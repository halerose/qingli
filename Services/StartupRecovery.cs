using System.Text.Json;

namespace PurgeWin.Services;

internal enum StartupAction { Normal, Recover, Bypass }

// This type has no WinUI dependency: it runs before the XAML runtime starts.
internal sealed class StartupRecovery(string dataFolder)
{
    private readonly string _statePath = Path.Combine(dataFolder, "startup-state.json");
    private string? _attemptId;
    private sealed record Attempt(string Id, DateTimeOffset Time);

    internal static string DefaultDataFolder
    {
        get
        {
#if PURGE_UX_TEST
            string? testRoot = Environment.GetEnvironmentVariable("PURGE_TEST_DATA_ROOT");
            if (!string.IsNullOrWhiteSpace(testRoot) && Path.IsPathFullyQualified(testRoot)) return testRoot;
#endif
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Purge");
        }
    }


    internal static StartupAction ParseArguments(IEnumerable<string> args)
    {
        var options = args.ToArray();
        if (options.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--screenshots", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--scheduled-clean", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--uninstall-cleanup", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--", StringComparison.Ordinal) && a.EndsWith("probe", StringComparison.OrdinalIgnoreCase)))
            return StartupAction.Bypass;
        return options.Any(a => a.Equals("--recover", StringComparison.OrdinalIgnoreCase))
            ? StartupAction.Recover : StartupAction.Normal;
    }

    internal StartupAction Begin(IEnumerable<string> args, DateTimeOffset now)
    {
        var action = ParseArguments(args);
        if (action != StartupAction.Normal) return action;
        try
        {
            Directory.CreateDirectory(dataFolder);
            var attempts = ReadAttempts().Where(a => a is not null && !string.IsNullOrEmpty(a.Id)
                && a.Time <= now && now - a.Time <= TimeSpan.FromSeconds(60)).ToList();
            _attemptId = Guid.NewGuid().ToString("N");
            attempts.Add(new Attempt(_attemptId, now));
            WriteAttempts(attempts);
            return attempts.Count >= 3 ? StartupAction.Recover : StartupAction.Normal;
        }
        catch { return StartupAction.Normal; } // An unavailable state file must not prevent startup.
    }

    internal void MarkStable()
    {
        if (_attemptId is null) return;
        try
        {
            var attempts = ReadAttempts();
            if (attempts.Count > 0 && attempts[^1].Id == _attemptId) WriteAttempts([]);
        }
        catch { }
    }

    internal void Clear()
    {
        Directory.CreateDirectory(dataFolder);
        WriteAttempts([]);
    }

    internal string? ResetSettings(DateTimeOffset now)
    {
        string settings = Path.Combine(dataFolder, "settings.json");
        if (!File.Exists(settings)) return null;
        string backup = Path.Combine(dataFolder, $"settings.json.{now:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.bak");
        File.Copy(settings, backup, overwrite: false);
        File.Delete(settings); // Never remove settings unless the backup succeeded.
        return backup;
    }

    private List<Attempt> ReadAttempts()
    {
        try { return JsonSerializer.Deserialize<List<Attempt>>(File.ReadAllText(_statePath)) ?? []; }
        catch { return []; }
    }

    private void WriteAttempts(List<Attempt> attempts)
    {
        string temp = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(attempts));
            File.Move(temp, _statePath, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
