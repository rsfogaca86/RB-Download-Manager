using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Rbdm.Desktop;

/// <summary>
/// Instala a integração com um clique: registra a ponte, mantém a extensão atualizada numa pasta fixa,
/// abre a página de extensões de cada navegador com o caminho copiado e detecta sozinho quando ela foi carregada.
/// </summary>
public partial class IntegrationDialog : Window
{
    private const string Host = "com.rbdownloadmanager.bridge";
    private static readonly string[] ChromiumVendors =
    [
        @"Google\Chrome", @"Microsoft\Edge", @"Opera Software", @"Opera Software\Opera Stable", @"BraveSoftware\Brave-Browser"
    ];
    private static readonly string IntegrationFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RBDM", "integration");

    private readonly List<(BrowserTarget Target, TextBlock Status, Button Action)> rows = [];
    private readonly Queue<BrowserTarget> pending = new();
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private BrowserTarget? current;
    private string chromiumId = "", geckoId = "";

    public IntegrationDialog()
    {
        InitializeComponent();
        Lead.Text = Ui.T("Instale a extensão do RBDM nos navegadores deste computador.");
        InstallAllButton.Content = Ui.T("Instalar em todos");
        RemoveButton.Content = Ui.T("Remover integração");
        poll.Tick += (_, _) => Refresh();
        Closed += (_, _) => poll.Stop();
        Run(() =>
        {
            chromiumId = BrowserSetup.ChromiumId();
            geckoId = BrowserSetup.GeckoId();
            BuildRows();
            Refresh();
            poll.Start();
        });
    }

