using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Visage.Api.Data;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

public record PhotoSummary(int Id, string FileName, int? ClusterId, bool IsPicked = false, bool IsRejected = false);
public record RenameClusterRequest(string Name);
public record MergeRequest(int SourceClusterId, int TargetClusterId);

// ── /projects/{projectId}/clusters/* ─────────────────────────────────────────

[ApiController]
[Route("projects/{projectId:int}/clusters")]
public class ClustersController : ControllerBase
{
    private readonly VisageDbContext _db;
    private readonly FilesystemService   _fs;

    public ClustersController(VisageDbContext db, FilesystemService fs)
    {
        _db = db;
        _fs = fs;
    }

    /// <summary>GET /projects/{projectId}/clusters/{clusterId}/face-rep — representative face crop.</summary>
    [HttpGet("{clusterId:int}/face-rep")]
    public async Task<IActionResult> FaceRep(int projectId, int clusterId, CancellationToken ct)
    {
        var cluster = await _db.Clusters
            .Include(c => c.Project)
            .FirstOrDefaultAsync(c => c.Id == clusterId && c.ProjectId == projectId, ct);

        if (cluster is null || string.IsNullOrEmpty(cluster.RepresentativeFacePath))
            return NotFound();

        var abs = Path.Combine(cluster.Project.RootPath, cluster.RepresentativeFacePath);
        if (!System.IO.File.Exists(abs)) return NotFound();

        return PhysicalFile(abs, "image/jpeg");
    }

    [HttpGet("{clusterId:int}/photos")]
    public async Task<ActionResult<IEnumerable<PhotoSummary>>> Photos(
        int projectId, int clusterId, CancellationToken ct)
    {
        // Query through the many-to-many join so VIP album clusters surface
        // every photo that matched that VIP, not only photos whose disk home
        // happens to be that cluster.
        var photos = await _db.PhotoClusters
            .Where(pc => pc.ClusterId == clusterId && pc.Photo.ProjectId == projectId)
            .Select(pc => pc.Photo)
            .OrderBy(p => p.FileName)
            .Select(p => new PhotoSummary(p.Id, p.FileName, p.ClusterId, p.IsPicked, p.IsRejected))
            .ToListAsync(ct);

        return Ok(photos);
    }

    /// <summary>POST /projects/{projectId}/clusters/{clusterId}/rename</summary>
    [HttpPost("{clusterId:int}/rename")]
    public async Task<IActionResult> Rename(
        int projectId, int clusterId,
        [FromBody] RenameClusterRequest req,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { error = "name is required" });

        var cluster = await _db.Clusters
            .Include(c => c.Project)
            .FirstOrDefaultAsync(c => c.Id == clusterId && c.ProjectId == projectId, ct);

        if (cluster is null) return NotFound();

        await ClusterRenameHelper.ApplyAsync(_db, cluster, req.Name.Trim(), ct);
        return NoContent();
    }
}

// ── /clusters/* (flat routes per spec §7) ────────────────────────────────────

[ApiController]
[Route("clusters")]
public class ClustersFlatController : ControllerBase
{
    private readonly VisageDbContext _db;

    public ClustersFlatController(VisageDbContext db) => _db = db;

    /// <summary>POST /clusters/{id}/rename</summary>
    [HttpPost("{clusterId:int}/rename")]
    public async Task<IActionResult> Rename(
        int clusterId,
        [FromBody] RenameClusterRequest req,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { error = "name is required" });

        var cluster = await _db.Clusters
            .Include(c => c.Project)
            .FirstOrDefaultAsync(c => c.Id == clusterId, ct);

        if (cluster is null) return NotFound();

