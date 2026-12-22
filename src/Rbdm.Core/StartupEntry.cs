using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Rbdm.Core;

/// <summary>Entrada "Iniciar com o Windows": evita que uma cópia antiga do RBDM continue abrindo no logon.</summary>
public static class StartupEntry
{
    /// <summary>
    /// Verdadeiro quando a entrada existe, abre outra cópia do RBDM e essa cópia sumiu ou é mais antiga que a atual.
    /// Sem entrada, a opção está desligada e continua assim.
    /// </summary>
    public static bool IsStale(string? command, string executable, Version current, Func<string, Version?>? versionOf = null)
    {
        var match = Regex.Match(command ?? "", "\\A\"(?<path>[^\"]+\\\\RBDM\\.exe)\" --startup\\z", RegexOptions.IgnoreCase);
        if (!match.Success) return false;
        var path = match.Groups["path"].Value;
        return !string.Equals(path, executable, StringComparison.OrdinalIgnoreCase) &&
            ((versionOf ?? FileVersion)(path) is not { } other || AppUpdates.IsNewer(current, other));
    }

    private static Version? FileVersion(string path)
    {
        if (!File.Exists(path)) return null;
        var info = FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }
}
