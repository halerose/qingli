using System.Diagnostics;
using System.Text.RegularExpressions;

namespace PurgeWin.Services;

public enum UninstallKind { Unknown, Msi, Inno, Nsis, Squirrel }
public enum UninstallExit { Unknown, VerifyRegistration, Cancelled, Busy, RebootPendingVerification, Failed }

/// <summary>Starts an application's registered uninstall command directly,
/// without introducing an extra cmd.exe /c shell interpretation.</summary>
public static class UninstallCommand
{
    public static ProcessStartInfo CreateStartInfo(string command) => CreateStartInfo(command, File.Exists);

    internal static ProcessStartInfo CreateStartInfo(string command, Func<string, bool>? fileExists)
    {
        if (string.IsNullOrWhiteSpace(command)) throw new ArgumentException("No registered uninstaller.", nameof(command));
        fileExists ??= File.Exists;
        var input = command.Trim();
        string file;
        string args;

        if (input[0] == '"')
        {
            var end = input.IndexOf('"', 1);
            if (end < 2 || (end + 1 < input.Length && !char.IsWhiteSpace(input[end + 1]) && input[end + 1] != '/'))
                throw new ArgumentException("Invalid uninstall command.", nameof(command));
            file = input[1..end];
            args = input[(end + 1)..].TrimStart();
        }
        else
        {
            (file, int end) = ResolveUnquotedExecutable(input, fileExists);
            args = input[end..].TrimStart();
        }

        if (string.IsNullOrWhiteSpace(file)) throw new ArgumentException("Missing uninstall executable.", nameof(command));
        return new ProcessStartInfo(file, args) { UseShellExecute = true };
    }

    private static (string File, int End) ResolveUnquotedExecutable(string input, Func<string, bool> fileExists)
    {
        // Follow CreateProcessW's left-to-right order for ambiguous unquoted paths.
        // Probe explicit paths here; leave PATH lookup for bare names to the launcher.
        for (int end = 1; end <= input.Length; end++)
        {
            if (end < input.Length && !char.IsWhiteSpace(input[end])) continue;
            if (char.IsWhiteSpace(input[end - 1])) continue;
            string candidate = input[..end];
            if (!Path.HasExtension(candidate) && !candidate.EndsWith('.')) candidate += ".exe";
            if (Regex.IsMatch(candidate, @"\.(exe|com|cmd|bat)\z", IgnoreCase) &&
                IsValidExecutablePath(candidate) && fileExists(candidate))
                return (candidate, end);
        }

        int boundary = OfflineExecutableEnd(input);
        return (input[..boundary], boundary);
    }

    private static int OfflineExecutableEnd(string input)
    {
        var suffix = Regex.Match(input, @"\.(exe|com|cmd|bat)(?=\s|$)", IgnoreCase);
        if (!suffix.Success)
        {
            int space = 0;
            while (space < input.Length && !char.IsWhiteSpace(input[space])) space++;
            return space;
        }

        // With no disk match, prefer a spaced .com directory over an indistinguishable
        // relative path argument. A standalone hyphen can be part of the directory name.
        int end = suffix.Index + suffix.Length;
        while (suffix.Value.Equals(".com", StringComparison.OrdinalIgnoreCase))
        {
            var next = suffix.NextMatch();
            if (!next.Success) break;
            string continuation = input[end..next.Index];
            if (!continuation.Contains('\\') || Regex.IsMatch(continuation, @"[:=""<>|?*]|\s[/\\]|\s-\S")) break;
            suffix = next;
            end = suffix.Index + suffix.Length;
        }
        return end;
    }

    private static bool IsValidExecutablePath(string path)
    {
        // Validate the UNC server and share too. Only the leading separators or
        // a drive root may be skipped, so duplicate separators leave empty parts.
        bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
        int start = unc ? 2 : Regex.IsMatch(path, @"^[A-Za-z]:[\\/]") ? 3 : 0;
        var parts = path[start..].Split('\\', '/');
        var invalid = Path.GetInvalidFileNameChars();
        return (!unc || parts.Length >= 3) &&
            parts.All(part => !string.IsNullOrWhiteSpace(part) && part.IndexOfAny(invalid) < 0 &&
                part.IndexOfAny(['?', '*', '<', '>', '|', '"', ':']) < 0 && !part.Any(char.IsControl));
    }

