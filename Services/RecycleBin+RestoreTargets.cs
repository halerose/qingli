namespace PurgeWin.Services;

public static partial class RecycleBin
{
    // Match RestoreAsync's Shell properties and freeze its originalPaths filter.
    // New entries cannot expand the write set after admission.
    internal static Task<string[]> CaptureRestoreTargetsAsync(string[] roots, CancellationToken token)
    {
        var completion = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            object? shell = null, bin = null, items = null;
            try
            {
                var scope = new PathScope(ValidRoots(roots));
                using var reads = VolumeIoGate.Shared.AcquireReads(scope.Roots, token);
                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
                bin = ((dynamic)shell!).NameSpace(10);
                items = ((dynamic)bin!).Items();
                for (int i = 0; i < (int)((dynamic)items).Count; i++)
                {
                    reads.Token.ThrowIfCancellationRequested();
                    object? entry = null;
                    try
                    {
                        entry = ((dynamic)items).Item(i);
                        string path = ((dynamic)entry!).Path;
                        if (!scope.Contains(path)) continue;
                        string parent = ((dynamic)entry).ExtendedProperty("System.Recycle.DeletedFrom");
                        string name = ((dynamic)entry).Name;
                        if (!Path.IsPathFullyQualified(parent) || string.IsNullOrWhiteSpace(name)
                            || name != Path.GetFileName(name) || name is "." or "..")
                            throw new IOException("Invalid original path.");
                        targets.Add(Path.GetFullPath(Path.Combine(parent, name)));
                    }
                    finally { Release(entry); }
                }
                completion.TrySetResult(targets.ToArray());
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally { Release(items); Release(bin); Release(shell); }
        }) { IsBackground = true, Name = "Purge-RecycleBin-Targets" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal static bool SafeRestoreParents(IEnumerable<string> parents)
    {
        try
        {
            var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var parent in parents)
            {
                if (!Path.IsPathFullyQualified(parent) || parent.StartsWith(@"\\", StringComparison.Ordinal))
                    return false;
                var chain = new Stack<string>();
                for (string? path = parent; path is not null && !verified.Contains(path); path = Path.GetDirectoryName(path))
                    chain.Push(path);
                while (chain.TryPop(out var path))
                {
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
                            return false;
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                    verified.Add(path);
                }
            }
            return true;
        }
        catch (Exception) { return false; }
    }
}
