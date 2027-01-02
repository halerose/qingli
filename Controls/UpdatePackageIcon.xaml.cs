using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PurgeWin.Controls;

public sealed partial class UpdatePackageIcon : UserControl
{
    private bool _isWarning;

    public UpdatePackageIcon() => InitializeComponent();

    public bool IsWarning
    {
        get => _isWarning;
        set
        {
            if (_isWarning == value) return;
            _isWarning = value;
            PackageView.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            WarningView.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
