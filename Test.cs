using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

// Calculs dont le resultat est toujours le meme sur un processeur sain.
static class Calc
{
    public static readonly string[] Names = { "calcul entier", "calcul à virgule", "calcul vectoriel", "chiffrement", "mémoire cache", "grands nombres", "compression", "matrices" };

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
        else if (kind == 4)
        {
            int[] v = new int[1 << 17]; // 512 Ko : tient dans le cache du coeur
            uint x = 2463534242;
            for (int i = 0; i < v.Length; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; v[i] = (int)x; }
            Array.Sort(v);
            for (int r = 0; r < 4; r++)
                for (int i = 0; i < v.Length; i++) { int j = (i * 40503 + r) & (v.Length - 1); int t = v[i]; v[i] = v[j] + r; v[j] = t; }
            for (int i = 0; i < v.Length; i++) h = Mix(h, (ulong)(uint)v[i]);
        }
        else if (kind == 5)
        {
            BigInteger m = BigInteger.Pow(2, 2203) - 1, x = 3;
            for (int i = 0; i < 4000; i++) x = (x * x + 7) % m;
            foreach (byte b in x.ToByteArray()) h = Mix(h, b);
        }
        else if (kind == 6)
        {
            byte[] data = new byte[1 << 18], back = new byte[1 << 18];
            uint x = 2463534242;
            for (int i = 0; i < data.Length; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; data[i] = (byte)(x % 23 + (uint)(i >> 12)); }
            using (MemoryStream s = new MemoryStream())
            {
                using (DeflateStream z = new DeflateStream(s, CompressionMode.Compress, true)) z.Write(data, 0, data.Length);
                h = Mix(h, (ulong)s.Length);
                s.Position = 0;
                using (DeflateStream z = new DeflateStream(s, CompressionMode.Decompress, true))
                    for (int n = 0, got; n < back.Length && (got = z.Read(back, n, back.Length - n)) > 0; ) n += got;
            }
            for (int i = 0; i < back.Length; i += 8) h = Mix(h, BitConverter.ToUInt64(back, i));
        }
        else
        {
            const int N = 128;
            double[] a = new double[N * N], b = new double[N * N];
            for (int i = 0; i < a.Length; i++) { a[i] = (i * 7919 % 1000) / 1000.0; b[i] = (i * 104729 % 1000) / 1000.0; }
            for (int r = 0; r < 4; r++)
            {
                double[] c = new double[N * N];
                for (int i = 0; i < N; i++)
                    for (int k = 0; k < N; k++)
                    {
                        double v = a[i * N + k] / N;
                        for (int j = 0; j < N; j++) c[i * N + j] += v * b[k * N + j];
                    }
                a = c;
            }
            foreach (double v in a) h = Mix(h, Bits(v));
        }
        return h;
    }

    // Calcule deux fois : une reference fausse ferait accuser tous les coeurs.
    public static ulong Reference(int kind)
    {
        ulong first = Run(kind);
        if (Run(kind) != first) throw new InvalidOperationException("un calcul de référence (" + Names[kind] + ") a donné deux résultats différents. C'est déjà un signe d'instabilité.");
        return first;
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

    // Etapes : 0 = 1er thread seul (frequence maximale), 1 = 2e thread seul, 2 = les deux, 3 = a-coups.
    static int PhaseAt(double part, int threads)
    {
        if (threads == 1) return part < 0.75 ? 0 : 3;
        return Math.Min(3, (int)(part * 4));
    }

    // --coeur masque secondes ref,ref,... idParent [repos|erreur]
    // Ecrit son avancement : "F;etape" et "T;thread;calcul en cours;calcul faux;nombre,nombre,..."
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

        List<ThreadProgress> all = ThreadProgress.For(mask);
        bool moved = false;
        Stopwatch clock = Stopwatch.StartNew();
        List<Thread> threads = new List<Thread>();
        for (int n = 0; n < all.Count; n++)
        {
            ThreadProgress me = all[n];
            int index = n;
            Thread t = new Thread(() =>
            {
                Thread.BeginThreadAffinity();
                SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(1UL << me.Cpu));
                Thread.Sleep(0);
                int i = index;
                while (!moved)
                {
                    double part = clock.Elapsed.TotalSeconds / seconds;
                    if (part >= 1) break;
                    if (GetCurrentProcessorNumber() != me.Cpu) { moved = true; break; }
                    int phase = PhaseAt(part, all.Count);
                    if (mode == "repos" || (phase < 2 && phase != index)) { me.Current = -1; Thread.Sleep(20); continue; }
                    int kind = i++ % refs.Length;
                    me.Current = kind;
                    ulong got = Calc.Run(kind);
                    if (mode == "erreur" && index == all.Count - 1 && part > 0.6) got ^= 1; // fausse panne, pour verifier le test
                    // Un thread en erreur s'arrete, l'autre continue : on sait ainsi lesquels sont touches.
                    if (got != refs[kind]) { me.Bad = kind; break; }
                    me.Counts[kind]++;
                    if (phase == 3) { me.Current = -1; Thread.Sleep(5 + i % 4 * 10); } // pauses variees : montees et descentes de tension
                }
                me.Current = -1;
            });
            t.Start();
            threads.Add(t);
        }
        while (threads.Any(t => t.IsAlive))
        {
            Report(PhaseAt(clock.Elapsed.TotalSeconds / seconds, all.Count), all);
            if (parent.HasExited) Environment.Exit(Orphan);
            Thread.Sleep(150);
        }
        Report(clock.Elapsed.TotalSeconds >= seconds ? 4 : PhaseAt(clock.Elapsed.TotalSeconds / seconds, all.Count), all); // 4 = tout est fait
        return all.Any(t => t.Bad >= 0) ? WrongResult : moved ? WrongCore : Ok;
    }

    static void Report(int phase, List<ThreadProgress> all)
    {
        Console.Out.WriteLine("F;" + phase);
        foreach (ThreadProgress t in all) Console.Out.WriteLine("T;" + t.Cpu + ";" + t.Current + ";" + t.Bad + ";" + string.Join(",", t.Counts));
        Console.Out.Flush();
    }
}

