using PurgeWin.Utilities;

namespace PurgeWin.Models;

public enum LargeFileCategory
{
    All,
    Video,
    Audio,
    Image,
    Archive,
    Document,
    DiskImage,
    VirtualMachine,
    AiModel,
    Duplicate,
    OneDrive,
    Other,
}

public static class LargeFileCategoryText
{
    public static string Display(LargeFileCategory category) => category switch
    {
        LargeFileCategory.All => Loc.T("Tout", "All"),
        LargeFileCategory.Video => Loc.T("Vidéos et enregistrements", "Videos & recordings"),
        LargeFileCategory.Audio => Loc.T("Musique et enregistrements", "Music & recordings"),
        LargeFileCategory.Image => Loc.T("Photos et images", "Photos & images"),
        LargeFileCategory.Archive => Loc.T("Archives", "Archives"),
        LargeFileCategory.Document => Loc.T("Documents et PDF", "Documents & PDFs"),
        LargeFileCategory.DiskImage => Loc.T("Images système d'installation", "System install images"),
        LargeFileCategory.VirtualMachine => Loc.T("Disques de machine virtuelle", "Virtual machine disks"),
        LargeFileCategory.AiModel => Loc.T("Fichiers de modèles IA", "AI model files"),
        LargeFileCategory.Duplicate => Loc.T("Doublons", "Duplicates"),
        LargeFileCategory.OneDrive => Loc.T("Fichiers locaux OneDrive", "OneDrive local files"),
        _ => Loc.T("Autres fichiers volumineux", "Other large files"),
    };
}
