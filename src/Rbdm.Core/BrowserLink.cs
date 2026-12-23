using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rbdm.Core;

/// <summary>Último contato da extensão com a ponte: a prova de que ela está ativa e a versão que está rodando.</summary>
public sealed record ExtensionContact(string Id, string Version, DateTimeOffset At, bool Left = false);

/// <summary>Registro da extensão num perfil do Chromium. Private: liberada em janelas anônimas (null quando não se sabe).</summary>
public sealed record ExtensionEntry(string? Folder, bool Disabled, bool DeveloperModeOff, bool? Private = null);

/// <summary>
/// Conversa entre o aplicativo e a extensão, por arquivos da conta: a ponte grava quem se apresentou, e o
/// aplicativo deixa um pedido (remover ou abrir a liberação de janelas anônimas) que a página de controle da extensão recolhe.
/// </summary>
public static class BrowserLink
{
    public static readonly string[] Clients = ["chrome", "edge", "brave", "opera", "firefox"];
    private static readonly TimeSpan OrderLife = TimeSpan.FromSeconds(60);

    public static string Folder { get; set; } = Path.Combine(
        Environment.GetEnvironmentVariable("RBDM_DATA_DIR") is { } data && Path.IsPathFullyQualified(data) ? data :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RBDM"), "integration");

    private static string PathOf(string kind, string client) => Clients.Contains(client)
        ? Path.Combine(Folder, $"{kind}-{client}.json") : throw new ArgumentException("Navegador desconhecido.");

    /// <summary>ID da extensão que chamou a ponte, informado pelo próprio navegador na linha de comando.</summary>
    public static string? CallerId(string[] args) => args
        .Select(a => Regex.Match(a, @"\Achrome-extension://([a-p]{32})/\z") is { Success: true } m ? m.Groups[1].Value :
            a == "rbdm@rbdownloadmanager.local" ? a : null).FirstOrDefault(id => id is not null);

    public static void Record(string client, string id, string version, bool left = false)
    {
        if (!Version.TryParse(version, out _)) throw new ArgumentException("Versão inválida.");
        Write(PathOf("contato", client), new ExtensionContact(id, version, DateTimeOffset.Now, left));
    }

    public static ExtensionContact? Contact(string client) => Read<ExtensionContact>(PathOf("contato", client));

    private sealed record Order(string Action, DateTimeOffset At);

    public static void RequestRemoval(string client) => Write(PathOf("pedido", client), new Order("remove", DateTimeOffset.Now));

    /// <summary>Pede à extensão que abra a página do navegador com a opção de janelas anônimas.</summary>
    public static void RequestPrivate(string client) => Write(PathOf("pedido", client), new Order("private", DateTimeOffset.Now));

    public static void ClearRequest(string client)
    {
        try { File.Delete(PathOf("pedido", client)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Pedido pendente. Vale por um minuto, para nunca atingir uma extensão reinstalada depois.</summary>
    public static string? Pending(string client) => Read<Order>(PathOf("pedido", client)) is { } order &&
        DateTimeOffset.Now - order.At is var age && age >= TimeSpan.Zero && age < OrderLife ? order.Action : null;

    /// <summary>
    /// Lê o registro de um perfil. Depois de remover a extensão, o Chromium deixa um registro vazio com o mesmo
    /// ID: só conta como instalada a que tem pasta ou origem.
    /// </summary>
    public static ExtensionEntry? ReadEntry(JsonElement preferences, string id)
    {
        if (preferences.ValueKind != JsonValueKind.Object ||
            !preferences.TryGetProperty("extensions", out var extensions) || extensions.ValueKind != JsonValueKind.Object ||
            !extensions.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object ||
            !settings.TryGetProperty(id, out var entry) || entry.ValueKind != JsonValueKind.Object)
            return null;
        var folder = entry.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String ? path.GetString() : null;
        if (string.IsNullOrEmpty(folder) && !entry.TryGetProperty("location", out _)) return null;
        // Lista nas versões atuais; máscara de bits nas antigas.
        const long developerMode = 1 << 24;
        long[] reasons = [];
        if (entry.TryGetProperty("disable_reasons", out var value))
            reasons = value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number).Select(v => v.GetInt64()).ToArray()
                : value.ValueKind == JsonValueKind.Number && value.GetInt64() != 0 ? [value.GetInt64()] : [];
        var off = reasons.Any(r => (r & developerMode) != 0);
        return new(folder, reasons.Length > 0, off, entry.TryGetProperty("incognito", out var allowed) && allowed.ValueKind == JsonValueKind.True);
    }

    /// <summary>
    /// O perfil é gravado com atraso: um contato (ou uma despedida) mais recente que ele vale mais.
    /// </summary>
    public static bool IsPresent(bool inProfile, DateTimeOffset profileSaved, ExtensionContact? contact) =>
        contact is null || contact.At <= profileSaved ? inProfile : !contact.Left;

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Folder);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
