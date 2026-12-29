using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

// Coeurs choisis pour une appli.
class AppRule
{
    public string Target, Name;
    public string Match;          // dossier fini par "\", fichier exact, ou "paquet:Nom_editeur" pour le Store
    public List<int> Threads = new List<int>();
    public volatile int Applied, Refused; // programmes regles / proteges contre le reglage, au dernier passage

    public ulong Mask { get { ulong m = 0; foreach (int t in Threads) m |= 1UL << t; return m; } }

    const string Package = "paquet:", SteamGames = @"\steamapps\common\";
    public static bool InSteamGames(string path) { return path.IndexOf(SteamGames, StringComparison.OrdinalIgnoreCase) >= 0; }

    public bool Matches(string path)
    {
        if (path == "") return false;
        if (Match.StartsWith(Package))
        {
            // ...\WindowsApps\Nom_1.2.3.0_x64__editeur\...
            int cut = Match.LastIndexOf('_');
            string name = Match.Substring(Package.Length, cut - Package.Length), publisher = Match.Substring(cut + 1);
            return Regex.IsMatch(path, @"\\" + Regex.Escape(name) + @"_[^\\]*__" + Regex.Escape(publisher) + @"\\", RegexOptions.IgnoreCase);
        }
        if (!Match.EndsWith("\\")) return path.Equals(Match, StringComparison.OrdinalIgnoreCase);
        // Le reglage de Steam ne doit pas s'etendre aux jeux ranges dans son dossier.
        return path.StartsWith(Match, StringComparison.OrdinalIgnoreCase) && (!InSteamGames(path) || InSteamGames(Match));
    }

    // Le reglage le plus precis gagne.
    public static AppRule Find(List<AppRule> rules, string path)
    {
        return rules.Where(r => r.Matches(path)).OrderByDescending(r => r.Match.Length).FirstOrDefault();
    }

