using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

// Un plantage note par Windows dans son journal "Application".
class Crash
{
    public DateTime Time;
    public string App = "", Path = "", Module = "";
    public uint Code;
    public bool Hang; // ne repondait plus

    static readonly Regex gpu = new Regex(@"^(nvwgf2|nvoglv|nvlddmkm|nvd3d|nvcuda|nvrtum|nvgpucomp|atidxx|atio|aticfx|amdxx|amdxc|amdxn|amdvlk|igd|igc|igxe)", RegexOptions.IgnoreCase);
    static readonly Regex system = new Regex(@"^(ntdll|kernelbase|kernel32|ucrtbase|msvcrt|combase|user32|win32u)\.dll$", RegexOptions.IgnoreCase);
    static readonly Dictionary<uint, string> causes = new Dictionary<uint, string>
    {
        { 0xC0000005, "Accès à une zone mémoire interdite" },
        { 0xC0000006, "Lecture d'un fichier impossible (disque ou réseau)" },
        { 0xC000001D, "Instruction que le processeur a refusée" },
        { 0xC0000094, "Division par zéro" },
        { 0xC0000096, "Instruction réservée à Windows" },
        { 0xC00000FD, "Mémoire de travail du programme saturée (pile)" },
        { 0xC0000135, "Fichier manquant" },
        { 0xC0000142, "Un composant n'a pas pu démarrer" },
        { 0xC0000374, "Mémoire du programme abîmée" },
        { 0xC0000409, "Arrêt de sécurité : le programme a détecté une anomalie" },
        { 0xC0000602, "Arrêt volontaire après une erreur grave" },
        { 0xE0434352, "Erreur interne du programme (.NET)" },
        { 0xE06D7363, "Erreur interne du programme (C++)" },
        { 0x80000003, "Point d'arrêt : le programme s'est arrêté lui-même" }
    };

    public string Name { get { return App.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? App.Substring(0, App.Length - 4) : App; } }
    public bool InGpuDriver { get { return gpu.IsMatch(Module); } }

    // Souvent hors de portee du lanceur : on ne peut pas dire qu'ils etaient proteges.
    public bool FromWindows { get { return Path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase); } }

    public string Why
    {
        get
        {
            if (Hang) return L.T("Ne répondait plus, puis a été fermée.");
            string s;
            s = causes.TryGetValue(Code, out s) ? L.T(s) : L.T("Erreur 0x{0:X8}", Code);
            if (InGpuDriver) return L.T("{0}, dans le pilote graphique ({1}).", s, Module);
            // Ces composants signalent l'erreur, ils en sont rarement la cause.
            if (Module == "" || system.IsMatch(Module)) return s + ".";
            if (Module.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return L.T("{0}, hors de tout fichier connu.", s);
            return Module.Equals(App, StringComparison.OrdinalIgnoreCase) ? L.T("{0}, dans le programme lui-même.", s) : L.T("{0}, dans {1}.", s, Module);
        }
    }
}

static class Journal
{
    public const int Days = 30;

    // Lit les plantages, du plus recent au plus ancien. since = debut de la periode reellement couverte.
    public static List<Crash> Read(out DateTime since)
    {
        List<Crash> list = new List<Crash>();
        since = DateTime.Now.AddDays(-Days);
        using (EventLogReader r = new EventLogReader(new EventLogQuery("Application", PathType.LogName)))
        using (EventRecord first = r.ReadEvent())
            if (first != null && first.TimeCreated > since) since = first.TimeCreated.Value;
        string q = "*[System[((Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002))"
            + " and TimeCreated[@SystemTime>='" + since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + "']]]";
        using (EventLogReader r = new EventLogReader(new EventLogQuery("Application", PathType.LogName, q) { ReverseDirection = true }))
            for (EventRecord e = r.ReadEvent(); e != null; e = r.ReadEvent())
                using (e)
                {
                    List<string> p = e.Properties.Select(x => Convert.ToString(x.Value, CultureInfo.InvariantCulture)).ToList();
                    Func<int, string> at = i => i < p.Count ? p[i].Trim() : "";
                    if (at(0) == "" || e.TimeCreated == null) continue;
                    Crash c = new Crash { Time = e.TimeCreated.Value, App = at(0), Hang = e.Id == 1002 };
                    if (c.Hang) c.Path = at(5);
                    else
                    {
                        c.Module = at(3);
                        c.Path = at(10);
                        uint.TryParse(at(6).Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out c.Code);
                    }
                    list.Add(c);
                }
        return list;
    }

