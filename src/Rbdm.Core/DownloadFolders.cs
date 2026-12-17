namespace Rbdm.Core;

public static class DownloadFolders
{
    public static string Create(string downloads)
    {
        var root = Path.Combine(downloads, "RBDM Downloads");
        return Prepare(root);
    }

    public static string Prepare(string root)
    {
        foreach (var folder in new[] { "Documentos", "Videos", "Programas" })
            Directory.CreateDirectory(Path.Combine(root, folder));
        return root;
    }

    public static string ForFile(string root, string name)
    {
        var category = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".odt" or ".ods" or
            ".odp" or ".epub" or ".txt" or ".csv" or ".rtf" or ".md" or ".xml" => "Documentos",
            ".mp4" or ".mkv" or ".webm" or ".avi" or ".mov" or ".mpg" or ".mpeg" or ".wmv" or
            ".m4v" or ".flv" or ".ts" or ".3gp" => "Videos",
            _ => "Programas"
        };
        return Path.Combine(root, category);
    }
}
