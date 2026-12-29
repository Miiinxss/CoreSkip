using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;

// Demarrage en administrateur : une tache planifiee, creee avec un seul accord de Windows.
// La tache lance une copie dans Program Files. Un fichier du Bureau pourrait etre remplace
// par n'importe quel programme, qui deviendrait alors administrateur sans rien demander.
static class AdminStart
{
    const string TaskName = "LanceurSansCoeur6";
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), TaskName);
    public static readonly string Copy = Path.Combine(Folder, TaskName + ".exe");
    static readonly string XmlFile = Path.Combine(Folder, "tache.xml"); // present = option active

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool MoveFileEx(string from, string to, int flags);

    public static bool Enabled { get { return File.Exists(XmlFile); } }

    // Vrai si la copie est plus ancienne que ce programme.
    public static bool CopyOutdated
    {
        get { return Enabled && !IsCopy && (!File.Exists(Copy) || File.GetLastWriteTimeUtc(Copy) < File.GetLastWriteTimeUtc(Program.ExePath)); }
    }
    static bool IsCopy { get { return Program.ExePath.Equals(Copy, StringComparison.OrdinalIgnoreCase); } }

    static string UserSid { get { using (WindowsIdentity id = WindowsIdentity.GetCurrent()) return id.User.Value; } }

    // Peut attendre la reponse de l'utilisateur : a appeler hors de l'interface.
    public static bool Set(bool on)
    {
        string dir = Config.Dir.TrimEnd('\\');
        if (Launcher.IsAdmin) return Apply(on, UserSid, dir);
        try
        {
            string args = "--tache " + (on ? "oui" : "non") + " " + UserSid + " \"" + dir + "\"";
            using (Process p = Process.Start(new ProcessStartInfo(Program.ExePath, args) { UseShellExecute = true, Verb = "runas" }))
            {
                p.WaitForExit();
                return p.ExitCode == 0;
            }
        }
        catch (Win32Exception) { return false; } // demande refusee
    }

    // Demande des droits d'administrateur.
    public static bool Apply(bool on, string sid, string dir)
    {
        try
        {
            if (on)
            {
                Directory.CreateDirectory(Folder);
                PutCopy();
                File.WriteAllText(XmlFile, TaskXml(sid, dir), Encoding.Unicode);
                if (Schtasks("/Create /F /TN " + TaskName + " /XML \"" + XmlFile + "\"")) return true;
                File.Delete(XmlFile);
                return false;
            }
            if (!Schtasks("/Delete /F /TN " + TaskName) && Schtasks("/Query /TN " + TaskName)) return false;
            File.Delete(XmlFile);
            try { File.Delete(Copy); Directory.Delete(Folder); }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException)) throw;
                foreach (string f in Directory.GetFiles(Folder)) MoveFileEx(f, null, 4); // encore ouvert : supprime au prochain demarrage
                MoveFileEx(Folder, null, 4);
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static void PutCopy()
    {
        if (IsCopy) return;
        try { File.Copy(Program.ExePath, Copy, true); }
        catch (IOException) // copie en cours d'utilisation : on la met de cote
        {
            string old = Copy + "." + DateTime.UtcNow.Ticks + ".ancien";
            File.Move(Copy, old);
            MoveFileEx(old, null, 4);
            File.Copy(Program.ExePath, Copy, true);
        }
    }

    // Une version plus recente vient d'etre ouverte en administrateur : la tache doit la suivre.
    public static void RefreshCopy()
    {
        if (!Launcher.IsAdmin || !CopyOutdated) return;
        try { PutCopy(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static bool Schtasks(string args)
    {
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");
        using (Process p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }))
        {
            p.WaitForExit();
            return p.ExitCode == 0;
        }
    }

    public static string TaskXml(string sid, string dir)
    {
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n"
            + "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n"
            + "  <RegistrationInfo><Description>Ouvre Lanceur sans coeur 6 en administrateur a l'ouverture de la session.</Description></RegistrationInfo>\r\n"
            + "  <Triggers><LogonTrigger><UserId>" + sid + "</UserId></LogonTrigger></Triggers>\r\n"
            + "  <Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n"
            + "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"
            + "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority></Settings>\r\n"
            + "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(Copy) + "</Command><Arguments>"
            + SecurityElement.Escape("--cache --dossier \"" + dir + "\"") + "</Arguments></Exec></Actions>\r\n</Task>\r\n";
    }
}
