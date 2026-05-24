using Microsoft.AspNetCore.Mvc;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

[ApiController]
[Route("projects/{id:int}")]
public class ProcessingController : ControllerBase
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly FilesystemService    _fs;
    private readonly LicenseService       _license;
    private readonly ProcessingStateService _state;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<ProcessingController> _log;

    public ProcessingController(
        IServiceScopeFactory scopeFactory,
        FilesystemService fs,
        LicenseService license,
        ProcessingStateService state,
        IHostApplicationLifetime lifetime,
        ILogger<ProcessingController> log)
    {
        _scopeFactory = scopeFactory;
        _fs           = fs;
        _license      = license;
        _state        = state;
        _lifetime     = lifetime;
        _log          = log;
    }

    /// <summary>
    /// Starts processing in the background. Returns immediately.
    /// Progress is pushed via SignalR (ProcessingHub → "ProcessingProgress").
    /// Spec §9: gated behind a valid license; per-shoot credits are consumed here.
    /// </summary>
    [HttpPost("process")]
    public IActionResult Process(int id)
    {
        // ── License gate ──────────────────────────────────────────────────────
        var status = _license.GetStatus();
        if (!status.IsValid)
            return StatusCode(402, new { error = "No active license. Please activate Visage in Settings." });

        // ── Concurrency gate ──────────────────────────────────────────────────
        // Only one processing run per project at a time. Atomic TryStart also
        // claims the state slot so the progress UI can be restored on refresh.
        if (!_state.TryStart(id, "process"))
            return Conflict(new { error = "Processing is already running for this project." });

        // Consume a credit if plan is "credits" (do it AFTER the concurrency gate
        // so a rejected second click doesn't burn a credit).
        if (status.Plan == "credits" && !_license.ConsumeCredit())
        {
            _state.Stop(id);
            return StatusCode(402, new { error = "No shoot credits remaining. Please purchase more in Settings." });
        }

        // ── Launch pipeline on a dedicated (non-pool) thread ─────────────────
        // LongRunning allocates a real OS thread rather than a ThreadPool thread.
        // Without this, the CPU-heavy sort stages (blur detection, DCT hashing,
        // ML inference) block pool threads and delay concurrent UI requests.
        // async continuations after each await still run on pool threads, but
        // each individual CPU burst is bounded and pool threads remain free for
        // request handling between awaits.
        var appStopping = _lifetime.ApplicationStopping;
        _ = Task.Factory.StartNew(async () =>
        {
            using var scope  = _scopeFactory.CreateScope();
            var pipeline     = scope.ServiceProvider.GetRequiredService<ProcessingPipeline>();
            try
            {
                await pipeline.RunAsync(id, appStopping);
            }
            catch (OperationCanceledException)
            {
                _log.LogInformation("Processing cancelled for project {ProjectId} due to shutdown.", id);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Processing failed for project {ProjectId}", id);
            }
            finally
            {
                _state.Stop(id);
            }
        }, appStopping, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

        return Accepted();
    }

    /// <summary>
    /// Returns the current processing state for the project so the UI can
    /// restore the progress bar after a refresh or reconnect.
    /// </summary>
    [HttpGet("processing/status")]
    public IActionResult Status(int id)
    {
        var snap = _state.Get(id);
        if (snap is null)
            return Ok(new { running = false });

        return Ok(new
        {
            running   = true,
            scope     = snap.Scope,
            stage     = snap.Stage,
            processed = snap.Processed,
            total     = snap.Total,
            startedAt = snap.StartedAt,
        });
    }

    [HttpPost("undo")]
    public async Task<IActionResult> Undo(int id, CancellationToken ct)
    {
        var ok = await _fs.UndoLastAsync(id, ct);
        return ok ? Ok() : NotFound("No transactions to undo.");
    }
}
