using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("RB Download Manager")]

internal static class Launcher
{
    internal static string Architecture(bool is64Bit)
    {
        return is64Bit ? "x64" : "x86";
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app",
            Architecture(Environment.Is64BitOperatingSystem));
        string command = args.Length == 1 ? args[0] : "";
        if (command != "--register" && command != "--background" && command != "--startup") command = "";
        try
        {
            using (Process child = Process.Start(new ProcessStartInfo(Path.Combine(folder, "RBDM.exe"), command)
            {
                WorkingDirectory = folder, UseShellExecute = false
            }))
            {
                if (command != "--register") return 0;
                child.WaitForExit();
                return child.ExitCode;
            }
        }
        catch (Exception error)
        {
            if (command == "")
                MessageBox.Show("Extraia a pasta completa do ZIP antes de abrir o RBDM.\n" + error.Message,
                    "RB Download Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
