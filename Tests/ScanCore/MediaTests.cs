#if SCAN_CORE_TEST
using PurgeWin.Services;
using System.Runtime.InteropServices;
using static PurgeWin.Services.DriveMediaDetector;

internal static partial class Program
{
    private static async Task MediaTests()
    {
        static void Layout<T>(string a, string b, string c) where T : struct
        {
            Check(Marshal.SizeOf<T>() == 12);
            Check(Marshal.OffsetOf<T>(a) == 0 && Marshal.OffsetOf<T>(b) == 4 && Marshal.OffsetOf<T>(c) == 8);
            Check(typeof(T).GetField(c, System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)!.FieldType == typeof(byte));
        }

        Layout<StoragePropertyQuery>("PropertyId", "QueryType", "AdditionalParameters");
        Layout<SeekPenaltyDescriptor>("Version", "Size", "IncursSeekPenalty");
        var reply = new SeekPenaltyDescriptor { Version = 12, Size = 12 };
        Check(StorageDeviceProperty == 0);
        Check(Marshal.SizeOf<StorageDeviceDescriptor>() == 40);
        foreach (var (field, offset) in new[] { ("Version", 0), ("Size", 4), ("DeviceType", 8),
                     ("VendorIdOffset", 12), ("SerialNumberOffset", 24), ("BusType", 28),
                     ("RawPropertiesLength", 32), ("RawDeviceProperties", 36) })
            Check(Marshal.OffsetOf<StorageDeviceDescriptor>(field) == offset);
        var disk = new StorageDeviceDescriptor { Version = 40, Size = 80, BusType = 17 };
        Check(Resolve("V", 7, disk, 80, reply, 12) == new DriveMedia("disk:7", "V", DriveMedium.Ssd));
        var serial = new DriveMedia("unknown", "V", DriveMedium.Hdd);
        foreach (uint bus in new uint[] { 0, 14, 15, 16, 127 })
            Check(Resolve("V", 7, disk with { BusType = bus }, 80, reply, 12) == serial);
        foreach (uint length in new uint[] { 0, 28, 39, 79 })
            Check(Resolve("V", 7, disk, length, reply, 12) == serial);
        foreach (uint length in new uint[] { 0, 8, 11 })
            Check(Resolve("V", 7, disk, 80, reply, length) == serial);
        Check(Resolve("V", 7, disk, 80, reply with { IncursSeekPenalty = 2 }, 12) == serial);
        Check(Resolve("V", 7, disk, 80, reply with { Version = 0 }, 12) == serial);
        Check(Classify(reply, 12) == DriveMedium.Ssd);
        for (uint size = 0; size < 12; size++) Check(Classify(reply, size) == DriveMedium.Hdd);
        Check(Classify(reply with { Version = 0 }, 12) == DriveMedium.Hdd);
        Check(Classify(reply with { Size = 8 }, 12) == DriveMedium.Hdd);
        Check(Classify(reply with { IncursSeekPenalty = 1 }, 12) == DriveMedium.Hdd);
        Check((await DetectAsync(@"\\server\share\", default)).Limit == 1);
        await Expect<OperationCanceledException>(DetectAsync(@"C:\", new(true)));
        var local = await DetectAsync(Path.GetPathRoot(Environment.SystemDirectory)!, default);
        Console.WriteLine($"Local probe {local.PhysicalId} {local.Medium} limit {local.Limit}");
    }
}
#endif
