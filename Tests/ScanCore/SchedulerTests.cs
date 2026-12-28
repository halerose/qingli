#if SCAN_CORE_TEST
using PurgeWin.Services;
using System.Collections.Concurrent;

internal static partial class Program
{
    private static async Task VerifyReservationOrder()
    {
        using var firstReserved = new ManualResetEventSlim();
        using var secondReserved = new ManualResetEventSlim();
        using var firstRelease = new ManualResetEventSlim();
        using var secondRelease = new ManualResetEventSlim();
        int reservations = 0;
        await using var scheduler = new ScanScheduler(() =>
        {
            int index = Interlocked.Increment(ref reservations);
            if (index > 2) return;
            (index == 1 ? firstReserved : secondReserved).Set();
            (index == 1 ? firstRelease : secondRelease).Wait(TimeSpan.FromSeconds(5));
        });
        var order = new ConcurrentQueue<string>();
        var a = new DriveMedia("0", "A", DriveMedium.Ssd);
        var b = new DriveMedia("1", "B", DriveMedium.Ssd);
        long gen = scheduler.BeginGeneration();
        await scheduler.SetCurrentVolume("A");
        Task Queue(DriveMedia drive, string label) => scheduler.ScanDirectoryAsync(drive, gen, start =>
        {
            order.Enqueue(label);
            start.Enter();
        });
        var a1 = Queue(a, "A1");
        Check(firstReserved.Wait(TimeSpan.FromSeconds(3)));
        var a2 = Queue(a, "A2");
        Check(secondReserved.Wait(TimeSpan.FromSeconds(3)));
        var change = scheduler.SetCurrentVolume("B");
        var b1 = Queue(b, "B");
        firstRelease.Set();
        Check(SpinWait.SpinUntil(() => scheduler.PendingCount == 2, TimeSpan.FromSeconds(2)));
        Check(!change.IsCompleted && order.IsEmpty);
        secondRelease.Set();
        await Task.WhenAll(change, a1, a2, b1);
        Check(order.SequenceEqual(["B", "A1", "A2"]));
    }

    private static async Task VerifyEntryGate()
    {
        var disk = new DriveMedia("0", "A", DriveMedium.Ssd);
        foreach (bool pause in new[] { true, false })
        {
            using var reserved = new ManualResetEventSlim();
            using var proceed = new ManualResetEventSlim();
            await using var scheduler = new ScanScheduler(() =>
            {
                reserved.Set();
                proceed.Wait(TimeSpan.FromSeconds(4));
            });
            int starts = 0;
            long gen = scheduler.BeginGeneration();
            var job = scheduler.ScanDirectoryAsync(disk, gen, start =>
            {
                Interlocked.Increment(ref starts);
                start.Enter();
            });
            Check(reserved.Wait(TimeSpan.FromSeconds(3)));
            if (pause) scheduler.SetPaused(true);
            else scheduler.BeginGeneration();
            proceed.Set();
            if (pause)
            {
                Check(SpinWait.SpinUntil(() => scheduler.PendingCount == 1, TimeSpan.FromSeconds(2)));
                Check(starts == 0 && !job.IsCompleted);
                scheduler.SetPaused(false);
                await job;
                Check(starts == 1);
            }
            else
            {
                await Expect<OperationCanceledException>(job);
                Check(starts == 0);
            }
        }
    }

