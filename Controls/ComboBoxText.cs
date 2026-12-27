using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace PurgeWin.Controls;

internal static class ComboBoxText
{
    internal static bool Set(ComboBoxItem? item, string text)
    {
        if (item is null || Equals(item.Content, text)) return false;
        item.Content = text;
        return true;
    }

    internal static void SetAutomationName(ComboBox? combo, string name)
    {
        if (combo is null) return;
        if (!Equals(AutomationProperties.GetName(combo), name))
            AutomationProperties.SetName(combo, name);
    }
}
