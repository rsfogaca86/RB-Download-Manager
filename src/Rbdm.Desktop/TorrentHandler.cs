using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>
/// Registro do RBDM no Windows para links magnet e arquivos .torrent, só para a conta atual. Se outro programa já
/// cuida deles, o RBDM apenas entra na lista de opções: quem troca o padrão é a pessoa, em Configurações.
/// </summary>
internal static class TorrentHandler
{
    private const string Classes = @"Software\Classes\";
    private const string FileId = "RBDM.Torrent";
    private const string LinkId = "RBDM.Magnet";
    private const string Capabilities = @"Software\RBDM\Capabilities";
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "RBDM.exe");
    private static string Command => $"\"{Executable}\" \"%1\"";

    /// <summary>Lê o que o Windows ou outra cópia do RBDM passou na linha de comando.</summary>
    public static TorrentSource? FromArgument(string argument)
    {
        if (TorrentLinks.IsMagnet(argument)) return new(argument);
        if (!TorrentLinks.IsTorrentName(argument) || !File.Exists(argument)) return null;
        var file = new FileInfo(argument);
        return file.Length is > 0 and <= 16 * 1024 * 1024 ? TorrentSource.From(File.ReadAllBytes(argument)) : null;
    }

    /// <summary>Roda ao instalar e ao abrir a cópia instalada: mantém o caminho certo e ocupa só o que está vago.</summary>
    public static void Adopt()
    {
        try
        {
            if (!AppUpdates.IsInstalled(BrowserSetup.PackageRoot) || !File.Exists(Executable)) return;
            WriteProgram();
            if (Owner("magnet") is null) TakeLink();
            if (Owner(".torrent") is null) TakeFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    public static bool IsDefault => IsMine("magnet") && IsMine(".torrent");

    /// <summary>
    /// A pedido da pessoa. Se ela já escolheu outro programa, o Windows só aceita a troca feita por ela: abre a página
    /// de aplicativos padrão e devolve false.
    /// </summary>
    public static bool MakeDefault()
    {
        WriteProgram();
        TakeLink();
        TakeFile();
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        if (IsDefault) return true;
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=RBDM") { UseShellExecute = true })?.Dispose();
        return false;
    }

    /// <summary>Na desinstalação, tira só o que é do RBDM.</summary>
    public static void Unregister()
    {
        var user = Registry.CurrentUser;
        using (var magnet = user.OpenSubKey(Classes + @"magnet\shell\open\command"))
            if ((magnet?.GetValue(null) as string)?.Contains("RBDM.exe", StringComparison.OrdinalIgnoreCase) == true)
                user.DeleteSubKeyTree(Classes + "magnet", false);
        using (var file = user.OpenSubKey(Classes + ".torrent", true))
        {
            if (file?.GetValue(null) as string == FileId) file.DeleteValue("", false);
            using var list = file?.OpenSubKey("OpenWithProgids", true);
            list?.DeleteValue(FileId, false);
        }
        user.DeleteSubKeyTree(Classes + FileId, false);
        user.DeleteSubKeyTree(Classes + LinkId, false);
        user.DeleteSubKeyTree(@"Software\RBDM", false);
        using var apps = user.OpenSubKey(@"Software\RegisteredApplications", true);
        apps?.DeleteValue("RBDM", false);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static void WriteProgram()
    {
        Write(Classes + FileId, "", "Torrent");
        Write(Classes + FileId + @"\DefaultIcon", "", $"\"{Executable}\",0");
        Write(Classes + FileId + @"\shell\open\command", "", Command);
        WriteLink(Classes + LinkId);
        Write(Classes + @".torrent\OpenWithProgids", FileId, "");
        Write(Capabilities, "ApplicationName", "RB Download Manager");
        Write(Capabilities, "ApplicationDescription", "Gerenciador de downloads e torrents");
        Write(Capabilities + @"\FileAssociations", ".torrent", FileId);
        Write(Capabilities + @"\UrlAssociations", "magnet", LinkId);
        Write(@"Software\RegisteredApplications", "RBDM", Capabilities);
    }

    private static void TakeLink() => WriteLink(Classes + "magnet");
    private static void TakeFile() => Write(Classes + ".torrent", "", FileId);

    private static void WriteLink(string key)
    {
        Write(key, "", "URL:Magnet");
        Write(key, "URL Protocol", "");
        Write(key + @"\DefaultIcon", "", $"\"{Executable}\",0");
        Write(key + @"\shell\open\command", "", Command);
    }

    private static void Write(string path, string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path);
        if (key.GetValue(name) as string != value) key.SetValue(name, value, RegistryValueKind.String);
    }

    /// <summary>Comando que abre hoje este tipo de link ou arquivo; nulo quando não há nenhum.</summary>
    private static string? Owner(string kind)
    {
        uint size = 0;
        AssocQueryString(0x1000, 1, kind, "open", null, ref size);
        if (size == 0) return null;
        var text = new char[size];
        return AssocQueryString(0x1000, 1, kind, "open", text, ref size) == 0 && size > 1 ? new string(text, 0, (int)size - 1) : null;
    }

    private static bool IsMine(string kind) => Owner(kind)?.Contains(Executable, StringComparison.OrdinalIgnoreCase) == true;

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
    private static extern int AssocQueryString(uint flags, int kind, string assoc, string? verb, [Out] char[]? result, ref uint size);
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int id, uint flags, IntPtr first, IntPtr second);
}
