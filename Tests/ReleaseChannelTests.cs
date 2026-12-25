using PurgeWin.Utilities;

internal static class ReleaseChannelTests
{
    public static void Run(Action<string, bool> check)
    {
        foreach (var (version, expected) in new (string?, bool)[]
        {
            ("2.1.2", false),
            ("2.1.2+970a25063fed", false),
            ("2.1.2+build-beta.1", false),
            ("2.2.0-beta.1", true),
            ("2.1.2-beta.3+82e525a", true),
            (null, false),
            ("", false),
            (" ", false),
            ("not-a-version", false),
            ("2.1.2-", false),
            ("2.1.2-beta..1", false),
            ("2.1.2-beta.01", false),
            ("2.1.2-beta+", false),
            ("2.1.2-beta+sha+extra", false),
            (" 2.1.2-beta.1", false)
        })
            check($"Prerelease detection for {version ?? "<null>"}", ReleaseChannel.IsPrereleaseVersion(version) == expected);
    }
}
