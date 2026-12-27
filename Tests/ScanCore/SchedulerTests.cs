#if SCAN_CORE_TEST
using PurgeWin.Services;
using System.Collections.Concurrent;

internal static partial class Program
{
    private static async Task SchedulerTests()
    {
        await using var scheduler = new ScanScheduler();
        var ssd = new DriveMedia("0", "A", DriveMedium.Ssd);
        var hdd = new DriveMedia("1", "B", DriveMedium.Hdd);
        var other = hdd with { PhysicalId = "2", VolumeId = "C" };
        long gen = scheduler.BeginGeneration();
        scheduler.SetCurrentVolume("A");
        scheduler.SetHiddenOrIdle(true);
        scheduler.SetPaused(true);
        var order = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        using var ready = new CountdownEvent(3);
        Task Queue(DriveMedia drive, string label) => scheduler.ScanDirectoryAsync(drive, gen, token =>
        {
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
        scheduler.SetCurrentVolume("C");
        scheduler.SetPaused(false);
        await Task.WhenAll(batch);

        scheduler.SetCurrentVolume("B");
        scheduler.SetHiddenOrIdle(false);
        release.Reset();
        using var entered = new ManualResetEventSlim();
        var running = scheduler.ScanDirectoryAsync(hdd, gen, token =>
        {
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
        scheduler.SetCurrentVolume(null);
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
        var stopping = scheduler.ScanDirectoryAsync(ssd, gen, token =>
        {
            entered.Set();
            Check(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
        });
        Check(entered.Wait(TimeSpan.FromSeconds(4)));
        await scheduler.DisposeAsync();
        await Expect<OperationCanceledException>(stopping);
    }
}
#endif
