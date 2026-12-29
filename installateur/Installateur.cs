using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: AssemblyTitle("CoreSkip")]
[assembly: AssemblyVersion("2.7.0.0")]

// Installe CoreSkip pour l'utilisateur, sans droits d'administrateur. Une copie de ce programme,
// a cote de l'appli, sert a la desinstaller.
//   --desinstaller        retire l'appli (lance par les parametres de Windows)
//   --fermer              ferme CoreSkip quand il tourne en administrateur
//   --essai DOSSIER       tout se passe dans ce dossier et dans une cle de registre d'essai
static class Setup
{
    const string App = "CoreSkip", OldApp = "LanceurSansCoeur6";
    static readonly string[] SettingsFiles = { "reglages.txt", "ajouts-manuels.txt", "categories.txt", "favoris.txt", "recentes.txt", "regles.txt", "apps-connues.txt", "protection.txt", "langue.txt" };

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    public static string Trial; // dossier d'essai, ou null
    static string Special(Environment.SpecialFolder f, string trialName) { return Trial == null ? Environment.GetFolderPath(f) : Path.Combine(Trial, trialName); }
    public static string Dir { get { return Path.Combine(Special(Environment.SpecialFolder.LocalApplicationData, "Local"), "Programs", App); } }
    public static string Exe { get { return Path.Combine(Dir, App + ".exe"); } }
    static string Uninstaller { get { return Path.Combine(Dir, "Desinstaller.exe"); } }
    static string Desktop { get { return Special(Environment.SpecialFolder.DesktopDirectory, "Bureau"); } }
    public static string DesktopLink { get { return Path.Combine(Desktop, App + ".lnk"); } }
    static string MenuLink { get { return Path.Combine(Special(Environment.SpecialFolder.Programs, "Menu"), App + ".lnk"); } }
    static string Registre { get { return Trial == null ? @"Software\Microsoft\Windows\CurrentVersion\" : @"Software\CoreSkipEssai\"; } }
    static string RunKey { get { return Registre + "Run"; } }
    static string UninstallKey { get { return Registre + @"Uninstall\" + App; } }
    static string AdminTask { get { return Path.Combine(Trial == null ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) : Path.Combine(Trial, "ProgramFiles"), App, "tache.xml"); } }

    public static bool Installed { get { return File.Exists(Exe); } }
    public static string Version { get { Version v = Assembly.GetExecutingAssembly().GetName().Version; return v.Major + "." + v.Minor; } }

    static string RunValue
    {
        get
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k == null ? null : (k.GetValue(App) ?? k.GetValue(OldApp)) as string;
        }
    }
    public static bool StartsWithWindows { get { return RunValue != null || File.Exists(AdminTask); } }

    // Dossier d'un CoreSkip utilise jusque-la sans installation, pour reprendre ses reglages.
    public static string OldSettings
    {
        get
        {
            if (File.Exists(Path.Combine(Dir, SettingsFiles[0]))) return null;
            List<string> places = new List<string>();
            string run = RunValue;
            if (run != null && run.StartsWith("\"") && run.IndexOf('"', 1) > 0) places.Add(Path.GetDirectoryName(run.Substring(1, run.IndexOf('"', 1) - 1)));
            places.Add(Desktop);
            places.Add(AppDomain.CurrentDomain.BaseDirectory);
            return places.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(Path.Combine(p, SettingsFiles[0])));
        }
    }

    // ------------------------------------------------ Fermeture de l'appli
    static List<Process> Running()
    {
        List<Process> all = Process.GetProcessesByName(App).Concat(Process.GetProcessesByName(OldApp)).ToList();
        if (Trial == null) return all;
        return all.Where(p => { try { return p.MainModule.FileName.StartsWith(Trial, StringComparison.OrdinalIgnoreCase); } catch (Win32Exception) { return false; } catch (InvalidOperationException) { return false; } }).ToList();
    }
    public static bool IsRunning { get { return Running().Count > 0; } }

    static bool WaitClosed(int ms)
    {
        for (int i = 0; i < ms / 200; i++) { if (!IsRunning) return true; Thread.Sleep(200); }
        return !IsRunning;
    }

    public static void Kill()
    {
        foreach (Process p in Running())
            using (p)
                try { p.Kill(); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
    }

    static void CloseApp()
    {
        if (!IsRunning) return;
        if (Trial == null) PostMessage((IntPtr)0xFFFF, RegisterWindowMessage("CoreSkip_Quit"), IntPtr.Zero, IntPtr.Zero); // a partir de la 2.7
        if (WaitClosed(4000)) return;
        Kill();
        if (WaitClosed(1500)) return;
        RunAsAdmin(Assembly.GetExecutingAssembly().Location, "--fermer"); // ouvert en administrateur
        if (!WaitClosed(4000)) throw new IOException(L.T("CoreSkip est encore ouvert. Ferme-le près de l'horloge, puis réessaie."));
    }

    static void RunAsAdmin(string exe, string args)
    {
        try
        {
            using (Process p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas" }))
            {
                p.WaitForExit();
                if (p.ExitCode == 0) return;
            }
        }
        catch (Win32Exception) { } // demande refusee
        throw new IOException(L.T("Windows n'a pas donné son accord."));
    }

    // Demarrage en administrateur : la tache doit suivre le nouveau dossier, ou disparaitre.
    static void AdminStart(bool on)
    {
        if (Trial != null) return;
        using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            RunAsAdmin(Exe, "--tache " + (on ? "oui" : "non") + " " + id.User.Value + " \"" + Dir + "\"");
    }

    // ------------------------------------------------ Installation
    public static void Install(bool desktop, bool startup, Action<string> step)
    {
        string old = OldSettings;
        bool adminTask = File.Exists(AdminTask);
        step(L.T("Fermeture de CoreSkip…"));
        CloseApp();

        step(L.T("Copie des fichiers…"));
        Directory.CreateDirectory(Dir);
        // Ecrit d'abord a cote : une copie interrompue ne casse pas la version en place.
        string fresh = Exe + ".nouveau";
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("CoreSkip.exe"))
        using (FileStream f = File.Create(fresh)) s.CopyTo(f);
        if (File.Exists(Exe)) File.Delete(Exe);
        File.Move(fresh, Exe);
        string self = Assembly.GetExecutingAssembly().Location;
        if (!self.Equals(Uninstaller, StringComparison.OrdinalIgnoreCase)) File.Copy(self, Uninstaller, true);
        if (old != null)
            foreach (string n in SettingsFiles)
                if (File.Exists(Path.Combine(old, n)) && !File.Exists(Path.Combine(Dir, n))) File.Copy(Path.Combine(old, n), Path.Combine(Dir, n));
        if (LanguageChosen) File.WriteAllText(Path.Combine(Dir, "langue.txt"), L.Code);

        step(L.T("Création des raccourcis…"));
        Shortcut(MenuLink);
        if (desktop) Shortcut(DesktopLink); else File.Delete(DesktopLink);
        if (adminTask && startup) AdminStart(true); else if (adminTask) AdminStart(false);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            k.DeleteValue(OldApp, false);
            if (startup && !adminTask) k.SetValue(App, "\"" + Exe + "\" --cache"); else k.DeleteValue(App, false);
        }
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", App);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("DisplayIcon", Exe);
            k.SetValue("Publisher", "Miiinxss");
            k.SetValue("URLInfoAbout", "https://github.com/Miiinxss/CoreSkip");
            k.SetValue("InstallLocation", Dir);
            k.SetValue("UninstallString", "\"" + Uninstaller + "\" --desinstaller" + (Trial == null ? "" : " --essai \"" + Trial + "\""));
            k.SetValue("EstimatedSize", (int)((new FileInfo(Exe).Length + new FileInfo(Uninstaller).Length) / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }
    public static bool LanguageChosen;

    static void Shortcut(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = Exe;
        link.WorkingDirectory = Dir;
        link.Save();
    }

    // ------------------------------------------------ Desinstallation
    public static void Uninstall(bool keepSettings, Action<string> step)
    {
        step(L.T("Fermeture de CoreSkip…"));
        CloseApp();
        step(L.T("Suppression…"));
        if (File.Exists(AdminTask) && File.Exists(Exe)) AdminStart(false); // d'abord : un refus ne laisse rien a moitie retire
        File.Delete(Exe);
        File.Delete(MenuLink);
        File.Delete(DesktopLink);
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
        {
            // Une autre copie de l'appli peut avoir repris le demarrage : on ne retire que la notre.
            string v = k == null ? null : k.GetValue(App) as string;
            if (v != null && v.IndexOf(Exe, StringComparison.OrdinalIgnoreCase) >= 0) k.DeleteValue(App, false);
        }
        if (!keepSettings) foreach (string n in SettingsFiles) File.Delete(Path.Combine(Dir, n));
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

        // Un programme ouvert ne peut pas s'effacer, mais il peut sortir du dossier. Windows videra les fichiers temporaires.
        Environment.CurrentDirectory = Path.GetTempPath();
        try
        {
            if (File.Exists(Uninstaller)) File.Move(Uninstaller, Path.Combine(Path.GetTempPath(), "CoreSkip-" + Guid.NewGuid().ToString("N") + ".tmp"));
            if (Directory.Exists(Dir) && !Directory.EnumerateFileSystemEntries(Dir).Any()) Directory.Delete(Dir);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

class SetupWindow
{
    public Window Win;
    readonly bool uninstall;
    readonly List<Border> dots = new List<Border>();
    bool busy;
    Action go;

    T Get<T>(string n) where T : class { return (T)Win.FindName(n); }
    Brush Res(string n) { return (Brush)Win.FindResource(n); }

    public SetupWindow(bool uninstalling)
    {
        uninstall = uninstalling;
        Win = L.LoadWindow("Installateur.xaml");
        using (System.Drawing.Icon i = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location))
            Win.Icon = Imaging.CreateBitmapSourceFromHIcon(i.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        for (int i = 0; i < 9; i++)
        {
            Border d = new Border { CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 6, 6), Background = Res(i == 5 ? "Bad" : "Ok") };
            dots.Add(d);
            Get<UniformGrid>("Dots").Children.Add(d);
        }
        Get<Button>("BtnClose").Click += delegate { Win.Close(); };
        Get<Button>("BtnGo").Click += delegate { if (go != null) go(); };
        Win.Closing += (s, e) => { if (busy) e.Cancel = true; };
        Button language = Get<Button>("BtnLanguage");
        List<string> codes = L.Codes;
        string next = codes[(codes.IndexOf(L.Code) + 1) % codes.Count];
        language.Content = L.NameOf(next);
        language.Click += delegate
        {
            L.Use(next);
            Setup.LanguageChosen = true;
            SetupWindow w = new SetupWindow(uninstall);
            foreach (string n in new[] { "SwDesktop", "SwStartup", "SwKeep" }) w.Get<CheckBox>(n).IsChecked = Get<CheckBox>(n).IsChecked;
            w.Win.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Win.Left = Win.Left; w.Win.Top = Win.Top;
            w.Win.Show();
            Win.Close();
        };
        Get<DockPanel>("RowDesktop").Visibility = Get<DockPanel>("RowStartup").Visibility = uninstall ? Visibility.Collapsed : Visibility.Visible;
        Get<DockPanel>("RowKeep").Visibility = uninstall ? Visibility.Visible : Visibility.Collapsed;
        Get<CheckBox>("SwKeep").IsChecked = true;
        Get<CheckBox>("SwDesktop").IsChecked = !Setup.Installed || File.Exists(Setup.DesktopLink);
        Get<CheckBox>("SwStartup").IsChecked = !Setup.Installed || Setup.StartsWithWindows;
        if (uninstall) Welcome(L.T("Désinstaller CoreSkip"), L.T("L'appli, ses raccourcis et le démarrage avec Windows seront retirés."), L.T("Désinstaller"), "");
        else Welcome("CoreSkip", L.T("Éloigne tes applications d'un cœur de processeur défaillant.") + "\n" + L.T("Version {0}", Setup.Version),
            Setup.Installed ? L.T("Mettre à jour") : L.T("Installer"),
            string.Join("\n", new[] { Setup.IsRunning ? L.T("CoreSkip est ouvert : il sera fermé pendant l'installation.") : null,
                Setup.OldSettings != null ? L.T("Tes réglages actuels seront repris.") : null, L.T("Installé pour toi seul, dans {0}", Setup.Dir) }.Where(x => x != null)));
        go = Start;
    }

    void Welcome(string heading, string message, string button, string detail)
    {
        Get<TextBlock>("Heading").Text = heading;
        Get<TextBlock>("Message").Text = message;
        Get<Button>("BtnGo").Content = button;
        Get<TextBlock>("Detail").Text = detail;
    }

    void Start()
    {
        busy = true;
        Get<Button>("BtnGo").IsEnabled = Get<Button>("BtnLanguage").IsEnabled = Get<Button>("BtnClose").IsEnabled = false;
        Get<Button>("BtnGo").Opacity = 0.4;
        bool desktop = Get<CheckBox>("SwDesktop").IsChecked == true, startup = Get<CheckBox>("SwStartup").IsChecked == true, keep = Get<CheckBox>("SwKeep").IsChecked == true;
        foreach (string n in new[] { "SwDesktop", "SwStartup", "SwKeep" }) Get<CheckBox>(n).IsEnabled = false;
        if (SystemParameters.ClientAreaAnimation)
            for (int i = 0; i < 9; i++)
                if (i != 5) dots[i].BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromMilliseconds(70 * i) });
        Thread t = new Thread(() =>
        {
            string error = null;
            Action<string> step = s => Win.Dispatcher.Invoke((Action)(() => Get<TextBlock>("Detail").Text = s));
            try { if (uninstall) Setup.Uninstall(keep, step); else Setup.Install(desktop, startup, step); }
            catch (Exception e) { error = e.Message; }
            Win.Dispatcher.Invoke((Action)(() => Finish(error)));
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); // raccourcis
        t.Start();
    }

    void Finish(string error)
    {
        busy = false;
        foreach (Border d in dots) d.BeginAnimation(UIElement.OpacityProperty, null);
        Button b = Get<Button>("BtnGo");
        b.IsEnabled = Get<Button>("BtnClose").IsEnabled = true;
        b.Opacity = 1;
        foreach (string n in new[] { "SwDesktop", "SwStartup", "SwKeep" }) Get<CheckBox>(n).IsEnabled = error != null;
        if (error != null) { Welcome(L.T("Ça n'a pas marché"), error, L.T("Réessayer"), ""); return; }
        Get<Button>("BtnLanguage").Visibility = Visibility.Collapsed;
        foreach (string n in new[] { "RowDesktop", "RowStartup", "RowKeep" }) Get<DockPanel>(n).Visibility = Visibility.Collapsed;
        if (uninstall)
        {
            Welcome(L.T("CoreSkip est désinstallé"), L.T("Les programmes déjà ouverts gardent leurs cœurs jusqu'à leur fermeture."), L.T("Fermer"), "");
            go = Win.Close;
            return;
        }
        Welcome(L.T("CoreSkip est installé"), L.T("Tu le retrouves dans le menu Démarrer."), L.T("Ouvrir CoreSkip"), "");
        go = () =>
        {
            try { using (Process.Start(new ProcessStartInfo(Setup.Exe) { WorkingDirectory = Setup.Dir })) { } Win.Close(); }
            catch (Win32Exception e) { Get<TextBlock>("Detail").Text = e.Message; }
        };
    }
}

static class SetupProgram
{
    [STAThread]
    static void Main(string[] args)
    {
        int i = Array.IndexOf(args, "--essai");
        if (i >= 0 && i + 1 < args.Length) Setup.Trial = Path.GetFullPath(args[i + 1]).TrimEnd('\\');
        if (args.Contains("--fermer")) { Setup.Kill(); return; }
        string file = Path.Combine(Setup.Dir, "langue.txt");
        L.Use(File.Exists(file) ? File.ReadAllText(file).Trim() : "");
        Application app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
        new SetupWindow(args.Contains("--desinstaller")).Win.Show();
        app.Run();
    }
}
