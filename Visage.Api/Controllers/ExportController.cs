using Microsoft.AspNetCore.Mvc;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

[ApiController]
[Route("projects/{projectId:int}/export")]
public class ExportController : ControllerBase
{
    private readonly ExportService _export;

    public ExportController(ExportService export) => _export = export;

    /// <summary>
    /// POST /projects/{id}/export
    /// Body: { "mode": "xmp-sidecars" | "zip" }
    /// Returns: { "outputPath": "C:\..." }
    /// Spec §7 — export endpoint.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Export(int projectId, [FromBody] ExportRequest req, CancellationToken ct)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.Mode))
            return BadRequest(new { error = "mode is required: 'xmp-sidecars' or 'zip'" });

        try
        {
            string outputPath = req.Mode switch
            {
                "xmp-sidecars" => await _export.ExportXmpSidecarsAsync(projectId, ct),
                "zip"          => await _export.ExportZipPerClusterAsync(projectId, ct),
                "lrcat"        => await _export.ExportLightroomCatalogAsync(projectId, ct),
                _              => throw new ArgumentException($"Unknown mode: {req.Mode}"),
            };

            return Ok(new { outputPath });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }
}

public record ExportRequest(string Mode);
