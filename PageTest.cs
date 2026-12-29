using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

// Page "Test des coeurs" : une carte par coeur, une ligne par thread, une case par type de calcul.
class TestPage
{
    class Card
    {
        public RadioButton Root;
        public TextBlock State, Blocked, Kind;
        public Border Bar;
        public List<Border[]> Cells = new List<Border[]>();
        public List<TextBlock> Counts = new List<TextBlock>();
        public CoreState Shown = CoreState.Attente;
    }

    static CultureInfo Fr { get { return L.Culture; } }
    readonly Window win;
    readonly Dictionary<int, Card> cards = new Dictionary<int, Card>();
    readonly Dictionary<int, CoreResult> shown = new Dictionary<int, CoreResult>(); // dernier resultat de chaque coeur
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
    readonly TextBlock status;
    readonly Button quick, full, stop, one, block;
    readonly Action<IEnumerable<int>> blockThreads;
    readonly List<TextBlock> phases = new List<TextBlock>();
    TextBlock[,] table;
    CoreTest test, last;
    int selected;
    bool follow; // le detail suit le coeur en cours tant que l'utilisateur n'en choisit pas un

    T Get<T>(string n) where T : class { return (T)win.FindName(n); }
    Brush Res(string n) { return (Brush)win.FindResource(n); }
    static bool Animated { get { return SystemParameters.ClientAreaAnimation; } }

    public TestPage(Window w, Action<IEnumerable<int>> onBlock)
    {
        blockThreads = onBlock;
        win = w;
        status = Get<TextBlock>("TestStatus");
        quick = Get<Button>("BtnQuick");
        full = Get<Button>("BtnFull");
        stop = Get<Button>("BtnStop");
        one = Get<Button>("BtnOne");
        block = Get<Button>("BtnBlock");
        quick.Content = L.T("Test rapide ({0} min)", Minutes(20));
        full.Content = L.T("Test approfondi ({0} min)", Minutes(180));
        block.Click += delegate
        {
            CoreResult r = ToBlock;
            if (r == null) return;
            blockThreads(r.Progress.Select(t => t.Cpu));
            status.Text = L.T("Le cœur {0} est maintenant bloqué pour tes applications.", r.Core);
        };
        UniformGrid grid = Get<UniformGrid>("CoreGrid");
        foreach (CoreResult r in CoreTest.AllCores())
        {
            shown[r.Core] = r;
            grid.Children.Add((cards[r.Core] = Build(r)).Root);
        }
        grid.SizeChanged += delegate
        {
            bool narrow = grid.ActualWidth < 700;
            grid.Columns = narrow ? 2 : 4;
            StackPanel buttons = Get<StackPanel>("TestButtons"); // sous le texte si la fenetre est petite
            DockPanel.SetDock(buttons, narrow ? Dock.Bottom : Dock.Right);
            buttons.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness(24, 0, 0, 0);
        };

        CoreResult blocked = shown.Values.FirstOrDefault(IsBlocked);
        Select(blocked == null ? 0 : blocked.Core);
        Refresh();
        quick.Click += delegate { Start(new CoreTest(20, CoreTest.AllCores())); };
        full.Click += delegate { Start(new CoreTest(180, CoreTest.AllCores())); };
        one.Click += delegate { Start(new CoreTest(60, CoreTest.AllCores().Where(r => r.Core == selected))); };
        stop.Click += delegate { Stop(); };
        timer.Tick += delegate { Refresh(); };
    }

    static int Minutes(int perCore) { return (int)Math.Ceiling(Cpu.Cores.Count * (perCore + 0.5) / 60); }

    // Un seul coeur en erreur et pas encore bloque : on propose de le faire. Plusieurs : c'est plutot un reglage general.
    CoreResult ToBlock
    {
        get
        {
            List<CoreResult> bad = shown.Values.Where(r => r.Failed).ToList();
            return test == null && bad.Count == 1 && shown.Count > 1 && !IsBlocked(bad[0]) ? bad[0] : null;
        }
    }

    static bool IsBlocked(CoreResult r) { return (r.Mask & ~Config.ExcludedMask) == 0; }

