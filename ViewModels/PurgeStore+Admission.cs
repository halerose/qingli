using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using PurgeWin.Models;
using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private static readonly CleanCategory[] TrackedSelectionCategories =
    [
        CleanCategory.AppCaches,
        CleanCategory.DevGlobalCaches,
        CleanCategory.DevDeep,
        CleanCategory.LargeFiles,
        CleanCategory.OneDrive,
        CleanCategory.Uninstaller,
    ];

    private readonly object _selectionTrackingSync = new();
    private readonly ConditionalWeakTable<INotifyPropertyChanged, object> _selectionHooked = new();
    private readonly Dictionary<CleanCategory, string> _selectionCategoryFingerprints = new();
    private readonly Dictionary<CleanCategory, long> _selectionCategoryRevisions = new();
    private bool _refreshingSelection, _selectionDirty;

    internal void InitializeSelectionTracking()
    {
        lock (_selectionTrackingSync)
        {
            _selectionCategoryFingerprints.Clear();
            _selectionCategoryRevisions.Clear();
            foreach (var category in TrackedSelectionCategories)
            {
                _selectionCategoryFingerprints[category] = ComputeCategorySelectionFingerprint(category);
                _selectionCategoryRevisions[category] = 0;
            }
        }
        SubscribeSelectionCollection(CacheItems);
        SubscribeSelectionCollection(DevItems);
        SubscribeSelectionCollection(LargeFileItems);
        SubscribeSelectionCollection(OneDriveItems);
        SubscribeSelectionCollection(InstalledApps);
        SubscribeSelectionCollection(OrphanLeftovers);
        SubscribeSelectionCollection(CliTools);
    }

    private void SubscribeSelectionCollection<T>(ObservableCollection<T> collection) where T : INotifyPropertyChanged
    {
        foreach (var item in collection) HookSelectionObject(item);
        collection.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
            {
                bool selectedAdded = false;
                foreach (var item in e.NewItems)
                {
                    if (item is not T typed) continue;
                    HookSelectionObject(typed);
                    selectedAdded |= IsSelectionObjectSelected(typed);
                }
                if (selectedAdded) EnsureSelectionFingerprint();
            }
            else if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Move)
            {
                EnsureSelectionFingerprint();
            }
            else if (e.Action == NotifyCollectionChangedAction.Replace)
            {
                if (e.NewItems is not null)
                    foreach (var item in e.NewItems)
                        if (item is T typed) HookSelectionObject(typed);
                EnsureSelectionFingerprint();
            }
            else if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (var item in collection) HookSelectionObject(item);
                EnsureSelectionFingerprint();
            }
        };
    }

    private void HookSelectionObject(object? item)
    {
        if (item is not INotifyPropertyChanged observable) return;
        if (_selectionHooked.TryGetValue(observable, out _)) return;
        _selectionHooked.Add(observable, new object());
        observable.PropertyChanged += OnTrackedSelectionChanged;
        if (item is InstalledAppItem app)
        {
            foreach (var leftover in app.Leftovers)
                if (leftover is INotifyPropertyChanged leftoverObservable)
                    HookSelectionObject(leftover);
        }
    }

    private void OnTrackedSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(CacheItem.IsSelected), StringComparison.Ordinal)
            || string.IsNullOrEmpty(e.PropertyName))
            EnsureSelectionFingerprint();
    }

    private static bool IsSelectionObjectSelected(object item) => item switch
    {
        CacheItem cache => cache.IsSelected,
        DevItem dev => dev.IsSelected,
        LargeFileItem large => large.IsSelected,
        OneDriveFileItem oneDrive => oneDrive.IsSelected,
        InstalledAppItem app => app.IsSelected,
        OrphanLeftoverItem orphan => orphan.IsSelected,
        CliToolItem cli => cli.IsSelected,
        AppLeftoverItem leftover => leftover.IsSelected,
        _ => false,
    };

    private void EnsureSelectionFingerprint()
    {
        // Only collection/property publishers touch bound rows. Admission continuations
        // consume the published values under the same lock, even without a dispatcher.
        lock (_selectionTrackingSync)
        {
            _selectionDirty = true;
            if (_refreshingSelection) return;
            _refreshingSelection = true;
            try
            {
                while (_selectionDirty)
                {
                    _selectionDirty = false;
                    foreach (var category in TrackedSelectionCategories)
                    {
                        var fingerprint = ComputeCategorySelectionFingerprint(category);
                        if (_selectionCategoryFingerprints.GetValueOrDefault(category) == fingerprint) continue;
                        _selectionCategoryFingerprints[category] = fingerprint;
                        _selectionCategoryRevisions[category] =
                            _selectionCategoryRevisions.GetValueOrDefault(category) + 1;
                    }
                }
            }
            finally { _refreshingSelection = false; }
        }
    }

    private static string DevIdentity(DevItem item)
    {
        static string Key(string path) => (PathScope.Normalize(path) ?? path).ToUpperInvariant();
        var paths = item.Paths.Select(Key).Order(StringComparer.Ordinal);
        var targets = (item.CleanupTargets ?? []).Select(t => $"{Key(t.Path)}|{t.Bytes}").Order(StringComparer.Ordinal);
        return System.Text.Json.JsonSerializer.Serialize(new[]
        {
            item.Section.ToString(), item.Id, item.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            item.Level.ToString(), item.GitState.ToString(), string.Join("\0", paths), string.Join("\0", targets)
        });
    }

    private static IEnumerable<string> DevIdentities(IEnumerable<DevItem> items) =>
        items.Select(DevIdentity).Order(StringComparer.Ordinal);

    internal bool MatchesDevSelection(IEnumerable<DevItem> expected) =>
        DevIdentities(expected).SequenceEqual(DevIdentities(SelectedDevItems));

