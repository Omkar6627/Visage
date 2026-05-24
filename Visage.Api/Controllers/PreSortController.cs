using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Visage.Api.Data;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

// ── DTOs ─────────────────────────────────────────────────────────────────────
public record CreateBucketRequest(string Name);

public record BucketDto(int Id, string Name, int SortIndex, int PhotoCount);

public record AssignPhotosRequest(int[] PhotoIds);

/// <summary>
/// Pre-sort endpoints — spec §10.
///
/// Flow: GET all shoot photos (flat) → create buckets → assign photos → run AI per bucket.
/// All state saved to SQLite in real time so a crash loses nothing.
/// </summary>
[ApiController]
[Route("projects/{projectId:int}/presort")]
public class PreSortController : ControllerBase
{
    private readonly VisageDbContext _db;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly LicenseService       _license;
    private readonly ProcessingStateService _state;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<PreSortController> _log;

    public PreSortController(
        VisageDbContext db,
        IServiceScopeFactory scopeFactory,
        LicenseService license,
        ProcessingStateService state,
        IHostApplicationLifetime lifetime,
        ILogger<PreSortController> log)
    {
        _db          = db;
        _scopeFactory = scopeFactory;
        _license     = license;
        _state       = state;
        _lifetime    = lifetime;
        _log         = log;
    }

    // ── Flat photo list (all photos in the project, unsorted) ─────────────────

    /// <summary>GET /projects/{id}/presort/photos — all photos with their bucket assignment.</summary>
    [HttpGet("photos")]
    public async Task<ActionResult<IEnumerable<PreSortPhotoDto>>> Photos(
        int projectId, CancellationToken ct)
    {
        var photos = await _db.Photos
            .Where(p => p.ProjectId == projectId)
            .Select(p => new PreSortPhotoDto(
                p.Id,
                p.FileName,
                _db.BucketPhotos
                    .Where(bp => bp.PhotoId == p.Id)
                    .Select(bp => (int?)bp.BucketId)
                    .FirstOrDefault()))
            .ToListAsync(ct);

        return Ok(photos);
    }

    // ── Buckets CRUD ──────────────────────────────────────────────────────────

    [HttpGet("buckets")]
    public async Task<ActionResult<IEnumerable<BucketDto>>> ListBuckets(
        int projectId, CancellationToken ct)
    {
        var buckets = await _db.Buckets
            .Where(b => b.ProjectId == projectId)
            .OrderBy(b => b.SortIndex)
            .Select(b => new BucketDto(
                b.Id, b.Name, b.SortIndex,
                _db.BucketPhotos.Count(bp => bp.BucketId == b.Id)))
            .ToListAsync(ct);

        return Ok(buckets);
    }

