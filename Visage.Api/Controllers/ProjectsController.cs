using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Visage.Api.Contracts;
using Visage.Api.Data;
using Visage.Api.Services;

namespace Visage.Api.Controllers;

[ApiController]
[Route("projects")]
public class ProjectsController : ControllerBase
{
    private readonly VisageDbContext _db;
    private readonly FilesystemService    _fs;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ProjectsController> _log;

    public ProjectsController(
        VisageDbContext db,
        FilesystemService fs,
        IServiceScopeFactory scopeFactory,
        ILogger<ProjectsController> log)
    {
        _db = db;
        _fs = fs;
        _scopeFactory = scopeFactory;
        _log = log;
    }

    [HttpPost]
    public async Task<ActionResult<ProjectSummary>> Create(CreateProjectRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name))     return BadRequest("Name is required.");
        if (string.IsNullOrWhiteSpace(req.RootPath)) return BadRequest("RootPath is required.");
        if (!Directory.Exists(req.RootPath))         return BadRequest($"Folder does not exist: {req.RootPath}");

        var project = new Project
        {
            Name      = req.Name.Trim(),
            ShootDate = req.Date,
            RootPath  = Path.GetFullPath(req.RootPath),
        };

        _db.Projects.Add(project);
        await _db.SaveChangesAsync(ct);

        // Initialise shoot folder: copy source files → _originals/, scan into Photos table
        await _fs.InitialiseAsync(project, ct);

        return CreatedAtAction(nameof(Get), new { id = project.Id }, ToSummary(project, 0, 0));
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<ProjectSummary>>> List(CancellationToken ct)
    {
        var rows = await _db.Projects
            .Select(p => new ProjectSummary(
                p.Id, p.Name, p.ShootDate, p.RootPath,
                p.Photos.Count, p.Clusters.Count))
            .ToListAsync(ct);

        return Ok(rows);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ProjectDetail>> Get(int id, CancellationToken ct)
    {
        var project = await _db.Projects
            .Include(p => p.Clusters)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (project is null) return NotFound();

        // Spec §3.3: reconcile SQLite against actual disk state on every project open.
        // Run in the background so the UI is not blocked — any new photos will appear
        // on the next load or via the FilesystemChanged SignalR event.
        //
        // Must use its own DI scope: the request-scoped DbContext is not thread-safe,
        // and we keep querying it below to build the response.
        var projectId = project.Id;
        var scopeFactory = _scopeFactory;
        var log = _log;
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<VisageDbContext>();
                var fs = scope.ServiceProvider.GetRequiredService<FilesystemService>();
                var bgProject = await db.Projects.FindAsync(new object?[] { projectId }, CancellationToken.None);
                if (bgProject is not null)
                    await fs.ReconcileAsync(bgProject, CancellationToken.None);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Background reconcile failed for project {ProjectId}", projectId);
            }
        });

        // Cluster photo counts come from the PhotoClusters join so VIP albums
        // include their virtual (non-primary) memberships, not just photos
        // whose disk home happens to equal the cluster.
        var clusterCounts = await _db.PhotoClusters
            .Where(pc => pc.Photo.ProjectId == project.Id)
            .GroupBy(pc => pc.ClusterId)
            .Select(g => new { ClusterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ClusterId, x => x.Count, ct);

        var clusters = project.Clusters
            .OrderBy(c => c.SortIndex)
            .Select(c => new ClusterSummary(
                c.Id, c.Name, c.SortIndex, c.Kind,
                clusterCounts.TryGetValue(c.Id, out var n) ? n : 0,
                c.RepresentativeFacePath))
            .ToList();

        return Ok(new ProjectDetail(
            project.Id, project.Name, project.ShootDate, project.RootPath, clusters));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var project = await _db.Projects.FindAsync(new object?[] { id }, ct);
        if (project is null) return NotFound();

        _db.Projects.Remove(project);
        await _db.SaveChangesAsync(ct);

        // We do NOT delete the shoot folder on disk — filesystem is the source of truth.
        // Photographer must delete files manually if intended.
        return NoContent();
    }

    private static ProjectSummary ToSummary(Project p, int photoCount, int clusterCount)
        => new(p.Id, p.Name, p.ShootDate, p.RootPath, photoCount, clusterCount);
}
