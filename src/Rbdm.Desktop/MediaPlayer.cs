using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Rbdm.Desktop;

/// <summary>Abre no player do usuário um vídeo que ainda está baixando.</summary>
internal static class MediaPlayer
{
    // Estes tocam qualquer formato e aceitam o endereço direto.
    private static readonly string[] Preferred = ["vlc.exe", "mpv.exe", "PotPlayerMini64.exe", "PotPlayerMini.exe", "mpc-hc64.exe", "mpc-be64.exe"];

    public static void Open(string url)
    {
        if (Preferred.Select(Find).FirstOrDefault(path => path is not null) is { } player)
        {
            Process.Start(new ProcessStartInfo(player) { UseShellExecute = false, ArgumentList = { url } })?.Dispose();
            return;
        }
        // Sem nenhum deles, uma lista de reprodução abre no player padrão do Windows.
        var list = Path.Combine(Path.GetTempPath(), "RBDM-assistir.m3u");
        File.WriteAllText(list, "#EXTM3U\r\n" + url + "\r\n");
        Process.Start(new ProcessStartInfo(list) { UseShellExecute = true })?.Dispose();
    }

    private static string? Find(string exe)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            using (var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                if ((key?.GetValue(null) as string)?.Trim('"') is { } path && File.Exists(path)) return path;
        var folders = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath);
        return exe == "vlc.exe" ? folders.Select(folder => Path.Combine(folder, "VideoLAN", "VLC", exe)).FirstOrDefault(File.Exists) : null;
    }
}
