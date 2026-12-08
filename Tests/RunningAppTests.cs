using PurgeWin.Services;

internal static class RunningAppTests
{
    private sealed class FakeProcess(int session, string name, bool unreadable = false, bool exits = false)
    {
        internal bool Disposed;
        internal int Session => !Disposed && !unreadable ? session : throw new InvalidOperationException();
        internal string Name => !Disposed && !unreadable && !exits ? name : throw new InvalidOperationException();
    }

    internal static void Run(Action<string, bool> check)
    {
        var processes = new[] { new FakeProcess(1, "unreadable", unreadable: true), new FakeProcess(1, "gone", exits: true),
            new FakeProcess(1, "chrome"), new FakeProcess(2, "firefox") };
        var names = RunningAppDetector.CollectProcessNames(processes, 1, p => p.Session, p => p.Name, p => p.Disposed = true);
        check("Unavailable process does not hide later same-session application and all handles are disposed",
            names.SetEquals(["chrome"]) && processes.All(p => p.Disposed));
        var apps = RunningAppDetector.MatchRunning(["chrome", "firefox"], names);
        check("Matching application is detected without asserting a lock", apps.Count == 1 && apps[0].AppName == "Google Chrome");
        var later = new[] { new FakeProcess(1, "other"), new FakeProcess(1, "chrome") };
        var afterDisposeError = RunningAppDetector.CollectProcessNames(later, 1, p => p.Session, p => p.Name,
            p => { p.Disposed = true; if (ReferenceEquals(p, later[0])) throw new InvalidOperationException(); });
        check("A disposal error does not prevent reading later processes", afterDisposeError.Contains("chrome") && later.All(p => p.Disposed));
    }
}
