using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

// Ce qu'affiche une tuile.
public class Tile
{
    internal AppEntry App;
    public string Name { get; set; }
    public string Tip { get; set; }
    public ImageSource Icon { get; set; }
    public Visibility NewBadge { get; set; }
    public bool Fav { get; set; }
    public ImageSource Cover { get; set; }
    public ImageSource SmallIcon { get { return Cover == null ? Icon : null; } } // seulement sans jaquette
}

// Charge de chaque thread, lue directement aupres de Windows.
static class CpuLoad
{
    [StructLayout(LayoutKind.Sequential)]
    struct Perf { public long Idle, Kernel, User, Dpc, Interrupt; public uint Count; }
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, [Out] Perf[] buf, int size, out int read);
    static Perf[] last;

    public static double[] Read()
    {
        int n = Environment.ProcessorCount, read;
        Perf[] now = new Perf[n];
        double[] load = new double[n];
        if (NtQuerySystemInformation(8, now, Marshal.SizeOf(typeof(Perf)) * n, out read) != 0) return load;
        if (last != null)
            for (int i = 0; i < n; i++)
            {
                double total = (now[i].Kernel - last[i].Kernel) + (now[i].User - last[i].User); // Kernel inclut Idle
                if (total > 0) load[i] = Math.Max(0, Math.Min(1, 1 - (now[i].Idle - last[i].Idle) / total));
            }
        last = now;
        return load;
    }
}