    public static string Verdict(List<Crash> all, int guarded)
    {
        if (all.Count == 0) return L.T("Windows n'a noté aucun plantage.");
        List<string> apps = all.Select(c => c.Name.ToLowerInvariant()).Distinct().ToList();
        string s;
        if (apps.Count == 1 && all.Count >= 3) s = L.T("Seule {0} plante. Le problème vient sans doute plus de cette appli que du PC : répare-la ou réinstalle-la.", all[0].Name);
        else if (apps.Count >= 3) s = L.T("{0} programmes différents ont planté. Quand plusieurs sont touchés, vérifie aussi la mémoire, les pilotes et le processeur.", apps.Count);
        else s = L.T("Trop peu de plantages pour en tirer une conclusion.");
        int gpu = all.Count(c => c.InGpuDriver);
        if (gpu > 0) s += " " + L.N(gpu, "Un plantage est signalé dans le pilote graphique : mets-le à jour.", "{0} plantages sont signalés dans le pilote graphique : mets-le à jour.");
        if (guarded > 0) s += " " + L.N(guarded, "Un plantage a eu lieu avec la protection active : le cœur bloqué n'est sans doute pas en cause pour celui-là.", "{0} plantages ont eu lieu avec la protection active : le cœur bloqué n'est sans doute pas en cause pour ceux-là.");
        return s;
    }
}

// Note les periodes ou la protection etait active, pour les comparer aux plantages.
static class GuardHistory
{
    class Period { public DateTime From, To; public string Threads; }
    static readonly string FileName = Path.Combine(Config.Dir, "protection.txt");
    static readonly List<Period> list = new List<Period>();
    static Period current;
    static DateTime saved;

