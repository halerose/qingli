using PurgeWin.Services;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

internal sealed partial class ConfirmationGuard
{
    internal ConfirmationGuard(PurgeStore store, Func<bool> matches)
        : this(() => store.CaptureConfirmationSnapshot(), matches)
    {
    }

    internal ConfirmationGuard(PurgeStore store, Func<bool> matches, IEnumerable<string>? targetPaths,
        IEnumerable<CleanCategory> categories, bool trackSelection = true)
        : this(() => store.CaptureAdmissionSnapshot(targetPaths, null, categories, null, trackSelection),
            matches, trackCollectionChanges: false)
    {
    }

    internal ConfirmationGuard(PurgeStore store, Func<bool> matches, IEnumerable<VolumeIdentity>? volumes,
        IEnumerable<CleanCategory> categories, IEnumerable<string>? frozenValues, bool trackSelection = true)
        : this(() => store.CaptureAdmissionSnapshot(null, frozenValues, categories, volumes, trackSelection),
            matches, trackCollectionChanges: false)
    {
    }
}
