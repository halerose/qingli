namespace PurgeWin.Models;

public static class LargeFileDisplay
{
    public static string WithPath(string label, string? path) =>
        string.IsNullOrEmpty(path) ? label : $"{label} ({path})";

    public static string? LegacyFolderLabelEn(string labelFr) => labelFr switch
    {
        "Téléchargements" => "Downloads",
        "Bureau" => "Desktop",
        "Documents" => "Documents",
        "Vidéos" => "Videos",
        "Musique" => "Music",
        "Images" => "Pictures",
        "Modèle IA" => "AI model",
        _ => null,
    };

    public static string? LegacySpecialLabelEn(string? specialLabelFr) => specialLabelFr switch
    {
        "Store Ollama" => "Ollama store",
        "Modèle Hugging Face" => "Hugging Face model",
        "Modèle IA local" => "Local AI model",
        _ => null,
    };

    public static bool TrySplitLegacyFolderDisplay(string value, out string label, out string path)
    {
        var separator = value.IndexOf(" (", StringComparison.Ordinal);
        if (separator > 0 && value.EndsWith(')'))
        {
            var inner = value[(separator + 2)..^1];
            if (inner.Length > 0)
            {
                label = value[..separator];
                path = inner;
                return true;
            }
        }
        label = value;
        path = "";
        return false;
    }

    public static (string LabelFr, string? LabelEn, string? Path) RestoreFolderDisplay(
        string folderDisplay, string? folderDisplayEn, string? folderPath)
    {
        if (!string.IsNullOrEmpty(folderPath)) return (folderDisplay, folderDisplayEn, folderPath);
        if (!TrySplitLegacyFolderDisplay(folderDisplay, out var labelFr, out var path))
            return (folderDisplay, folderDisplayEn, null);
        var labelEn = folderDisplayEn is not null && TrySplitLegacyFolderDisplay(folderDisplayEn, out var english, out _)
            ? english
            : LegacyFolderLabelEn(labelFr) ?? folderDisplayEn;
        return (labelFr, labelEn, path);
    }
}