    // ------------------------------------------------ Construction
    Card Build(CoreResult r)
    {
        Card c = new Card();
        StackPanel p = new StackPanel();
        DockPanel head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        c.State = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(c.State, Dock.Right);
        head.Children.Add(c.State);
        StackPanel name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(new TextBlock { Text = L.T("Cœur {0}", r.Core), FontSize = 15, FontWeight = FontWeights.SemiBold });
        name.Children.Add(c.Kind = new TextBlock { Text = Cpu.Kind(r.Core), FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(6, 0, 0, 1), VerticalAlignment = VerticalAlignment.Bottom });
        name.Children.Add(c.Blocked = new TextBlock { Text = L.T("bloqué"), FontSize = 12, Foreground = Res("Bad"), Margin = new Thickness(6, 0, 0, 1), VerticalAlignment = VerticalAlignment.Bottom });
        head.Children.Add(name);
        p.Children.Add(head);
        foreach (ThreadProgress t in r.Progress)
        {
            DockPanel row = new DockPanel { Height = 22 };
            TextBlock label = new TextBlock { Text = "T" + t.Cpu, Width = 28, FontSize = 12, Foreground = Res("Muted"), VerticalAlignment = VerticalAlignment.Center };
            TextBlock count = new TextBlock { Width = 42, FontSize = 12, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(count, Dock.Right);
            row.Children.Add(label);
            row.Children.Add(count);
            UniformGrid cells = new UniformGrid { Rows = 1, VerticalAlignment = VerticalAlignment.Center };
            Border[] list = new Border[Calc.Names.Length];
            for (int k = 0; k < list.Length; k++)
                cells.Children.Add(list[k] = new Border { Height = 10, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 3, 0), ToolTip = L.T("Thread {0} : {1}", t.Cpu, L.T(Calc.Names[k])) });
            row.Children.Add(cells);
            p.Children.Add(row);
            c.Cells.Add(list);
            c.Counts.Add(count);
        }
        Grid track = new Grid { Height = 3, Margin = new Thickness(0, 8, 0, 0) };
        track.Children.Add(c.Bar = new Border { Background = Res("Ok"), CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 });
        p.Children.Add(track);
        c.Root = new RadioButton { Style = (Style)win.FindResource("CoreCard"), GroupName = "coeurs", Content = p };
        c.Root.Click += delegate { follow = false; Select(r.Core); Get<Border>("DetailPanel").BringIntoView(); };
        return c;
    }

