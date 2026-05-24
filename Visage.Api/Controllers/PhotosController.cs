using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Visage.Api.Data;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

public record MovePhotoRequest(int TargetClusterId);
public record FlagPhotoRequest(bool? IsPicked, bool? IsRejected);

[ApiController]
[Route("photos")]
public class PhotosController : ControllerBase
{
    private readonly FilesystemService       _fs;
    private readonly VisageDbContext     _db;

    public PhotosController(FilesystemService fs, VisageDbContext db)
    {
        _fs = fs;
        _db = db;
    }

    /// <summary>POST /photos/{id}/move — move photo to a different cluster.</summary>
    [HttpPost("{id:int}/move")]
    public async Task<IActionResult> Move(int id, [FromBody] MovePhotoRequest req, CancellationToken ct)
    {
        try
        {
            await _fs.MovePhotoAsync(id, req.TargetClusterId, ct);
            return Ok();
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(ex.Message);
        }
    }

    /// <summary>
    /// POST /photos/{id}/flag
    /// Body: { "isPicked": true|false|null, "isRejected": true|false|null }
    /// Null values leave the existing flag unchanged.
    /// Spec: P = pick/approve, X = reject in Lightbox (§6.1).
    /// Persisted so lrcat export can mark picks/rejects as Lightroom flags.
    /// </summary>
    [HttpPost("{id:int}/flag")]
    public async Task<IActionResult> Flag(int id, [FromBody] FlagPhotoRequest req, CancellationToken ct)
    {
        var photo = await _db.Photos.FindAsync(new object?[] { id }, ct);
        if (photo is null) return NotFound();

        if (req.IsPicked.HasValue)
        {
            photo.IsPicked   = req.IsPicked.Value;
            if (req.IsPicked.Value) photo.IsRejected = false; // mutually exclusive
        }

        if (req.IsRejected.HasValue)
        {
            photo.IsRejected = req.IsRejected.Value;
            if (req.IsRejected.Value) photo.IsPicked = false; // mutually exclusive
        }

        await _db.SaveChangesAsync(ct);
        return Ok(new { photo.IsPicked, photo.IsRejected });
    }

    /// <summary>
    /// GET /photos/{id}/image
    /// Streams the full-resolution working copy of the photo to the client.
    /// Spec: Lightbox should show full-res, not the 320px WebP thumbnail.
    /// Note: path is derived from DB (relative) + project root (server-side only).
    /// The Angular client never sees the absolute disk path.
    /// </summary>
    [HttpGet("{id:int}/image")]
    public async Task<IActionResult> Image(int id, CancellationToken ct)
    {
        var photo = await _db.Photos
            .Include(p => p.Project)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (photo is null) return NotFound();
        if (photo.RelativePath is null || photo.RelativePath.StartsWith("__missing__"))
            return NotFound("Photo file is missing on disk.");

        var absPath = Path.Combine(photo.Project.RootPath, photo.RelativePath);
        if (!System.IO.File.Exists(absPath))
            return NotFound("Photo file not found on disk.");

        var ext         = Path.GetExtension(absPath).ToLowerInvariant();
        var contentType = ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png"            => "image/png",
            ".webp"           => "image/webp",
            _                 => "application/octet-stream",
        };

        // Stream directly — no copy to memory; this is a local file serve
        var stream = System.IO.File.OpenRead(absPath);
        return File(stream, contentType, enableRangeProcessing: true);
    }
}
