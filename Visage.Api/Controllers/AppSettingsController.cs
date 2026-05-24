using Microsoft.AspNetCore.Mvc;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

/// <summary>
/// GET  /settings — returns current app settings
/// PUT  /settings — updates and persists app settings
/// </summary>
[ApiController]
[Route("settings")]
public class AppSettingsController : ControllerBase
{
    private readonly AppSettingsService       _settings;
    private readonly QualityFilterService     _quality;

    public AppSettingsController(AppSettingsService settings, QualityFilterService quality)
    {
        _settings = settings;
        _quality  = quality;
    }

    [HttpGet]
    public ActionResult<AppSettingsData> Get() => Ok(_settings.Current);

    [HttpPut]
    public IActionResult Put([FromBody] AppSettingsData data)
    {
        _settings.Update(data);

        // Apply immediately to running singletons so the next pipeline run uses them
        _quality.BlurThreshold          = _settings.Current.BlurThreshold;
        _quality.DuplicateHammingThreshold = _settings.Current.DuplicateHammingThreshold;
        // VipThreshold is applied per-run in ProcessingPipeline from AppSettingsService.Current

        return Ok(_settings.Current);
    }
}