    private static async Task VerifySwitchAndPolicy()
    {
        var policies = new ConcurrentDictionary<uint, bool>();
        await using var scheduler = new ScanScheduler(applyEco: (id, value) =>
        {
            policies[id] = value;
            if (value) throw new System.ComponentModel.Win32Exception(5);
        });
        var a = new DriveMedia("0", "A", DriveMedium.Ssd);
        var b = new DriveMedia("1", "B", DriveMedium.Hdd);
        var c = new DriveMedia("2", "C", DriveMedium.Hdd);
        await scheduler.SetCurrentVolume("A");
        long gen = scheduler.BeginGeneration();
        using var entered = new CountdownEvent(3);
        using var first = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        using var third = new ManualResetEventSlim();
        var ids = new ConcurrentBag<uint>();
        Task Hold(DriveMedia drive, ManualResetEventSlim release) =>
            scheduler.ScanDirectoryAsync(drive, gen, start =>
            {
                var token = start.Enter();
                ids.Add(ScanThreadPolicy.GetCurrentThreadId());
                entered.Signal();
                Check(release.Wait(TimeSpan.FromSeconds(5), token));
            });
        var a1 = Hold(a, first);
        var a2 = Hold(a, second);
        var oldBackground = Hold(c, third);
        Check(entered.Wait(TimeSpan.FromSeconds(3)));
        scheduler.SetHiddenOrIdle(true);
        Check(ids.All(id => policies[id]));
        scheduler.SetHiddenOrIdle(false);
        Check(ids.All(id => !policies[id]));

        var change = scheduler.SetCurrentVolume("B");
        Check(!change.IsCompleted);
        var newForeground = scheduler.ScanDirectoryAsync(b, gen, start => start.Enter());
        var newBackground = scheduler.ScanDirectoryAsync(c, gen, start => start.Enter());
        first.Set();
        await a1;
        Check(!change.IsCompleted && !newForeground.IsCompleted && !newBackground.IsCompleted);
        third.Set();
        await oldBackground;
        await change;
        await newForeground;
        Check(!a2.IsCompleted && !newBackground.IsCompleted);
        second.Set();
        await Task.WhenAll(a2, newBackground);
    }

    private static async Task VerifyUnknownDisk()
    {
        await using var scheduler = new ScanScheduler();
        var known = new DriveMedia("0", "A", DriveMedium.Ssd);
        var network = await DriveMediaDetector.DetectAsync(@"\\server\share", default);
        var unknown = new DriveMedia("unknown", "D", DriveMedium.Hdd);
        long gen = scheduler.BeginGeneration();
        await scheduler.SetCurrentVolume("A");
        using var ready = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        int active = 0;
        Task Hold() => scheduler.ScanDirectoryAsync(known, gen, start =>
        {
            var token = start.Enter();
            Interlocked.Increment(ref active);
            ready.Signal();
            Check(release.Wait(TimeSpan.FromSeconds(5), token));
            Interlocked.Decrement(ref active);
        });
        var pair = new[] { Hold(), Hold() };
        Check(ready.Wait(TimeSpan.FromSeconds(3)));
        var unrecognized = scheduler.ScanDirectoryAsync(unknown, gen, start =>
        {
            start.Enter();
            Check(Volatile.Read(ref active) == 0);
        });
        Check(scheduler.PendingCount == 1);
        release.Set();
        await Task.WhenAll(pair.Append(unrecognized));
        scheduler.SetPaused(true);
        await scheduler.SetCurrentVolume(network.VolumeId);
        var order = new ConcurrentQueue<string>();
        Task Queue(DriveMedia drive) => scheduler.ScanDirectoryAsync(drive, gen, start =>
        {
            start.Enter();
            order.Enqueue(drive.VolumeId);
        });
        var background = Queue(known);
        var foreground = Queue(network);
        scheduler.SetPaused(false);
        await Task.WhenAll(background, foreground);
        Check(order.SequenceEqual([network.VolumeId, "A"]));
    }

