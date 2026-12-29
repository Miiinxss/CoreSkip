using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("CoreSkip")]
[assembly: AssemblyVersion("2.7.0.0")]

// ---------------------------------------------------------------- Reglages
static class Config
{
    // Les fichiers restent a cote de l'exe : le dossier peut etre deplace tel quel.
    // Sauf pour la copie lancee par la tache planifiee, qui recoit le dossier d'origine.
    public static readonly string Dir = FindDir();
    static string FindDir()
    {
        string[] a = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(a, "--dossier");
        return i > 0 && i + 1 < a.Length && Directory.Exists(a[i + 1]) ? a[i + 1] : AppDomain.CurrentDomain.BaseDirectory;
    }
    static readonly string FileSettings = Path.Combine(Dir, "reglages.txt");
    static readonly string FileManual = Path.Combine(Dir, "ajouts-manuels.txt");
    static readonly string FileCategories = Path.Combine(Dir, "categories.txt");
    static readonly string FileFavorites = Path.Combine(Dir, "favoris.txt");
    static readonly string FileRecent = Path.Combine(Dir, "recentes.txt");
    static readonly string FileRules = Path.Combine(Dir, "regles.txt");
    static readonly string FileLanguage = Path.Combine(Dir, "langue.txt"); // a part : l'installateur l'ecrit avant la premiere ouverture
    static readonly string FileKnown = Path.Combine(Dir, "apps-connues.txt");

    public static List<int> Excluded = new List<int>(); // rien de bloque tant que l'utilisateur n'a pas choisi
    public static bool FirstRun;
    public static bool Guard = true;
    public static List<string> Manual = new List<string>();
    public static volatile List<AppRule> Rules = new List<AppRule>(); // jamais modifiee sur place : lue par la protection
    public static List<string> Favorites = new List<string>(), Recent = new List<string>();
    public static Dictionary<string, Category> Moved = new Dictionary<string, Category>(); // choix faits au clic droit
    public static HashSet<string> Known; // null au tout premier lancement