    // Quels programmes surveiller pour cette appli ? null si on ne sait pas.
    public static string MatchFor(AppEntry a)
    {
        if (a.IsGame) return string.IsNullOrEmpty(a.InstallDir) ? null : a.InstallDir.TrimEnd('\\') + "\\";
        const string store = "shell:AppsFolder\\";
        if (a.Target.StartsWith(store))
        {
            Match m = Regex.Match(a.Target.Substring(store.Length), @"^([A-Za-z0-9.\-]+_[a-z0-9]{13})!");
            if (m.Success) return Package + m.Groups[1].Value;
        }
        string exe = a.Source == "Ajout manuel" ? a.Target : a.Link;
        if (exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) exe = ResolveLink(exe);
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) return null;
        string riot = RiotGame(exe, a.Arguments);
        if (riot != null) return riot;
        string dir = Path.GetDirectoryName(exe).TrimEnd('\\') + "\\";
        return IsShared(dir) ? exe : dir;
    }

    // Les raccourcis des jeux Riot ouvrent le client Riot : le dossier du jeu est note a part.
    static string RiotGame(string exe, string args)
    {
        Match m = Regex.Match(args, @"--launch-product=(\w+)\s+--launch-patchline=(\w+)");
        if (!m.Success || !Path.GetFileName(exe).Equals("RiotClientServices.exe", StringComparison.OrdinalIgnoreCase)) return null;
        string id = m.Groups[1].Value + "." + m.Groups[2].Value;
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Riot Games\Metadata", id, id + ".product_settings.yaml");
        try
        {
            string dir = Regex.Match(File.ReadAllText(file), "product_install_full_path:\\s*\"([^\"]+)\"").Groups[1].Value.Replace('/', '\\');
            return Directory.Exists(dir) ? dir.TrimEnd('\\') + "\\" : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static string ResolveLink(string path)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            return (string)shell.CreateShortcut(path).TargetPath ?? "";
        }
        catch (System.Runtime.InteropServices.COMException) { return ""; }
    }

    // Dossiers qui contiennent plusieurs applis : on ne vise alors que le fichier.
    static bool IsShared(string dir)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (dir.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || Path.GetPathRoot(dir).Equals(dir, StringComparison.OrdinalIgnoreCase)) return true;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[] { home, Path.Combine(home, "Downloads"), local, Path.Combine(local, "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
            .Any(d => d != "" && dir.Equals(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
    }

    public string Save() { return Target + "\t" + Name + "\t" + Match + "\t" + string.Join(",", Threads); }
    public static AppRule Load(string line)
    {
        string[] s = line.Split('\t');
        List<int> t;
        if (s.Length != 4 || s[2] == "" || !Config.TryParseThreads(s[3], out t) || t.Count == 0) return null;
        return new AppRule { Target = s[0], Name = s[1], Match = s[2], Threads = t };
    }

    // "Cœurs 0 à 3 et 6"
    public string CoresText
    {
        get
        {
            List<int> c = Enumerable.Range(0, Cpu.Cores.Count).Where(i => (Cpu.Cores[i].Mask & Mask) != 0).ToList();
            List<string> parts = new List<string>();
            for (int i = 0; i < c.Count; )
            {
                int j = i;
                while (j + 1 < c.Count && c[j + 1] == c[j] + 1) j++;
                if (j - i >= 2) parts.Add(L.T("{0} à {1}", c[i], c[j]));
                else for (int k = i; k <= j; k++) parts.Add(c[k].ToString());
                i = j + 1;
            }
            string list = parts.Count < 2 ? string.Join("", parts) : L.T("{0} et {1}", string.Join(", ", parts.Take(parts.Count - 1)), parts.Last());
            return L.T(c.Count > 1 ? "Cœurs {0}" : "Cœur {0}", list);
        }
    }

    public string Status
    {
        get
        {
            if (!Config.Guard) return L.T("Protection coupée, réglage inactif");
            if ((Mask & ~Config.ExcludedMask) == 0) return L.T("Ignoré : tous ses cœurs sont bloqués");
            if (Refused > 0 && Applied == 0) return L.T("Refusé par Windows ou par un anti-triche");
            return Applied == 0 ? L.T("Pas ouverte") : L.N(Applied, "Appliqué à {0} programme", "Appliqué à {0} programmes");
        }
    }
}

// Fenetre "Choisir les coeurs" et liste dans Reglages.
class RulesUi
{
    readonly Window win;
    readonly Action<string> toast;
    readonly List<ToggleButton> keys = new List<ToggleButton>();
    readonly Dictionary<AppRule, TextBlock> states = new Dictionary<AppRule, TextBlock>();
    AppRule editing;
    IInputElement back; // reprend le focus a la fermeture

    T Get<T>(string n) where T : class { return (T)win.FindName(n); }
    Brush Res(string n) { return (Brush)win.FindResource(n); }

    public RulesUi(Window w, Action<string> onToast)
    {
        win = w;
        toast = onToast;
        UniformGrid grid = Get<UniformGrid>("RuleCores");
        grid.Columns = Cpu.Cores.Count <= 6 ? Math.Max(2, Cpu.Cores.Count) : Cpu.Cores.Count <= 16 ? 4 : 8;
        for (int i = 0; i < Cpu.Cores.Count; i++)
        {
            ToggleButton k = new ToggleButton { Style = (Style)w.FindResource("CoreKey"), Tag = i };
            k.Click += delegate { Paint(); };
            keys.Add(k);
            grid.Children.Add(k);
        }
        Button big = Get<Button>("BtnRuleBig");
        big.Visibility = Enumerable.Range(0, Cpu.Cores.Count).Any(i => Cpu.Kind(i) != "") ? Visibility.Visible : Visibility.Collapsed;
        big.Click += delegate { foreach (ToggleButton k in keys) k.IsChecked = k.IsEnabled && Cpu.Kind((int)k.Tag) == ""; Paint(); };
        Get<Button>("BtnRuleAll").Click += delegate { foreach (ToggleButton k in keys) k.IsChecked = k.IsEnabled; Paint(); };
        Get<Button>("BtnRuleSave").Click += delegate { Save(); };
        Get<Button>("BtnRuleCancel").Click += delegate { Close(); };
        Get<Grid>("RuleDialog").KeyDown += (s, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        FillList();
    }

    public void Open(AppEntry a)
    {
        AppRule r = Config.Rules.FirstOrDefault(x => x.Target == a.Target);
        string match = r != null ? r.Match : AppRule.MatchFor(a);
        if (r == null) r = Config.Rules.FirstOrDefault(x => x.Match == match); // deux raccourcis du meme programme partagent leur reglage
        if (match == null) { toast(L.T("CoreSkip ne sait pas quels programmes surveiller pour {0}.", a.Name)); return; }
        Open(r ?? new AppRule { Target = a.Target, Name = a.Name, Match = match });
    }

    void Open(AppRule r)
    {
        editing = r;
        back = Keyboard.FocusedElement;
        Get<TextBlock>("RuleTitle").Text = L.T("Cœurs pour {0}", r.Name);
        foreach (ToggleButton k in keys)
        {
            ulong core = Cpu.Cores[(int)k.Tag].Mask;
            bool blocked = (core & ~Config.ExcludedMask) == 0;
            k.IsEnabled = !blocked;
            k.IsChecked = !blocked && (r.Threads.Count == 0 || (r.Mask & core) != 0);
            string kind = blocked ? L.T("bloqué") : Cpu.Kind((int)k.Tag);
            k.Content = L.T("Cœur {0}", k.Tag) + (kind == "" ? "" : "\n" + kind);
            AutomationProperties.SetName(k, L.T("Cœur {0}", k.Tag) + (kind == "" ? "" : ", " + kind));
        }
        Get<Grid>("RuleDialog").Visibility = Visibility.Visible;
        Paint();
        ToggleButton first = keys.FirstOrDefault(k => k.IsEnabled);
        if (first != null) first.Focus();
    }

    void Paint()
    {
        int n = keys.Count(k => k.IsChecked == true), all = keys.Count(k => k.IsEnabled);
        Get<Button>("BtnRuleSave").IsEnabled = n > 0;
        Get<TextBlock>("RuleNote").Text = n == 0 ? L.T("Choisis au moins un cœur.")
            : n == all ? L.T("Tous les cœurs disponibles : pas de réglage particulier.")
            : L.T("{0} cœurs sur {1}. Moins de cœurs peut ralentir l'appli.", n, all);
        if (n == 1) Get<TextBlock>("RuleNote").Text = L.T("1 cœur sur {0}. L'appli risque d'être très lente.", all);
    }

    void Save()
    {
        List<int> cores = keys.Where(k => k.IsChecked == true).Select(k => (int)k.Tag).ToList();
        bool all = cores.Count == keys.Count(k => k.IsEnabled);
        ulong mask = 0;
        foreach (int c in cores) mask |= Cpu.Cores[c].Mask;
        AppRule r = new AppRule { Target = editing.Target, Name = editing.Name, Match = editing.Match, Threads = Enumerable.Range(0, 64).Where(i => (mask >> i & 1) != 0).ToList() };
        Change(editing.Target, all ? null : r);
        toast(all ? L.T("{0} utilise tous les cœurs disponibles", r.Name) : L.T("{0} : {1}", r.Name, r.CoresText.ToLower()) + (Config.Guard ? "" : L.T(", dès que la protection sera active")));
        Close();
    }

    void Change(string target, AppRule rule)
    {
        List<AppRule> list = Config.Rules.Where(x => x.Target != target).ToList();
        if (rule != null) list.Add(rule);
        Config.Rules = list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); // nouvelle liste : la protection lit l'ancienne en meme temps
        Config.Save();
        Affinity.Restore(); // rend leurs coeurs aux programmes, le prochain passage reapplique tout
        FillList();
    }

    void Close()
    {
        Get<Grid>("RuleDialog").Visibility = Visibility.Collapsed;
        if (back != null) back.Focus();
    }

    void FillList()
    {
        StackPanel box = Get<StackPanel>("RuleList");
        box.Children.Clear();
        states.Clear();
        if (Config.Rules.Count == 0)
        {
            box.Children.Add(new TextBlock { Style = (Style)win.FindResource("Note"), Text = L.T("Aucun pour l'instant. Fais un clic droit sur une appli, puis « Choisir les cœurs ».") });
            return;
        }
        foreach (AppRule rule in Config.Rules)
        {
            AppRule r = rule;
            if (box.Children.Count > 0) box.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(0, 14, 0, 14) });
            DockPanel row = new DockPanel();
            StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(buttons, Dock.Right);
            Button edit = new Button { Style = (Style)win.FindResource("Btn"), Content = L.T("Modifier") }, remove = new Button { Style = (Style)win.FindResource("Btn"), Content = L.T("Retirer"), Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetName(edit, L.T("Modifier {0}", r.Name));
            AutomationProperties.SetName(remove, L.T("Retirer {0}", r.Name));
            edit.Click += delegate { Open(r); };
            remove.Click += delegate { Change(r.Target, null); toast(L.T("{0} utilise tous les cœurs disponibles", r.Name)); };
            buttons.Children.Add(edit);
            buttons.Children.Add(remove);
            row.Children.Add(buttons);
            StackPanel text = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
            text.Children.Add(new TextBlock { Text = r.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            TextBlock state = new TextBlock { Style = (Style)win.FindResource("Note") };
            text.Children.Add(state);
            states[r] = state;
            row.Children.Add(text);
            box.Children.Add(row);
        }
        Tick();
    }

    public void Tick() { foreach (KeyValuePair<AppRule, TextBlock> s in states) s.Value.Text = s.Key.CoresText + ". " + s.Key.Status + "."; }
}