class MainWindow
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "CoreSkip";

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    public readonly Window Win;
    readonly bool trial; // essai : ni icone pres de l'horloge, ni demarrage automatique
    readonly Forms.NotifyIcon tray;
    readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
    readonly AutoResetEvent rescan = new AutoResetEvent(false);
    readonly HashSet<string> fresh = new HashSet<string>();
    readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>(), covers = new Dictionary<string, ImageSource>();
    readonly List<Border> meterFill = new List<Border>();
    readonly List<Border> meterCell = new List<Border>();
    readonly List<ToggleButton> threadKeys = new List<ToggleButton>();
    readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
    readonly DispatcherTimer tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    readonly TestPage testPage;
    readonly JournalPage journalPage;
    readonly RulesUi rulesUi;
    List<AppEntry> apps = new List<AppEntry>();
    bool quitting, scanned, syncing;

    T Get<T>(string name) where T : class { return (T)Win.FindName(name); }
    Brush Res(string name) { return (Brush)Win.FindResource(name); }

    public MainWindow(bool trialMode)
    {
        trial = trialMode;
        Win = L.LoadWindow("Fenetre.xaml");
        System.Drawing.Icon exeIcon = System.Drawing.Icon.ExtractAssociatedIcon(Program.ExePath);
        ImageSource logo = Imaging.CreateBitmapSourceFromHIcon(exeIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        Win.Icon = logo;
        Get<Image>("Logo").Source = logo;
        if (Launcher.IsAdmin) { Win.Title += L.T(" (administrateur)"); Get<StackPanel>("RowAdmin").Visibility = Visibility.Collapsed; }

        // Fenetre
        Get<Button>("BtnMin").Click += delegate { Win.WindowState = WindowState.Minimized; };
        Get<Button>("BtnMax").Click += delegate { Win.WindowState = Win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; };
        Get<Button>("BtnClose").Click += delegate { Win.Close(); };
        Win.StateChanged += delegate
        {
            bool max = Win.WindowState == WindowState.Maximized;
            Get<Grid>("Root").Margin = new Thickness(max ? 7 : 0); // sinon Windows coupe les bords
            Get<Button>("BtnMax").Content = max ? "\uE923" : "\uE922";
        };
        Win.Closing += OnClosing;

        // Navigation et recherche
        foreach (string n in new[] { "NavApps", "NavWindows", "NavTest", "NavJournal", "NavSettings" })
            Get<RadioButton>(n).Checked += delegate { Get<TextBox>("Search").Text = ""; Fill(); Get<ScrollViewer>("PageApps").ScrollToTop(); SlideIn(); };
        TextBox search = Get<TextBox>("Search");
        search.TextChanged += delegate
        {
            Get<TextBlock>("SearchHint").Visibility = search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
            Fill();
        };
        search.KeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape) search.Text = "";
            if (e.Key != Key.Enter || search.Text.Trim() == "") return;
            Tile first = new[] { "ListOn", "ListGames", "ListMine", "ListWindows" }
                .SelectMany(n => Get<ItemsControl>(n).Items.Cast<Tile>()).FirstOrDefault();
            if (first != null) Launch(first.App);
        };
        Win.PreviewKeyDown += (s, e) =>
        {
            if (Get<Grid>("RuleDialog").Visibility == Visibility.Visible) return;
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (Get<DockPanel>("SearchRow").Visibility != Visibility.Visible) { Get<RadioButton>("NavApps").IsChecked = true; Win.UpdateLayout(); }
                search.Focus();
                e.Handled = true;
            }
        };

        // Tuiles
        Win.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
        {
            Tile t = TileOf(e.OriginalSource);
            if (t == null) return;
            FrameworkElement source = (FrameworkElement)e.OriginalSource;
            if (source.Tag as string == "fav") ToggleFavorite(t.App); else Launch(t.App);
        }));
        Win.AddHandler(FrameworkElement.ContextMenuOpeningEvent, new ContextMenuEventHandler((s, e) =>
        {
            Tile t = TileOf(e.Source) ?? TileOf(e.OriginalSource);
            if (t == null) return;
            e.Handled = true;
            OpenMenu(t.App, (UIElement)e.Source);
        }));
        Get<Button>("BtnAdd").Click += delegate { AddManual(); };

        // Reglages
        BuildLanguages();
        BuildThreads();
        testPage = new TestPage(Win, BlockThreads);
        if (!trial && Config.FirstRun)
        {
            Get<RadioButton>("NavTest").IsChecked = true;
            Get<TextBlock>("TestStatus").Text = L.T("Aucun cœur n'est bloqué pour l'instant. Lance le test pour trouver un cœur défaillant, ou choisis-le dans Réglages. Ferme tes jeux avant : le PC peut redémarrer.");
        }
        Get<TextBlock>("CpuText").Text = Cpu.Summary;
        rulesUi = new RulesUi(Win, Toast);
        journalPage = new JournalPage(Win);
        GuardHistory.Load();
        Get<RadioButton>("NavJournal").Checked += delegate { journalPage.Refresh(); };
        if (!trial && testPage.ShowInterrupted()) Get<RadioButton>("NavTest").IsChecked = true;
        CheckBox guard = Get<CheckBox>("SwGuard"), startup = Get<CheckBox>("SwStartup"), adminStart = Get<CheckBox>("SwAdminStart");
        guard.IsChecked = Config.Guard;
        guard.Click += delegate
        {
            Config.Guard = guard.IsChecked == true;
            Config.Save();
            if (!Config.Guard) Affinity.Restore();
            UpdateState();
        };
        if (!trial)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null && k.GetValue(Program.OldName) != null) { k.DeleteValue(Program.OldName, false); SetStartup(true); } // ancien nom de l'appli
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                startup.IsChecked = k != null && k.GetValue(RunName) != null;
            if (startup.IsChecked == true) SetStartup(true); // remet le bon chemin si le dossier a ete deplace
            adminStart.IsChecked = AdminStart.Enabled;
            if (AdminStart.Enabled) startup.IsChecked = true;
            startup.Click += delegate
            {
                if (startup.IsChecked == true || !AdminStart.Enabled) { SetStartup(startup.IsChecked == true); return; }
                SetAdminStart(false, ok => { startup.IsChecked = !ok; if (ok) SetStartup(false); });
            };
            adminStart.Click += delegate
            {
                bool on = adminStart.IsChecked == true;
                SetAdminStart(on, ok =>
                {
                    if (!ok) { Toast(L.T("Rien n'a changé : Windows n'a pas donné son accord.")); return; }
                    SetStartup(!on); // la tache remplace le demarrage normal
                    startup.IsChecked = true;
                    Toast(on ? L.T("CoreSkip s'ouvrira en administrateur au prochain démarrage.") : L.T("CoreSkip s'ouvrira normalement au prochain démarrage."));
                });
            };
        }
        Get<Button>("BtnAdmin").Click += delegate
        {
            if (Program.RestartAsAdmin()) { quitting = true; Win.Close(); }
        };

        toastTimer.Tick += delegate { toastTimer.Stop(); FadeToast(0); };
        tick.Tick += delegate
        {
            UpdateState();
            if (!trial) GuardHistory.Track(Config.Guard && Config.Excluded.Count > 0, string.Join(",", Config.Excluded));
            if (Win.IsVisible && Get<RadioButton>("NavJournal").IsChecked == true) journalPage.Tick();
        };

        if (!trial)
        {
            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            menu.Items.Add(L.T("Ouvrir"), null, delegate { Show(); });
            menu.Items.Add(L.T("Quitter (arrête la protection)"), null, delegate { quitting = true; Win.Close(); });
            tray = new Forms.NotifyIcon { Icon = exeIcon, Text = "CoreSkip", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += delegate { Show(); };
        }

        if (trial) { Win.WindowStartupLocation = WindowStartupLocation.Manual; Win.Left = -6000; Win.Top = 0; Win.ShowActivated = false; } // hors ecran
        // Cree la fenetre Windows meme si elle reste cachee, pour recevoir la demande d'une seconde ouverture.
        IntPtr handle = new WindowInteropHelper(Win).EnsureHandle();
        HwndSource.FromHwnd(handle).AddHook(Hook);
        Program.ChangeWindowMessageFilterEx(handle, Program.ShowMessage, 1, IntPtr.Zero);
        Program.ChangeWindowMessageFilterEx(handle, Program.QuitMessage, 1, IntPtr.Zero);
        int round = 2;
        DwmSetWindowAttribute(handle, 33, ref round, 4); // coins arrondis de Windows 11

        Fill();
        UpdateState();
        tick.Start();
        StartWorkers();
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Program.ShowMessage && !trial) Show();
        if (msg == Program.QuitMessage && !trial) Quit(); // demande de l'installateur
        return IntPtr.Zero;
    }

    void Quit() { quitting = true; Win.Close(); }

    // Langue : un bouton par choix. L'appli se rouvre dans la nouvelle langue.
    void BuildLanguages()
    {
        foreach (string code in new[] { "" }.Concat(L.Codes))
        {
            string c = code;
            RadioButton b = new RadioButton { Style = (Style)Win.FindResource("CoreKey"), GroupName = "langue", Height = 36, MinWidth = 144, Margin = new Thickness(0, 0, 8, 0),
                Content = c == "" ? L.T("Comme Windows") : L.NameOf(c), IsChecked = Config.Language == c };
            b.Click += delegate
            {
                if (Config.Language == c) return;
                Config.Language = c;
                Config.SaveLanguage();
                string before = L.Code;
                L.Use(c);
                string now = L.Code;
                L.Use(before);
                if (now == before) return;
                if (testPage.Running) { Toast(L.T("La langue changera à la prochaine ouverture de CoreSkip.")); return; }
                if (!trial && Program.Reopen()) Quit();
            };
            Get<StackPanel>("LanguageRow").Children.Add(b);
        }
    }

    public void ShowSettings() { Get<RadioButton>("NavSettings").IsChecked = true; }

    public void Show()
    {
        Win.Show();
        if (Win.WindowState == WindowState.Minimized) Win.WindowState = WindowState.Normal;
        if (!trial) Win.Activate();
    }

    static Tile TileOf(object source)
    {
        FrameworkElement f = source as FrameworkElement;
        return f == null ? null : f.DataContext as Tile;
    }

    // ------------------------------------------------ Travail de fond
    void StartWorkers()
    {
        Thread scan = new Thread(ScanLoop) { IsBackground = true };
        scan.SetApartmentState(ApartmentState.STA);
        scan.Start();
        new Thread(GuardLoop) { IsBackground = true }.Start();
        foreach (Environment.SpecialFolder sf in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
        {
            string dir = Environment.GetFolderPath(sf);
            if (!Directory.Exists(dir)) continue;
            FileSystemWatcher w = new FileSystemWatcher(dir) { IncludeSubdirectories = true };
            w.Created += delegate { rescan.Set(); };
            w.Deleted += delegate { rescan.Set(); };
            w.Renamed += delegate { rescan.Set(); };
            w.EnableRaisingEvents = true;
            watchers.Add(w);
        }
    }

    void GuardLoop()
    {
        while (true)
        {
            try { Affinity.Sweep(); } catch (Exception e) { Debug.WriteLine(e); }
            Thread.Sleep(1000);
        }
    }

    // Se reveille a chaque changement du menu Demarrer, et sinon toutes les 30 s (Store, Steam, Epic).
    void ScanLoop()
    {
        while (true)
        {
            List<AppEntry> result = Scanner.Scan(true);
            Dictionary<string, ImageSource> added = new Dictionary<string, ImageSource>(), addedCovers = new Dictionary<string, ImageSource>();
            foreach (AppEntry a in result)
                if (!icons.ContainsKey(a.Target) && !added.ContainsKey(a.Target)) added[a.Target] = ToWpf(a.Icon);
            foreach (AppEntry a in result)
                if (a.CoverPath != null && !covers.ContainsKey(a.Target)) { ImageSource c = LoadCover(a.CoverPath); if (c != null) addedCovers[a.Target] = c; }
            if (Win.Dispatcher.HasShutdownStarted) return;
            try
            {
                Win.Dispatcher.Invoke((Action)(() =>
                {
                    foreach (KeyValuePair<string, ImageSource> i in added) icons[i.Key] = i.Value;
                    foreach (KeyValuePair<string, ImageSource> i in addedCovers) covers[i.Key] = i.Value;
                    if (addedCovers.Count > 0) scanned = false; // redessine meme si la liste n'a pas change
                    OnScanned(result);
                }));
            }
            catch (OperationCanceledException) { return; } // fermeture en cours
            if (rescan.WaitOne(30000)) Thread.Sleep(1500); // laisse l'installateur finir ses raccourcis
        }
    }

    static ImageSource LoadCover(string path)
    {
        try
        {
            BitmapImage b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = 264;
            b.UriSource = new Uri(path);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) { Debug.WriteLine(e); return null; } // image absente ou illisible : l'icone suffit
    }

    static ImageSource ToWpf(System.Drawing.Bitmap b)
    {
        using (MemoryStream m = new MemoryStream())
        {
            b.Save(m, System.Drawing.Imaging.ImageFormat.Png);
            m.Position = 0;
            BitmapFrame f = BitmapFrame.Create(m, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            f.Freeze();
            return f;
        }
    }

    void OnScanned(List<AppEntry> result)
    {
        bool first = Config.Known == null;
        if (first) Config.Known = new HashSet<string>();
        List<string> added = new List<string>();
        foreach (AppEntry a in result)
            if (Config.Known.Add(a.Target) && !first) { fresh.Add(a.Target); added.Add(a.Name); }
        bool changed = !scanned || !result.Select(a => a.Target + a.Name).SequenceEqual(apps.Select(a => a.Target + a.Name));
        apps = result;
        scanned = true;
        if (first || added.Count > 0) Config.Save();
        if (added.Count > 0)
        {
            string names = string.Join(", ", added.Take(5));
            if (Win.IsVisible) Toast(L.T("Ajouté : {0}", names));
            else if (tray != null) tray.ShowBalloonTip(4000, L.T("Nouvelle application ajoutée"), names, Forms.ToolTipIcon.Info);
        }
        if (changed) Fill();
    }

    // ------------------------------------------------ Affichage
    void Fill()
    {
        bool settings = Get<RadioButton>("NavSettings").IsChecked == true, windows = Get<RadioButton>("NavWindows").IsChecked == true;
        bool testing = Get<RadioButton>("NavTest").IsChecked == true, journal = Get<RadioButton>("NavJournal").IsChecked == true;
        string q = Get<TextBox>("Search").Text.Trim();
        bool searching = q != "";
        Get<DockPanel>("SearchRow").Visibility = settings || testing || journal ? Visibility.Collapsed : Visibility.Visible;
        Get<Button>("BtnAdd").Visibility = windows ? Visibility.Collapsed : Visibility.Visible;
        Get<TextBlock>("HeadWindows").Visibility = searching ? Visibility.Visible : Visibility.Collapsed; // sinon repete le titre de la page
        Get<TextBlock>("PageTitle").Text = L.T(settings ? "Réglages" : testing ? "Test des cœurs" : journal ? "Plantages" : windows ? "Outils Windows" : "Mes applications");
        Get<TextBlock>("PageNote").Text = L.T(settings ? "Choisis les threads à éviter et ce qui est protégé."
            : testing ? "Chaque thread refait des calculs dont le résultat est connu, même sur les cœurs bloqués."
            : journal ? "Les applis que Windows a vues planter ces 30 derniers jours, et pourquoi."
            : windows ? "Les applications fournies avec Windows." : Config.Excluded.Count == 0 ? "Aucun cœur n'est bloqué pour l'instant." : "Elles se lancent sans utiliser les threads bloqués.");
        Get<ScrollViewer>("PageSettings").Visibility = settings && !searching ? Visibility.Visible : Visibility.Collapsed;
        Get<ScrollViewer>("PageTest").Visibility = testing && !searching ? Visibility.Visible : Visibility.Collapsed;
        Get<ScrollViewer>("PageJournal").Visibility = journal && !searching ? Visibility.Visible : Visibility.Collapsed;
        Get<ScrollViewer>("PageApps").Visibility = (settings || testing || journal) && !searching ? Visibility.Collapsed : Visibility.Visible;

        List<Tile> on = new List<Tile>(), mine = new List<Tile>(), tools = new List<Tile>(), games = new List<Tile>(), favs = new List<Tile>(), recent = new List<Tile>();
        bool home = !searching && !windows;
        foreach (AppEntry a in apps.OrderBy(x => fresh.Contains(x.Target) ? 0 : 1))
        {
            if (searching && a.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
            Category c = a.Category;
            // La recherche porte sur tout, quelle que soit la page.
            bool fav = Config.Favorites.Contains(a.Target);
            if (home && fav) { favs.Add(NewTile(a)); continue; }
            if (home && Config.Recent.Contains(a.Target)) recent.Add(NewTile(a));
            if (!searching && (c == Category.OutilWindows) != windows) continue;
            (c == Category.ToujoursAllumee ? on : c == Category.OutilWindows ? tools : a.IsGame ? games : mine).Add(NewTile(a));
        }
        Section("SecFav", "ListFav", favs.OrderBy(t => Config.Favorites.IndexOf(t.App.Target)).ToList());
        Section("SecRecent", "ListRecent", recent.OrderBy(t => Config.Recent.IndexOf(t.App.Target)).Take(5).ToList());
        Section("SecGames", "ListGames", games);
        Section("SecOn", "ListOn", on);
        Section("SecMine", "ListMine", mine);
        Section("SecWindows", "ListWindows", tools);
        TextBlock empty = Get<TextBlock>("Empty");
        empty.Visibility = on.Count + mine.Count + tools.Count + games.Count + favs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = !scanned ? L.T("Recherche de tes applications…")
            : searching ? L.T("Aucune application ne correspond à « {0} ».", q) : L.T("Aucune application ici pour l'instant.");
    }

    Tile NewTile(AppEntry a)
    {
        ImageSource cover;
        covers.TryGetValue(a.Target, out cover);
        AppRule rule = Config.Rules.FirstOrDefault(x => x.Target == a.Target);
        return new Tile
        {
            App = a, Name = a.Name, Icon = icons[a.Target], Cover = cover, Fav = Config.Favorites.Contains(a.Target),
            Tip = (a.Source == "Windows" ? a.Name : a.Name + " (" + L.T(a.Source) + ")") + (rule == null ? "" : "\n" + rule.CoresText),
            NewBadge = fresh.Contains(a.Target) ? Visibility.Visible : Visibility.Collapsed
        };
    }

    void Section(string panel, string list, List<Tile> tiles)
    {
        Get<StackPanel>(panel).Visibility = tiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Get<ItemsControl>(list).ItemsSource = tiles;
    }

    // Petite transition au changement de page.
    void SlideIn()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        Grid pages = Get<Grid>("Pages");
        TimeSpan d = TimeSpan.FromMilliseconds(180);
        pages.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
        pages.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, d) { EasingFunction = new QuadraticEase() });
    }

    void BuildThreads()
    {
        List<CoreResult> cores = CoreTest.AllCores();
        UniformGrid meter = Get<UniformGrid>("Meter"), grid = Get<UniformGrid>("ThreadGrid");
        meter.Columns = cores.Count;
        meter.Rows = cores.Max(c => c.Progress.Count);
        // Une colonne par coeur, une ligne par thread.
        for (int row = 0; row < meter.Rows; row++)
            foreach (CoreResult c in cores)
            {
                if (row >= c.Progress.Count) { meter.Children.Add(new Border()); continue; }
                int t = c.Progress[row].Cpu;
                Border fill = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(3), Tag = t };
                Border cell = new Border { Height = 26, Margin = new Thickness(0, 0, cores.Count > 12 ? 2 : 4, 4), CornerRadius = new CornerRadius(cores.Count > 12 ? 1 : 3), Child = fill, Tag = t };
                meter.Children.Add(cell);
                meterFill.Add(fill);
                meterCell.Add(cell);
            }
        foreach (CoreResult c in cores)
        {
            UniformGrid keys = new UniformGrid { Rows = 1, Margin = new Thickness(0, 10, -6, -6) };
            foreach (ThreadProgress p in c.Progress)
            {
                ToggleButton key = new ToggleButton { Style = (Style)Win.FindResource("ThreadKey"), Content = p.Cpu.ToString(), Tag = p.Cpu };
                System.Windows.Automation.AutomationProperties.SetName(key, L.T("Thread {0}, cœur {1}", p.Cpu, c.Core));
                key.IsChecked = Config.Excluded.Contains(p.Cpu);
                key.Click += delegate { ApplyThreads(key); };
                keys.Children.Add(key);
                threadKeys.Add(key);
            }
            StackPanel box = new StackPanel();
            StackPanel name = new StackPanel { Orientation = Orientation.Horizontal };
            name.Children.Add(new TextBlock { Text = L.T("Cœur {0}", c.Core), FontSize = 15, FontWeight = FontWeights.SemiBold });
            name.Children.Add(new TextBlock { Text = Cpu.Kind(c.Core), FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(6, 0, 0, 1), VerticalAlignment = VerticalAlignment.Bottom });
            box.Children.Add(name);
            box.Children.Add(keys);
            grid.Children.Add(new Border { Child = box, Style = (Style)Win.FindResource("Panel"), Padding = new Thickness(15, 13, 15, 15) });
        }
        grid.SizeChanged += delegate { grid.Columns = grid.ActualWidth < 700 ? 2 : 4; };
    }

    // Bloque ces threads en plus de ceux deja choisis.
    void BlockThreads(IEnumerable<int> threads)
    {
        ToggleButton last = null;
        foreach (ToggleButton k in threadKeys.Where(k => threads.Contains((int)k.Tag))) { k.IsChecked = true; last = k; }
        if (last != null) ApplyThreads(last);
    }

    void ApplyThreads(ToggleButton changed)
    {
        if (syncing) return;
        List<int> chosen = threadKeys.Where(k => k.IsChecked == true).Select(k => (int)k.Tag).OrderBy(i => i).ToList();
        if (chosen.Count == threadKeys.Count)
        {
            syncing = true;
            changed.IsChecked = !changed.IsChecked;
            syncing = false;
            Toast(L.T("Il faut laisser au moins un thread libre."));
            return;
        }
        Affinity.Restore();
        Config.Excluded = chosen;
        Config.Save();
        Affinity.ProtectSelf();
        testPage.Refresh();
        UpdateState();
    }

    void UpdateState()
    {
        bool none = Config.Excluded.Count == 0;
        Get<System.Windows.Shapes.Ellipse>("StateDot").Fill = Res(!Config.Guard ? "Bad" : none ? "Muted" : "Ok");
        Get<TextBlock>("StateText").Text = L.T(!Config.Guard ? "Protection coupée" : none ? "Aucun cœur bloqué" : "Protection active");
        if (!Win.IsVisible) return;
        double[] load = CpuLoad.Read();
        for (int i = 0; i < meterFill.Count; i++)
        {
            int t = (int)meterFill[i].Tag;
            bool blocked = Config.Excluded.Contains(t);
            double used = t < load.Length ? load[t] : 0;
            meterCell[i].Background = blocked ? new SolidColorBrush(Color.FromRgb(0x4A, 0x20, 0x1D)) : Res("Line");
            meterCell[i].ToolTip = L.T("Thread {0} : {1} %", t, (int)(used * 100)) + (blocked ? " (" + L.T("bloqué") + ")" : "");
            meterFill[i].Background = Res(blocked ? "Bad" : "Ok");
            meterFill[i].BeginAnimation(FrameworkElement.HeightProperty,
                new DoubleAnimation(Math.Max(2, used * 26), TimeSpan.FromMilliseconds(400)));
        }
        string list = string.Join(", ", Config.Excluded);
        Get<TextBlock>("MeterText").Text = !Config.Guard ? L.T("Active-la dans Réglages.") : none ? L.T("Choisis-le dans Réglages, ou lance le test.") : L.T(Config.Excluded.Count > 1 ? "Threads {0} bloqués" : "Thread {0} bloqué", list)
            + "\n" + L.T("{0} processus protégés", Affinity.ProtectedCount);
        rulesUi.Tick();
        List<string> refused = Affinity.Refused;
        Get<TextBlock>("RefusedText").Text = !Config.Guard ? L.T("La protection est coupée.")
            : none ? L.T("Aucun thread n'est bloqué.") : refused.Count == 0 ? L.T("Aucun.")
            : L.T("Windows refuse de les modifier, ils peuvent encore utiliser les threads bloqués : {0}.", string.Join(", ", refused));
    }

    void Toast(string text)
    {
        Get<TextBlock>("ToastText").Text = text;
        FadeToast(1);
        toastTimer.Stop();
        toastTimer.Start();
    }

    void FadeToast(double to)
    {
        Get<Border>("Toast").BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(180)));
    }

    // ------------------------------------------------ Actions
    void Launch(AppEntry a)
    {
        try
        {
            Launcher.Launch(a.Target);
            Toast(!Config.Guard && Config.Excluded.Count > 0 && (Launcher.IsAdmin || a.Source != "Ajout manuel")
                ? L.T("{0} se lance, mais la protection est coupée : active-la dans Réglages.", a.Name)
                : L.T(Config.Excluded.Count == 0 ? "{0} se lance" : "{0} se lance sans les threads bloqués", a.Name));
            fresh.Remove(a.Target);
            Config.Recent.Remove(a.Target);
            Config.Recent.Insert(0, a.Target);
            if (Config.Recent.Count > 12) Config.Recent.RemoveRange(12, Config.Recent.Count - 12);
            Config.Save();
            Fill();
        }
        catch (Exception e) { Toast(L.T("Impossible de lancer {0} : {1}", a.Name, e.Message)); }
    }

    void OpenMenu(AppEntry a, UIElement target)
    {
        ContextMenu m = new ContextMenu { PlacementTarget = target };
        AddItem(m, "Lancer", () => Launch(a));
        AddItem(m, Config.Favorites.Contains(a.Target) ? "Retirer des favoris" : "Ajouter aux favoris", () => ToggleFavorite(a));
        AddItem(m, "Choisir les cœurs…", () => rulesUi.Open(a));
        if (a.Category != Category.ToujoursAllumee) AddItem(m, "Déplacer vers Toujours allumées", () => Move(a, Category.ToujoursAllumee));
        if (a.Category != Category.MesApplis) AddItem(m, "Déplacer vers Applications et jeux", () => Move(a, Category.MesApplis));
        if (a.Category != Category.OutilWindows) AddItem(m, "Déplacer vers Outils Windows", () => Move(a, Category.OutilWindows));
        if (Config.Manual.Contains(a.Target))
            AddItem(m, "Retirer de la liste", () =>
            {
                Config.Manual = Config.Manual.Where(p => p != a.Target).ToList();
                Config.Save();
                rescan.Set();
            });
        m.IsOpen = true;
    }

    static void AddItem(ContextMenu m, string text, Action action)
    {
        MenuItem i = new MenuItem { Header = L.T(text) };
        i.Click += delegate { action(); };
        m.Items.Add(i);
    }

    void Move(AppEntry a, Category c)
    {
        Config.Moved[a.Target] = c;
        Config.Save();
        Fill();
        Toast(L.T("{0} déplacé vers {1}", a.Name, L.T(c == Category.ToujoursAllumee ? "Toujours allumées" : c == Category.MesApplis ? "Applications et jeux" : "Outils Windows")));
    }

    void AddManual()
    {
        OpenFileDialog d = new OpenFileDialog { Filter = L.T("Applications") + "|*.exe;*.lnk;*.bat", Title = L.T("Ajouter une application"), DereferenceLinks = false };
        if (d.ShowDialog(Win) != true || Config.Manual.Contains(d.FileName)) return;
        Config.Manual = new List<string>(Config.Manual) { d.FileName };
        Config.Save();
        rescan.Set();
    }

    // Windows peut demander l'accord de l'utilisateur : on attend sans bloquer la fenetre.
    void SetAdminStart(bool on, Action<bool> done)
    {
        CheckBox a = Get<CheckBox>("SwAdminStart"), s = Get<CheckBox>("SwStartup");
        a.IsEnabled = s.IsEnabled = false;
        new Thread(() =>
        {
            bool ok = AdminStart.Set(on);
            Win.Dispatcher.BeginInvoke((Action)(() =>
            {
                a.IsEnabled = s.IsEnabled = true;
                a.IsChecked = AdminStart.Enabled;
                done(ok);
            }));
        }) { IsBackground = true }.Start();
    }

    void ToggleFavorite(AppEntry a)
    {
        bool removed = Config.Favorites.Remove(a.Target);
        if (!removed) Config.Favorites.Add(a.Target);
        Config.Save();
        Fill();
        Toast(L.T(removed ? "{0} retiré des favoris" : "{0} ajouté aux favoris", a.Name));
    }

    void SetStartup(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            if (on) k.SetValue(RunName, "\"" + Program.HomeExe + "\" --cache");
            else k.DeleteValue(RunName, false);
    }

    void OnClosing(object sender, CancelEventArgs e)
    {
        if (!quitting && !trial && Config.Guard)
        {
            e.Cancel = true;
            Win.Hide();
            tray.ShowBalloonTip(3000, L.T("Protection toujours active"), L.T("Le lanceur reste près de l'horloge. Clic droit puis Quitter pour l'arrêter."), Forms.ToolTipIcon.Info);
            return;
        }
        testPage.Stop();
        if (!trial) GuardHistory.Save();
        if (tray != null) tray.Dispose();
        Application.Current.Shutdown();
    }
}