    public static void Load()
    {
        list.Clear();
        current = null;
        try
        {
            if (!File.Exists(FileName)) return;
            foreach (string line in File.ReadAllLines(FileName))
            {
                string[] s = line.Split(';');
                DateTime a, b;
                if (s.Length == 3 && Parse(s[0], out a) && Parse(s[1], out b)) list.Add(new Period { From = a, To = b, Threads = s[2] });
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static bool Parse(string s, out DateTime d) { return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d); }

    // Appele chaque seconde ; n'ecrit qu'aux changements, puis une fois par minute.
    public static void Track(bool on, string threads)
    {
        DateTime now = DateTime.UtcNow;
        // Plus d'une minute sans passage : le PC etait en veille, on ouvre une nouvelle periode.
        bool same = current != null && on && current.Threads == threads && now - current.To < TimeSpan.FromMinutes(1);
        if (current != null && now - current.To < TimeSpan.FromMinutes(1)) current.To = now;
        if (!same)
        {
            bool changed = current != null || on;
            current = null;
            if (on) list.Add(current = new Period { From = now, To = now, Threads = threads });
            if (!changed) return;
        }
        else if (now - saved < TimeSpan.FromMinutes(1)) return;
        Save();
    }

    public static void Save()
    {
        saved = DateTime.UtcNow;
        list.RemoveAll(p => p.To < saved.AddDays(-Journal.Days - 1));
        try { File.WriteAllLines(FileName, list.Select(p => p.From.ToString("o") + ";" + p.To.ToString("o") + ";" + p.Threads)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Threads bloques a cet instant ; "" = protection coupee ; null = on ne sait pas.
    public static string At(DateTime local)
    {
        DateTime t = local.ToUniversalTime();
        if (list.Count == 0 || t < list.Min(p => p.From)) return null;
        Period hit = list.FirstOrDefault(p => t >= p.From && t <= p.To.AddSeconds(2));
        return hit == null ? "" : hit.Threads;
    }
}

// Page "Plantages" : un bloc par programme, une ligne par plantage.
class JournalPage
{
    const int MaxRows = 5;
    static CultureInfo Fr { get { return L.Culture; } }
    readonly Window win;
    bool reading;
    string drawn;
    DateTime lastRead;

    T Get<T>(string n) where T : class { return (T)win.FindName(n); }
    Brush Res(string n) { return (Brush)win.FindResource(n); }

    public JournalPage(Window w) { win = w; }

    // Appele chaque seconde quand la page est affichee.
    public void Tick() { if (DateTime.UtcNow - lastRead > TimeSpan.FromSeconds(10)) Refresh(); }

    public void Refresh()
    {
        if (reading) return;
        reading = true;
        lastRead = DateTime.UtcNow;
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<Crash> all = null;
            DateTime since = DateTime.Now;
            string error = null;
            try { all = Journal.Read(out since); }
            catch (Exception e) { Debug.WriteLine(e); error = L.T("Impossible de lire le journal de Windows : {0}", e.Message); }
            win.Dispatcher.BeginInvoke((Action)(() =>
            {
                reading = false;
                if (error != null) { Get<TextBlock>("CrashStatus").Text = error; drawn = null; }
                else Show(all, since);
            }));
        });
    }

    public void Show(List<Crash> all, DateTime since)
    {
        string key = since.Ticks + "|" + string.Join("|", all.Select(c => c.App + c.Time.Ticks));
        if (key == drawn) return; // rien de neuf : garde la position de lecture
        drawn = key;
        int guarded = all.Count(c => !c.FromWindows && !string.IsNullOrEmpty(GuardHistory.At(c.Time)));
        Get<TextBlock>("CrashStatus").Text = Journal.Verdict(all, guarded);
        Get<TextBlock>("CrashCount").Text = all.Count.ToString("N0", Fr);
        List<IGrouping<string, Crash>> groups = all.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Get<TextBlock>("CrashApps").Text = groups.Count.ToString("N0", Fr);
        Get<TextBlock>("CrashGuarded").Text = guarded.ToString("N0", Fr);
        Get<TextBlock>("CrashSince").Text = since.ToString("d MMM", Fr);
        StackPanel box = Get<StackPanel>("CrashList");
        box.Children.Clear();
        foreach (IGrouping<string, Crash> g in groups) box.Children.Add(Block(g.ToList()));
    }

    UIElement Block(List<Crash> list)
    {
        StackPanel p = new StackPanel();
        DockPanel head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        TextBlock n = new TextBlock { Text = L.N(list.Count, "{0} plantage", "{0} plantages"), Foreground = Res("Bad"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(n, Dock.Right);
        head.Children.Add(n);
        head.Children.Add(new TextBlock { Text = list[0].Name, FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 16, 0), ToolTip = list[0].Path == "" ? null : list[0].Path });
        p.Children.Add(head);
        foreach (Crash c in list.Take(MaxRows))
        {
            p.Children.Add(new Border { Height = 1, Background = Res("Line") });
            Grid row = new Grid { Margin = new Thickness(0, 9, 0, 9) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            string guard = c.FromWindows ? null : GuardHistory.At(c.Time);
            Cell(row, 0, c.Time.ToString("d MMM, HH:mm", Fr), Res("Muted"));
            Cell(row, 1, c.Why, win.Foreground).ToolTip = c.Hang ? null : c.Module == "" ? L.T("Code 0x{0:X8}", c.Code) : L.T("Code 0x{0:X8}, signalé par {1}", c.Code, c.Module);
            Cell(row, 2, c.FromWindows ? L.T("Programme Windows") : guard == null ? L.T("Protection inconnue") : guard == "" ? L.T("Sans protection") : L.T("Protection active"), string.IsNullOrEmpty(guard) ? Res("Muted") : Res("Ok"))
                .ToolTip = string.IsNullOrEmpty(guard) ? null : L.T("Threads bloqués : {0}", guard.Replace(",", ", "));
            p.Children.Add(row);
        }
        if (list.Count > MaxRows)
            p.Children.Add(new TextBlock { Text = L.T("Et {0} de plus depuis le {1:M}.", list.Count - MaxRows, list.Last().Time), FontSize = 13, Foreground = Res("Muted") });
        return new Border { Child = p, Style = (Style)win.FindResource("Panel") };
    }

    static TextBlock Cell(Grid g, int col, string text, Brush color)
    {
        TextBlock t = new TextBlock { Text = text, FontSize = 13, Foreground = color, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 16, 0) };
        Grid.SetColumn(t, col);
        g.Children.Add(t);
        return t;
    }
}
