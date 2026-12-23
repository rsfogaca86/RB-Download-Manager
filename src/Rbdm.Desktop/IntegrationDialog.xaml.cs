using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>
/// Instala a integração com um clique: registra a ponte, mantém a extensão atualizada numa pasta fixa,
/// abre a página de extensões de cada navegador com o caminho copiado e detecta sozinho quando ela foi carregada.
/// </summary>
public partial class IntegrationDialog : Window
{
    private const string Host = "com.rbdownloadmanager.bridge";
    // Trocados só nos testes, para não mexer no registro real da ponte.
    internal static string GeckoVendor { get; set; } = "Mozilla";
    internal static string[] ChromiumVendors { get; set; } =
    [
        @"Google\Chrome", @"Microsoft\Edge", @"Opera Software", @"Opera Software\Opera Stable", @"BraveSoftware\Brave-Browser"
    ];
    private static readonly string IntegrationFolder = BrowserLink.Folder;

    private sealed record Row(BrowserTarget Target, TextBlock Status, Button Action, Button Remove, TextBlock Private, Hyperlink Allow);

    /// <summary>Ação em curso num navegador: o resultado só é anunciado quando o próprio navegador confirma.</summary>
    private sealed record Work(bool Removing, DateTimeOffset Started);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(25);
    private readonly List<Row> rows = [];
    private readonly Dictionary<BrowserTarget, Work> working = [];
    private readonly Queue<BrowserTarget> pending = new();
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IReadOnlyList<BrowserTarget> targets;
    private BrowserTarget? current;
    private string chromiumId = "", geckoId = "";
    private bool allReady, unregisterAtEnd;

    public IntegrationDialog() : this(null) { }

