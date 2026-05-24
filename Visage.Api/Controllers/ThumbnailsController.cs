using Microsoft.AspNetCore.Mvc;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

[ApiController]
[Route("thumbnails")]
public class ThumbnailsController : ControllerBase
{
    private readonly ThumbnailService _thumbs;

    public ThumbnailsController(ThumbnailService thumbs) => _thumbs = thumbs;

    /// <summary>GET /thumbnails/{shootId}/{filename} → WebP bytes.</summary>
    [HttpGet("{shootId:int}/{filename}")]
    public async Task<IActionResult> Get(int shootId, string filename, CancellationToken ct)
    {
        // Reject path traversal attempts
        if (filename.Contains("..") || Path.IsPathRooted(filename))
            return BadRequest("Invalid filename.");

        var path = await _thumbs.GetOrCreateAsync(shootId, filename, ct);
        if (path is null) return NotFound();

        var bytes = await System.IO.File.ReadAllBytesAsync(path, ct);
        return File(bytes, "image/webp");
    }
}
