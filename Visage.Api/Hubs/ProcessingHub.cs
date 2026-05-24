using Microsoft.AspNetCore.SignalR;

namespace Visage.Api.Hubs;

/// <summary>
/// SignalR hub that pushes live processing events to the Angular client.
///
/// Events emitted (all sent via IHubContext&lt;ProcessingHub&gt; from services):
///   • "ProcessingProgress"  { projectId, stage, processed, total }
///   • "ClusterReady"        { projectId, clusterId, name, photoCount }
///   • "FilesystemChanged"   { projectId, kind, path }
/// </summary>
public class ProcessingHub : Hub { }

public record ProcessingProgress(int ProjectId, string Stage, int Processed, int Total);
public record ClusterReady(int ProjectId, int ClusterId, string Name, int PhotoCount);