    public static string Language = ""; // vide = comme Windows
    public static void SaveLanguage()
    {
        try { File.WriteAllText(FileLanguage, Language); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Load()
    {
        Language = ReadLines(FileLanguage).Select(l => l.Trim()).FirstOrDefault(l => L.Codes.Contains(l)) ?? "";
        L.Use(Language);
        FirstRun = !File.Exists(FileSettings);
        bool sameCpu = true;
        foreach (string line in ReadLines(FileSettings))
        {
            int i = line.IndexOf('=');
            if (i < 0) continue;
            string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
            List<int> threads;
            if (k == "threads_exclus" && TryParseThreads(v, out threads)) Excluded = threads;
            if (k == "processeur") sameCpu = v == Cpu.Name;
            if (k == "protection_globale") Guard = v != "0";
        }
        if (!sameCpu) Excluded = new List<int>(); // dossier copie sur un autre PC : ces threads n'ont plus de sens
        Manual = ReadLines(FileManual).ToList();
        Rules = sameCpu ? ReadLines(FileRules).Select(l => AppRule.Load(l)).Where(x => x != null).ToList() : new List<AppRule>();
        Favorites = ReadLines(FileFavorites).ToList();
        Recent = ReadLines(FileRecent).ToList();
        foreach (string line in ReadLines(FileCategories))
        {
            int i = line.IndexOf('\t');
            Category c;
            if (i > 0 && Enum.TryParse(line.Substring(0, i), out c)) Moved[line.Substring(i + 1)] = c;
        }
        if (File.Exists(FileKnown)) Known = new HashSet<string>(ReadLines(FileKnown));
    }

    static string[] ReadLines(string f)
    {
        try { return File.Exists(f) ? File.ReadAllLines(f).Where(l => l.Trim() != "").ToArray() : new string[0]; }
        catch (IOException) { return new string[0]; }
    }

    public static void Save()
    {
        try
        {
            File.WriteAllLines(FileSettings, new[] {
                "threads_exclus=" + string.Join(",", Excluded), "protection_globale=" + (Guard ? "1" : "0"), "processeur=" + Cpu.Name });
            File.WriteAllLines(FileManual, Manual);
            File.WriteAllLines(FileRules, Rules.Select(x => x.Save()));
            File.WriteAllLines(FileFavorites, Favorites);
            File.WriteAllLines(FileRecent, Recent);
            File.WriteAllLines(FileCategories, Moved.Select(m => m.Value + "\t" + m.Key));
            if (Known != null) File.WriteAllLines(FileKnown, Known);
        }
        catch (Exception e)
        {
            if (!(e is IOException || e is UnauthorizedAccessException)) throw;
        }
    }

    public static bool TryParseThreads(string s, out List<int> result)
    {
        result = new List<int>();
        foreach (string p in s.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int n;
            if (!int.TryParse(p, out n) || n < 0 || n >= Environment.ProcessorCount) return false;
            if (!result.Contains(n)) result.Add(n);
        }
        return result.Count < Environment.ProcessorCount;
    }

    public static ulong ExcludedMask
    {
        get { ulong m = 0; foreach (int t in Excluded) m |= 1UL << t; return m; }
    }
}

// ---------------------------------------------------------------- Protection
static class Affinity
{
    const uint PROCESS_SET_INFORMATION = 0x0200, PROCESS_QUERY_LIMITED = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessAffinityMask(IntPtr h, out UIntPtr proc, out UIntPtr sys);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessAffinityMask(IntPtr h, UIntPtr mask);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long create, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    class Seen { public long Created; public string Path; }
    static readonly Dictionary<int, Seen> paths = new Dictionary<int, Seen>();

    // Chemin du programme, garde en memoire tant qu'il tourne. isNew = premiere fois qu'on le voit.
    static string PathOf(IntPtr h, int pid, out bool isNew)
    {
        long c, x, k, u;
        GetProcessTimes(h, out c, out x, out k, out u);
        Seen s;
        isNew = !paths.TryGetValue(pid, out s) || s.Created != c;
        if (isNew)
        {
            StringBuilder b = new StringBuilder(1024);
            int n = b.Capacity;
            paths[pid] = s = new Seen { Created = c, Path = QueryFullProcessImageName(h, 0, b, ref n) ? b.ToString() : "" };
        }
        return s.Path;
    }

    // Programme qu'on ne peut pas regler (anti-triche, administrateur) : on cherche quand meme a quelle appli il est.
    static AppRule RuleOfRefused(List<AppRule> rules, int pid)
    {
        IntPtr h = rules.Count == 0 ? IntPtr.Zero : OpenProcess(PROCESS_QUERY_LIMITED, false, pid);
        if (h == IntPtr.Zero) return null;
        try { bool n; return AppRule.Find(rules, PathOf(h, pid, out n)); }
        finally { CloseHandle(h); }
    }

    class Saved { public long Created; public ulong Mask; }
    static readonly Dictionary<int, Saved> originals = new Dictionary<int, Saved>();
    static readonly object gate = new object();
    static readonly HashSet<int> exempt = new HashSet<int>(); // programmes du test des coeurs

    // Sous le meme verrou que Sweep : la protection ne peut pas passer entre le demarrage et l'exception.
    public static Process StartExempt(ProcessStartInfo psi)
    {
        lock (gate) { Process p = Process.Start(psi); exempt.Add(p.Id); return p; }
    }
    public static void EndExempt(int pid) { lock (gate) exempt.Remove(pid); }

    public static int ProtectedCount;
    public static List<string> Refused = new List<string>();

    // Les programmes demarres par ce processus heritent de ses threads autorises.
    public static void ProtectSelf()
    {
        ulong all = Environment.ProcessorCount >= 64 ? ulong.MaxValue : (1UL << Environment.ProcessorCount) - 1;
        using (Process me = Process.GetCurrentProcess())
            me.ProcessorAffinity = (IntPtr)(long)(all & ~Config.ExcludedMask);
    }

    public static void Sweep()
    {
        lock (gate)
        {
            if (!Config.Guard) return;
            ulong bad = Config.ExcludedMask;
            int ok = 0, self = Process.GetCurrentProcess().Id;
            List<AppRule> rules = Config.Rules;
            List<AppRule> applied = new List<AppRule>(), denied = new List<AppRule>();
            List<string> refused = new List<string>();
            HashSet<int> alive = new HashSet<int>();
            foreach (Process p in Process.GetProcesses())
            {
                using (p)
                {
                    int pid = p.Id;
                    if (pid == 0 || pid == 4) continue;
                    alive.Add(pid);
                    if (pid == self) { ok++; continue; }
                    if (exempt.Contains(pid)) continue;
                    IntPtr h = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED, false, pid);
                    if (h == IntPtr.Zero)
                    {
                        AppRule missed = RuleOfRefused(rules, pid);
                        if (missed != null) denied.Add(missed);
                        // Session 0 = services Windows, pas des applications.
                        if (p.SessionId != 0) refused.Add(p.ProcessName);
                        continue;
                    }
                    try
                    {
                        UIntPtr cur, sys;
                        if (!GetProcessAffinityMask(h, out cur, out sys)) continue;
                        ulong mask = cur.ToUInt64();
                        if (mask == 0) continue;
                        ulong free = sys.ToUInt64() & ~bad, wanted = mask & ~bad;
                        if (wanted == 0) wanted = free;
                        ulong origin = mask; // a rendre plus tard
                        AppRule rule = null;
                        if (rules.Count > 0)
                        {
                            bool isNew;
                            string path = PathOf(h, pid, out isNew);
                            rule = AppRule.Find(rules, path);
                            if (rule != null && (rule.Mask & free) == 0) rule = null;
                            if (rule != null) wanted = rule.Mask & free;
                            // Un jeu lance par Steam herite des coeurs de Steam : le reglage ne vaut que pour l'appli choisie.
                            bool inherited = isNew && rules.Any(r => (r.Mask & free) == mask);
                            if (inherited) origin = sys.ToUInt64();
                            if (inherited && rule == null) wanted = free;
                        }
                        if (mask == wanted)
                        {
                            ok++;
                            if (rule != null) { applied.Add(rule); Remember(h, pid, sys.ToUInt64()); } // coeurs herites de son parent
                            continue;
                        }
                        if (!SetProcessAffinityMask(h, new UIntPtr(wanted)))
                        {
                            if (rule != null) denied.Add(rule);
                            if (p.SessionId != 0) refused.Add(p.ProcessName);
                            continue;
                        }
                        ok++;
                        if (rule != null) applied.Add(rule);
                        Remember(h, pid, origin);
                    }
                    finally { CloseHandle(h); }
                }
            }
            foreach (int dead in originals.Keys.Where(k => !alive.Contains(k)).ToList()) originals.Remove(dead);
            foreach (int dead in paths.Keys.Where(k => !alive.Contains(k)).ToList()) paths.Remove(dead);
            foreach (AppRule r in rules) { r.Applied = applied.Count(a => a == r); r.Refused = denied.Count(a => a == r); }
            ProtectedCount = ok;
            Refused = refused.Distinct().OrderBy(n => n).ToList();
        }
    }

    // Garde les coeurs d'origine, pour pouvoir les rendre.
    static void Remember(IntPtr h, int pid, ulong mask)
    {
        long c, x, k, u;
        GetProcessTimes(h, out c, out x, out k, out u);
        Saved s;
        if (!originals.TryGetValue(pid, out s) || s.Created != c) originals[pid] = new Saved { Created = c, Mask = mask };
    }

    public static void Restore()
    {
        lock (gate)
        {
            foreach (KeyValuePair<int, Saved> e in originals)
            {
                IntPtr h = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED, false, e.Key);
                if (h == IntPtr.Zero) continue;
                long c, x, k, u;
                if (GetProcessTimes(h, out c, out x, out k, out u) && c == e.Value.Created)
                    SetProcessAffinityMask(h, new UIntPtr(e.Value.Mask));
                CloseHandle(h);
            }
            originals.Clear();
        }
    }
}

