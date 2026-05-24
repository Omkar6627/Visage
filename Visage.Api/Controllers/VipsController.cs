using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Visage.Api.Data;
using Visage.MlSpike;

namespace Visage.Api.Controllers;

/// <summary>
/// VIP face registration — spec §4.
///
/// POST /projects/{id}/vips          — upload face photo(s) + person name, store ArcFace embedding
/// GET  /projects/{id}/vips          — list registered VIPs
/// DELETE /projects/{id}/vips/{vipId} — remove a VIP anchor
/// </summary>
[ApiController]
[Route("projects/{projectId:int}/vips")]
public class VipsController : ControllerBase
{
    private readonly VisageDbContext _db;
    private readonly FaceEmbeddingService? _faceEmbed;
    private readonly ILogger<VipsController> _log;

    public VipsController(
        VisageDbContext db,
        ILogger<VipsController> log,
        FaceEmbeddingService? faceEmbed = null)
    {
        _db        = db;
        _faceEmbed = faceEmbed;
        _log       = log;
    }

    /// <summary>
    /// GET /projects/{id}/vips
    /// Returns all VIP anchors for the project.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<IEnumerable<VipDto>>> List(int projectId, CancellationToken ct)
    {
        var vips = await _db.Vips
            .Where(v => v.ProjectId == projectId)
            .Select(v => new VipDto(v.Id, v.PersonName, v.SourceRelativePath))
            .ToListAsync(ct);

        return Ok(vips);
    }

    /// <summary>
    /// POST /projects/{id}/vips
    /// Multipart: "name" (string) + one or more "photo" files.
    ///
    /// Each uploaded photo → ArcFace embedding → VipAnchor row in SQLite.
    /// Up to 3 photos per VIP (spec §4.1).
    /// </summary>
    [HttpPost]
    [RequestSizeLimit(50 * 1024 * 1024)] // 50 MB — 3 face photos
    public async Task<ActionResult<IEnumerable<VipDto>>> Register(
        int projectId,
        [FromForm] string name,
        IFormFileCollection photos,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
            return BadRequest(new { error = "name is required" });

        if (photos is null || photos.Count == 0)
            return BadRequest(new { error = "At least one face photo is required" });

        if (photos.Count > 3)
            return BadRequest(new { error = "Maximum 3 face photos per VIP (spec §4.1)" });

        var project = await _db.Projects.FindAsync(new object?[] { projectId }, ct);
        if (project is null) return NotFound();

        // Temp folder for uploaded face crops
        var tmpDir = Path.Combine(Path.GetTempPath(), $"ws-vip-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);

        try
        {
            var created = new List<VipAnchor>();

            foreach (var file in photos)
            {
                if (file.Length == 0) continue;

                var ext     = Path.GetExtension(file.FileName).ToLowerInvariant();
                var tmpFile = Path.Combine(tmpDir, $"{Guid.NewGuid():N}{ext}");

                await using (var fs = System.IO.File.Create(tmpFile))
                    await file.CopyToAsync(fs, ct);

                byte[] embedding;

                if (_faceEmbed is not null)
                {
                    var vec = _faceEmbed.GetEmbedding(tmpFile);
                    EmbeddingMath.L2Normalize(vec);
                    embedding = FloatsToBytes(vec);
                }
                else
                {
                    // Model not loaded — store a zero embedding so the row exists.
                    // Matching will never trigger (cosine = 0 against any real vector).
                    _log.LogWarning("ArcFace model not loaded — storing zero embedding for VIP '{Name}'", name);
                    embedding = new byte[512 * sizeof(float)];
                }

                var anchor = new VipAnchor
                {
                    ProjectId          = projectId,
                    PersonName         = name.Trim(),
                    FaceEmbedding      = embedding,
                    SourceRelativePath = null, // not storing uploaded file in shoot folder
                };

                _db.Vips.Add(anchor);
                created.Add(anchor);
            }

            await _db.SaveChangesAsync(ct);

            var result = created.Select(v => new VipDto(v.Id, v.PersonName, v.SourceRelativePath));
            return Ok(result);
        }
        finally
        {
            // Clean up temp files regardless of success/failure
            try { Directory.Delete(tmpDir, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// DELETE /projects/{id}/vips/{vipId}
    /// Removes a VIP anchor row. Does not affect already-processed photos.
    /// </summary>
    [HttpDelete("{vipId:int}")]
    public async Task<IActionResult> Delete(int projectId, int vipId, CancellationToken ct)
    {
        var anchor = await _db.Vips
            .FirstOrDefaultAsync(v => v.Id == vipId && v.ProjectId == projectId, ct);

        if (anchor is null) return NotFound();

        _db.Vips.Remove(anchor);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static byte[] FloatsToBytes(float[] v)
    {
        var bytes = new byte[v.Length * sizeof(float)];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}

public record VipDto(int Id, string PersonName, string? SourceRelativePath);