#if PURGE_UX_TEST
    internal Action? TestSelectionEnumeration { get; set; }
#endif
    private string ComputeCategorySelectionFingerprint(CleanCategory category)
    {
#if PURGE_UX_TEST
        TestSelectionEnumeration?.Invoke();
#endif
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string value)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(value));
            hash.AppendData([0]);
        }
        switch (category)
        {
            case CleanCategory.AppCaches:
                foreach (var item in CacheItems)
                {
                    if (!item.IsSelected) continue;
                    Add($"c|{item.Entry.Key}|{string.Join("|", item.Paths)}");
                }
                break;
            case CleanCategory.DevGlobalCaches:
            case CleanCategory.DevDeep:
                bool global = category == CleanCategory.DevGlobalCaches;
                foreach (var key in DevIdentities(DevItems.Where(item => item.IsSelected
                             && (item.Section == DevSectionKind.GlobalCache) == global)))
                    Add(key);
                break;
            case CleanCategory.LargeFiles:
                foreach (var item in LargeFileItems)
                    if (item.IsSelected) Add($"l|{item.FullPath}");
                break;
            case CleanCategory.OneDrive:
                foreach (var item in OneDriveItems)
                    if (item.IsSelected) Add($"o|{item.FullPath}");
                break;
            case CleanCategory.Uninstaller:
                foreach (var item in InstalledApps)
                {
                    if (!item.IsSelected) continue;
                    var leftovers = string.Join("|", item.Leftovers.Select(leftover => leftover.Path));
                    Add($"a|{item.Key}|{item.InstallLocation}|{leftovers}");
                }
                foreach (var item in OrphanLeftovers)
                    if (item.IsSelected) Add($"r|{item.FullPath}");
                foreach (var item in CliTools)
                    if (item.IsSelected) Add($"t|{item.Path}");
                break;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static CleanCategory[] NormalizeSelectionCategories(IEnumerable<CleanCategory>? categories) =>
        (categories ?? []).Distinct().OrderBy(category => (int)category).ToArray();

    private (string Fingerprint, long Revision) CaptureSelectionState(IEnumerable<CleanCategory>? categories)
    {
        var normalized = NormalizeSelectionCategories(categories);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long revision = 0;
        lock (_selectionTrackingSync)
        {
            foreach (var category in normalized)
            {
                var fingerprint = _selectionCategoryFingerprints.GetValueOrDefault(category, "");
                revision = unchecked(revision * 31 + _selectionCategoryRevisions.GetValueOrDefault(category));
                hash.AppendData(Encoding.UTF8.GetBytes($"{(int)category}:{fingerprint}"));
                hash.AppendData([0]);
            }
        }
        return (Convert.ToHexString(hash.GetHashAndReset()), revision);
    }

    private static IReadOnlyList<VolumeIdentity> NormalizeAdmissionVolumes(IEnumerable<VolumeIdentity> volumes) =>
        volumes.Where(volume => !string.IsNullOrWhiteSpace(volume.Key))
            .GroupBy(volume => volume.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(volume => volume.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static bool SameVolumeSet(IReadOnlyList<VolumeIdentity> left, IReadOnlyList<VolumeIdentity> right) =>
        left.Count == right.Count
        && left.Select(volume => volume.Key).OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(right.Select(volume => volume.Key).OrderBy(key => key, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<VolumeIdentity> AllKnownVolumeIdentities(bool fresh)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in Drives)
        {
            if (!drive.IsAllDrives && drive.IsAvailable)
                roots.Add(drive.Key);
        }
        var scopeVolumes = GetScopeVolumes(_scopeSession.Current);
        foreach (var volume in scopeVolumes) roots.Add(volume.Identity.RootPath);
        if (roots.Count == 0)
            foreach (var root in PathScope.AvailableRoots()) roots.Add(root);
        var volumes = roots.Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(root => fresh ? VolumeIoGate.Shared.ResolveFresh(root) : VolumeIoGate.Shared.Resolve(root));
        return NormalizeAdmissionVolumes(volumes);
    }

    private IReadOnlyList<VolumeIdentity> ResolveAdmissionVolumes(
        IReadOnlyList<string> targetPaths, IEnumerable<VolumeIdentity>? explicitVolumes, bool unknownWriteSet, bool fresh)
    {
        var volumes = new List<VolumeIdentity>();
        if (explicitVolumes is not null) volumes.AddRange(explicitVolumes);
        foreach (var path in targetPaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            volumes.Add(fresh ? VolumeIoGate.Shared.ResolveFresh(path) : VolumeIoGate.Shared.Resolve(path));
        }
        if (unknownWriteSet) volumes.AddRange(AllKnownVolumeIdentities(fresh));
        return NormalizeAdmissionVolumes(volumes);
    }

    private static string FingerprintAdmissionTargets(IEnumerable<string>? targetValues, IReadOnlyList<VolumeIdentity> volumes)
    {
        var values = new List<string>();
        if (targetValues is not null)
        {
            foreach (var value in targetValues)
            {
                if (string.IsNullOrWhiteSpace(value)) continue;
                var trimmed = (PathScope.Normalize(value) ?? value.Trim()).TrimEnd('\\', '/').ToUpperInvariant();
                values.Add("p:" + trimmed);
            }
        }
        foreach (var volume in volumes)
        {
            values.Add("v:" + volume.Key.ToUpperInvariant() + "|" +
                (volume.RootPath ?? "").Trim().TrimEnd('\\', '/').ToUpperInvariant());
        }
        if (values.Count == 0) return "";
        values.Sort(StringComparer.Ordinal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var value in values)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(value));
            hash.AppendData([0]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal ConfirmationSnapshot CaptureAdmissionSnapshot(
        IEnumerable<string>? targetPaths,
        IEnumerable<string>? targetValues,
        IEnumerable<CleanCategory>? categories,
        IEnumerable<VolumeIdentity>? explicitVolumes,
        bool trackSelection,
        bool unknownWriteSet = false)
    {
        var context = CurrentScanContext;
        var categoryList = (categories ?? []).Distinct().OrderBy(category => (int)category).ToArray();
        var pathList = (targetPaths ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        var volumes = ResolveAdmissionVolumes(pathList, explicitVolumes, unknownWriteSet, fresh: true);
        var volumeKeys = volumes.Select(volume => volume.Key).ToArray();
        TryGetCompletedScanVector(context.Key, volumeKeys, categoryList, out var vector);
        var targetFingerprint = FingerprintAdmissionTargets(targetValues ?? pathList, volumes);
        var selection = trackSelection ? CaptureSelectionState(categoryList) : ("", 0L);
        return ConfirmationSnapshot.CaptureWithVector(ScopeRevision, context, ModeRevision, Mode,
            PermanentPolicy.CategoryVersion, trackSelection, selection.Item2, targetFingerprint,
            selection.Item1, vector);
    }

    internal bool ValidateConfirmationSnapshot(ConfirmationSnapshot snapshot, IReadOnlyList<string> targetPaths,
        IReadOnlyList<CleanCategory>? requiredCategories = null)
    {
        var required = requiredCategories ?? snapshot.ScanVersions?.Categories ?? [];
        var freshVolumes = ResolveAdmissionVolumes(targetPaths, null, false, fresh: true);
        return ValidateAdmissionSnapshot(snapshot, targetPaths, targetPaths, required, freshVolumes,
            null, false, snapshot.TrackSelection);
    }

    private bool ValidateAdmissionSnapshot(
        ConfirmationSnapshot snapshot,
        IReadOnlyList<string> targetPaths,
        IReadOnlyList<string> targetValues,
        IReadOnlyList<CleanCategory> requiredCategories,
        IReadOnlyList<VolumeIdentity> freshVolumes,
        IEnumerable<VolumeIdentity>? explicitVolumes,
        bool unknownWriteSet,
        bool trackSelection)
    {
        if (snapshot.ScopeRevision != ScopeRevision
            || !ReferenceEquals(CurrentScanContext, snapshot.Context)
            || !_scopeSession.IsCurrent(snapshot.Context)
            || snapshot.ModeRevision != ModeRevision
            || snapshot.Mode != Mode
            || snapshot.CategoryVersion != PermanentPolicy.CategoryVersion)
            return false;
        if (trackSelection != snapshot.TrackSelection) return false;
        if (trackSelection)
        {
            var selection = CaptureSelectionState(snapshot.ScanVersions?.Categories ?? requiredCategories);
            if (snapshot.SelectionRevision != selection.Revision
                || !string.Equals(snapshot.SelectionFingerprint, selection.Fingerprint, StringComparison.Ordinal))
                return false;
        }
        var fingerprint = FingerprintAdmissionTargets(targetValues, freshVolumes);
        if (!string.Equals(snapshot.TargetFingerprint, fingerprint, StringComparison.Ordinal)) return false;
        if (snapshot.ScanVersions is not { Complete: true } frozen) return false;
        foreach (var category in requiredCategories.Distinct())
            if (!frozen.Categories.Contains(category)) return false;
        var vectorVolumes = frozen.VolumeKeys.ToArray();
        if (!SameVolumeKeys(vectorVolumes, freshVolumes.Select(volume => volume.Key).ToArray())) return false;
        if (!TryGetCompletedScanVector(snapshot.Context.Key, vectorVolumes, frozen.Categories, out var current)) return false;
        return current.Complete && frozen.SameAs(current);
    }

    private static bool SameVolumeKeys(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count) return false;
        var rightSet = new HashSet<string>(right, StringComparer.OrdinalIgnoreCase);
        return left.All(rightSet.Contains);
    }

#if PURGE_UX_TEST
    internal async Task<bool> TestPrepareSelectionAsync(string path, Func<bool> afterDrain)
    {
        int calls = 0;
        if (!TryBeginWriteAdmission(new()
            {
                TargetPaths = [path], RequiredCategories = [CleanCategory.LargeFiles],
                VolumesStillMatch = () => ++calls == 1 || afterDrain(), RescanCategories = []
            }, out var admission) || admission is null) return false;
        using (admission) return await PrepareWriteAdmissionAsync(admission, CurrentScanContext.Token);
    }

    internal async Task<bool> TestWriteAsync(string path, Task finish, params CleanCategory[] refresh)
    {
        if (!TryBeginWriteAdmission(new() { TargetPaths = [path], TrackSelection = false, RescanCategories = refresh }, out var admission)
            || admission is null) return false;
        using (admission)
        {
            if (!await PrepareWriteAdmissionAsync(admission, CurrentScanContext.Token)) return false;
            admission.BeginWrite();
            await finish;
        }
        await admission.LocalRescanTask;
        return true;
    }
#endif

    internal sealed class AdmissionWriteRequest
    {
        internal IReadOnlyList<string> TargetPaths { get; init; } = [];
        internal IReadOnlyList<string>? TargetValues { get; init; }
        internal IReadOnlyList<VolumeIdentity>? ExplicitVolumes { get; init; }
        internal bool UnknownWriteSet { get; init; }
        internal IReadOnlyList<CleanCategory> RequiredCategories { get; init; } = [];
        internal IReadOnlyList<CleanCategory>? RescanCategories { get; init; }
        internal ConfirmationSnapshot? Snapshot { get; init; }
        internal bool TrackSelection { get; init; } = true;
        internal bool UseCrossProcessGate { get; init; } = true;
        internal bool RescanInterrupted { get; init; } = true;
        internal bool WaitDuplicateCheck { get; init; } = true;
        internal bool AllowDuringHomeRequest { get; init; }
        internal bool RescanSaveScanCache { get; init; } = true;
        internal Func<bool>? VolumesStillMatch { get; init; }
    }

    internal sealed class CleanWriteAdmission : IDisposable
    {
        private readonly PurgeStore _store;
        private readonly VolumeWriteLease _gateLease;
        private readonly CrossProcessCleanLease? _crossProcess;
        private int _begun;
        private int _disposed;

        internal CleanWriteAdmission(
            PurgeStore store,
            VolumeWriteLease gateLease,
            CrossProcessCleanLease? crossProcess,
            ConfirmationSnapshot snapshot,
            IReadOnlyList<VolumeIdentity> volumes,
            IReadOnlyList<VolumeIdentity> involvedVolumes,
            IReadOnlyList<string> targetPaths,
            IReadOnlyList<string> targetValues,
            IReadOnlyList<VolumeIdentity>? explicitVolumes,
            bool unknownWriteSet,
            bool trackSelection,
            IReadOnlyList<CleanCategory> requiredCategories,
            IReadOnlyList<CleanCategory> rescanCategories,
            IReadOnlyList<(string VolumeKey, CleanCategory Category)> interrupted,
            Func<bool>? volumesStillMatch,
            bool waitDuplicateCheck,
            bool allowDuringHomeRequest,
            bool rescanSaveScanCache)
        {
            _store = store;
            _gateLease = gateLease;
            _crossProcess = crossProcess;
            Snapshot = snapshot;
            Volumes = volumes;
            InvolvedVolumes = involvedVolumes;
            VolumeKeys = involvedVolumes.Select(volume => volume.Key).ToArray();
            LeaseVolumeKeys = volumes.Select(volume => volume.Key).ToArray();
            TargetPaths = targetPaths;
            TargetValues = targetValues;
            ExplicitVolumes = explicitVolumes;
            UnknownWriteSet = unknownWriteSet;
            TrackSelection = trackSelection;
            RequiredCategories = requiredCategories;
            RescanCategories = rescanCategories;
            Interrupted = interrupted;
            VolumesStillMatch = volumesStillMatch;
            WaitDuplicateCheck = waitDuplicateCheck;
            AllowDuringHomeRequest = allowDuringHomeRequest;
            RescanSaveScanCache = rescanSaveScanCache;
        }

        internal ConfirmationSnapshot Snapshot { get; }
        internal IReadOnlyList<VolumeIdentity> Volumes { get; }
        internal IReadOnlyList<VolumeIdentity> InvolvedVolumes { get; }
        internal IReadOnlyList<string> VolumeKeys { get; }
        internal IReadOnlyList<string> LeaseVolumeKeys { get; }
        internal IReadOnlyList<string> TargetPaths { get; }
        internal IReadOnlyList<string> TargetValues { get; }
        internal IReadOnlyList<VolumeIdentity>? ExplicitVolumes { get; }
        internal bool UnknownWriteSet { get; }
        internal bool TrackSelection { get; }
        internal IReadOnlyList<CleanCategory> RequiredCategories { get; }
        internal IReadOnlyList<CleanCategory> RescanCategories { get; }
        internal IReadOnlyList<(string VolumeKey, CleanCategory Category)> Interrupted { get; }
        internal Func<bool>? VolumesStillMatch { get; }
        internal bool WaitDuplicateCheck { get; }
        internal bool AllowDuringHomeRequest { get; }
        internal bool RescanSaveScanCache { get; }
        internal VolumeWriteLease GateLease => _gateLease;
        internal CrossProcessCleanLease? CrossProcessLease => _crossProcess;
        internal bool ExternalExitUnconfirmed { get; set; }
        internal bool HasBegun => Volatile.Read(ref _begun) != 0;
        internal bool IsReleased => Volatile.Read(ref _disposed) != 0;
        internal bool BeginWrite() => Interlocked.Exchange(ref _begun, 1) == 0;
        internal IDisposable EnterOwnership() => _gateLease.EnterOwnership();
        internal Task LocalRescanTask { get; set; } = Task.CompletedTask;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _store.ReleaseWriteAdmission(this);
        }
    }

    private bool TryBeginWriteAdmission(AdmissionWriteRequest request, out CleanWriteAdmission? admission)
    {
        admission = null;
        if (!HasActiveDrives || Volatile.Read(ref _exitRequested) != 0) return false;
        EnsureScanContext();
        var context = CurrentScanContext;
        if (!_scopeSession.IsCurrent(context)) return false;
        var targetPaths = (request.TargetPaths ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        var targetValues = request.TargetValues?.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray() ?? targetPaths;
        var requiredCategories = (request.RequiredCategories ?? []).Distinct().ToArray();
        var involvedList = new List<VolumeIdentity>();
        IReadOnlyList<VolumeIdentity>? captureExplicit = request.ExplicitVolumes;
        if (request.UnknownWriteSet)
        {
            EnsureScanContext();
            var scopeVolumes = GetScopeVolumes(_scopeSession.Current).Select(volume => volume.Identity).ToArray();
            involvedList.AddRange(scopeVolumes);
            captureExplicit ??= scopeVolumes;
        }
        if (request.ExplicitVolumes is not null) involvedList.AddRange(request.ExplicitVolumes);
        foreach (var path in targetPaths)
            involvedList.Add(VolumeIoGate.Shared.ResolveFresh(path));
        var involvedVolumes = NormalizeAdmissionVolumes(involvedList);
        var leaseVolumes = request.UnknownWriteSet
            ? NormalizeAdmissionVolumes(involvedVolumes.Concat(AllKnownVolumeIdentities(true)))
            : involvedVolumes;
        if (leaseVolumes.Any(volume => !volume.HasPhysicalIdentity)) return false;
        ConfirmationSnapshot snapshot;
        if (request.Snapshot is { } provided)
        {
            snapshot = provided;
            if (!ValidateAdmissionSnapshot(snapshot, targetPaths, targetValues, requiredCategories,
                involvedVolumes, captureExplicit, false, request.TrackSelection))
                return false;
        }
        else
        {
            snapshot = CaptureAdmissionSnapshot(targetPaths, targetValues, requiredCategories,
                captureExplicit, request.TrackSelection, unknownWriteSet: false);
            if (!ValidateAdmissionSnapshot(snapshot, targetPaths, targetValues, requiredCategories,
                involvedVolumes, captureExplicit, false, request.TrackSelection))
                return false;
        }
        if (request.VolumesStillMatch is { } matcher)
        {
            try { if (!matcher()) return false; }
            catch { return false; }
        }

        lock (_operationGate)
        {
            if (_writeOperationActive || Volatile.Read(ref _exitRequested) != 0
                || IsCleaning || ActiveClean is not null || _writeLease is not null)
                return false;
            _writeOperationActive = true;
        }

        CrossProcessCleanLease? cross = null;
        VolumeWriteLease? gateLease = null;
        var succeeded = false;
        try
        {
            if (request.UseCrossProcessGate)
            {
                cross = VolumeIoGate.TryEnterCrossProcessClean();
                if (cross is null) return false;
            }
            gateLease = VolumeIoGate.Shared.TryReserveWrite(leaseVolumes);
            if (gateLease is null) return false;
            bool aborted;
            lock (_operationGate)
            {
                aborted = Volatile.Read(ref _exitRequested) != 0;
                if (!aborted)
                {
                    _writeLease = gateLease;
                }
            }
            if (aborted) return false;

            bool waitDuplicate = request.WaitDuplicateCheck && DuplicateOverlaps(gateLease.VolumeKeys);
            if (waitDuplicate) BeginCancelDuplicateCheckForWrite();
            var interrupted = request.RescanInterrupted && gateLease.VolumeKeys.Count > 0
                ? CancelScanSlotsForVolumes(gateLease.VolumeKeys)
                : Array.Empty<(string VolumeKey, CleanCategory Category)>();
            var rescanCategories = (request.RescanCategories ?? request.RequiredCategories ?? [])
                .Distinct()
                .ToArray();
            admission = new CleanWriteAdmission(this, gateLease, cross, snapshot, leaseVolumes,
                involvedVolumes, targetPaths, targetValues, captureExplicit, request.UnknownWriteSet,
                request.TrackSelection, requiredCategories, rescanCategories, interrupted,
                request.VolumesStillMatch, waitDuplicate, request.AllowDuringHomeRequest,
                request.RescanSaveScanCache);
            succeeded = true;
            return true;
        }
        finally
        {
            if (!succeeded)
            {
                if (gateLease is not null)
                {
                    lock (_operationGate)
                    {
                        if (ReferenceEquals(_writeLease, gateLease))
                        {
                            _writeLease = null;
                        }
                    }
                    gateLease.Dispose();
                }
                cross?.Dispose();
                lock (_operationGate)
                {
                    _writeLease = null;
                    _writeOperationActive = false;
                }
            }
        }
    }

    internal async Task<bool> PrepareWriteAdmissionAsync(CleanWriteAdmission admission, CancellationToken token)
    {
        bool ready;
        try
        {
            if (admission.WaitDuplicateCheck)
                await WaitForDuplicateThreadExitAsync().ConfigureAwait(false);
            await admission.GateLease.WaitForReadsDrainedAsync(token).ConfigureAwait(false);
            ready = Volatile.Read(ref _exitRequested) == 0;
            if (ready && admission.VolumesStillMatch is { } matcher)
            {
                try { ready = matcher(); }
                catch { ready = false; }
            }
            if (ready)
            {
                var freshVolumes = ResolveAdmissionVolumes(admission.TargetPaths, admission.ExplicitVolumes,
                    unknownWriteSet: false, fresh: true);
                ready = SameVolumeSet(freshVolumes, admission.InvolvedVolumes)
                    && ValidateAdmissionSnapshot(admission.Snapshot, admission.TargetPaths, admission.TargetValues,
                        admission.RequiredCategories, freshVolumes, admission.ExplicitVolumes,
                        false, admission.TrackSelection);
            }
        }
        catch (OperationCanceledException)
        {
            ready = false;
        }
        return ready;
    }

    internal bool ValidateWriteAdmissionNow(CleanWriteAdmission admission)
    {
        if (admission.IsReleased || Volatile.Read(ref _exitRequested) != 0) return false;
        if (admission.VolumesStillMatch is { } matcher)
        {
            try { if (!matcher()) return false; }
            catch { return false; }
        }
        var freshVolumes = ResolveAdmissionVolumes(admission.TargetPaths, admission.ExplicitVolumes,
            unknownWriteSet: false, fresh: true);
        if (!SameVolumeSet(freshVolumes, admission.InvolvedVolumes)) return false;
        return ValidateAdmissionSnapshot(admission.Snapshot, admission.TargetPaths, admission.TargetValues,
            admission.RequiredCategories, freshVolumes, admission.ExplicitVolumes,
            false, admission.TrackSelection);
    }

    private void ReleaseWriteAdmission(CleanWriteAdmission admission)
    {
        SlotKey[] deferred = [];
        var invalidate = admission.HasBegun;
        var volumeKeys = admission.VolumeKeys;
        var rescanCategories = admission.RescanCategories;
        try
        {
            if (invalidate)
            {
                if (admission.ExternalExitUnconfirmed)
                {
                    InvalidateCleanVolumes(admission.LeaseVolumeKeys);
                    RemoveCachedSnapshotsForVolumes(admission.LeaseVolumeKeys);
                    try { File.Delete(Path.Combine(AppData.Folder, "scan-cache.json")); }
                    catch (Exception ex) { App.LogCrash("Invalidate scan cache", ex); }
                    InvalidateDuplicateCheck(clearMarkers: true);
                    ResetVolumePhases();
                    LastScan = null;
                    foreach (var category in NamedCleanSlots)
                    {
                        ClearCategoryResults(category);
                        SetSlotPhase(category, ScanPhase.NotScanned);
                    }
                    RefreshAllFilteredViews();
                    SetScanNotice(ScanNotice.Incomplete);
                    NotifyScanState();
                }
                else if (rescanCategories.Count > 0 && volumeKeys.Count > 0)
                    InvalidateCleanVolumes(volumeKeys, rescanCategories);
                RemoveCachedSnapshotsForVolumes(admission.LeaseVolumeKeys);
            }
        }
        finally
        {
            admission.GateLease.Dispose();
            admission.CrossProcessLease?.Dispose();
            lock (_operationGate)
            {
                if (ReferenceEquals(_writeLease, admission.GateLease))
                {
                    if (ReferenceEquals(CurrentScanContext, _deferredContext))
                        deferred = _deferredSlots.ToArray();
                    if (admission.ExternalExitUnconfirmed)
                    {
                        _pendingScan?.Completion.TrySetResult(false);
                        _pendingScan = null;
                    }
                    _deferredSlots.Clear();
                    _deferredContext = null;
                    _writeLease = null;
                    _writeOperationActive = false;
                }
            }
        }
        if (Volatile.Read(ref _exitRequested) != 0) return;
        if (admission.ExternalExitUnconfirmed) return;
        // A rejected confirmation must also restart any scans already interrupted.
        var affected = admission.Interrupted.Concat(deferred.Select(s => (s.VolumeKey, s.Category)));
        if (invalidate)
            affected = affected.Concat(volumeKeys.SelectMany(key =>
                rescanCategories.Select(category => (VolumeKey: key, Category: category))));
        var distinct = affected.Distinct().ToArray();
        var groups = distinct.Where(pair => pair.Category != CleanCategory.Optimization)
            .GroupBy(pair => pair.VolumeKey, StringComparer.OrdinalIgnoreCase);
        var tasks = groups.Select(group =>
            ScheduleLocalRescanAfterWrite([group.Key], group.Select(pair => pair.Category).Distinct().ToArray(),
                admission.AllowDuringHomeRequest, admission.RescanSaveScanCache)).ToList();
        if (distinct.Any(pair => pair.Category == CleanCategory.Optimization))
            tasks.Add(ScheduleLocalRescanAfterWrite(GetScopeVolumeKeys(CurrentScanContext),
                [CleanCategory.Optimization], admission.AllowDuringHomeRequest, admission.RescanSaveScanCache));
        admission.LocalRescanTask = Task.WhenAll(tasks);
    }

    private void RemoveCachedSnapshotsForVolumes(IReadOnlyCollection<string> volumeKeys)
    {
        if (volumeKeys.Count == 0) return;
        var keys = new HashSet<string>(volumeKeys, StringComparer.OrdinalIgnoreCase);
        _scopeCache.RemoveWhere(snapshot => snapshot.VolumeKeys.Any(key => keys.Contains(key)));
    }

    private Task ScheduleLocalRescanAfterWrite(IReadOnlyList<string> volumeKeys,
        IReadOnlyList<CleanCategory> categories, bool allowDuringHomeRequest, bool saveScanCache)
    {
        if (Volatile.Read(ref _exitRequested) != 0) return Task.CompletedTask;
        var context = CurrentScanContext;
        if (!_scopeSession.IsCurrent(context)) return Task.CompletedTask;
        var scopeKeys = GetScopeVolumeKeys(context);
        var targetKeys = volumeKeys.Where(key => scopeKeys.Contains(key, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (targetKeys.Length == 0 || categories.Count == 0) return Task.CompletedTask;
        return OnUiAsync(() =>
        {
            if (Volatile.Read(ref _exitRequested) != 0 || !_scopeSession.IsCurrent(context))
                return Task.CompletedTask;
            return TryRefreshInActiveBatch(context, targetKeys, categories, saveScanCache)
                ?? StartScanBatchAsync(context, categories, allowDuringHomeRequest,
                saveScanCache: saveScanCache, volumeFilter: targetKeys);
        }).Unwrap();
    }

    internal bool CanAdmitWrite(IReadOnlyList<string> targetPaths, IReadOnlyList<CleanCategory> requiredCategories,
        bool requireDuplicateStable = false, IEnumerable<VolumeIdentity>? extraVolumes = null)
    {
        if (!HasActiveDrives || !HasValidScanContext || IsCleaning || ActiveClean is not null
            || IsWriteOperationActive || Volatile.Read(ref _exitRequested) != 0)
            return false;
        var context = CurrentScanContext;
        if (context.Token.IsCancellationRequested) return false;
        var categories = requiredCategories.Distinct().OrderBy(category => (int)category).ToArray();
        var volumes = ResolveAdmissionVolumes(targetPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), extraVolumes, false, fresh: false);
        if (requireDuplicateStable && DuplicateOverlaps(volumes.Select(volume => volume.Key))) return false;
        if (categories.Length == 0) return true;
        if (volumes.Count == 0) return false;
        return TryGetCompletedScanVector(context.Key, volumes.Select(volume => volume.Key), categories, out var vector)
            && vector.Complete;
    }

    internal IReadOnlyList<VolumeIdentity> ScopeVolumeIdentities()
    {
        EnsureScanContext();
        return GetScopeVolumes(_scopeSession.Current).Select(volume => volume.Identity).ToArray();
    }

    internal bool CanCleanSelectedCaches()
    {
        var selected = CacheItems.Where(item => item.IsSelected && item.CanSelect).ToList();
        return selected.Count > 0 && CanAdmitWrite(CacheTargetPaths(selected), [CleanCategory.AppCaches]);
    }

    internal bool CanCleanSelectedDev()
    {
        var selected = SelectedDevItems.ToList();
        if (selected.Count == 0) return false;
        var categories = AdmissionDevCategories(selected);
        if (categories.Count == 0) return false;
        var paths = Mode == CleanupMode.Safe
            ? SafeAdmissionTargetPaths([], selected)
            : selected.SelectMany(item => item.Paths).ToList();
        return CanAdmitWrite(paths, categories);
    }

    internal bool CanCleanSelectedLargeFiles()
    {
        var selected = LargeFileItems.Where(item => item.IsSelected).ToList();
        return selected.Count > 0
            && CanAdmitWrite(selected.Select(item => item.FullPath).ToList(),
                [CleanCategory.LargeFiles], requireDuplicateStable: true);
    }

    internal bool CanEvictLargeFile(LargeFileItem item)
    {
        if (!item.IsOneDriveSynced || !CreateScope().CanDelete(item.FullPath)) return false;
        return CanAdmitWrite([item.FullPath], [CleanCategory.LargeFiles], requireDuplicateStable: true);
    }

    private List<string> StartupToggleTargetPaths(StartupAppItem item)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.ExecutablePath) && File.Exists(item.ExecutablePath))
            paths.Add(item.ExecutablePath);
        else if (!item.IsPackagedTask && !string.IsNullOrWhiteSpace(item.RevealPath) && File.Exists(item.RevealPath))
            paths.Add(item.RevealPath!);
        return paths;
    }

    internal bool CanToggleStartup(StartupAppItem item)
    {
        if (IsChangingStartup || OptimizationPhase == ScanPhase.Scanning || !item.CanToggle) return false;
        return CanAdmitWrite(StartupToggleTargetPaths(item), []);
    }

    internal bool CanEvictOneDriveItem(OneDriveFileItem item)
    {
        if (!item.CanEvictLocalCopy || !CreateScope().CanDelete(item.FullPath)) return false;
        return CanAdmitWrite([item.FullPath], [CleanCategory.OneDrive], requireDuplicateStable: true);
    }

    internal bool CanEvictSelectedOneDrive()
    {
        var scope = CreateScope();
        var targets = OneDriveItems.Where(item => item.IsSelected && item.CanEvictLocalCopy && scope.CanDelete(item.FullPath)).ToList();
        return targets.Count > 0 && CanAdmitWrite(targets.Select(item => item.FullPath).ToList(),
            [CleanCategory.OneDrive], requireDuplicateStable: true);
    }

    internal bool CanCleanSelectedOneDrive()
    {
        var selected = OneDriveItems.Where(item => item.IsSelected).ToList();
        return selected.Count > 0 && CanAdmitWrite(selected.Select(item => item.FullPath).ToList(),
            [CleanCategory.OneDrive], requireDuplicateStable: true);
    }

    internal bool CanOpenUninstallReview(IReadOnlyList<InstalledAppItem> apps, UninstallCleanupPlan? plan = null)
    {
        if (apps.Count == 0) return false;
        var extraVolumes = IsExternalUninstallBatch(apps) ? ScopeVolumeIdentities() : null;
        if (plan is not null)
        {
            var paths = UninstallAdmissionTargetPaths(apps, plan);
            var categories = new List<CleanCategory> { CleanCategory.Uninstaller };
            if (plan.CleanableCaches.Count > 0) categories.Add(CleanCategory.AppCaches);
            return CanAdmitWrite(paths, categories, extraVolumes: extraVolumes);
        }
        var targetPaths = apps.SelectMany(app => new[] { app.InstallLocation }
            .Concat(app.Leftovers.Select(leftover => leftover.Path)))
            .Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path!).ToList();
        return CanAdmitWrite(targetPaths, [CleanCategory.Uninstaller], extraVolumes: extraVolumes);
    }

    internal bool CanLaunchUninstaller(InstalledAppItem app) =>
        app is { CanUninstall: true } && CanOpenUninstallReview([app]);

    internal bool CanCleanSelectedUninstallCurrentTab()
    {
        if (UninstallSubTab == UninstallerSubTab.InstalledApps)
        {
            var picked = InstalledApps.Where(app => app.IsSelected).ToList();
            return picked.Count > 0 && CanOpenUninstallReview(picked);
        }
        var targets = UninstallCleanupTargets(UninstallSubTab);
        return targets.Count > 0 && CanAdmitWrite(targets.Select(pair => pair.Path).ToList(),
            [CleanCategory.Uninstaller]);
    }

    internal bool CanInteractUninstaller => HasActiveDrives && !IsCleaning && ActiveClean is null
        && !IsWriteOperationActive && Volatile.Read(ref _exitRequested) == 0;

    internal bool CanRunMaintenanceTask(MaintenanceTaskItem task) =>
        task.CanRun && CanAdmitWrite(MaintenanceTargetPaths(task.Id), []);

    internal bool CanRunSelectedMaintenance()
    {
        var picked = MaintenanceTasks.Where(task => task.IsSelected).ToList();
        if (picked.Count == 0) return false;
        return CanAdmitWrite(picked.SelectMany(task => MaintenanceTargetPaths(task.Id)).ToList(), []);
    }

    internal bool CanAdmitTrashAction(bool restore)
    {
        _ = restore;
        return HasActiveDrives && !IsCleaning && ActiveClean is null
            && !IsWriteOperationActive && Volatile.Read(ref _exitRequested) == 0;
    }

    internal bool CanOpenResultTrash(CleanOutcome? outcome) =>
        outcome is not null && Mode == CleanupMode.Careful
        && CleanResultCta.ShouldShowEmptyButton(outcome, Mode) && CanAdmitTrashAction(false);
}
