using PurgeWin.Models;

namespace PurgeWin.Services;

public static class EverythingElseScanner
{
    public static async Task<List<EverythingElseFolder>> MeasureAsync(PathScope scope, CancellationToken token = default)
    {
        var items = new List<EverythingElseFolder>();
        foreach (var root in scope.Roots)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var folders = await FolderExplorer.ReadAsync(root, scope, token);
                items.AddRange(folders.Select(f => scope.Roots.Count > 1 ? f with { Name = root.TrimEnd('\\') + "\\" + f.Name } : f));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return items.OrderByDescending(i => i.Bytes).ToList();
    }
}