    // Tableau du bas : une ligne par type de calcul, une colonne par thread.
    void Select(int core)
    {
        selected = core;
        cards[core].Root.IsChecked = true;
        CoreResult r = shown[core];
        Grid g = Get<Grid>("DetailGrid");
        g.Children.Clear(); g.RowDefinitions.Clear(); g.ColumnDefinitions.Clear();
        int n = r.Progress.Count;
        for (int i = 0; i <= n; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
        for (int k = 0; k <= Calc.Names.Length; k++) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        table = new TextBlock[Calc.Names.Length, n];
        Cell(g, 0, 0, L.T("Type de calcul")).Foreground = Res("Muted");
        for (int i = 0; i < n; i++) Cell(g, 0, i + 1, "Thread " + r.Progress[i].Cpu).Foreground = Res("Muted");
        for (int k = 0; k < Calc.Names.Length; k++)
        {
            Border line = new Border { Height = 1, Background = Res("Line"), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(line, k + 1); Grid.SetColumnSpan(line, n + 1);
            g.Children.Add(line);
            Cell(g, k + 1, 0, char.ToUpper(L.T(Calc.Names[k])[0]) + L.T(Calc.Names[k]).Substring(1));
            for (int i = 0; i < n; i++) table[k, i] = Cell(g, k + 1, i + 1, "");
        }
        UniformGrid steps = Get<UniformGrid>("PhaseRow");
        steps.Children.Clear(); phases.Clear();
        string[] names = n == 1 ? new[] { L.T("Thread {0} seul", r.Progress[0].Cpu), null, null, L.T("À-coups") }
            : new[] { L.T("Thread {0} seul", r.Progress[0].Cpu), L.T("Thread {0} seul", r.Progress[1].Cpu), L.T("Les deux"), L.T("À-coups") };
        foreach (string s in names)
        {
            TextBlock t = new TextBlock { Text = s, FontSize = 13, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            phases.Add(t);
            if (s != null) steps.Children.Add(new Border { Child = t, CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 6, 0) });
        }
        PaintDetail();
    }

    static TextBlock Cell(Grid g, int row, int col, string text)
    {
        TextBlock t = new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(t, row); Grid.SetColumn(t, col);
        g.Children.Add(t);
        return t;
    }

    // Appele au demarrage normal du lanceur : le PC s'est-il eteint pendant un test ?
    public bool ShowInterrupted()
    {
        int core = CoreTest.InterruptedCore();
        if (core < 0) return false;
        status.Text = L.T("Le PC s'est arrêté pendant le test du cœur {0}. Si tu ne l'as pas éteint toi-même, c'est un signe fort que ce cœur est instable.", core);
        if (shown.ContainsKey(core)) Select(core);
        return true;
    }

    // ------------------------------------------------ Deroulement
    public void Start(CoreTest t)
    {
        if (test != null) return;
        test = last = t;
        follow = true;
        quick.Visibility = full.Visibility = one.Visibility = Visibility.Collapsed;
        stop.Visibility = Visibility.Visible;
        foreach (CoreResult r in t.Results) shown[r.Core] = r;
        status.Text = L.T("Préparation…");
        Refresh();
        timer.Start();
        new Thread(() =>
        {
            string error = null;
            try { t.Run(() => win.Dispatcher.BeginInvoke((Action)Refresh)); }
            catch (Exception e) { error = L.T("Le test n'a pas pu continuer : {0}", e.Message); }
            win.Dispatcher.BeginInvoke((Action)(() => Finish(t, error)));
        }) { IsBackground = true }.Start();
    }

    public void Stop() { if (test != null) test.Stop(); }
    public bool Running { get { return test != null; } }

    void Finish(CoreTest t, string error)
    {
        timer.Stop();
        test = null;
        status.Text = error ?? CoreTest.Verdict(t, Config.ExcludedMask);
        quick.Visibility = full.Visibility = one.Visibility = Visibility.Visible;
        stop.Visibility = Visibility.Collapsed;
        CoreResult bad = t.Results.FirstOrDefault(r => r.Failed);
        if (follow && bad != null) Select(bad.Core);
        Refresh();
    }

    double Done { get { return test == null ? 0 : Math.Min(1, (DateTime.UtcNow - test.CoreStart).TotalSeconds / test.Seconds); } }

    public void Refresh()
    {
        CoreResult now = test == null ? null : test.Results.FirstOrDefault(r => r.State == CoreState.EnCours);
        if (now != null && follow && selected != now.Core) Select(now.Core);
        foreach (CoreResult r in shown.Values) Paint(r);
        PaintDetail();

        int count = last == null ? shown.Count : last.Results.Count;
        int finished = last == null ? 0 : last.Results.Count(r => r.State != CoreState.Attente && r.State != CoreState.EnCours);
        int bad = shown.Values.Count(r => r.Failed);
        Get<TextBlock>("StatCores").Text = finished + " / " + count;
        Get<TextBlock>("StatCalcs").Text = (last == null ? 0 : last.Results.Sum(r => r.Total)).ToString("N0", Fr);
        TextBlock b = Get<TextBlock>("StatBad");
        b.Text = bad.ToString();
        b.Foreground = bad > 0 ? Res("Bad") : win.Foreground;
        CoreResult toBlock = ToBlock;
        block.Visibility = toBlock == null ? Visibility.Collapsed : Visibility.Visible;
        if (toBlock != null) block.Content = L.T("Bloquer le cœur {0}", toBlock.Core);
        double all = (finished + (now == null ? 0 : Done)) / count;
        TimeSpan left = TimeSpan.FromSeconds(test == null ? 0 : (1 - all) * count * test.Seconds);
        Get<TextBlock>("StatTime").Text = test == null ? "–" : (left.TotalMinutes >= 1 ? (int)left.TotalMinutes + " min " : "") + left.Seconds + " s";
        SetWidth(Get<Border>("TestBar"), all * Get<Grid>("TestTrack").ActualWidth);
        if (now != null) status.Text = L.T("Test du cœur {0} en cours. Évite d'utiliser le PC pendant ce temps.", now.Core);
    }

    static void SetWidth(Border bar, double w)
    {
        if (Animated && w > bar.ActualWidth) bar.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(bar.ActualWidth, w, TimeSpan.FromMilliseconds(220)));
        else { bar.BeginAnimation(FrameworkElement.WidthProperty, null); bar.Width = Math.Max(0, w); }
    }

    static string Label(CoreState s)
    {
        switch (s)
        {
            case CoreState.EnCours: return L.T("En cours");
            case CoreState.Bon: return L.T("Aucune erreur");
            case CoreState.Erreur: return L.T("Erreur");
            case CoreState.Plante: return L.T("Planté");
            case CoreState.Invalide: return L.T("Non testé");
            default: return L.T("Pas testé");
        }
    }

    Brush Tint(CoreResult r)
    {
        return r.Failed ? Res("Bad") : r.State == CoreState.Bon ? Res("Ok") : r.State == CoreState.EnCours ? Brushes.White : Res("Muted");
    }

    void Paint(CoreResult r)
    {
        Card c = cards[r.Core];
        bool running = r.State == CoreState.EnCours;
        c.State.Text = r.State == CoreState.Bon ? "OK" : r.State == CoreState.Attente ? "–" : Label(r.State);
        c.State.Foreground = Tint(r);
        c.Blocked.Visibility = IsBlocked(r) ? Visibility.Visible : Visibility.Collapsed;
        c.Kind.Visibility = IsBlocked(r) ? Visibility.Collapsed : Visibility.Visible; // pas la place pour les deux
        for (int i = 0; i < c.Cells.Count; i++)
        {
            ThreadProgress t = r.Progress[i];
            for (int k = 0; k < c.Cells[i].Length; k++)
                c.Cells[i][k].Background = t.Bad == k ? Res("Bad") : running && t.Current == k ? Brushes.White : t.Counts[k] > 0 ? Res("Ok") : Res("Track");
            c.Counts[i].Text = t.Total == 0 ? "" : t.Total.ToString("N0", Fr);
        }
        SetWidth(c.Bar, running ? Done * ((FrameworkElement)c.Bar.Parent).ActualWidth : 0);
        AutomationProperties.SetName(c.Root, L.T("Cœur {0}, threads {1}, {2}", r.Core, r.Threads, Label(r.State)));
        if (c.Shown != r.State) Effect(c, r);
        c.Shown = r.State;
    }

    // Contour : pulse pendant le test, s'efface quand le coeur est bon, reste rouge en cas d'erreur.
    void Effect(Card c, CoreResult r)
    {
        if (r.State != CoreState.EnCours && r.State != CoreState.Bon && !r.Failed) { c.Root.BorderBrush = Brushes.Transparent; return; }
        SolidColorBrush b = new SolidColorBrush(((SolidColorBrush)Res(r.Failed ? "Bad" : "Ok")).Color);
        if (r.State == CoreState.EnCours && Animated)
            b.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(900)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        if (r.State == CoreState.Bon)
        {
            if (Animated) b.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(1200)));
            else b.Opacity = 0;
        }
        c.Root.BorderBrush = b;
    }

    static string Right(long n) { return L.N(n, "{0:N0} juste", "{0:N0} justes"); }

    void PaintDetail()
    {
        CoreResult r = shown[selected];
        bool running = r.State == CoreState.EnCours;
        Get<TextBlock>("DetailTitle").Text = L.T("Détail du cœur {0}", r.Core);
        TextBlock state = Get<TextBlock>("DetailState");
        state.Text = (r.Detail == "" ? Label(r.State) : L.T("{0} : {1}", Label(r.State), r.Detail))
            + (r.Total == 0 ? "" : L.T(", {0:N0} calculs justes", r.Total)) + (IsBlocked(r) ? L.T(". Bloqué pour tes applications.") : ".");
        state.Foreground = r.Failed ? Res("Bad") : Res("Muted");
        for (int i = 0; i < phases.Count; i++)
        {
            Border box = phases[i].Parent as Border;
            if (box == null) continue;
            bool active = running && r.Phase == i, done = r.State != CoreState.Invalide && r.Phase > i;
            box.Background = active ? Res("Ok") : Res("CardHover");
            phases[i].Foreground = active ? new SolidColorBrush(Color.FromRgb(0x06, 0x28, 0x1D)) : done ? Res("Ok") : Res("Muted");
        }
        for (int i = 0; i < r.Progress.Count; i++)
            for (int k = 0; k < Calc.Names.Length; k++)
            {
                ThreadProgress t = r.Progress[i];
                TextBlock cell = table[k, i];
                bool active = running && t.Current == k;
                cell.Text = t.Bad == k ? L.T("Résultat faux, après {0}", Right(t.Counts[k])) : t.Counts[k] > 0 ? Right(t.Counts[k]) : active ? L.T("En cours") : "–";
                cell.Foreground = t.Bad == k ? Res("Bad") : active ? Brushes.White : t.Counts[k] > 0 ? Res("Ok") : Res("Muted");
            }
    }
}
