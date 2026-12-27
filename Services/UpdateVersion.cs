using System.Globalization;
using System.Text.RegularExpressions;

namespace PurgeWin.Services;

public enum UpdateChannel { Stable, Beta }

/// <summary>
/// Single source of truth for update version parsing, ordering and exact build identity.
/// Core numbers are compared first, a final release outranks a beta of the
/// same core, and beta numbers are ordered numerically (beta.10 > beta.9).
/// Build metadata after '+' identifies a commit but never affects ordering;
/// exact build identity comparisons include it. Only three-segment
/// X.Y.Z-beta.N prereleases are eligible for the dual-source Beta channel.
/// </summary>
public readonly struct UpdateVersion : IComparable<UpdateVersion>, IEquatable<UpdateVersion>
{
    private static readonly Regex Pattern = new(
        @"^(?<major>[0-9]+)\.(?<minor>[0-9]+)\.(?<build>[0-9]+)(?:\.(?<revision>[0-9]+))?" +
        @"(?:-beta\.(?<beta>0|[1-9][0-9]*))?" +
        @"(?:\+(?<metadata>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z",
        RegexOptions.CultureInvariant);

    public int Major { get; }
    public int Minor { get; }
    public int Build { get; }
    public int Revision { get; }
    public bool HasRevision { get; }
    public int? Beta { get; }
    public string Metadata { get; }

    public bool IsBeta => Beta.HasValue;
    public bool IsBetaChannelBuild => Beta.HasValue && !HasRevision;
    public UpdateChannel Channel => Beta.HasValue ? UpdateChannel.Beta : UpdateChannel.Stable;
    public Version Core => new(Major, Minor, Build, Revision);
    public string CoreText => Revision == 0
        ? FormattableString.Invariant($"{Major}.{Minor}.{Build}")
        : FormattableString.Invariant($"{Major}.{Minor}.{Build}.{Revision}");

    public string Display
    {
        get
        {
            string core = CoreText;
            string beta = Beta is { } value ? FormattableString.Invariant($"-beta.{value}") : "";
            string metadata = Metadata.Length > 0 ? "+" + Metadata : "";
            return core + beta + metadata;
        }
    }

    private UpdateVersion(int major, int minor, int build, int revision, bool hasRevision, int? beta, string metadata)
    {
        Major = major;
        Minor = minor;
        Build = build;
        Revision = revision;
        HasRevision = hasRevision;
        Beta = beta;
        Metadata = metadata;
    }

    public static UpdateVersion Parse(string? value)
    {
        if (!TryParse(value, out var version)) throw new UpdateException(UpdateError.Release);
        return version;
    }

    public static bool TryParse(string? value, out UpdateVersion version)
    {
        version = default;
        if (string.IsNullOrEmpty(value)) return false;
        string text = value.Length > 0 && (value[0] is 'v' or 'V') ? value[1..] : value;
        var match = Pattern.Match(text);
        if (!match.Success) return false;
        if (!TryNumber(match.Groups["major"].Value, out int major)
            || !TryNumber(match.Groups["minor"].Value, out int minor)
            || !TryNumber(match.Groups["build"].Value, out int build)) return false;
        int revision = 0;
        var revisionGroup = match.Groups["revision"];
        bool hasRevision = revisionGroup.Success;
        if (hasRevision && !TryNumber(revisionGroup.Value, out revision)) return false;
        int? beta = null;
        var betaGroup = match.Groups["beta"];
        if (betaGroup.Success)
        {
            if (!TryNumber(betaGroup.Value, out int betaNumber)) return false;
            beta = betaNumber;
        }
        string metadata = match.Groups["metadata"].Success ? match.Groups["metadata"].Value : "";
        version = new UpdateVersion(major, minor, build, revision, hasRevision, beta, metadata);
        return true;
    }

    /// <summary>
    /// Formats an assembly version without discarding a non-zero fourth
    /// segment, so stable four-part builds keep their revision for rollback.
    /// </summary>
    public static string FormatAssemblyVersion(Version? version)
    {
        if (version is null) return "0.0.0";
        return version.Revision > 0
            ? FormattableString.Invariant($"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}")
            : FormattableString.Invariant($"{version.Major}.{version.Minor}.{version.Build}");
    }

    private static bool TryNumber(string value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number >= 0;

    public bool CoreEquals(UpdateVersion other) =>
        Major == other.Major && Minor == other.Minor && Build == other.Build && Revision == other.Revision;

    /// <summary>Compares versions for ordering; '+' build metadata is ignored.</summary>
    public int CompareForOrdering(UpdateVersion other)
    {
        int comparison = Major.CompareTo(other.Major);
        if (comparison != 0) return comparison;
        comparison = Minor.CompareTo(other.Minor);
        if (comparison != 0) return comparison;
        comparison = Build.CompareTo(other.Build);
        if (comparison != 0) return comparison;
        comparison = Revision.CompareTo(other.Revision);
        if (comparison != 0) return comparison;
        if (Beta is null && other.Beta is null) return 0;
        if (Beta is null) return 1;
        if (other.Beta is null) return -1;
        return Beta.Value.CompareTo(other.Beta.Value);
    }

    /// <summary>Compares the complete canonical build identity, including '+' metadata.</summary>
    public bool EqualsExactBuild(UpdateVersion other) =>
        Major == other.Major && Minor == other.Minor && Build == other.Build && Revision == other.Revision
        && Beta == other.Beta && string.Equals(Metadata, other.Metadata, StringComparison.Ordinal);

    public bool EqualsExactBuild(string? value) => TryParse(value, out var other) && EqualsExactBuild(other);

    public int CompareTo(UpdateVersion other) => CompareForOrdering(other);

    public bool Equals(UpdateVersion other) => CompareForOrdering(other) == 0;

    public override bool Equals(object? obj) => obj is UpdateVersion other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Major);
        hash.Add(Minor);
        hash.Add(Build);
        hash.Add(Revision);
        hash.Add(Beta);
        return hash.ToHashCode();
    }

    public override string ToString() => Display;

    public static bool operator ==(UpdateVersion left, UpdateVersion right) => left.Equals(right);
    public static bool operator !=(UpdateVersion left, UpdateVersion right) => !left.Equals(right);
    public static bool operator <(UpdateVersion left, UpdateVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(UpdateVersion left, UpdateVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(UpdateVersion left, UpdateVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(UpdateVersion left, UpdateVersion right) => left.CompareTo(right) >= 0;
}
