namespace Rbdm.Core;

public static class DownloadFolders
{
    public static readonly string[] Names = ["Documentos", "PDFs", "Musicas", "Videos", "Programas", "Torrents"];

    public static string Create(string downloads)
    {
        var root = Path.Combine(downloads, "RBDM Downloads");
        return Prepare(root);
    }

    public static string Prepare(string root)
    {
        foreach (var folder in Names)
            Directory.CreateDirectory(Path.Combine(root, folder));
        return root;
    }

    public static string ForTorrent(string root) => Path.Combine(root, "Torrents");

    public static string ForFile(string root, string name)
    {
        var category = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => "PDFs",
            ".mp3" or ".m4a" or ".aac" or ".flac" or ".wav" or ".ogg" or ".oga" or ".opus" or ".wma" or ".aiff" or ".aif" or ".alac" or ".mid" or ".midi" or ".amr" => "Musicas",
            ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".odt" or ".ods" or
            ".odp" or ".epub" or ".txt" or ".csv" or ".rtf" or ".md" or ".xml" => "Documentos",
            ".mp4" or ".mkv" or ".webm" or ".avi" or ".mov" or ".mpg" or ".mpeg" or ".wmv" or
            ".m4v" or ".flv" or ".ts" or ".3gp" => "Videos",
            ".torrent" => "Torrents",
            _ => "Programas"
        };
        return Path.Combine(root, category);
    }
}