// ---------------------------------------------------------------- Recherche des applications
enum Category { ToujoursAllumee, MesApplis, OutilWindows }

class AppEntry
{
    public string Name, Target, IconPath, Source, Link = "", CoverPath, InstallDir, Arguments = "";
    public bool IsGame { get { return Source == "Steam" || Source == "Epic"; } }
    public Bitmap Icon;

    static readonly Regex alwaysOn = new Regex(@"^(discord.*|steam|epic games launcher|spotify.*|battle\.net|ea( app)?|ubisoft connect|gog galaxy|riot client|whatsapp.*|telegram.*|slack|signal)$", RegexOptions.IgnoreCase);
    // Editeur Microsoft, dossiers System32 / SysWOW64 / Windows, composants du systeme.
    static readonly Regex windowsId = new Regex(@"_8wekyb3d8bbwe!|_cw5n1h2txyewy!|^\{(1AC14E77-02E7-4E5D-B744-2EB1AE5198B7|D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27|F38BF404-1D43-42F2-9305-67DE0B28FC23)\}|^Microsoft\.Windows\.|^MSEdge$|^Microsoft\.SkyDrive|^Clipchamp\.|^MicrosoftCorporationII\.", RegexOptions.IgnoreCase);

    public Category Category
    {
        get
        {
            Category c;
            if (Config.Moved.TryGetValue(Target, out c)) return c;
            if (alwaysOn.IsMatch(Name)) return Category.ToujoursAllumee;
            if (Source != "Windows") return Category.MesApplis;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
            return windowsId.IsMatch(Target.Substring("shell:AppsFolder\\".Length)) || Link.StartsWith(win, StringComparison.OrdinalIgnoreCase)
                ? Category.OutilWindows : Category.MesApplis;
        }
    }
}