// Avancement d'un thread : nombre de calculs justes par type, calcul en cours, calcul faux.
class ThreadProgress
{
    public int Cpu;
    public volatile int Current = -1, Bad = -1;
    public long[] Counts = new long[Calc.Names.Length];
    public long Total { get { return Counts.Sum(); } }

    public static List<ThreadProgress> For(ulong mask)
    {
        return Enumerable.Range(0, 64).Where(i => (mask >> i & 1) != 0).Select(i => new ThreadProgress { Cpu = i }).ToList();
    }
}

enum CoreState { Attente, EnCours, Bon, Erreur, Plante, Invalide }

class CoreResult
{
    public int Core;
    public ulong Mask;
    public CoreState State;
    public string Detail = "";
    public int Phase = -1;
    public List<ThreadProgress> Progress;
    public string Threads { get { return string.Join(" et ", Progress.Select(t => t.Cpu)); } }
    public bool Failed { get { return State == CoreState.Erreur || State == CoreState.Plante; } }
    public long Total { get { return Progress.Sum(t => t.Total); } }

    public CoreResult(int core, ulong mask) { Core = core; Mask = mask; Reset(); }
    public void Reset() { State = CoreState.Attente; Detail = ""; Phase = -1; Progress = ThreadProgress.For(Mask); }

    public void Read(string line)
    {
        string[] s = line.Trim().Split(';');
        if (s.Length == 2 && s[0] == "F") { Phase = int.Parse(s[1]); return; }
        if (s.Length != 5 || s[0] != "T") return;
        ThreadProgress t = Progress.FirstOrDefault(p => p.Cpu == int.Parse(s[1]));
        if (t == null) return;
        t.Counts = s[4].Split(',').Select(long.Parse).ToArray();
        t.Current = int.Parse(s[2]);
        t.Bad = int.Parse(s[3]);
    }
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
    public volatile bool Stopped;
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
            .Select((m, n) => new CoreResult(n, m)).ToList();
    }

    public void Run(Action changed)
    {
        SetThreadExecutionState(0x80000001); // pas de mise en veille pendant le test
        DateTime begin = DateTime.Now;
        try
        {
            string refs = string.Join(",", Enumerable.Range(0, Calc.Names.Length).Select(k => Calc.Reference(k)));
            foreach (CoreResult r in Results)
            {
                if (Stopped) break;
                WriteMarker(r.Core);
                CoreStart = DateTime.UtcNow;
                r.State = CoreState.EnCours;
                changed();
                RunCore(r, refs);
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
        p.OutputDataReceived += (s, e) => { if (e.Data != null) r.Read(e.Data); };
        p.BeginOutputReadLine();
        bool ended = p.WaitForExit((int)((Seconds + 20) * 1000));
        if (!ended) Kill(p);
        else p.WaitForExit(); // attend aussi les dernieres lignes
        lock (gate) current = null;
        int code = ended ? p.ExitCode : -1;
        Affinity.EndExempt(p.Id);
        p.Dispose();

        if (Stopped) { r.Reset(); return; }
        if (!ended) { r.State = CoreState.Plante; r.Detail = "le calcul s'est bloqué"; }
        else if (code == CoreWorker.Ok) r.State = CoreState.Bon;
        else if (code == CoreWorker.WrongResult)
        {
            r.Detail = string.Join(" et ", r.Progress.Where(t => t.Bad >= 0).Select(t => "thread " + t.Cpu + " (" + Calc.Names[t.Bad] + ")"));
            r.State = CoreState.Erreur;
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
        if (bad.Count == 0 && good.Count == 0) return t.Stopped ? "Test arrêté." : "Le test n'a pas pu se faire. Ferme les autres outils qui règlent les cœurs, puis recommence.";
        if (bad.Count == 0)
            s = (t.Stopped ? "Test arrêté : " + good.Count + (good.Count > 1 ? " cœurs vérifiés" : " cœur vérifié") + ", aucune erreur."
                    : t.Results.Count == 1 ? "Cœur " + good[0].Core + " : aucune erreur trouvée." : "Aucune erreur trouvée.")
                + " Ça ne prouve pas que tout va bien : une panne peut n'apparaître qu'après longtemps."
                + (t.Seconds < 180 ? " Essaie le test approfondi." : "");
        else if (bad.Count == 1 && (bad[0].Mask & ~blocked) == 0)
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
