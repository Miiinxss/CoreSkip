using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

// Calculs dont le resultat est toujours le meme sur un processeur sain.
static class Calc
{
    public static readonly string[] Names = { "calcul entier", "calcul à virgule", "calcul vectoriel", "chiffrement", "mémoire cache" };

    static ulong Mix(ulong h, ulong v) { h ^= v; h *= 0x9E3779B97F4A7C15UL; return h ^ (h >> 29); }

    public static ulong Run(int kind)
    {
        ulong h = 1469598103934665603UL;
        if (kind == 0)
        {
            ulong a = 88172645463325252UL;
            for (int i = 1; i < 3000000; i++) { a ^= a << 13; a ^= a >> 7; a ^= a << 17; h = Mix(h, a / (ulong)i); }
        }
        else if (kind == 1)
        {
            double x = 0.5, y = 1.25, z = 0.75;
            for (int i = 0; i < 2000000; i++)
            {
                x = 3.8 * x * (1 - x);
                y = Math.Sqrt(y * y + x) / (1 + z * 0.01);
                z = z * 0.999 + x * y;
            }
            h = Mix(Mix(Mix(h, Bits(x)), Bits(y)), Bits(z));
        }
        else if (kind == 2)
        {
            Vector4 a = new Vector4(0.1f, 0.2f, 0.3f, 0.4f), b = new Vector4(1.1f, 0.9f, 1.05f, 0.95f), c = b * 0.5f, d = a + b;
            Vector4 k = new Vector4(0.97f), one = Vector4.One;
            for (int i = 0; i < 3000000; i++)
            {
                a = a * k + b * 0.01f; b = b * k + c * a; c = c * k + d * 0.02f; d = one - a * d * 0.3f;
                b = Vector4.Min(b, one + one); d = Vector4.Max(d, -one);
            }
            Vector4 s = a + b * 2 + c * 3 + d * 5;
            h = Mix(Mix(h, Bits(s.X)), Mix(Bits(s.Y), Bits(s.Z + s.W)));
        }
        else if (kind == 3)
        {
            byte[] data = new byte[1 << 20], key = new byte[16], iv = new byte[16];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 31 + (i >> 8));
            for (int i = 0; i < 16; i++) key[i] = (byte)(i * 7 + 3);
            using (AesCryptoServiceProvider aes = new AesCryptoServiceProvider { Key = key, IV = iv })
            using (ICryptoTransform t = aes.CreateEncryptor())
            using (SHA256Cng sha = new SHA256Cng())
                for (int r = 0; r < 4; r++)
                {
                    data = t.TransformFinalBlock(data, 0, 1 << 20);
                    h = Mix(h, BitConverter.ToUInt64(sha.ComputeHash(data), 0));
                }
        }
        else
        {
            int[] v = new int[1 << 17]; // 512 Ko : tient dans le cache du coeur
            uint x = 2463534242;
            for (int i = 0; i < v.Length; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; v[i] = (int)x; }
            Array.Sort(v);
            for (int r = 0; r < 4; r++)
                for (int i = 0; i < v.Length; i++) { int j = (i * 40503 + r) & (v.Length - 1); int t = v[i]; v[i] = v[j] + r; v[j] = t; }
            for (int i = 0; i < v.Length; i++) h = Mix(h, (ulong)(uint)v[i]);
        }
        return h;
    }

    static ulong Bits(double d) { return (ulong)BitConverter.DoubleToInt64Bits(d); }
}