    /// <summary>Builds a ProcessStartInfo that prefers silent/unattended flags when supported
    /// so batch uninstallation does not require manual clicks for each app.</summary>
    public static ProcessStartInfo CreateUnattendedStartInfo(
        string? uninstallString, string? quietUninstallString = null, bool preferUnattended = true, bool isMsi = false)
    {
        if ((preferUnattended || string.IsNullOrWhiteSpace(uninstallString)) &&
            !string.IsNullOrWhiteSpace(quietUninstallString))
        {
            try
            {
                var quiet = CreateStartInfo(quietUninstallString);
                var name = Path.GetFileName(quiet.FileName);
                if (IsValidExecutablePath(quiet.FileName) &&
                    (Regex.IsMatch(name, @"^.+\.(exe|com|cmd|bat)\z", IgnoreCase) || GetKind(quiet) == UninstallKind.Msi) &&
                    !quiet.Arguments.Contains('\0') && Tokens(quiet.Arguments) is not null)
                    return quiet;
            }
            catch (ArgumentException) { } // Invalid registration. No process has been started.
        }

        var psi = CreateStartInfo(uninstallString ?? "");
        if (!preferUnattended || Tokens(psi.Arguments) is not { } tokens) return psi;
        bool Has(string flag) => tokens.Contains(flag, StringComparer.OrdinalIgnoreCase);
        void Add(string flag)
        {
            if (!Has(flag)) psi.Arguments = $"{psi.Arguments} {flag}".TrimStart();
        }

        // Registry metadata can also describe a wrapper with its own command syntax.
        switch (GetKind(psi))
        {
            case UninstallKind.Msi:
                psi.Arguments = TokenPattern.Replace(psi.Arguments, m =>
                    Regex.IsMatch(m.Value, @"^/i(\{|$)", IgnoreCase) ? "/X" + m.Value[2..] : m.Value);
                if (!tokens.Any(t => Regex.IsMatch(t, @"^/q(uiet|[nbrf][!+-]*)?$", IgnoreCase))) Add("/passive");
                if (!Has("/forcerestart") && !Has("/promptrestart")) Add("/norestart");
                break;
            case UninstallKind.Inno:
                if (!Has("/SILENT")) Add("/VERYSILENT");
                Add("/SUPPRESSMSGBOXES");
                Add("/NORESTART");
                break;
            case UninstallKind.Squirrel:
                if (Has("--uninstall") && !Has("--silent")) Add("-s");
                break;
            case UninstallKind.Nsis:
                // NSIS reads raw switches. Everything after _?= belongs to the final path.
                foreach (Match token in TokenPattern.Matches(psi.Arguments))
                {
                    if (token.Value == "/S") return psi;
                    if (token.Value.StartsWith("_?=", StringComparison.Ordinal))
                    {
                        psi.Arguments = psi.Arguments.Insert(token.Index, "/S ");
                        return psi;
                    }
                }
                psi.Arguments = $"{psi.Arguments} /S".TrimStart();
                break;
        }
        return psi;
    }

    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex TokenPattern = new(@"(?:[^\s""\\]|\\[""\\]?|""(?:[^""\\]|\\.)*"")+",
        RegexOptions.NonBacktracking);

    private static string[]? Tokens(string args)
    {
        var tokens = new List<string>();
        int end = 0;
        foreach (Match match in TokenPattern.Matches(args))
        {
            if (!args.AsSpan(end, match.Index - end).IsWhiteSpace()) return null;
            tokens.Add(match.Value.Trim('"'));
            end = match.Index + match.Length;
        }
        return args.AsSpan(end).IsWhiteSpace() ? tokens.ToArray() : null;
    }

    public static UninstallKind GetKind(ProcessStartInfo command)
    {
        var name = Path.GetFileName(command.FileName);
        if (Regex.IsMatch(name, @"^msiexec(\.exe)?\z", IgnoreCase)) return UninstallKind.Msi;
        if (Regex.IsMatch(name, @"^unins[0-9]+\.exe\z", IgnoreCase)) return UninstallKind.Inno;
        if (Regex.IsMatch(name, @"^uninst.*\.exe\z", IgnoreCase)) return UninstallKind.Nsis;
        return name.Equals("Update.exe", StringComparison.OrdinalIgnoreCase) ? UninstallKind.Squirrel : UninstallKind.Unknown;
    }

    public static UninstallExit ClassifyExit(UninstallKind kind, int? code) => (kind, code) switch
    {
        (_, null) => UninstallExit.Unknown,
        (_, 0) => UninstallExit.VerifyRegistration,
        (UninstallKind.Msi, 1602) => UninstallExit.Cancelled,
        (UninstallKind.Msi, 1618) => UninstallExit.Busy,
        (UninstallKind.Msi, 1641 or 3010) => UninstallExit.RebootPendingVerification,
        _ => UninstallExit.Failed,
    };
}
