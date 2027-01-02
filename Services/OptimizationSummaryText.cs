using PurgeWin.Utilities;

namespace PurgeWin.Services;

public static class OptimizationSummaryText
{
    public static string Format(int enabled, int disabled, int unknown)
    {
        string enabledFr = $"{enabled} activée{(enabled > 1 ? "s" : "")}";
        string disabledFr = $"{disabled} désactivée{(disabled > 1 ? "s" : "")}";
        return unknown > 0
            ? Loc.T(
                $"{enabledFr} · {disabledFr} · {unknown} état inconnu",
                $"{enabled} enabled · {disabled} disabled · {unknown} unknown",
                $"{enabled} 项已启用 · {disabled} 项已禁用 · {unknown} 项状态未知")
            : Loc.T(
                $"{enabledFr} · {disabledFr}",
                $"{enabled} enabled · {disabled} disabled",
                $"{enabled} 项已启用 · {disabled} 项已禁用");
    }
}