    private void BuildRows()
    {
        var targets = BrowserSetup.Detect();
        if (targets.Count == 0)
        {
            Result.Text = Ui.T("Nenhum navegador compatível encontrado (Chrome, Edge, Brave, Opera ou Firefox).");
            InstallAllButton.IsEnabled = false;
            return;
        }
        foreach (var target in targets)
        {
            var name = new TextBlock { Text = target.Name, FontWeight = FontWeights.SemiBold, FontSize = 14,
                Foreground = (Brush)FindResource("Ink") };
            var status = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
            var action = new Button { Content = Ui.T("Instalar"), VerticalAlignment = VerticalAlignment.Center, MinWidth = 96 };
            action.Click += (_, _) => Run(() =>
            {
                if (Installed(target) && !Ready(target, true)) ShowPrivateHelp(target);
                else Begin([target]);
            });
            DockPanel.SetDock(action, Dock.Right);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(name);
            info.Children.Add(status);
            var line = new DockPanel { LastChildFill = true };
            line.Children.Add(action);
            line.Children.Add(info);
            Browsers.Children.Add(new Border
            {
                Child = line, Padding = new Thickness(0, 10, 0, 10),
                BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 0, 0, 1)
            });
            rows.Add((target, status, action));
        }
    }

    private bool Installed(BrowserTarget target) => BrowserSetup.IsInstalled(target, chromiumId, geckoId);

    /// <summary>Instalada e funcionando: no Firefox sempre privativo, também liberada em janelas privativas.</summary>
    private bool Ready(BrowserTarget target, bool installed) =>
        installed && !(target.Family == "firefox" && BrowserSetup.FirefoxPrivateBlocked(target, geckoId));

    private void Refresh()
    {
        var bridge = BridgeRegistered();
        var state = rows.ToDictionary(r => r.Target, r => Installed(r.Target));
        var ready = rows.ToDictionary(r => r.Target, r => Ready(r.Target, state[r.Target]));
        foreach (var (target, status, action) in rows)
        {
            var installed = state[target];
            if (installed && !ready[target])
            {
                status.Text = Ui.T("Instalada, mas bloqueada: o Firefox está em Nunca memorizar histórico. Clique em Liberar.");
                status.Foreground = (Brush)FindResource("Muted");
                action.Content = Ui.T("Liberar");
                continue;
            }
            var temporary = !installed && target.Family == "firefox" && BrowserSetup.FirefoxState(target, geckoId) == "temporary";
            status.Text = installed
                ? (bridge ? Ui.T("Extensão instalada e conectada ao RBDM.") : Ui.T("Extensão instalada. Clique em Reconectar."))
                : target == current ? Ui.T("Aguardando você carregar a extensão…")
                : temporary ? Ui.T("Extensão temporária: sai ao fechar o Firefox. Clique em Instalar para deixá-la permanente.")
                : Ui.T("Extensão não instalada.");
            status.Foreground = (Brush)FindResource(installed && bridge ? "Accent" : "Muted");
            action.Content = Ui.T(installed ? "Reconectar" : "Instalar");
        }
        allReady = rows.Count > 0 && bridge && ready.Values.All(v => v);
        InstallAllButton.Content = Ui.T(allReady ? "Tudo pronto" : "Instalar em todos");
        if (current != null && state.GetValueOrDefault(current))
        {
            current = null;
            OpenNext();
        }
    }

    private bool allReady;

    private void InstallAll(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (allReady) { Close(); return; }
        if (rows.FirstOrDefault(r => Installed(r.Target) && !Ready(r.Target, true)).Target is { } blocked &&
            rows.Where(r => r.Target != blocked).All(r => Installed(r.Target)))
        {
            RegisterHost();
            ShowPrivateHelp(blocked);
            return;
        }
        Begin(rows.Select(r => r.Target).ToList());
    });

    private void ShowPrivateHelp(BrowserTarget target)
    {
        BrowserSetup.OpenFirefoxAddons(target);
        Steps.Visibility = Visibility.Visible;
        StepsTitle.Text = Ui.T("Libere a extensão nas janelas privativas do Firefox.");
        StepsText.Text = Ui.T("Seu Firefox está em Nunca memorizar histórico, então toda janela é privativa. Na página de extensões que abriu (ou cole about:addons na barra), clique em RB Download Manager e, em Executar em janelas privativas, escolha Permitir. Depois recarregue o YouTube.");
        Result.Text = "";
    }

    private void Begin(IReadOnlyList<BrowserTarget> targets)
    {
        RegisterHost();
        pending.Clear();
        foreach (var target in targets.Where(t => !Installed(t))) pending.Enqueue(target);
        current = null;
        if (pending.Count == 0)
        {
            Steps.Visibility = Visibility.Collapsed;
            Result.Text = Ui.T("A extensão já está instalada em todos os navegadores. A conexão foi atualizada.");
            Refresh();
            return;
        }
        OpenNext();
    }

    private void OpenNext()
    {
        if (pending.Count == 0)
        {
            Steps.Visibility = Visibility.Collapsed;
            Result.Text = Ui.T("Pronto. Os navegadores já enviam downloads para o RBDM.");
            Refresh();
            return;
        }
        current = pending.Dequeue();
        BrowserSetup.Open(current);
        Steps.Visibility = Visibility.Visible;
        if (current.Family == "firefox" && BrowserSetup.HasSignedFirefox)
        {
            StepsTitle.Text = Ui.T("Confirme no Firefox.");
            StepsText.Text = BrowserSetup.FirefoxAlwaysPrivate(current)
                ? Ui.T("Na janela do Firefox, marque Permitir que esta extensão seja executada em janelas privativas e clique em Adicionar. Seu Firefox usa só janelas privativas, então sem essa opção a extensão não funciona.")
                : Ui.T("Clique em Adicionar na janela do Firefox. A extensão fica instalada de vez e se atualiza sozinha.");
        }
        else
        {
            StepsTitle.Text = string.Format(Ui.T("Siga os passos que abriram no {0}."), current.Name);
            StepsText.Text = Ui.T("O endereço da página de extensões já está copiado: cole na barra de endereço. A página tem botões para copiar o caminho. Quando a extensão for carregada, o RBDM passa para o próximo navegador.");
        }
        Result.Text = "";
        Refresh();
    }

    private static bool BridgeRegistered()
    {
        var bridge = Path.Combine(AppContext.BaseDirectory, "Rbdm.Bridge.exe");
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\{ChromiumVendors[0]}\NativeMessagingHosts\{Host}");
        if (key?.GetValue("") is not string manifest || !File.Exists(manifest) || !File.Exists(bridge)) return false;
        try
        {
            using var config = JsonDocument.Parse(File.ReadAllText(manifest));
            return config.RootElement.GetProperty("path").GetString() == bridge;
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException) { return false; }
    }

    /// <summary>Registra a ponte para esta versão e atualiza a pasta fixa da extensão. Também usado por --register.</summary>
    internal static void RegisterHost()
    {
        var bridge = Path.Combine(AppContext.BaseDirectory, "Rbdm.Bridge.exe");
        if (!File.Exists(bridge))
            throw new IOException(Ui.T("Abra o RBDM instalado ou o RBDM.exe do pacote para instalar a integração."));
        BrowserSetup.SyncExtensions();
        Directory.CreateDirectory(IntegrationFolder);
        var chromiumPath = Path.Combine(IntegrationFolder, "chromium.json");
        var firefoxPath = Path.Combine(IntegrationFolder, "firefox.json");
        File.WriteAllText(chromiumPath, JsonSerializer.Serialize(new
        {
            name = Host, description = "RB Download Manager", path = bridge, type = "stdio",
            allowed_origins = new[] { $"chrome-extension://{BrowserSetup.ChromiumId()}/" }
        }));
        File.WriteAllText(firefoxPath, JsonSerializer.Serialize(new
        {
            name = Host, description = "RB Download Manager", path = bridge, type = "stdio",
            allowed_extensions = new[] { BrowserSetup.GeckoId() }
        }));
        foreach (var vendor in ChromiumVendors)
            SetRegistration(vendor, chromiumPath);
        SetRegistration("Mozilla", firefoxPath);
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
        pending.Clear();
        current = null;
        Steps.Visibility = Visibility.Collapsed;
        Result.Text = Ui.T("Integração removida. Para tirar a extensão, remova-a na página de extensões do navegador.");
        Refresh();
    });

    private static void SetRegistration(string vendor, string manifest)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\{vendor}\NativeMessagingHosts\{Host}");
        key.SetValue("", manifest, RegistryValueKind.String);
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Result.Text = ex.Message; }
    }
}
