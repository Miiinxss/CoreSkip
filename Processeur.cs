using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

// Un coeur physique : ses threads et son type (les Intel recents melangent coeurs performants et economes).
class CoreInfo
{
    public ulong Mask;
    public int Class; // plus grand = plus performant
}

// Ce que Windows dit du processeur. Rien n'est suppose : ni le nombre de coeurs, ni deux threads par coeur.
static class Cpu
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetLogicalProcessorInformationEx(int relation, IntPtr buf, ref int size);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [StructLayout(LayoutKind.Sequential)] struct GroupAffinity { public UIntPtr Mask; public ushort Group, R1, R2, R3; }
    [DllImport("kernel32.dll")] static extern bool GetThreadGroupAffinity(IntPtr t, out GroupAffinity a);

    public static List<CoreInfo> Cores = ReadCores();

    public static string Name
    {
        get
        {
            string s = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string;
            return string.IsNullOrWhiteSpace(s) ? L.T("Processeur") : Regex.Replace(s, @"\s+(\d+-Core\s+)?(Processor|CPU)\b.*$", "").Trim();
        }
    }

    static List<CoreInfo> ReadCores()
    {
        int size = 0;
        GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref size);
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetLogicalProcessorInformationEx(0, buf, ref size)) throw new Win32Exception();
            GroupAffinity here; // au-dela de 64 threads, Windows fait des groupes : on gere celui du lanceur
            int group = GetThreadGroupAffinity(GetCurrentThread(), out here) ? here.Group : 0;
            List<CoreInfo> list = new List<CoreInfo>();
            for (int at = 0; at < size; at += Marshal.ReadInt32(buf, at + 4))
                if (Marshal.ReadInt16(buf, at + 40) == group)
                    list.Add(new CoreInfo { Class = Marshal.ReadByte(buf, at + 9), Mask = (ulong)Marshal.ReadInt64(buf, at + 32) });
            return list.OrderBy(c => c.Mask).ToList();
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    static bool Hybrid { get { return Cores.Select(c => c.Class).Distinct().Count() > 1; } }
    static int Threads(CoreInfo c) { return Enumerable.Range(0, 64).Count(i => (c.Mask >> i & 1) != 0); }

    // "économe" pour les petits coeurs d'un processeur mixte, sinon rien.
    public static string Kind(int core)
    {
        return Hybrid && Cores[core].Class < Cores.Max(c => c.Class) ? L.T("économe") : "";
    }

    public static string Summary
    {
        get
        {
            int small = Enumerable.Range(0, Cores.Count).Count(i => Kind(i) != ""), big = Cores.Count - small;
            string kinds = small == 0 ? "" : " (" + L.T("{0} et {1}", L.N(big, "{0} performant", "{0} performants"), L.N(small, "{0} économe", "{0} économes")) + ")";
            return L.T("{0} : {1}, {2}.", Name, L.N(Cores.Count, "{0} cœur", "{0} cœurs") + kinds, L.N(Cores.Sum(c => Threads(c)), "{0} thread", "{0} threads"));
        }
    }
}