// Petit programme a part, attache a un seul coeur. S'il plante, le lanceur reste ouvert.
static class CoreWorker
{
    public const int Ok = 0, WrongResult = 10, WrongCore = 11, Orphan = 12;

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr t, UIntPtr mask);
    [DllImport("kernel32.dll")] static extern int GetCurrentProcessorNumber();
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);

    // --coeur masque secondes ref,ref,ref,ref,ref idParent [repos|erreur]
    public static int Work(string[] a)
    {
        SetErrorMode(3); // pas de fenetre Windows si ce programme plante
        ulong mask = ulong.Parse(a[1]);
        double seconds = double.Parse(a[2], CultureInfo.InvariantCulture);
        ulong[] refs = a[3].Split(',').Select(ulong.Parse).ToArray();
        string mode = a.Length > 5 ? a[5] : "";
        Process parent;
        try { parent = Process.GetProcessById(int.Parse(a[4])); } catch (ArgumentException) { return Orphan; }
        using (Process me = Process.GetCurrentProcess())
        {
            me.ProcessorAffinity = (IntPtr)(long)mask;
            me.PriorityClass = ProcessPriorityClass.BelowNormal; // le PC reste utilisable
        }

        List<int> cpus = Enumerable.Range(0, 64).Where(i => (mask >> i & 1) != 0).ToList();
        int result = Ok;
        Stopwatch clock = Stopwatch.StartNew();
        List<Thread> threads = new List<Thread>();
        for (int n = 0; n < cpus.Count; n++)
        {
            int cpu = cpus[n], index = n;
            Thread t = new Thread(() =>
            {
                Thread.BeginThreadAffinity();
                SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(1UL << cpu));
                Thread.Sleep(0);
                for (int i = index; result == Ok && clock.Elapsed.TotalSeconds < seconds; i++)
                {
                    // 1er tiers : un seul thread (frequence maximale). 2e : les deux. 3e : a-coups.
                    double part = clock.Elapsed.TotalSeconds / seconds;
                    if (GetCurrentProcessorNumber() != cpu) { result = WrongCore; return; }
                    if (mode == "repos" || (index > 0 && part < 1 / 3.0)) { Thread.Sleep(20); continue; }
                    int kind = i % refs.Length;
                    ulong got = Calc.Run(kind);
                    if (mode == "erreur" && clock.Elapsed.TotalSeconds > seconds / 2) got ^= 1; // fausse panne, pour verifier le test
                    if (got != refs[kind])
                    {
                        Console.Out.WriteLine(cpu + ";" + kind);
                        Console.Out.Flush();
                        result = WrongResult;
                        return;
                    }
                    if (part > 2 / 3.0) Thread.Sleep(8);
                }
            });
            t.Start();
            threads.Add(t);
        }
        foreach (Thread t in threads)
            while (!t.Join(500))
                if (parent.HasExited) Environment.Exit(Orphan);
        return result;
    }
}

enum CoreState { Attente, EnCours, Bon, Erreur, Plante, Invalide }

class CoreResult
{
    public int Core;
    public ulong Mask;
    public CoreState State;
    public string Detail = "";
    public string Threads { get { return string.Join(" et ", Enumerable.Range(0, 64).Where(i => (Mask >> i & 1) != 0)); } }
    public bool Failed { get { return State == CoreState.Erreur || State == CoreState.Plante; } }
}

// Enchaine les coeurs et rend compte a la page.
class CoreTest
{
    [StructLayout(LayoutKind.Sequential)]
    struct CpuInfo { public UIntPtr Mask; public int Relation; public ulong A, B; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetLogicalProcessorInformation([Out] CpuInfo[] buf, ref int size);
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

    // Note ecrite avant chaque coeur : si le PC s'eteint pendant le test, on sait lequel etait teste.
    static readonly string Marker = Path.Combine(Path.GetTempPath(), "LanceurSansCoeur6-test.txt");

    public readonly List<CoreResult> Results;
    public readonly double Seconds;
    public string Mode = "";        // essais internes uniquement
    public DateTime CoreStart;
    public int HardwareErrors;
    public bool Stopped;
    Process current;
    readonly object gate = new object();

    public CoreTest(double secondsPerCore, IEnumerable<CoreResult> cores) { Seconds = secondsPerCore; Results = cores.ToList(); }

    public static List<CoreResult> AllCores()
    {
        int size = 0, one = Marshal.SizeOf(typeof(CpuInfo));
        GetLogicalProcessorInformation(null, ref size);
        CpuInfo[] buf = new CpuInfo[size / one];
        if (!GetLogicalProcessorInformation(buf, ref size)) throw new System.ComponentModel.Win32Exception();
        return buf.Where(i => i.Relation == 0).Select(i => i.Mask.ToUInt64()).OrderBy(m => m)
            .Select((m, n) => new CoreResult { Core = n, Mask = m }).ToList();
    }

    public void Run(Action changed)
    {
        SetThreadExecutionState(0x80000001); // pas de mise en veille pendant le test
        DateTime begin = DateTime.Now;
        try
        {
            ulong[] refs = Enumerable.Range(0, Calc.Names.Length).Select(k => Calc.Run(k)).ToArray();
            string refText = string.Join(",", refs);
            foreach (CoreResult r in Results)
            {
                if (Stopped) break;
                WriteMarker(r.Core);
                CoreStart = DateTime.UtcNow;
                r.State = CoreState.EnCours;
                changed();
                RunCore(r, refText);
                changed();
            }
            Thread.Sleep(500);
            HardwareErrors = CountHardwareErrors(begin);
        }
        finally
        {
            try { File.Delete(Marker); } catch (IOException) { }
            SetThreadExecutionState(0x80000000);
        }
    }