static class Scanner
{
    static readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>();
    static readonly Regex skipName = new Regex(@"d[ée]sinstall|uninstall|readme|lisez-moi|release notes|website|site web", RegexOptions.IgnoreCase);
    static readonly string[] skipExt = { ".txt", ".chm", ".html", ".htm", ".pdf", ".rtf", ".url", ".md", ".hlp" };

    // A appeler depuis un thread STA (objets COM du shell).
    public static List<AppEntry> Scan(bool withIcons)
    {
        Dictionary<string, AppEntry> found = new Dictionary<string, AppEntry>(StringComparer.CurrentCultureIgnoreCase);
        foreach (string path in Config.Manual.ToArray())
            if (File.Exists(path)) Add(found, Path.GetFileNameWithoutExtension(path), path, path, "Ajout manuel");
        Try(() => ScanSteam(found));
        Try(() => ScanEpic(found));
        Try(() => ScanAppsFolder(found));
        List<AppEntry> list = found.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (withIcons)
            foreach (AppEntry a in list)
            {
                Bitmap b;
                if (!icons.TryGetValue(a.Target, out b)) icons[a.Target] = b = CoverIcon(a.CoverPath) ?? ShellIcon.Get(a.IconPath, 96);
                a.Icon = b;
            }
        return list;
    }

    // Une source absente ou illisible ne doit pas empecher les autres.
    static void Try(Action a)
    {
        try { a(); } catch (Exception e) { Debug.WriteLine(e); }
    }

