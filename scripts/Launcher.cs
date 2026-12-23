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

    // Enquanto o atualizador do RBDM roda, a trava guarda o PID do PowerShell que faz a troca de arquivos.
    internal static bool Updating()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"RBDM\atualizando.lock");
            if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(20)) return false;
            int pid;
            if (!int.TryParse(File.ReadAllText(file).Trim(), out pid)) return false;
            using (Process process = Process.GetProcessById(pid))
                return !process.HasExited && process.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app",
            Architecture(Environment.Is64BitOperatingSystem));
        string command = args.Length == 1 ? args[0] : "";
        // Link magnet ou arquivo .torrent (ex.: solto sobre o atalho): segue para o aplicativo como veio.
        bool torrent = command.IndexOf('"') < 0 && (command.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
            command.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase));
        bool quiet = command == "--register" || command == "--unregister";
        if (torrent) command = "\"" + command + "\"";
        else if (!quiet && command != "--background" && command != "--startup") command = "";
        if (!quiet && Updating())
        {
            if (command == "")
                MessageBox.Show("O RB Download Manager está sendo atualizado.\nAguarde: ele abre sozinho quando terminar.",
                    "RB Download Manager", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        try
        {
            using (Process child = Process.Start(new ProcessStartInfo(Path.Combine(folder, "RBDM.exe"), command)
            {
                WorkingDirectory = folder, UseShellExecute = false
            }))
            {
                if (!quiet) return 0;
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
