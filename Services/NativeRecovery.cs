using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

// Native common controls remain available without loading WinUI or XAML.
internal static class NativeRecovery
{
    private const string LatestUrl = "https://github.com/halerose/qingli/releases/latest";
    private const uint MbIconInformation = 0x40;

    internal static void ShowAlreadyRunning()
    {
        LoadLanguage();
        Message(Loc.T("Fermez Purge avant de lancer la réparation.", "Close Purge before opening recovery."));
    }

    internal static void Show(StartupRecovery recovery)
    {
        LoadLanguage();
        int choice = Choose();
        try
        {
            switch (choice)
            {
                case 101:
                    recovery.ResetSettings(DateTimeOffset.Now);
                    recovery.Clear();
                    var restart = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true };
                    restart.ArgumentList.Add("--safe-mode");
                    using (Process.Start(restart)) { }
                    break;
                case 102:
                    var cache = new UpdateRollbackCache(Path.Combine(StartupRecovery.DefaultDataFolder, "Updates"));
                    var assembly = typeof(NativeRecovery).Assembly;
                    string coreVersion = UpdateVersion.FormatAssemblyVersion(assembly.GetName().Version);
                    string informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                        ?.InformationalVersion ?? coreVersion;
                    bool betaBuild = ReleaseChannel.IsBetaChannel(informationalVersion, coreVersion);
                    string version = betaBuild ? informationalVersion : coreVersion;
                    string architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
                    if (!cache.TryLaunchRollback(version,
                        betaBuild ? UpdateChannel.Beta : UpdateChannel.Stable, architecture,
                        installer => UpdateInstaller.Start(installer, AppContext.BaseDirectory, Environment.ProcessId)))
                    {
                        if (MessageBox(IntPtr.Zero,
                            Loc.T("Aucune version précédente vérifiée n'est disponible. Ouvrir la page de téléchargement ?",
                                "No verified previous installer is available. Open the download page?"),
                            "Purge", 0x04 | MbIconInformation) == 6) OpenDownloadPage();
                        return;
                    }
                    break;
                case 103:
                    OpenDownloadPage();
                    break;
            }
        }
        catch
        {
            Message(Loc.T("La réparation n'a pas pu être lancée. Vos fichiers et votre historique sont conservés.",
                "Recovery could not be started. Your files and cleanup history are preserved."));
        }
    }

    private static void LoadLanguage()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(StartupRecovery.DefaultDataFolder, "settings.json")));
            if (doc.RootElement.TryGetProperty("Language", out var language)) Loc.SetLanguage(language.GetString());
        }
        catch { }
    }

    private static void OpenDownloadPage() => Process.Start(new ProcessStartInfo(LatestUrl) { UseShellExecute = true });

    private static void Message(string text) => MessageBox(IntPtr.Zero, text, "Purge", MbIconInformation);

    private static int Choose()
    {
        string[] labels =
        [
            Loc.T("Réinitialiser les paramètres et démarrer en mode sans échec", "Reset settings and start in safe mode"),
            Loc.T("Réinstaller la version précédente fonctionnelle", "Reinstall the previous working version"),
            Loc.T("Ouvrir la page de téléchargement de la dernière version stable", "Open the latest stable download page")
        ];
        string text = Loc.T("Choisissez une solution. La réinitialisation sauvegarde les paramètres et conserve l'historique de nettoyage.",
            "Choose a recovery option. Resetting backs up settings and keeps cleanup history.");
        IntPtr buttons = IntPtr.Zero;
        IntPtr[] strings = new IntPtr[labels.Length];
        try
        {
            int size = Marshal.SizeOf<TaskDialogButton>();
            buttons = Marshal.AllocHGlobal(size * labels.Length);
            for (int i = 0; i < labels.Length; i++)
            {
                strings[i] = Marshal.StringToHGlobalUni(labels[i]);
                Marshal.StructureToPtr(new TaskDialogButton { Id = 101 + i, Text = strings[i] }, buttons + i * size, false);
            }
            var config = new TaskDialogConfig
            {
                Size = (uint)Marshal.SizeOf<TaskDialogConfig>(), Flags = 0x08 | 0x10,
                CommonButtons = 0x08, Title = "Purge", Instruction = Loc.T("Réparer Purge", "Repair Purge"),
                Content = text, ButtonCount = (uint)labels.Length, Buttons = buttons, DefaultButton = 101
            };
            if (TaskDialogIndirect(ref config, out int button, out _, out _) == 0) return button;
        }
        catch { }
        finally
        {
            foreach (var pointer in strings) if (pointer != IntPtr.Zero) Marshal.FreeHGlobal(pointer);
            if (buttons != IntPtr.Zero) Marshal.FreeHGlobal(buttons);
        }
        // Fallback if common controls cannot be loaded: two standard native dialogs.
        int first = MessageBox(IntPtr.Zero, text + "\n\n" + Loc.T(
            "Réinitialiser les paramètres et démarrer en mode sans échec ? Choisissez Non pour les autres options.",
            "Reset settings and start in safe mode? Choose No to see the other recovery options."), "Purge", 0x03 | MbIconInformation);
        if (first == 6) return 101;
        if (first != 7) return 0;
        int second = MessageBox(IntPtr.Zero, Loc.T(
            "Réinstaller la version précédente fonctionnelle ? Choisissez Non pour ouvrir la page de téléchargement.",
            "Reinstall the previous working version? Choose No to open the latest stable download page."), "Purge", 0x03 | MbIconInformation);
        return second == 6 ? 102 : second == 7 ? 103 : 0;
    }

    // The Windows SDK declares both task dialog structures with one-byte packing.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogButton { internal int Id; internal IntPtr Text; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct TaskDialogConfig
    {
        internal uint Size; internal IntPtr Parent; internal IntPtr Instance; internal uint Flags; internal uint CommonButtons;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Title;
        internal IntPtr MainIcon;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Instruction;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Content;
        internal uint ButtonCount; internal IntPtr Buttons; internal int DefaultButton;
        internal uint RadioButtonCount; internal IntPtr RadioButtons; internal int DefaultRadioButton;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? VerificationText;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? ExpandedInformation;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? ExpandedControlText;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? CollapsedControlText;
        internal IntPtr FooterIcon;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Footer;
        internal IntPtr Callback; internal IntPtr CallbackData; internal uint Width;
    }

    [DllImport("comctl32.dll", CharSet = CharSet.Unicode)]
    private static extern int TaskDialogIndirect(ref TaskDialogConfig config, out int button, out int radioButton, out int verificationChecked);
    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
