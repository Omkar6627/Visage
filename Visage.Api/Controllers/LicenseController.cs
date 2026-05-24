using Microsoft.AspNetCore.Mvc;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

public record ActivateRequest(string LicenseKey);

[ApiController]
[Route("license")]
public class LicenseController : ControllerBase
{
    private readonly LicenseService _license;

    public LicenseController(LicenseService license) => _license = license;

    /// <summary>GET /license/status — returns current license validity and plan.</summary>
    [HttpGet("status")]
    public ActionResult<LicenseStatus> Status() =>
        Ok(_license.GetStatus());

    /// <summary>POST /license/activate — validates key with LemonSqueezy and writes local token.</summary>
    [HttpPost("activate")]
    public async Task<IActionResult> Activate(ActivateRequest req, CancellationToken ct)
    {
        var (ok, error) = await _license.ActivateAsync(req.LicenseKey, ct);
        if (!ok) return BadRequest(new { error });
        return Ok(_license.GetStatus());
    }

    /// <summary>
    /// POST /license/deactivate — releases this machine's activation slot
    /// on LemonSqueezy's side and removes the local token, so the user can
    /// activate the same key on a different device.
    /// </summary>
    [HttpPost("deactivate")]
    public async Task<IActionResult> Deactivate(CancellationToken ct)
    {
        var (ok, error) = await _license.DeactivateAsync(ct);
        if (!ok) return BadRequest(new { error });
        return Ok(_license.GetStatus());
    }
}