    [HttpPost("buckets")]
    public async Task<ActionResult<BucketDto>> CreateBucket(
        int projectId, CreateBucketRequest req, CancellationToken ct)
    {
        var maxIdx = await _db.Buckets
            .Where(b => b.ProjectId == projectId)
            .MaxAsync(b => (int?)b.SortIndex, ct) ?? 0;

        var bucket = new Bucket
        {
            ProjectId = projectId,
            Name      = req.Name.Trim(),
            SortIndex = maxIdx + 1,
        };

        _db.Buckets.Add(bucket);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(ListBuckets), new { projectId },
            new BucketDto(bucket.Id, bucket.Name, bucket.SortIndex, 0));
    }

    [HttpDelete("buckets/{bucketId:int}")]
    public async Task<IActionResult> DeleteBucket(
        int projectId, int bucketId, CancellationToken ct)
    {
        var bucket = await _db.Buckets
            .FirstOrDefaultAsync(b => b.Id == bucketId && b.ProjectId == projectId, ct);

        if (bucket is null) return NotFound();

        _db.Buckets.Remove(bucket);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ── Photo assignment ──────────────────────────────────────────────────────

    /// <summary>
    /// POST /projects/{id}/presort/buckets/{bucketId}/assign
    /// Assigns an array of photo IDs to this bucket. Moves them out of any previous bucket.
    /// Saved immediately — spec §10.2: "Pre-sort state saved to SQLite in real time".
    /// </summary>
    [HttpPost("buckets/{bucketId:int}/assign")]
    public async Task<IActionResult> AssignPhotos(
        int projectId, int bucketId, AssignPhotosRequest req, CancellationToken ct)
    {
        // Verify bucket belongs to project
        var bucketExists = await _db.Buckets
            .AnyAsync(b => b.Id == bucketId && b.ProjectId == projectId, ct);
        if (!bucketExists) return NotFound("Bucket not found.");

        // Verify all photos belong to project
        var validIds = await _db.Photos
            .Where(p => p.ProjectId == projectId && req.PhotoIds.Contains(p.Id))
            .Select(p => p.Id)
            .ToListAsync(ct);

        if (validIds.Count == 0) return BadRequest("No valid photo IDs.");

        // Remove existing assignments for these photos (move out of any previous bucket)
        var existing = await _db.BucketPhotos
            .Where(bp => validIds.Contains(bp.PhotoId))
            .ToListAsync(ct);
        _db.BucketPhotos.RemoveRange(existing);

        // Add new assignments
        _db.BucketPhotos.AddRange(validIds.Select(pid =>
            new BucketPhoto { BucketId = bucketId, PhotoId = pid }));

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// POST /projects/{id}/presort/buckets/{bucketId}/unassign
    /// Removes photos from this bucket (back to "Unsorted").
    /// </summary>
    [HttpPost("buckets/{bucketId:int}/unassign")]
    public async Task<IActionResult> UnassignPhotos(
        int projectId, int bucketId, AssignPhotosRequest req, CancellationToken ct)
    {
        var rows = await _db.BucketPhotos
            .Where(bp => bp.BucketId == bucketId && req.PhotoIds.Contains(bp.PhotoId))
            .ToListAsync(ct);

        _db.BucketPhotos.RemoveRange(rows);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    // ── Run AI ────────────────────────────────────────────────────────────────

    /// <summary>
    /// POST /projects/{id}/presort/run
    /// Triggers ProcessingPipeline restricted to each bucket's photos (spec §10).
    /// Each bucket forms its own clustering scope; unbucketed photos get a final
    /// pass so nothing is silently dropped. Returns immediately; progress via SignalR.
    /// Spec §9: gated behind a valid license; per-shoot credits are consumed here.
    /// </summary>
    [HttpPost("run")]
    public async Task<IActionResult> RunAi(int projectId, CancellationToken ct)
    {
        var hasPhotos = await _db.Photos.AnyAsync(p => p.ProjectId == projectId, ct);
        if (!hasPhotos) return BadRequest("No photos found for project.");

        // ── License gate ──────────────────────────────────────────────────────
        var status = _license.GetStatus();
        if (!status.IsValid)
            return StatusCode(402, new { error = "No active license. Please activate Visage in Settings." });

        // ── Concurrency gate ──────────────────────────────────────────────────
        if (!_state.TryStart(projectId, "presort"))
            return Conflict(new { error = "Processing is already running for this project." });

        if (status.Plan == "credits" && !_license.ConsumeCredit())
        {
            _state.Stop(projectId);
            return StatusCode(402, new { error = "No shoot credits remaining. Please purchase more in Settings." });
        }

        // ── Snapshot bucket → photoIds map before handing off to background task ─
        // The background task uses its own DbContext scope, so we pre-materialize
        // the assignments here using the request-scoped context.
        var bucketAssignments = await _db.BucketPhotos
            .Where(bp => _db.Buckets.Any(b => b.Id == bp.BucketId && b.ProjectId == projectId))
            .GroupBy(bp => bp.BucketId)
            .Select(g => new { BucketId = g.Key, PhotoIds = g.Select(x => x.PhotoId).ToList() })
            .ToListAsync(ct);

        var bucketedIds = bucketAssignments.SelectMany(a => a.PhotoIds).ToHashSet();
        var unbucketedIds = await _db.Photos
            .Where(p => p.ProjectId == projectId && !bucketedIds.Contains(p.Id))
            .Select(p => p.Id)
            .ToListAsync(ct);

        // ── Launch scoped pipeline runs in the background ─────────────────────
        var appStopping = _lifetime.ApplicationStopping;
        _ = Task.Run(async () =>
        {
            using var scope = _scopeFactory.CreateScope();
            var pipeline    = scope.ServiceProvider.GetRequiredService<ProcessingPipeline>();
            try
            {
                foreach (var bucket in bucketAssignments)
                {
                    if (bucket.PhotoIds.Count == 0) continue;
                    await pipeline.RunAsync(projectId, appStopping, bucket.PhotoIds);
                }

                if (unbucketedIds.Count > 0)
                    await pipeline.RunAsync(projectId, appStopping, unbucketedIds);
            }
            catch (OperationCanceledException)
            {
                _log.LogInformation("PreSort AI cancelled for project {ProjectId} due to shutdown.", projectId);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "PreSort AI run failed for {ProjectId}", projectId);
            }
            finally
            {
                _state.Stop(projectId);
            }
        }, appStopping);

        return Accepted();
    }
}

public record PreSortPhotoDto(int Id, string FileName, int? BucketId);
