using Microsoft.EntityFrameworkCore;
using Visage.Api.Data;
using Visage.Api.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace Visage.Api.Services;

/// <summary>
/// Owns the filesystem side of a shoot project.
///
/// Spec contracts (see Section 3.3 + Section 5):
///   • Filesystem is the source of truth; SQLite is a projection.
///   • _originals/ is created once and NEVER modified after that.
///   • All stored paths are RELATIVE to the shoot root.
///   • Every file move goes through this service and is logged in FileTransaction.
///   • FileSystemWatcher reconciles external edits back into SQLite.
/// </summary>
public class FilesystemService
{
    public const string OriginalsFolder     = "_originals";
    public const string UncategorizedFolder = "99_Uncategorized";
    public const string FaceRepsFolder      = "_faces";

    private static readonly string[] SupportedExtensions =
        { ".jpg", ".jpeg", ".png" };

    private readonly VisageDbContext        _db;
    private readonly IHubContext<ProcessingHub>  _hub;
    private readonly ILogger<FilesystemService>  _log;
    private readonly ProcessingStateService      _state;

    // Keep one watcher per project so we can stop on delete.
    private readonly Dictionary<int, FileSystemWatcher> _watchers = new();

    public FilesystemService(
        VisageDbContext db,
        IHubContext<ProcessingHub> hub,
        ILogger<FilesystemService> log,
        ProcessingStateService state)
    {
        _db    = db;
        _hub   = hub;
        _log   = log;
        _state = state;
    }

    /// <summary>
    /// Called after a project is created. Copies source images into _originals/
    /// (if not already present) and inserts a Photo row per file.
    /// Creates 99_Uncategorized and puts everything there initially.
    /// </summary>
    public async Task InitialiseAsync(Project project, CancellationToken ct)
    {
        var root      = project.RootPath;
        var originals = Path.Combine(root, OriginalsFolder);
        var uncat     = Path.Combine(root, UncategorizedFolder);

        Directory.CreateDirectory(originals);
        Directory.CreateDirectory(uncat);

        // Step 1: Move any loose source files at the root into _originals/.
        // Move (not copy) so the root-level originals disappear — only _originals/ and
        // sorted folders will exist after processing. If _originals already has the file
        // (e.g. project re-created over the same root), leave both in place so nothing is lost.
        foreach (var src in Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly))
        {
            if (!IsSupported(src)) continue;

            var dst = Path.Combine(originals, Path.GetFileName(src));
            if (!File.Exists(dst))
            {
                File.Move(src, dst);
                _log.LogInformation("Moved to _originals: {File}", Path.GetFileName(src));
            }
        }

        // Step 2: Ensure the Uncategorized cluster exists in DB.
        var uncatCluster = await _db.Clusters
            .FirstOrDefaultAsync(c => c.ProjectId == project.Id && c.Name == UncategorizedFolder, ct);

        if (uncatCluster is null)
        {
            uncatCluster = new Cluster
            {
                ProjectId = project.Id,
                Name      = UncategorizedFolder,
                SortIndex = 99,
                Kind      = "uncategorized",
            };
            _db.Clusters.Add(uncatCluster);
            await _db.SaveChangesAsync(ct);
        }

        // Step 3: For every file in _originals/, place a working copy in Uncategorized
        // (if not already there) and record a Photo row.
        foreach (var orig in Directory.EnumerateFiles(originals))
        {
            if (!IsSupported(orig)) continue;

            var fileName = Path.GetFileName(orig);
            var working  = Path.Combine(uncat, fileName);
            if (!File.Exists(working))
                File.Copy(orig, working);

            var rel = Path.Combine(UncategorizedFolder, fileName)
                          .Replace('\\', '/');

            var exists = await _db.Photos
                .AnyAsync(p => p.ProjectId == project.Id && p.RelativePath == rel, ct);

            if (!exists)
            {
                var info  = new FileInfo(working);
                var photo = new Photo
                {
                    ProjectId    = project.Id,
                    ClusterId    = uncatCluster.Id,
                    RelativePath = rel,
                    FileName     = fileName,
                    SizeBytes    = info.Length,
                };
                _db.Photos.Add(photo);
                // Seed the primary PhotoCluster membership so the many-to-many
                // join is the single source of truth from day one.
                _db.PhotoClusters.Add(new PhotoCluster
                {
                    Photo     = photo,
                    Cluster   = uncatCluster,
                    IsPrimary = true,
                });
            }
        }

