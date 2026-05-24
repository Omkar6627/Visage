using System.Collections.Concurrent;

namespace Visage.Api.Services;

/// <summary>
/// Tracks which projects have an active processing run so we can
///   • reject a second /process while the first is still going, and
///   • restore the progress UI across page refreshes.
///
/// Registered as a singleton. The pipeline reports progress here in lockstep
/// with the SignalR hub; controllers own the start/stop lifecycle.
/// </summary>
public class ProcessingStateService
{
    public record Snapshot(
        int      ProjectId,
        string   Scope,
        string   Stage,
        int      Processed,
        int      Total,
        DateTime StartedAt);

    private readonly ConcurrentDictionary<int, Snapshot> _byProject = new();

    /// <summary>
    /// Atomically claims the processing slot for a project. Returns false if
    /// another run is already in flight.
    /// </summary>
    public bool TryStart(int projectId, string scope)
    {
        var initial = new Snapshot(projectId, scope, "queued", 0, 0, DateTime.UtcNow);
        return _byProject.TryAdd(projectId, initial);
    }

    public void Report(int projectId, string stage, int processed, int total)
    {
        _byProject.AddOrUpdate(
            projectId,
            _ => new Snapshot(projectId, "cluster", stage, processed, total, DateTime.UtcNow),
            (_, prev) => prev with { Stage = stage, Processed = processed, Total = total });
    }

    public void Stop(int projectId) => _byProject.TryRemove(projectId, out _);

    public Snapshot? Get(int projectId) =>
        _byProject.TryGetValue(projectId, out var s) ? s : null;

    public bool IsRunning(int projectId) => _byProject.ContainsKey(projectId);
}
