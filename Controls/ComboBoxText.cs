using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace PurgeWin.Controls;

internal static class ComboBoxText
{
    internal static void WatchClosed(ComboBox? combo, Action onClosed)
    {
        if (combo is null || onClosed is null) return;
        combo.DropDownClosed += (_, _) => onClosed();
        combo.RegisterPropertyChangedCallback(ComboBox.IsDropDownOpenProperty, (sender, _) =>
        {
            if (sender is ComboBox { IsDropDownOpen: false }) onClosed();
        });
    }

    internal static bool Set(ComboBox? owner, ComboBoxItem? item, string text)
    {
        if (owner?.IsDropDownOpen == true) return false;
        return Set(item, text);
    }

    internal static bool Set(ComboBoxItem? item, string text)
    {
        if (item is null || Equals(item.Content, text)) return false;
        item.Content = text;
        return true;
    }

    internal static void SetAutomationName(ComboBox? combo, string name)
    {
        if (combo is null || combo.IsDropDownOpen) return;
        if (!Equals(AutomationProperties.GetName(combo), name))
            AutomationProperties.SetName(combo, name);
    }
}
