using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace Rbdm.Desktop;

public partial class IntegrationDialog : Window
{
    private static readonly string PackageRoot = new DirectoryInfo(AppContext.BaseDirectory).Parent is { Name: "app", Parent: { } root }
        && File.Exists(Path.Combine(root.FullName, "RBDM.exe")) ? root.FullName : AppContext.BaseDirectory;
    private const string Host = "com.rbdownloadmanager.bridge";
    private static readonly string[] ChromiumVendors =
    [
        @"Google\Chrome", @"Microsoft\Edge", @"Opera Software", @"Opera Software\Opera Stable"
    ];
    private static readonly string IntegrationFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RBDM", "integration");

    public IntegrationDialog()
    {
        InitializeComponent();
        Run(ShowStatus);
    }

    private void ShowStatus()
    {
        var bridge = Path.Combine(AppContext.BaseDirectory, "Rbdm.Bridge.exe");
        var registered = new List<string>();
        foreach (var (vendor, name) in new[] { (ChromiumVendors[0], "Chrome"), (ChromiumVendors[1], "Edge"),
            (ChromiumVendors[2], "Opera"), ("Mozilla", "Firefox") })
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\{vendor}\NativeMessagingHosts\{Host}");
            if (key?.GetValue("") is not string manifest || !File.Exists(manifest))
                continue;
            using var config = JsonDocument.Parse(File.ReadAllText(manifest));
            if (File.Exists(bridge) && config.RootElement.GetProperty("path").GetString() == bridge)
                registered.Add(name);
        }
        Result.Text = registered.Count == 0 ? "Ponte ausente ou vinculada a outra versão. Clique em Reparar integração."
            : "Ponte desta versão registrada para " + string.Join(", ", registered) + ". Teste a conexão na extensão.";
    }

    private void OpenFolder(object sender, RoutedEventArgs e) => Run(() =>
    {
        var family = (string)((System.Windows.Controls.Button)sender).Tag;
        var path = Path.Combine(PackageRoot, "extensions", family);
        if (!Directory.Exists(path))
            throw new IOException("Extraia o pacote completo para acessar as extensões.");
        Clipboard.SetText(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        Result.Text = "Caminho copiado. Cole na janela de seleção do navegador.";
    });

    private void Register(object sender, RoutedEventArgs e) => Run(() =>
    {
        RegisterHost();
        ShowStatus();
    });

    internal static void RegisterHost()
    {
        var bridge = Path.Combine(AppContext.BaseDirectory, "Rbdm.Bridge.exe");
        if (!File.Exists(bridge))
            throw new IOException("Abra o RBDM.exe do pacote publicado para registrar a ponte.");
        var chromium = ReadManifest("chromium");
        using var firefox = ReadManifest("firefox");
        using (chromium)
        {
            var key = Convert.FromBase64String(chromium.RootElement.GetProperty("key").GetString()!);
            var hash = Convert.ToHexString(SHA256.HashData(key))[..32];
            var id = new string(hash.Select(c => (char)('a' + Convert.ToInt32(c.ToString(), 16))).ToArray());
            var gecko = firefox.RootElement.GetProperty("browser_specific_settings").GetProperty("gecko").GetProperty("id").GetString();
            Directory.CreateDirectory(IntegrationFolder);
            var chromiumPath = Path.Combine(IntegrationFolder, "chromium.json");
            var firefoxPath = Path.Combine(IntegrationFolder, "firefox.json");
            File.WriteAllText(chromiumPath, JsonSerializer.Serialize(new
            {
                name = Host, description = "RB Download Manager", path = bridge, type = "stdio",
                allowed_origins = new[] { $"chrome-extension://{id}/" }
            }));
            File.WriteAllText(firefoxPath, JsonSerializer.Serialize(new
            {
                name = Host, description = "RB Download Manager", path = bridge, type = "stdio",
                allowed_extensions = new[] { gecko }
            }));
            foreach (var vendor in ChromiumVendors)
                SetRegistration(vendor, chromiumPath);
            SetRegistration("Mozilla", firefoxPath);
        }
    }

    private void Unregister(object sender, RoutedEventArgs e) => Run(() =>
    {
        foreach (var vendor in ChromiumVendors.Append("Mozilla"))
        {
            using var parent = Registry.CurrentUser.OpenSubKey($@"Software\{vendor}\NativeMessagingHosts", writable: true);
            using var registered = parent?.OpenSubKey(Host);
            var config = Path.Combine(IntegrationFolder, vendor == "Mozilla" ? "firefox.json" : "chromium.json");
            if (registered?.GetValue("") as string == config)
            {
                registered.Dispose();
                parent!.DeleteSubKey(Host, throwOnMissingSubKey: false);
            }
        }
        Result.Text = "Registro da ponte removido. Desative ou remova a extensão pelo navegador.";
    });

    private static JsonDocument ReadManifest(string browser) => JsonDocument.Parse(
        File.ReadAllText(Path.Combine(PackageRoot, "extensions", browser, "manifest.json")));

    private static void SetRegistration(string vendor, string manifest)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\{vendor}\NativeMessagingHosts\{Host}");
        key.SetValue("", manifest, RegistryValueKind.String);
    }

    private void Guide(object sender, RoutedEventArgs e) => Run(() =>
    {
        var guide = Path.Combine(PackageRoot, "LEIA-ME.html");
        if (!File.Exists(guide))
            throw new IOException("O guia está disponível no pacote gerado por scripts/publicar.ps1.");
        Process.Start(new ProcessStartInfo(guide) { UseShellExecute = true });
    });

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Result.Text = ex.Message; }
    }
}
