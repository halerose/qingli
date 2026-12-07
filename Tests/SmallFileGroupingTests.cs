using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

internal static class SmallFileGroupingTests
{
    public static void Run(Action<string, bool> check)
    {
        EverythingElseFolder Entry(string name, long bytes, bool directory = false) =>
            new(name, name, @"C:\parent\" + name, "", "", EverythingElseBucket.YourFiles, bytes)
            { IsDirectory = directory };
        var a = Entry("a", 400_000);
        var b = Entry("b", 600_000);
        var exact = Entry("exact", 1_000_000);
        var zero = Entry("zero", 0);
        var child = Entry("child", 200_000, true);
        var raw = new[] { a, b, exact, zero, child };
        var grouped = SmallFileGrouping.Apply(raw, true, 1_000_000);
        var group = grouped.Single(i => i.IsSmallFileGroup);
        check("Small files use raw bytes and exact threshold stays separate", group.Bytes == 1_000_000
            && group.SmallFileMembers!.Count == 3 && grouped.Contains(exact) && grouped.Contains(child)
            && group.SizeText == "1 MB");
        check("Grouping neither double counts nor loses zero-byte files", grouped.Sum(i => i.Bytes) == raw.Sum(i => i.Bytes)
            && group.SmallFileMembers!.Contains(zero) && !grouped.Contains(a));
        Loc.SetLanguage("zh");
        check("Chinese group label includes the file count", group.DisplayName == "其他文件（3）");
        Loc.SetLanguage("fr");
        check("French group label includes the file count", group.DisplayName == "Autres fichiers (3)");
        Loc.SetLanguage("en");
        check("English group label includes the file count", group.DisplayName == "Other files (3)");
        check("Only matching input files contribute after filtering",
            SmallFileGrouping.Apply(raw.Where(i => i.Name is "a" or "exact").ToArray(), true, 1_000_000)
                .Single(i => i.IsSmallFileGroup).SmallFileMembers!.SequenceEqual(new[] { a }));
        check("Disabled and all-drives layouts preserve original entries",
            SmallFileGrouping.Apply(raw, true, 0).SequenceEqual(raw)
            && SmallFileGrouping.Apply(raw, false, 1_000_000).SequenceEqual(raw));
        check("Changing the threshold immediately regroups the same data",
            SmallFileGrouping.Apply(raw, true, 500_000).Single(i => i.IsSmallFileGroup).SmallFileMembers!.Count == 2);
        var many = Enumerable.Range(0, 300).Select(i => Entry("small" + i, 1)).Concat(new[] { exact }).ToArray();
        var manyGrouped = SmallFileGrouping.Apply(many, true, 1_000_000);
        check("Grouping occurs before map item limit", manyGrouped.Count == 2
            && manyGrouped.Single(i => i.IsSmallFileGroup).SmallFileMembers!.Count == 300);
        check("Empty and zero-only results remain accessible", SmallFileGrouping.Apply([], true, 1_000_000).Count == 0
            && SmallFileGrouping.Apply([zero], true, 1_000_000).Single().SmallFileMembers!.Single() == zero);
    }
}