    private static async Task SchedulerTests()
    {
        await VerifyReservationOrder();
        await VerifyEntryGate();
        await VerifySwitchAndPolicy();
        await VerifyUnknownDisk();
        await using var scheduler = new ScanScheduler();
        var ssd = new DriveMedia("0", "A", DriveMedium.Ssd);
        var hdd = new DriveMedia("1", "B", DriveMedium.Hdd);
        var other = hdd with { PhysicalId = "2", VolumeId = "C" };
        long gen = scheduler.BeginGeneration();
        await scheduler.SetCurrentVolume("A");
        scheduler.SetHiddenOrIdle(true);
        scheduler.SetPaused(true);
        var order = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        using var ready = new CountdownEvent(3);
        Task Queue(DriveMedia drive, string label) => scheduler.ScanDirectoryAsync(drive, gen, start =>
        {
            var token = start.Enter();
            Check(Thread.CurrentThread.Priority == ThreadPriority.BelowNormal);
            order.Enqueue(label);
            if (label is "a" or "b" or "c")
            {
                ready.Signal();
                Check(release.Wait(TimeSpan.FromSeconds(5), token));
            }
        });

        var batch = new[] { Queue(hdd, "b"), Queue(other, "d"), Queue(ssd, "a"), Queue(ssd, "c"), Queue(ssd, "e") };
        using var cancel = new CancellationTokenSource();
        var canceled = scheduler.ScanDirectoryAsync(hdd, gen, _ => throw new InvalidOperationException(), cancel.Token);
        cancel.Cancel();
        await Expect<OperationCanceledException>(canceled);
        Check(order.IsEmpty);
        scheduler.SetPaused(false);
        Check(ready.Wait(TimeSpan.FromSeconds(4)));
        scheduler.SetPaused(true);
        Check(order.Count == 3 && !order.Contains("d") && !order.Contains("e"));
        release.Set();
        await Task.WhenAll(batch[0], batch[2], batch[3]);
        await Task.Delay(80);
        Check(order.Count == 3);
        await scheduler.SetCurrentVolume("C");
        scheduler.SetPaused(false);
        await Task.WhenAll(batch);

        await scheduler.SetCurrentVolume("B");
        scheduler.SetHiddenOrIdle(false);
        release.Reset();
        using var entered = new ManualResetEventSlim();
        var running = scheduler.ScanDirectoryAsync(hdd, gen, start =>
        {
            var token = start.Enter();
            entered.Set();
            Check(release.Wait(TimeSpan.FromSeconds(5)));
        });
        Check(entered.Wait(TimeSpan.FromSeconds(4)));
        var sameDisk = Queue(hdd with { VolumeId = "D" }, "alias");
        await Task.Delay(80);
        Check(!order.Contains("alias"));
        gen = scheduler.BeginGeneration();
        await Expect<OperationCanceledException>(sameDisk);
        await Expect<OperationCanceledException>(scheduler.ScanDirectoryAsync(hdd, gen - 1, _ => { }));
        var next = Queue(hdd, "new");
        Check(!running.IsCompleted && !next.IsCompleted);
        release.Set();
        await Expect<OperationCanceledException>(running);
        await next;

        scheduler.SetPaused(true);
        await scheduler.SetCurrentVolume(null);
        var fifo = new[] { Queue(other, "one"), Queue(ssd, "two"), Queue(hdd, "three") };
        scheduler.SetPaused(false);
        await Task.WhenAll(fifo);
        Check(order.TakeLast(3).SequenceEqual(["one", "two", "three"]));

        // While hidden, a burst of generations must never dispatch a paused stale directory.
        scheduler.SetHiddenOrIdle(true);
        scheduler.SetPaused(true);
        for (int i = 0; i < 50; i++)
        {
            var stale = Queue(ssd, "stale");
            gen = scheduler.BeginGeneration();
            await Expect<OperationCanceledException>(stale);
        }
        scheduler.SetPaused(false);
        await Queue(ssd, "last");
        Check(!order.Contains("stale"));

        entered.Reset();
        var stopping = scheduler.ScanDirectoryAsync(ssd, gen, start =>
        {
            var token = start.Enter();
            entered.Set();
            Check(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
        });
        Check(entered.Wait(TimeSpan.FromSeconds(4)));
        await scheduler.DisposeAsync();
        await Expect<OperationCanceledException>(stopping);
    }
}
#endif