static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ChangeWindowMessageFilterEx(IntPtr h, int msg, int action, IntPtr info);
    public static readonly int ShowMessage = RegisterWindowMessage("CoreSkip_Show");
    public static readonly int QuitMessage = RegisterWindowMessage("CoreSkip_Quit");
    public static readonly string ExePath = Assembly.GetExecutingAssembly().Location;
    // Le fichier ouvert par l'utilisateur, meme quand c'est la copie de Program Files qui tourne.
    public static string HomeExe
    {
        get { string f = Path.Combine(Config.Dir, "CoreSkip.exe"); return File.Exists(f) ? f : ExePath; }
    }
    public const string OldName = "LanceurSansCoeur6"; // nom de l'appli jusqu'a la version 2.4
    static bool OldNameRunning { get { return Process.GetProcessesByName(OldName).Length > 0; } }
    const string Title = "CoreSkip";
    static Mutex instance;

    static bool TakeInstance()
    {
        bool created;
        try { instance = new Mutex(true, "CoreSkip", out created); }
        catch (UnauthorizedAccessException) { return false; } // une instance administrateur tourne deja
        if (!created) ReleaseInstance();
        return created;
    }
    static void ReleaseInstance() { if (instance != null) { instance.Dispose(); instance = null; } }

    public static bool RestartAsAdmin()
    {
        try
        {
            using (Process.Start(new ProcessStartInfo(ExePath, "--remplacer") { UseShellExecute = true, Verb = "runas" })) { }
            return true;
        }
        catch (Win32Exception) { return false; } // demande refusee
    }

    // Rouvre l'appli avec les memes droits, une fois celle-ci fermee.
    public static bool Reopen()
    {
        string args = "--apres " + Process.GetCurrentProcess().Id + " --reglages --dossier \"" + Config.Dir.TrimEnd('\\') + "\"";
        try { using (Process.Start(new ProcessStartInfo(ExePath, args) { UseShellExecute = false })) { } return true; }
        catch (Win32Exception) { return false; }
    }

    static IEnumerable<Process> OtherInstances()
    {
        int self = Process.GetCurrentProcess().Id;
        return Process.GetProcessesByName("CoreSkip").Concat(Process.GetProcessesByName(OldName)).Where(p => p.Id != self);
    }

    // Demarree avant la derniere mise a jour du fichier = ancienne version.
    static bool OldVersionRunning()
    {
        if (OldNameRunning) return true;
        if (AdminStart.CopyOutdated && OtherInstances().Any()) return true;
        DateTime built = File.GetLastWriteTime(ExePath);
        foreach (Process p in OtherInstances())
            using (p)
                try { if (p.StartTime < built) return true; }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
        return false;
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length >= 5 && args[0] == "--coeur") { Environment.ExitCode = CoreWorker.Work(args); return; }
        if (args.Length == 4 && args[0] == "--tache") { Environment.ExitCode = AdminStart.Apply(args[1] == "oui", args[2], args[3]) ? 0 : 1; return; }
        Config.Load();
        Affinity.ProtectSelf();

        // Diagnostic : --liste fichier.txt  /  --lancer "nom de l'application"  /  --essai
        if (args.Length == 2 && args[0] == "--liste")
        {
            File.WriteAllLines(args[1], Scanner.Scan(false).Select(a => a.Category + "\t" + a.Source + "\t" + a.Name + "\t" + a.Target), Encoding.UTF8);
            return;
        }
        if (args.Length == 2 && args[0] == "--lancer")
        {
            AppEntry a = Scanner.Scan(false).FirstOrDefault(x => x.Name.Equals(args[1], StringComparison.CurrentCultureIgnoreCase));
            if (a == null) { Environment.ExitCode = 1; return; }
            Launcher.Launch(a.Target);
            return;
        }

        int after = Array.IndexOf(args, "--apres"), pid;
        if (after >= 0 && after + 1 < args.Length && int.TryParse(args[after + 1], out pid))
            try { using (Process p = Process.GetProcessById(pid)) p.WaitForExit(10000); }
            catch (ArgumentException) { } // deja fermee

        bool trial = args.Contains("--essai");
        if (args.Contains("--remplacer"))
            foreach (Process p in OtherInstances())
                using (p)
                    try { p.Kill(); p.WaitForExit(5000); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }

        if (!trial && (OldNameRunning || !TakeInstance()))
        {
            if (!OldVersionRunning()) PostMessage((IntPtr)0xFFFF, ShowMessage, IntPtr.Zero, IntPtr.Zero); // montre la fenetre deja ouverte
            else if (MessageBox.Show(L.T("Une ancienne version de CoreSkip est encore ouverte.\n\nLa fermer et ouvrir la nouvelle ? Windows va demander l'autorisation."),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) RestartAsAdmin();
            return;
        }

        if (!trial) AdminStart.RefreshCopy();
        Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        MainWindow w = new MainWindow(trial);
        if (args.Contains("--reglages")) w.ShowSettings();
        if (!args.Contains("--cache")) w.Show();
        app.Run();
        ReleaseInstance();
    }
}
