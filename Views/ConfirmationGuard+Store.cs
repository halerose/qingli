using PurgeWin.Services;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

internal sealed partial class ConfirmationGuard
{
    internal ConfirmationGuard(PurgeStore store, Func<bool> matches)
        : this(() => store.CaptureConfirmationSnapshot(), matches)
    {
    }
}