        await ClusterRenameHelper.ApplyAsync(_db, cluster, req.Name.Trim(), ct);
        return NoContent();
    }

    /// <summary>
    /// POST /clusters/merge
    /// Body: { "sourceClusterId": N, "targetClusterId": M }
    /// Spec §7.
    /// </summary>
    [HttpPost("merge")]
    public async Task<IActionResult> Merge([FromBody] MergeRequest req, CancellationToken ct)
    {
        if (req.SourceClusterId == req.TargetClusterId)
            return BadRequest(new { error = "Source and target must be different." });

        var source = await _db.Clusters
            .Include(c => c.Project)
            .Include(c => c.Photos)
            .FirstOrDefaultAsync(c => c.Id == req.SourceClusterId, ct);

        var target = await _db.Clusters
            .FirstOrDefaultAsync(c => c.Id == req.TargetClusterId, ct);

        if (source is null) return NotFound(new { error = "Source cluster not found." });
        if (target is null) return NotFound(new { error = "Target cluster not found." });
        if (source.ProjectId != target.ProjectId)
            return BadRequest(new { error = "Clusters must be in the same project." });

        var project   = source.Project;
        var targetDir = Path.Combine(project.RootPath, target.Name);
        Directory.CreateDirectory(targetDir);

        // 1) Move files for every photo whose physical home is the source
        //    cluster, and repoint Photo.ClusterId to target.
        foreach (var photo in source.Photos.ToList())
        {
            var srcAbs = Path.Combine(project.RootPath, photo.RelativePath);
            var newRel = Path.Combine(target.Name, photo.FileName).Replace('\\', '/');
            var dstAbs = Path.Combine(project.RootPath, newRel);

            if (System.IO.File.Exists(srcAbs))
                System.IO.File.Move(srcAbs, dstAbs, overwrite: false);

            _db.FileTransactions.Add(new FileTransaction
            {
                ProjectId        = photo.ProjectId,
                PhotoId          = photo.Id,
                Operation        = "merge",
                FromRelativePath = photo.RelativePath,
                ToRelativePath   = newRel,
            });

            photo.ClusterId    = target.Id;
            photo.RelativePath = newRel;
        }

        // 2) Migrate every PhotoCluster row pointing at source over to target,
        //    deduping against rows that already exist for (photo, target).
        //    A row that already exists wins if it's primary; otherwise the
        //    incoming primary flag takes precedence.
        var sourceLinks = await _db.PhotoClusters
            .Where(pc => pc.ClusterId == source.Id)
            .ToListAsync(ct);

        var existingTargetLinks = await _db.PhotoClusters
            .Where(pc => pc.ClusterId == target.Id)
            .ToDictionaryAsync(pc => pc.PhotoId, ct);

        foreach (var link in sourceLinks)
        {
            if (existingTargetLinks.TryGetValue(link.PhotoId, out var existing))
            {
                existing.IsPrimary = existing.IsPrimary || link.IsPrimary;
                _db.PhotoClusters.Remove(link);
            }
            else
            {
                link.ClusterId = target.Id;
                existingTargetLinks[link.PhotoId] = link;
            }
        }

        await _db.SaveChangesAsync(ct);

        var sourceDir = Path.Combine(project.RootPath, source.Name);
        if (Directory.Exists(sourceDir) &&
            !Directory.EnumerateFileSystemEntries(sourceDir).Any())
            Directory.Delete(sourceDir);

        _db.Clusters.Remove(source);
        await _db.SaveChangesAsync(ct);

        return NoContent();
    }
}

// ── Shared rename logic ───────────────────────────────────────────────────────

internal static class ClusterRenameHelper
{
    internal static async Task ApplyAsync(
        VisageDbContext db,
        Cluster cluster,
        string newName,
        CancellationToken ct)
    {
        var project      = cluster.Project;
        var oldFolder    = Path.Combine(project.RootPath, cluster.Name);

        var prefixMatch  = System.Text.RegularExpressions.Regex.Match(cluster.Name, @"^(\d{2}_)");
        var newFolderName = prefixMatch.Success
            ? prefixMatch.Groups[1].Value + newName
            : newName;

        var newFolder = Path.Combine(project.RootPath, newFolderName);

        if (Directory.Exists(oldFolder) &&
            !string.Equals(oldFolder, newFolder, StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(oldFolder, newFolder);

            var photos = await db.Photos
                .Where(p => p.ClusterId == cluster.Id)
                .ToListAsync(ct);

            foreach (var photo in photos)
            {
                var file = Path.GetFileName(photo.RelativePath);
                photo.RelativePath = Path.Combine(newFolderName, file).Replace('\\', '/');
            }
        }

        cluster.Name = newFolderName;
        await db.SaveChangesAsync(ct);
    }
}