    internal IntegrationDialog(IReadOnlyList<BrowserTarget>? browsers)
    {
        InitializeComponent();
        targets = browsers ?? BrowserSetup.Detect();
        Lead.Text = Ui.T("Instale a extensão do RBDM nos navegadores deste computador.");
        InstallAllButton.Content = Ui.T("Instalar em todos");
        RemoveButton.Content = Ui.T("Remover de todos");
        poll.Tick += (_, _) => Run(Refresh);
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
        if (targets.Count == 0)
        {
            Result.Text = Ui.T("Nenhum navegador compatível encontrado (Chrome, Edge, Brave, Opera ou Firefox).");
            InstallAllButton.IsEnabled = RemoveButton.IsEnabled = false;
            return;
        }
        foreach (var target in targets)
        {
            var name = new TextBlock { Text = target.Name, FontWeight = FontWeights.SemiBold, FontSize = 15 }.Paint(TextBlock.ForegroundProperty, "Ink");
            var status = new TextBlock { FontSize = 13, Margin = new Thickness(0, 2, 12, 0), TextWrapping = TextWrapping.Wrap };
            var action = new Button { VerticalAlignment = VerticalAlignment.Center, MinWidth = 96 };
            var remove = new Button { Content = Ui.T("Remover"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            System.Windows.Automation.AutomationProperties.SetName(remove, Ui.T("Remover") + " " + target.Name);
            action.Click += (_, _) => Run(() => { unregisterAtEnd = false; pending.Clear(); Act(target); });
            remove.Click += (_, _) => Run(() => { unregisterAtEnd = false; Remove(target); });
            DockPanel.SetDock(action, Dock.Right);
            DockPanel.SetDock(remove, Dock.Right);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(name);
            info.Children.Add(status);
            var allow = new Hyperlink(new Run(Ui.T("Liberar")));
            allow.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            System.Windows.Automation.AutomationProperties.SetName(allow, $"{Ui.T("Liberar")} {Ui.T(target.PrivateWindows)} {target.Name}");
            allow.Click += (_, _) => Run(() => AllowPrivate(target));
            var hidden = new TextBlock { FontSize = 13, Margin = new Thickness(0, 2, 12, 0), TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed }.Paint(TextBlock.ForegroundProperty, "Muted");
            info.Children.Add(hidden);
            var line = new DockPanel { LastChildFill = true };
            line.Children.Add(action);
            line.Children.Add(remove);
            line.Children.Add(info);
            Browsers.Children.Add(new Border
            {
                Child = line, Padding = new Thickness(0, 12, 0, 12),
                BorderThickness = new Thickness(0, 0, 0, 1)
            }.Paint(Border.BorderBrushProperty, "Line"));
            rows.Add(new(target, status, action, remove, hidden, allow));
        }
    }

    private ExtensionStatus Inspect(BrowserTarget target) => BrowserSetup.Inspect(target, chromiumId, geckoId);

    /// <summary>Faz o que falta no navegador: instalar, atualizar, reativar ou só conferir a conexão.</summary>
    private void Act(BrowserTarget target)
    {
        var failures = RegisterHost();
        BrowserLink.ClearRequest(target.Client);
        working.Remove(target);
        current = null;
        Result.Text = "";
        var status = Inspect(target);
        switch (status.State)
        {
            case ExtensionState.Missing or ExtensionState.Temporary:
                current = target;
                BrowserSetup.Open(target);
                ShowInstallSteps(target);
                break;
            case ExtensionState.PrivateBlocked:
                ShowPrivateHelp(target);
                break;
            case ExtensionState.DeveloperModeOff:
                BrowserSetup.Open(target, BrowserSetup.Guide.DeveloperMode);
                ShowSteps(string.Format(Ui.T("Ligue o Modo do desenvolvedor no {0}."), target.Name),
                    Ui.T("O navegador desativa extensões carregadas por pasta quando esse modo está desligado. A página que abriu mostra onde ligar."));
                break;
            case ExtensionState.Disabled:
                BrowserSetup.Open(target, BrowserSetup.Guide.Enable);
                ShowSteps(string.Format(Ui.T("Reative a extensão no {0}."), target.Name),
                    Ui.T("Ela está instalada, mas desligada. A página que abriu mostra onde ligar."));
                break;
            case ExtensionState.OtherFolder:
                BrowserSetup.Open(target, BrowserSetup.Guide.Replace);
                ShowSteps(string.Format(Ui.T("Troque a extensão antiga no {0}."), target.Name),
                    Ui.T("A página que abriu mostra os passos: remover a cópia antiga e carregar a pasta do RBDM, que se atualiza sozinha a cada versão. Só é preciso fazer uma vez."));
                break;
            case ExtensionState.Outdated when target.Family == "firefox":
                BrowserSetup.Open(target);
                ShowSteps(Ui.T("Confirme a atualização no Firefox."),
                    Ui.T("Na janela do Firefox, clique em Adicionar (ou Atualizar). A versão nova substitui a anterior e mantém as permissões."));
                break;
            default:
                Steps.Visibility = Visibility.Collapsed;
                if (status.Controllable && target.Family == "chromium")
                {
                    working[target] = new(false, DateTimeOffset.Now);
                    BrowserSetup.OpenControl(target, status.Profiles);
                }
                else Result.Text = string.Format(Ui.T("{0}: extensão em dia. A conexão com o RBDM foi refeita."), target.Name);
                break;
        }
        ShowFailures(failures);
        Refresh();
    }

    /// <summary>Remove a extensão. Quando ela responde, sai sozinha; senão, mostra onde remover no navegador.</summary>
    private void Remove(BrowserTarget target)
    {
        var status = Inspect(target);
        if (!status.Installed) return;
        if (current == target) current = null;
        Result.Text = "";
        if (target.Family == "firefox")
        {
            BrowserSetup.OpenFirefoxAddons(target);
            ShowSteps(Ui.T("Remova a extensão no Firefox."),
                Ui.T("Na página de extensões que abriu (ou cole about:addons na barra), abra o menu ⋯ do RB Download Manager e clique em Remover."));
        }
        else if (status.Controllable)
        {
            // A extensão recolhe o pedido pela ponte, então ela precisa estar registrada.
            RegisterHost();
            BrowserLink.RequestRemoval(target.Client);
            working[target] = new(true, DateTimeOffset.Now);
            Steps.Visibility = Visibility.Collapsed;
            BrowserSetup.OpenControl(target, status.Profiles);
        }
        else ShowRemoveGuide(target);
        Refresh();
    }

    private void ShowRemoveGuide(BrowserTarget target)
    {
        BrowserSetup.Open(target, BrowserSetup.Guide.Remove);
        ShowSteps(string.Format(Ui.T("Remova a extensão no {0}."), target.Name),
            Ui.T("Ela não responde ao RBDM, então a remoção é feita no navegador. A página que abriu mostra os passos."));
    }

    private void ShowSteps(string title, string text)
    {
        StepsTitle.Text = title;
        StepsText.Text = text;
        Steps.Visibility = Visibility.Visible;
    }

    private void ShowFailures(IReadOnlyList<string> failures)
    {
        if (failures.Count > 0)
            Result.Text = Ui.T("Parte da extensão está em uso e será atualizada sozinha em instantes. Se continuar, feche o navegador e clique em Atualizar.");
    }

    private void Refresh()
    {
        var bridge = BridgeRegistered();
        var states = rows.ToDictionary(r => r.Target, r => Inspect(r.Target));
        foreach (var (target, work) in working.ToArray()) Follow(target, work, states[target]);
        foreach (var row in rows)
        {
            var target = row.Target;
            var status = states[target];
            var busy = working.TryGetValue(target, out var work);
            row.Status.Text = busy ? Ui.T(work!.Removing ? "Removendo…" : "Aguardando resposta da extensão…") : status.State switch
            {
                ExtensionState.Missing => target == current ? Ui.T("Aguardando você carregar a extensão…") : Ui.T("Extensão não instalada."),
                ExtensionState.Temporary => Ui.T("Extensão temporária: sai ao fechar o Firefox. Clique em Instalar para deixá-la permanente."),
                ExtensionState.PrivateBlocked => Ui.T("Instalada, mas bloqueada: o Firefox está em Nunca memorizar histórico. Clique em Liberar."),
                ExtensionState.DeveloperModeOff => Ui.T("Desativada pelo navegador: o Modo do desenvolvedor está desligado."),
                ExtensionState.Disabled => Ui.T("Instalada, mas desligada no navegador."),
                ExtensionState.OtherFolder when status.Store => Ui.T("Instalada pela loja, que não recebe mais versões. Clique em Atualizar para trocar."),
                ExtensionState.OtherFolder => Ui.T("Carregada de uma pasta antiga, que não recebe atualizações. Clique em Atualizar."),
                ExtensionState.Outdated when target.Family == "firefox" =>
                    string.Format(Ui.T("Versão {0}. O Firefox instala a nova sozinho em até um dia. Para antecipar, clique em Atualizar."), status.Version),
                ExtensionState.Outdated => string.Format(Ui.T("Versão {0}. A nova entra sozinha em até um minuto com o navegador aberto."), status.Version),
                ExtensionState.Unconfirmed => Ui.T("Instalada, mas ainda não falou com o RBDM. Clique em Atualizar."),
                _ when !bridge => Ui.T("Extensão instalada. Clique em Reconectar."),
                _ => status.Version is { } version ? string.Format(Ui.T("Versão {0} conectada ao RBDM."), version) : Ui.T("Extensão instalada e conectada ao RBDM.")
            };
            row.Status.Paint(TextBlock.ForegroundProperty, !busy && status.State == ExtensionState.Ready && bridge ? "Ok" : "Muted");
            row.Action.Content = Ui.T(status.State switch
            {
                ExtensionState.Missing or ExtensionState.Temporary => "Instalar",
                ExtensionState.PrivateBlocked => "Liberar",
                ExtensionState.DeveloperModeOff or ExtensionState.Disabled => "Reativar",
                ExtensionState.Ready => bridge ? "Verificar" : "Reconectar",
                _ => "Atualizar"
            });
            row.Action.IsEnabled = row.Remove.IsEnabled = !busy;
            ShowPrivate(row, busy || status.State != ExtensionState.Ready ? null : status.Private);
            row.Remove.Visibility = status.Installed ? Visibility.Visible : Visibility.Collapsed;
        }
        RemoveButton.IsEnabled = working.Count == 0 && (bridge || states.Values.Any(s => s.Installed));
        allReady = rows.Count > 0 && bridge && states.Values.All(s => s.State == ExtensionState.Ready);
        InstallAllButton.Content = Ui.T(allReady ? "Tudo pronto" : "Instalar em todos");
        InstallAllButton.IsEnabled = rows.Count > 0 && working.Count == 0;

        if (unregisterAtEnd && working.Count == 0)
        {
            unregisterAtEnd = false;
            Unregister();
            var left = rows.Where(r => states[r.Target].Installed).Select(r => r.Target.Name).ToArray();
            Result.Text = left.Length == 0 ? Ui.T("Integração removida de todos os navegadores.")
                : string.Format(Ui.T("O RBDM se desconectou dos navegadores. Falta remover a extensão em: {0}."), string.Join(", ", left));
        }
        else if (current != null && states[current].Installed)
        {
            Result.Text = string.Format(Ui.T("{0}: extensão instalada."), current.Name);
            Steps.Visibility = Visibility.Collapsed;
            current = null;
            Next();
        }
    }

    /// <summary>Acompanha a ação até o navegador confirmar ou o prazo acabar. Nunca termina em silêncio.</summary>
    private void Follow(BrowserTarget target, Work work, ExtensionStatus status)
    {
        if (work.Removing && !status.Installed)
        {
            working.Remove(target);
            BrowserLink.ClearRequest(target.Client);
            Result.Text = string.Format(Ui.T("{0}: extensão removida."), target.Name);
        }
        else if (!work.Removing && status.State == ExtensionState.Ready && BrowserLink.Contact(target.Client)?.At > work.Started)
        {
            working.Remove(target);
            Result.Text = string.Format(Ui.T("{0}: a extensão respondeu e está na versão {1}."), target.Name, status.Version);
            Next();
        }
        else if (DateTimeOffset.Now - work.Started > Patience || status.State is ExtensionState.DeveloperModeOff or ExtensionState.Disabled)
        {
            working.Remove(target);
            BrowserLink.ClearRequest(target.Client);
            if (work.Removing) ShowRemoveGuide(target);
            else
            {
                Result.Text = string.Format(Ui.T("{0}: a extensão não respondeu."), target.Name);
                // Desativada ou presa: conduz a correção. Carregar a mesma pasta de novo substitui a cópia sem removê-la.
                var developer = status.State is ExtensionState.DeveloperModeOff or ExtensionState.Disabled;
                BrowserSetup.Open(target, developer ? BrowserSetup.Guide.DeveloperMode : BrowserSetup.Guide.Install);
                ShowSteps(string.Format(Ui.T("Siga os passos que abriram no {0}."), target.Name), developer
                    ? Ui.T("O navegador desativa extensões carregadas por pasta quando esse modo está desligado. A página que abriu mostra onde ligar.")
                    : Ui.T("Carregue a pasta do RBDM de novo: ela substitui a cópia que parou de responder."));
            }
        }
    }

    private void InstallAll(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (allReady) { Close(); return; }
        unregisterAtEnd = false;
        pending.Clear();
        foreach (var row in rows.Where(r => Inspect(r.Target).State != ExtensionState.Ready)) pending.Enqueue(row.Target);
        if (pending.Count == 0)
        {
            var failures = RegisterHost();
            Result.Text = Ui.T("A extensão já está instalada em todos os navegadores. A conexão foi atualizada.");
            ShowFailures(failures);
            Refresh();
            return;
        }
        Next();
    });

    /// <summary>Um navegador por vez; os que ficaram prontos nesse meio-tempo são pulados.</summary>
    private void Next()
    {
        while (pending.TryDequeue(out var target))
        {
            if (Inspect(target).State == ExtensionState.Ready) continue;
            Act(target);
            return;
        }
    }

    private void RemoveAll(object sender, RoutedEventArgs e) => Run(() =>
    {
        pending.Clear();
        current = null;
        Steps.Visibility = Visibility.Collapsed;
        // Só as que respondem saem sozinhas; as outras são listadas no fim, sem abrir várias páginas de uma vez.
        foreach (var target in rows.Select(r => r.Target).Where(t => t.Family == "chromium" && Inspect(t).Controllable)) Remove(target);
        unregisterAtEnd = true;
        Refresh();
    });

    private void ShowPrivate(Row row, bool? allowed)
    {
        row.Private.Visibility = allowed is null ? Visibility.Collapsed : Visibility.Visible;
        if (allowed is null || Equals(row.Private.Tag, allowed)) return;
        if (Equals(row.Private.Tag, false) && allowed == true)
        {
            Steps.Visibility = Visibility.Collapsed;
            Result.Text = string.Format(Ui.T("{0}: liberado em janelas anônimas. Abra uma janela nova para usar."), row.Target.Name);
        }
        row.Private.Tag = allowed;
        row.Private.Inlines.Clear();
        row.Private.Inlines.Add(new Run(Ui.T(row.Target.PrivateWindows) + ": " + Ui.T(allowed == true ? "liberado." : "bloqueado pelo navegador.") + " "));
        if (allowed == false) row.Private.Inlines.Add(row.Allow);
    }

    /// <summary>
    /// Só a pessoa pode liberar a extensão em janelas anônimas. No Chromium, a própria extensão abre a página com a opção.
    /// </summary>
    private void AllowPrivate(BrowserTarget target)
    {
        pending.Clear();
        current = null;
        Result.Text = "";
        if (target.Family == "firefox")
        {
            BrowserSetup.OpenFirefoxAddons(target);
            ShowSteps(Ui.T("Libere a extensão nas janelas privativas do Firefox."),
                Ui.T("Na página de extensões que abriu (ou cole about:addons na barra), clique em RB Download Manager e, em Executar em janelas privativas, escolha Permitir."));
            return;
        }
        RegisterHost();
        BrowserLink.RequestPrivate(target.Client);
        BrowserSetup.OpenControl(target, Inspect(target).Profiles);
        ShowSteps(string.Format(Ui.T("Falta uma opção no {0}."), target.Name),
            string.Format(Ui.T("Na página que abriu, ligue {0}. O navegador só aceita que você mesmo faça isso, uma única vez."), Ui.T(target.PrivateOption)));
    }

    private void ShowPrivateHelp(BrowserTarget target)
    {
        BrowserSetup.OpenFirefoxAddons(target);
        ShowSteps(Ui.T("Libere a extensão nas janelas privativas do Firefox."),
            Ui.T("Seu Firefox está em Nunca memorizar histórico, então toda janela é privativa. Na página de extensões que abriu (ou cole about:addons na barra), clique em RB Download Manager e, em Executar em janelas privativas, escolha Permitir. Depois recarregue o YouTube."));
    }

    private void ShowInstallSteps(BrowserTarget target)
    {
        if (target.Family == "firefox" && BrowserSetup.HasSignedFirefox)
            ShowSteps(Ui.T("Confirme no Firefox."), BrowserSetup.FirefoxAlwaysPrivate(target)
                ? Ui.T("Na janela do Firefox, marque Permitir que esta extensão seja executada em janelas privativas e clique em Adicionar. Seu Firefox usa só janelas privativas, então sem essa opção a extensão não funciona.")
                : Ui.T("Clique em Adicionar na janela do Firefox. A extensão fica instalada de vez e se atualiza sozinha."));
        else
            ShowSteps(string.Format(Ui.T("Siga os passos que abriram no {0}."), target.Name),
                Ui.T("O endereço da página de extensões já está copiado: cole na barra de endereço. A página tem botões para copiar o caminho. Quando a extensão for carregada, o RBDM passa para o próximo navegador."));
    }

    /// <summary>
    /// Na cópia instalada, refaz a ponte que ficou apontando para outra pasta (ex.: uma cópia portátil antiga).
    /// Sem registro, a integração foi removida pelo usuário e continua assim.
    /// </summary>
    internal static void RepairBridge()
    {
        if (!AppUpdates.IsInstalled(BrowserSetup.PackageRoot) || BridgeRegistered()) return;
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\{ChromiumVendors[0]}\NativeMessagingHosts\{Host}");
        if (key is not null) RegisterHost();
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
    internal static IReadOnlyList<string> RegisterHost()
    {
        var bridge = Path.Combine(AppContext.BaseDirectory, "Rbdm.Bridge.exe");
        if (!File.Exists(bridge))
            throw new IOException(Ui.T("Abra o RBDM instalado ou o RBDM.exe do pacote para instalar a integração."));
        // Um arquivo da extensão em uso (o Firefox prende o XPI que instalou) não impede registrar a ponte.
        var failures = BrowserSetup.SyncExtensions();
        Directory.CreateDirectory(IntegrationFolder);
        var chromiumPath = Path.Combine(IntegrationFolder, "chromium.json");
        var firefoxPath = Path.Combine(IntegrationFolder, "firefox.json");
        File.WriteAllText(chromiumPath, JsonSerializer.Serialize(new
        {
            name = Host, description = "RB Download Manager", path = bridge, type = "stdio",
            allowed_origins = BrowserSetup.AllowedOrigins()
        }));
        File.WriteAllText(firefoxPath, JsonSerializer.Serialize(new
        {
            name = Host, description = "RB Download Manager", path = bridge, type = "stdio",
            allowed_extensions = new[] { BrowserSetup.GeckoId() }
        }));
        foreach (var vendor in ChromiumVendors)
            SetRegistration(vendor, chromiumPath);
        SetRegistration(GeckoVendor, firefoxPath);
        return failures;
    }

    private static void Unregister()
    {
        foreach (var vendor in ChromiumVendors.Append(GeckoVendor))
        {
            using var parent = Registry.CurrentUser.OpenSubKey($@"Software\{vendor}\NativeMessagingHosts", writable: true);
            using var registered = parent?.OpenSubKey(Host);
            var config = Path.Combine(IntegrationFolder, vendor == GeckoVendor ? "firefox.json" : "chromium.json");
            if (registered?.GetValue("") as string == config)
            {
                registered.Dispose();
                parent!.DeleteSubKey(Host, throwOnMissingSubKey: false);
            }
        }
    }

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
