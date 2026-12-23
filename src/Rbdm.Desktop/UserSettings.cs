using System.IO;
using System.Text.Json;
using Rbdm.Core;

namespace Rbdm.Desktop;

internal sealed record UserSettings(string Language = "pt-BR", string Folder = "", int Concurrent = 3,
    int Connections = 16, bool Categorize = true, bool Notify = false, bool Schedule = false,
    int StartHour = 0, int EndHour = 8, bool RememberWindow = true,
    double SeedRatio = 1, int UploadLimit = 2, string Theme = Rbdm.Desktop.Theme.System)
{
    private static string path = "";
    public static UserSettings Current { get; private set; } = new();
    internal static string StateFolder => Path.GetDirectoryName(path) ?? "";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool AllowStart => !Schedule || DownloadQueue.InSchedule(DateTime.Now.Hour, StartHour, EndHour);

    /// <summary>Primeira abertura: o idioma escolhido no instalador ou, sem ele, o do Windows. Fora de português e espanhol, inglês.</summary>
    internal static string FirstLanguage(string? installer, string windows) => installer is "pt-BR" or "en" or "es" ? installer :
        windows switch { "pt" => "pt-BR", "es" => "es", _ => "en" };

    public static UserSettings Defaults()
    {
        string? chosen = null;
        try { chosen = File.ReadAllText(Path.Combine(StateFolder, "idioma.txt")).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(FirstLanguage(chosen, System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName));
    }

    public static void Load(string directory)
    {
        path = Path.Combine(directory, "settings.json");
        Current = Defaults();
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)) is { } options)
            {
                options.Validate();
                Current = options;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
        { }
        Ui.Language(Current.Language);
        Rbdm.Desktop.Theme.Apply(Current.Theme);
    }

    private void Validate()
    {
        if (Concurrent is < 1 or > 8 || Connections is < 1 or > DownloadRequest.MaxConnections ||
            StartHour is < 0 or > 23 || EndHour is < 0 or > 23 || Language is not ("pt-BR" or "en" or "es") ||
            SeedRatio is not (-1 or 0 or 1 or 2) || Theme is not (Rbdm.Desktop.Theme.System or Rbdm.Desktop.Theme.Light or Rbdm.Desktop.Theme.Dark) || UploadLimit is < 0 or > 1000)
            throw new ArgumentException(Ui.T("Confira as configurações."));
        if (Schedule && StartHour == EndHour)
            throw new ArgumentException(Ui.T("Escolha horários diferentes."));
        if (Folder == null || Folder.Length > 0 && !Path.IsPathFullyQualified(Folder))
            throw new ArgumentException(Ui.T("Escolha uma pasta válida."));
    }

    public void Save()
    {
        Validate();
        if (Folder.Length > 0)
        {
            if (Categorize) DownloadFolders.Prepare(Folder);
            else Directory.CreateDirectory(Folder);
        }
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
        Current = this;
        Ui.Language(Language);
        Rbdm.Desktop.Theme.Apply(Theme);
    }
}