    static void Add(Dictionary<string, AppEntry> d, string name, string target, string icon, string source)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "CoreSkip" || d.ContainsKey(name)) return;
        d[name] = new AppEntry { Name = name, Target = target, IconPath = icon, Source = source };
    }

    // Menu Demarrer + applications du Microsoft Store.
    static void ScanAppsFolder(Dictionary<string, AppEntry> d)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic folder = shell.NameSpace("shell:AppsFolder");
        foreach (dynamic item in folder.Items())
        {
            string name = item.Name, id = item.Path;
            if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase) || skipName.IsMatch(name)) continue;
            string link = "", args = "";
            try { link = (item.ExtendedProperty("System.Link.TargetParsingPath") as string) ?? ""; args = (item.ExtendedProperty("System.Link.Arguments") as string) ?? ""; }
            catch (COMException) { }
            if (skipExt.Any(e => link.EndsWith(e, StringComparison.OrdinalIgnoreCase)
                              || id.EndsWith(e, StringComparison.OrdinalIgnoreCase))) continue;
            string target = "shell:AppsFolder\\" + id;
            Add(d, name, target, target, "Windows");
            if (d[name].Target == target) { d[name].Link = link; d[name].Arguments = args; }
        }
    }

    static void ScanSteam(Dictionary<string, AppEntry> d)
    {
        string root = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (root == null) return;
        root = root.Replace('/', '\\');
        List<string> libs = new List<string> { root };
        string vdf = Path.Combine(root, @"steamapps\libraryfolders.vdf");
        if (File.Exists(vdf))
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        foreach (string lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (string f in Directory.GetFiles(apps, "appmanifest_*.acf"))
            {
                string text = File.ReadAllText(f);
                string id = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"").Groups[1].Value;
                string name = Regex.Match(text, "\"name\"\\s+\"([^\"]+)\"").Groups[1].Value;
                if (id == "" || id == "228980") continue; // 228980 = composants communs Steam
                string target = "steam://rungameid/" + id;
                Add(d, name, target, Path.Combine(root, "steam.exe"), "Steam");
                AppEntry game;
                if (d.TryGetValue(name, out game) && game.Target == target) {
                    game.CoverPath = SteamCover(root, id);
                    string dir = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"").Groups[1].Value;
                    if (dir != "") game.InstallDir = Path.Combine(apps, "common", dir);
                }
            }
        }
    }

    // Jaquette deja telechargee par Steam, sinon null.
    static string SteamCover(string root, string id)
    {
        try
        {
            string cache = Path.Combine(root, @"appcache\librarycache"), dir = Path.Combine(cache, id), old = Path.Combine(cache, id + "_library_600x900.jpg");
            if (File.Exists(old)) return old;
            if (!Directory.Exists(dir)) return null;
            return Directory.GetFiles(dir, "library_*.jpg", SearchOption.AllDirectories)
                .Where(f => Regex.IsMatch(Path.GetFileName(f), @"^library_(600x900|capsule)(_[a-z]+)?\.jpg$", RegexOptions.IgnoreCase))
                .OrderBy(f => Path.GetFileName(f).Length).FirstOrDefault();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // Haut de la jaquette en carre : tous les jeux Steam ont sinon la meme icone.
    static Bitmap CoverIcon(string path)
    {
        if (path == null) return null;
        try
        {
            using (Bitmap all = new Bitmap(path))
            {
                int side = Math.Min(all.Width, all.Height);
                Bitmap b = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(all, new Rectangle(0, 0, 96, 96), new Rectangle((all.Width - side) / 2, (all.Height - side) / 2, side, side), GraphicsUnit.Pixel);
                }
                return b;
            }
        }
        catch (ArgumentException) { return null; } // image illisible
        catch (IOException) { return null; }
    }

    static void ScanEpic(Dictionary<string, AppEntry> d)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir)) return;
        foreach (string f in Directory.GetFiles(dir, "*.item"))
        {
            string text = File.ReadAllText(f);
            Func<string, string> get = k =>
                Regex.Unescape(Regex.Match(text, "\"" + k + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"").Groups[1].Value);
            string exe = get("LaunchExecutable"), app = get("AppName");
            if (exe == "" || app == "") continue;
            string target = "com.epicgames.launcher://apps/" + app + "?action=launch&silent=true";
            Add(d, get("DisplayName"), target,
                Path.Combine(get("InstallLocation"), exe.Replace('/', '\\')), "Epic");
            AppEntry game;
            if (d.TryGetValue(get("DisplayName"), out game) && game.Target == target) game.InstallDir = get("InstallLocation").Replace('/', '\\');
        }
    }
}

static class ShellIcon
{
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    public static Bitmap Get(string path, int size)
    {
        IntPtr hbm = IntPtr.Zero;
        try
        {
            Guid iid = typeof(IShellItemImageFactory).GUID;
            IShellItemImageFactory f;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out f) == 0
                && f.GetImage(new SIZE { cx = size, cy = size }, 4 /* icone seule */, out hbm) == 0)
                using (Bitmap raw = Image.FromHbitmap(hbm))
                {
                    Rectangle r = new Rectangle(0, 0, raw.Width, raw.Height);
                    BitmapData bd = raw.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        // Relit les memes pixels en gardant la transparence.
                        using (Bitmap alpha = new Bitmap(r.Width, r.Height, bd.Stride, PixelFormat.Format32bppPArgb, bd.Scan0))
                        {
                            Bitmap copy = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                            using (Graphics g = Graphics.FromImage(copy)) g.DrawImage(alpha, 0, 0, size, size);
                            return copy;
                        }
                    }
                    finally { raw.UnlockBits(bd); }
                }
        }
        catch (Exception e) { Debug.WriteLine(e); }
        finally { if (hbm != IntPtr.Zero) DeleteObject(hbm); }
        return SystemIcons.Application.ToBitmap();
    }
}

// ---------------------------------------------------------------- Lancement
static class Launcher
{
    public static bool IsAdmin
    {
        get { using (WindowsIdentity id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
    }

    public static void Launch(string target)
    {
        ProcessStartInfo psi;
        if (IsAdmin) // passe par l'explorateur pour que l'application ne soit pas lancee en admin
            psi = new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = false };
        else
        {
            psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (File.Exists(target)) psi.WorkingDirectory = Path.GetDirectoryName(target);
        }
        using (Process.Start(psi)) { }
    }
}