    void RunCore(CoreResult r, string refs)
    {
        string args = "--coeur " + r.Mask + " " + Seconds.ToString(CultureInfo.InvariantCulture) + " " + refs + " " + Process.GetCurrentProcess().Id + " " + Mode;
        ProcessStartInfo psi = new ProcessStartInfo(Program.ExePath, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        Process p = Affinity.StartExempt(psi);
        lock (gate) { current = p; if (Stopped) Kill(p); }
        bool ended = p.WaitForExit((int)((Seconds + 20) * 1000));
        if (!ended) { Kill(p); p.WaitForExit(5000); }
        lock (gate) current = null;
        string output = p.StandardOutput.ReadToEnd().Trim();
        int code = ended ? p.ExitCode : -1;
        Affinity.EndExempt(p.Id);
        p.Dispose();

        if (Stopped) { r.State = CoreState.Attente; return; }
        if (!ended) { r.State = CoreState.Plante; r.Detail = "le calcul s'est bloqué"; }
        else if (code == CoreWorker.Ok) r.State = CoreState.Bon;
        else if (code == CoreWorker.WrongResult)
        {
            r.State = CoreState.Erreur;
            string[] s = output.Split('\n')[0].Trim().Split(';');
            r.Detail = s.Length == 2 ? "thread " + s[0] + ", " + Calc.Names[int.Parse(s[1])] : "résultat faux";
        }
        else if (code == CoreWorker.WrongCore) { r.State = CoreState.Invalide; r.Detail = "un autre programme a changé son cœur"; }
        else { r.State = CoreState.Plante; r.Detail = "code 0x" + code.ToString("X8"); }
    }

    static void Kill(Process p)
    {
        try { p.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
    }

    public void Stop()
    {
        Stopped = true;
        lock (gate) if (current != null) Kill(current);
    }

    static int CountHardwareErrors(DateTime since)
    {
        try
        {
            string q = "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (Level=1 or Level=2 or Level=3) and TimeCreated[@SystemTime>='"
                + since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + "']]]";
            int n = 0;
            using (EventLogReader r = new EventLogReader(new EventLogQuery("System", PathType.LogName, q)))
                for (EventRecord e = r.ReadEvent(); e != null; e = r.ReadEvent()) { n++; e.Dispose(); }
            return n;
        }
        catch (EventLogException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    static void WriteMarker(int core)
    {
        try
        {
            using (FileStream f = new FileStream(Marker, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (StreamWriter w = new StreamWriter(f)) { w.Write(core); w.Flush(); f.Flush(true); }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Coeur en cours de test lors d'un arret du PC, sinon -1.
    public static int InterruptedCore()
    {
        try
        {
            if (!File.Exists(Marker)) return -1;
            int core;
            bool rebooted = File.GetLastWriteTimeUtc(Marker) < DateTime.UtcNow.AddMilliseconds(-(double)GetTickCount64());
            bool ok = int.TryParse(File.ReadAllText(Marker), out core);
            File.Delete(Marker);
            return ok && rebooted ? core : -1;
        }
        catch (IOException) { return -1; }
    }

    public static string Verdict(CoreTest t, ulong blocked)
    {
        List<CoreResult> bad = t.Results.Where(r => r.Failed).ToList(), good = t.Results.Where(r => r.State == CoreState.Bon).ToList();
        string names = string.Join(", ", bad.Select(r => r.Core)), s;
        bool allBlocked = bad.All(r => (r.Mask & ~blocked) == 0);
        if (bad.Count == 0 && good.Count == 0) return t.Stopped ? "Test arrêté." : "Le test n'a pas pu se faire. Ferme les autres outils qui règlent les cœurs, puis recommence.";
        if (bad.Count == 0)
            s = (t.Stopped ? "Test arrêté : " + good.Count + " cœurs vérifiés, aucune erreur." : "Aucune erreur trouvée.")
                + " Ça ne prouve pas que tout va bien : une panne peut n'apparaître qu'après longtemps. Essaie le test approfondi.";
        else if (bad.Count == 1 && allBlocked)
            s = "Le cœur " + names + " fait des erreurs, et tu le bloques déjà. Remets PBO et Curve Optimizer par défaut dans le BIOS, puis reteste. S'il échoue encore, fais jouer la garantie.";
        else if (bad.Count == 1)
            s = "Le cœur " + names + " fait des erreurs, mais il n'est pas bloqué. Bloque les threads " + bad[0].Threads + " dans Réglages.";
        else
            s = "Plusieurs cœurs font des erreurs (" + names + "). Ça ressemble plus à un réglage général : remets le BIOS par défaut, sans EXPO ni PBO, puis reteste.";
        if (t.Results.Any(r => r.State == CoreState.Invalide)) s += " Certains cœurs n'ont pas pu être testés.";
        if (t.HardwareErrors > 0) s += " Windows a aussi noté " + t.HardwareErrors + " erreur(s) matérielle(s) pendant le test.";
        return s;
    }
}

// Page "Test des coeurs".
class TestPage
{
    readonly Window win;
    readonly Dictionary<int, Border> cards = new Dictionary<int, Border>();
    readonly Dictionary<int, TextBlock> states = new Dictionary<int, TextBlock>();
    readonly Dictionary<int, Border> bars = new Dictionary<int, Border>();
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
    readonly TextBlock status;
    readonly Button quick, full, stop;
    CoreTest test;

    public TestPage(Window w)
    {
        win = w;
        status = (TextBlock)w.FindName("TestStatus");
        quick = (Button)w.FindName("BtnQuick");
        full = (Button)w.FindName("BtnFull");
        stop = (Button)w.FindName("BtnStop");
        UniformGrid grid = (UniformGrid)w.FindName("CoreGrid");
        foreach (CoreResult r in CoreTest.AllCores())
        {
            Border bar = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = Res("Ok") };
            TextBlock state = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Height = 36, Margin = new Thickness(0, 10, 0, 8) };
            StackPanel p = new StackPanel();
            p.Children.Add(new TextBlock { Text = "Cœur " + r.Core, FontSize = 16, FontWeight = FontWeights.SemiBold });
            p.Children.Add(new TextBlock { Text = "Threads " + r.Threads, FontSize = 12, Foreground = Res("Muted") });
            p.Children.Add(state);
            p.Children.Add(bar);
            Border card = new Border { Child = p, Background = Res("Card"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 10, 10) };
            grid.Children.Add(card);
            cards[r.Core] = card; states[r.Core] = state; bars[r.Core] = bar;
            Paint(r);
        }
        quick.Click += delegate { Start(new CoreTest(20, CoreTest.AllCores())); };
        full.Click += delegate { Start(new CoreTest(180, CoreTest.AllCores())); };
        stop.Click += delegate { Stop(); };
        timer.Tick += delegate { Tick(); };
    }

    Brush Res(string n) { return (Brush)win.FindResource(n); }

    // Appele au demarrage normal du lanceur : le PC s'est-il eteint pendant un test ?
    public bool ShowInterrupted()
    {
        int core = CoreTest.InterruptedCore();
        if (core < 0) return false;
        status.Text = "Le PC s'est arrêté pendant le test du cœur " + core + ". Si tu ne l'as pas éteint toi-même, c'est un signe fort que ce cœur est instable.";
        return true;
    }

    public void Start(CoreTest t)
    {
        if (test != null) return;
        test = t;
        quick.Visibility = full.Visibility = Visibility.Collapsed;
        stop.Visibility = Visibility.Visible;
        foreach (CoreResult r in t.Results) Paint(r);
        status.Text = "Préparation…";
        timer.Start();
        new Thread(() =>
        {
            string error = null;
            try { t.Run(() => win.Dispatcher.BeginInvoke((Action)(() => { foreach (CoreResult r in t.Results) Paint(r); }))); }
            catch (Exception e) { error = "Le test n'a pas pu continuer : " + e.Message; }
            win.Dispatcher.BeginInvoke((Action)(() => Finish(t, error)));
        }) { IsBackground = true }.Start();
    }

    public void Stop() { if (test != null) test.Stop(); }

    void Finish(CoreTest t, string error)
    {
        timer.Stop();
        test = null;
        foreach (CoreResult r in t.Results) Paint(r);
        status.Text = error ?? CoreTest.Verdict(t, Config.ExcludedMask);
        quick.Visibility = full.Visibility = Visibility.Visible;
        stop.Visibility = Visibility.Collapsed;
    }

    void Tick()
    {
        CoreResult r = test == null ? null : test.Results.FirstOrDefault(x => x.State == CoreState.EnCours);
        if (r == null) return;
        double done = Math.Min(1, (DateTime.UtcNow - test.CoreStart).TotalSeconds / test.Seconds);
        bars[r.Core].Width = done * Math.Max(0, cards[r.Core].ActualWidth - 28);
        int index = test.Results.IndexOf(r);
        TimeSpan left = TimeSpan.FromSeconds((test.Results.Count - index - done) * test.Seconds);
        status.Text = "Cœur " + r.Core + " en cours, encore " + (left.TotalMinutes >= 1 ? (int)left.TotalMinutes + " min " : "") + left.Seconds + " s environ.";
    }

    void Paint(CoreResult r)
    {
        TextBlock s = states[r.Core];
        bool running = r.State == CoreState.EnCours;
        s.Text = r.State == CoreState.Attente ? "Pas testé" : running ? "En cours…" : r.State == CoreState.Bon ? "Aucune erreur"
            : (r.State == CoreState.Erreur ? "Erreur : " : r.State == CoreState.Plante ? "Planté : " : "Non testé : ") + r.Detail;
        s.Foreground = r.Failed ? Res("Bad") : r.State == CoreState.Bon ? Res("Ok") : running ? Brushes.White : Res("Muted");
        cards[r.Core].Background = Res(running ? "CardHover" : "Card");
        if (!running) bars[r.Core].Width = 0;
    }
}
