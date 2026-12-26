namespace PurgeWin.Models;

public static class DevTabSelection
{
    public static bool? SelectAllState(IEnumerable<(bool CanSelect, bool IsSelected)> visible)
    {
        var selectable = 0;
        var selected = 0;
        foreach (var (canSelect, isSelected) in visible)
        {
            if (!canSelect) continue;
            selectable++;
            if (isSelected) selected++;
        }
        return selectable == 0 || selected == 0 ? false : selected == selectable ? true : null;
    }

    public static bool ShouldSelect(bool canSelect, bool selectAll) => canSelect && selectAll;
}