        await _db.SaveChangesAsync(ct);

        StartWatching(project);
    }

    /// <summary>
    /// Moves a photo from its current cluster to a target cluster.
    /// Spec: disk write first, then SQLite, then audit log.
    /// </summary>
    public async Task<Photo> MovePhotoAsync(int photoId, int targetClusterId, CancellationToken ct, bool saveChanges = true)
    {
        var photo = await _db.Photos
            .Include(p => p.Project)
            .FirstOrDefaultAsync(p => p.Id == photoId, ct)
            ?? throw new InvalidOperationException($"Photo {photoId} not found");

        var target = await _db.Clusters
            .FirstOrDefaultAsync(c => c.Id == targetClusterId && c.ProjectId == photo.ProjectId, ct)
            ?? throw new InvalidOperationException($"Cluster {targetClusterId} not found");

        var root    = photo.Project.RootPath;
        var fromAbs = Path.Combine(root, photo.RelativePath);
        var toRel   = Path.Combine(target.Name, photo.FileName).Replace('\\', '/');
        var toAbs   = Path.Combine(root, toRel);

        if (string.Equals(fromAbs, toAbs, StringComparison.OrdinalIgnoreCase))
            return photo;

        Directory.CreateDirectory(Path.GetDirectoryName(toAbs)!);

        // Disk first
        File.Move(fromAbs, toAbs, overwrite: false);

        // Then DB
        var fromRel      = photo.RelativePath;
        var oldClusterId = photo.ClusterId;
        photo.ClusterId    = target.Id;
        photo.RelativePath = toRel;

        // Keep the many-to-many join in sync with the disk home.
        // 1. Demote the old primary row (if any).
        // 2. Promote an existing (photo, target) row to primary if it exists —
        //    this is what happens when a VIP-member photo is moved into the
        //    same VIP cluster — or insert a fresh primary row otherwise.
        if (oldClusterId is int oldCid && oldCid != target.Id)
        {
            var oldPrimary = await _db.PhotoClusters.FirstOrDefaultAsync(
                pc => pc.PhotoId == photo.Id && pc.ClusterId == oldCid && pc.IsPrimary, ct);
            if (oldPrimary is not null)
                _db.PhotoClusters.Remove(oldPrimary);
        }

        var existingForTarget = await _db.PhotoClusters.FirstOrDefaultAsync(
            pc => pc.PhotoId == photo.Id && pc.ClusterId == target.Id, ct);

        if (existingForTarget is null)
        {
            _db.PhotoClusters.Add(new PhotoCluster
            {
                PhotoId   = photo.Id,
                ClusterId = target.Id,
                IsPrimary = true,
            });
        }
        else if (!existingForTarget.IsPrimary)
        {
            existingForTarget.IsPrimary = true;
        }

        _db.FileTransactions.Add(new FileTransaction
        {
            ProjectId        = photo.ProjectId,
            PhotoId          = photo.Id,
            Operation        = "move",
            FromRelativePath = fromRel,
            ToRelativePath   = toRel,
        });

        if (saveChanges)
            await _db.SaveChangesAsync(ct);
        return photo;
    }

    /// <summary>
    /// Reverses the most-recent active FileTransaction for this project.
    /// </summary>
    public async Task<bool> UndoLastAsync(int projectId, CancellationToken ct)
    {
        var tx = await _db.FileTransactions
            .Where(t => t.ProjectId == projectId && t.Active)
            .OrderByDescending(t => t.OccurredAt)
            .FirstOrDefaultAsync(ct);

        if (tx is null) return false;

        var project = await _db.Projects.FindAsync(new object?[] { projectId }, ct)
            ?? throw new InvalidOperationException("Project missing");

        var fromAbs = Path.Combine(project.RootPath, tx.FromRelativePath);
        var toAbs   = Path.Combine(project.RootPath, tx.ToRelativePath);

        if (File.Exists(toAbs))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fromAbs)!);
            File.Move(toAbs, fromAbs, overwrite: false);
        }

        if (tx.PhotoId is int pid)
        {
            var photo = await _db.Photos.FindAsync(new object?[] { pid }, ct);
            if (photo is not null)
            {
                var previousClusterId = photo.ClusterId;
                photo.RelativePath = tx.FromRelativePath;
                // ClusterId reconciliation: look up cluster by folder name of fromRelativePath
                var folder = Path.GetDirectoryName(tx.FromRelativePath)?.Replace('\\', '/') ?? "";
                var cluster = await _db.Clusters.FirstOrDefaultAsync(
                    c => c.ProjectId == projectId && c.Name == folder, ct);
                photo.ClusterId = cluster?.Id;

                // Roll back the primary PhotoCluster row to match. If the undo
                // lands on a cluster where a non-primary (VIP) row already
                // exists, promote it; otherwise insert a fresh primary row.
                if (previousClusterId is int prevId && prevId != photo.ClusterId)
                {
                    var prevPrimary = await _db.PhotoClusters.FirstOrDefaultAsync(
                        pc => pc.PhotoId == photo.Id && pc.ClusterId == prevId && pc.IsPrimary, ct);
                    if (prevPrimary is not null)
                        _db.PhotoClusters.Remove(prevPrimary);
                }

                if (photo.ClusterId is int newPrimaryClusterId)
                {
                    var existing = await _db.PhotoClusters.FirstOrDefaultAsync(
                        pc => pc.PhotoId == photo.Id && pc.ClusterId == newPrimaryClusterId, ct);
                    if (existing is null)
                    {
                        _db.PhotoClusters.Add(new PhotoCluster
                        {
                            PhotoId   = photo.Id,
                            ClusterId = newPrimaryClusterId,
                            IsPrimary = true,
                        });
                    }
                    else if (!existing.IsPrimary)
                    {
                        existing.IsPrimary = true;
                    }
                }
            }
        }

        tx.Active = false;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Spec §3.3: "On project open, always reconcile SQLite against actual disk state."
    ///
    /// Rules:
    ///   • Files on disk that are not in SQLite → added to 99_Uncategorized cluster.
    ///   • Photo rows whose file no longer exists on disk → RelativePath set to null
    ///     (marked missing) so the UI can show a warning rather than a broken thumbnail.
    ///   • Does NOT touch _originals/ — that folder is read-only by spec.
    /// </summary>
    public const string MissingPrefix = "__missing__/";

    public async Task ReconcileAsync(Project project, CancellationToken ct)
    {
        var root = project.RootPath;
        if (!Directory.Exists(root)) return;

        // Get or create the Uncategorized cluster
        var uncatCluster = await _db.Clusters
            .FirstOrDefaultAsync(c => c.ProjectId == project.Id && c.Name == UncategorizedFolder, ct);

        if (uncatCluster is null)
        {
            uncatCluster = new Cluster
            {
                ProjectId = project.Id,
                Name      = UncategorizedFolder,
                SortIndex = 99,
                Kind      = "uncategorized",
            };
            _db.Clusters.Add(uncatCluster);
            await _db.SaveChangesAsync(ct);
        }

        // Materialize disk enumeration once — outside _originals/ — and build
        // both relPath set and filename lookup so we can recover photos whose
        // files have moved under new paths (e.g. after clustering).
        var diskRelSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var diskByFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var absPath in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (!IsSupported(absPath)) continue;
            var rel = Path.GetRelativePath(root, absPath).Replace('\\', '/');
            if (rel.StartsWith($"{OriginalsFolder}/", StringComparison.OrdinalIgnoreCase)) continue;
            if (rel.StartsWith($"{FaceRepsFolder}/",  StringComparison.OrdinalIgnoreCase)) continue;

            diskRelSet.Add(rel);
            // First occurrence wins; _originals is excluded and the working
            // copy elsewhere is what we want to resolve to.
            diskByFileName.TryAdd(Path.GetFileName(absPath), rel);
        }

        // Load all project photos once so we can match by filename.
        var allPhotos = await _db.Photos
            .Where(p => p.ProjectId == project.Id)
            .ToListAsync(ct);

        var photoByFileName = allPhotos
            .GroupBy(p => p.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var dbRelPaths = allPhotos
            .Where(p => p.RelativePath != null &&
                        !p.RelativePath.StartsWith(MissingPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.RelativePath!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Pass 1: disk files not yet in DB. If filename matches a photo already
        // tracked (likely moved on disk), update its RelativePath instead of
        // inserting a duplicate row. Otherwise add to Uncategorized.
        foreach (var relPath in diskRelSet)
        {
            if (dbRelPaths.Contains(relPath)) continue;

            var fileName = Path.GetFileName(relPath);
            if (photoByFileName.TryGetValue(fileName, out var existing))
            {
                if (!string.Equals(existing.RelativePath, relPath, StringComparison.OrdinalIgnoreCase))
                {
                    _log.LogInformation(
                        "Reconcile: relocating photo {Id} {Old} → {New}",
                        existing.Id, existing.RelativePath, relPath);
                    existing.RelativePath = relPath;
                }
                continue;
            }

            _log.LogInformation("Reconcile: adding untracked file {Rel}", relPath);
            var info  = new FileInfo(Path.Combine(root, relPath));
            var photo = new Photo
            {
                ProjectId    = project.Id,
                ClusterId    = uncatCluster.Id,
                RelativePath = relPath,
                FileName     = fileName,
                SizeBytes    = info.Length,
            };
            _db.Photos.Add(photo);
            _db.PhotoClusters.Add(new PhotoCluster
            {
                Photo     = photo,
                Cluster   = uncatCluster,
                IsPrimary = true,
            });
            photoByFileName[fileName] = photo;
        }

        // Pass 2: photos in DB whose file isn't at the recorded path.
        foreach (var photo in allPhotos)
        {
            if (photo.RelativePath is null) continue;
            if (photo.RelativePath.StartsWith($"{OriginalsFolder}/", StringComparison.OrdinalIgnoreCase)) continue;

            var wasMissing = photo.RelativePath.StartsWith(MissingPrefix, StringComparison.OrdinalIgnoreCase);
            if (!wasMissing && diskRelSet.Contains(photo.RelativePath)) continue;

            // Try to recover by filename — clustering/manual moves land here.
            if (diskByFileName.TryGetValue(photo.FileName, out var recoveredRel) &&
                !string.Equals(recoveredRel, photo.RelativePath, StringComparison.OrdinalIgnoreCase))
            {
                _log.LogInformation(
                    "Reconcile: recovered photo {Id} at {Rel}", photo.Id, recoveredRel);
                photo.RelativePath = recoveredRel;
                continue;
            }

            // Truly missing. Only warn on the transition so we don't spam the log
            // every time the project is opened.
            if (!wasMissing)
            {
                _log.LogWarning(
                    "Reconcile: photo {Id} file missing on disk ({Rel})",
                    photo.Id, photo.RelativePath);
                photo.RelativePath = $"{MissingPrefix}{photo.FileName}";
            }
        }

        await _db.SaveChangesAsync(ct);

        // Start watcher if not already watching
        StartWatching(project);
    }

    // ── FileSystemWatcher ───────────────────────────────────────────────────

    private void StartWatching(Project project)
    {
        if (_watchers.ContainsKey(project.Id)) return;

        var w = new FileSystemWatcher(project.RootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
            EnableRaisingEvents = true,
        };

        var projectId = project.Id;
        w.Created += (_, e) => _ = NotifyChangedAsync(projectId, "created", e.FullPath);
        w.Deleted += (_, e) => _ = NotifyChangedAsync(projectId, "deleted", e.FullPath);
        w.Renamed += (_, e) => _ = NotifyChangedAsync(projectId, "renamed", e.FullPath);

        _watchers[project.Id] = w;
    }

    private async Task NotifyChangedAsync(int projectId, string kind, string path)
    {
        // During an active sort the pipeline moves hundreds of files. Emitting a
        // SignalR event per move floods the thread pool with concurrent sends and
        // starves UI requests. The UI already refreshes when the pipeline sends
        // ClusterReady / ProcessingProgress events, so suppress individual
        // filesystem events while the pipeline owns the project.
        if (_state.IsRunning(projectId)) return;
        try
        {
            await _hub.Clients.All.SendAsync("FilesystemChanged", new { projectId, kind, path });
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed to push FilesystemChanged event");
        }
    }

    private static bool IsSupported(string file) =>
        SupportedExtensions.Contains(Path.GetExtension(file).ToLowerInvariant());
}
