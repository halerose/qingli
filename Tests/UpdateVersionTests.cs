using PurgeWin.Services;

internal static class UpdateVersionTests
{
    public static void Run(Action<string, bool> check)
    {
        bool Rejects(string value)
        {
            try { UpdateVersion.Parse(value); return false; }
            catch (UpdateException) { return true; }
        }

        check("Beta numbers sort numerically (beta.10 > beta.9)",
            UpdateVersion.Parse("2.2.0-beta.10+aaaaaaa").CompareTo(UpdateVersion.Parse("2.2.0-beta.9+bbbbbbb")) > 0);
        check("Core and prerelease ordering matches 2.2.0 > 2.2.0-beta.12 > 2.1.2",
            UpdateVersion.Parse("2.2.0").CompareTo(UpdateVersion.Parse("2.2.0-beta.12")) > 0
            && UpdateVersion.Parse("2.2.0-beta.12").CompareTo(UpdateVersion.Parse("2.1.2")) > 0);
        check("Commit metadata is ignored for ordering and ordering equality",
            UpdateVersion.Parse("2.2.0-beta.12+aaaaaaa").CompareTo(UpdateVersion.Parse("2.2.0-beta.12+bbbbbbb")) == 0
            && UpdateVersion.Parse("2.2.0-beta.12+aaaaaaa").CompareForOrdering(UpdateVersion.Parse("2.2.0-beta.12+bbbbbbb")) == 0
            && UpdateVersion.Parse("2.2.0-beta.12+aaaaaaa") == UpdateVersion.Parse("2.2.0-beta.12")
            && UpdateVersion.Parse("v1.0.3+build") == UpdateVersion.Parse("1.0.3.0"));
        check("Exact build identity includes commit metadata and revision",
            UpdateVersion.Parse("2.2.0-beta.12+aaaaaaa").EqualsExactBuild(UpdateVersion.Parse("2.2.0-beta.12+aaaaaaa"))
            && !UpdateVersion.Parse("2.2.0-beta.12+aaaaaaa").EqualsExactBuild(UpdateVersion.Parse("2.2.0-beta.12+bbbbbbb"))
            && !UpdateVersion.Parse("2.2.0-beta.12+aaaaaaa").EqualsExactBuild(UpdateVersion.Parse("2.2.0-beta.12"))
            && !UpdateVersion.Parse("2.2.0.1").EqualsExactBuild(UpdateVersion.Parse("2.2.0"))
            && UpdateVersion.Parse("2.2.0.1").CompareForOrdering(UpdateVersion.Parse("2.2.0")) > 0
            && UpdateVersion.Parse("2.2.0-beta.10+aaaaaaa").EqualsExactBuild("2.2.0-beta.10+aaaaaaa")
            && !UpdateVersion.Parse("2.2.0-beta.10+aaaaaaa").EqualsExactBuild("2.2.0-beta.10+bbbbbbb"));
        check("Only three-segment beta versions qualify for the dual-source beta channel",
            UpdateVersion.Parse("2.2.0-beta.5+abcdef1").IsBetaChannelBuild
            && UpdateVersion.Parse("2.2.0-beta.5").IsBetaChannelBuild
            && UpdateVersion.Parse("2.2.0.0-beta.5+abcdef1").HasRevision
            && !UpdateVersion.Parse("2.2.0.0-beta.5+abcdef1").IsBetaChannelBuild
            && !UpdateVersion.Parse("2.2.0.0-beta.5").IsBetaChannelBuild
            && !UpdateVersion.Parse("2.2.0").IsBetaChannelBuild);
        check("Assembly version formatting preserves a non-zero fourth segment",
            UpdateVersion.FormatAssemblyVersion(new Version(2, 2, 0, 1)) == "2.2.0.1"
            && UpdateVersion.FormatAssemblyVersion(new Version(2, 2, 0, 0)) == "2.2.0"
            && UpdateVersion.FormatAssemblyVersion(new Version(2, 2, 0)) == "2.2.0"
            && UpdateVersion.FormatAssemblyVersion(null) == "0.0.0");
        check("Stable four-part versions compare with three-part equivalents",
            UpdateVersion.Parse("1.0.3.0") == UpdateVersion.Parse("1.0.3")
            && UpdateVersion.Parse("1.0.3.1") > UpdateVersion.Parse("1.0.3"));
        check("Higher core beta outranks lower stable",
            UpdateVersion.Parse("2.3.0-beta.1").CompareTo(UpdateVersion.Parse("2.2.0")) > 0);
        check("Beta display preserves the full version and commit",
            UpdateVersion.Parse("v2.2.0-beta.10+abcdef1").Display == "2.2.0-beta.10+abcdef1");
        check("Invalid versions are rejected",
            new[] { "", " ", "garbage", "1.0", "1.0.3-", "1.0.3-rc.1", "1.0.3-beta.01", "1.0.3-beta..1",
                    "1.0.3-beta+", "1.0.3+", " 1.0.3", "1.0.3 ", "1.0.3-beta.1+sha+extra" }
                .All(Rejects));
        check("Core match helper compares normalized numeric core only",
            UpdateVersion.Parse("2.2.0-beta.5+abcdef1").CoreEquals(UpdateVersion.Parse("2.2.0"))
            && UpdateVersion.Parse("2.2.0.0-beta.5+abcdef1").CoreEquals(UpdateVersion.Parse("2.2.0"))
            && !UpdateVersion.Parse("2.2.0-beta.5+abcdef1").CoreEquals(UpdateVersion.Parse("2.2.0.1"))
            && !UpdateVersion.Parse("2.2.0-beta.5+abcdef1").CoreEquals(UpdateVersion.Parse("2.1.2")));
    }
}
