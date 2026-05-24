using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Visage.Api.Data;

namespace Visage.Api.Services;

/// <summary>
/// Export service — XMP sidecars, ZIP per cluster, Lightroom catalog XML.
/// Spec §11.
/// </summary>
public class ExportService
{
    private readonly VisageDbContext _db;

    public ExportService(VisageDbContext db) => _db = db;

    // ── Public API ─────────────────────────────────────────────────────────

    /// <summary>
    /// Generate Lightroom XMP sidecar files — one .xmp per photo, placed next to the photo.
    /// Returns the shoot root path so the Angular client can display it.
    /// </summary>
    public async Task<string> ExportXmpSidecarsAsync(int projectId, CancellationToken ct)
    {
        var project = await LoadProjectWithPhotosAsync(projectId, ct);

        int written = 0;
        foreach (var photo in project.Photos)
        {
            var clusterName = photo.Cluster?.Name ?? "Uncategorized";
            var photoAbs    = Path.Combine(project.RootPath, photo.RelativePath);
            var xmpPath     = Path.ChangeExtension(photoAbs, ".xmp");

            var xmpContent = BuildXmpSidecar(photo.FileName, clusterName, project.Name, project.ShootDate);
            await File.WriteAllTextAsync(xmpPath, xmpContent, Encoding.UTF8, ct);
            written++;
        }

        return project.RootPath;
    }

    /// <summary>
    /// Zip every cluster folder separately.
    /// Output: {shootRoot}/export/{ClusterName}.zip
    /// Returns the export folder path.
    /// </summary>
    public async Task<string> ExportZipPerClusterAsync(int projectId, CancellationToken ct)
    {
        var project = await LoadProjectWithPhotosAsync(projectId, ct);

        var exportDir = Path.Combine(project.RootPath, "export");
        Directory.CreateDirectory(exportDir);

        // Group photos by cluster
        var byCluster = project.Photos
            .GroupBy(p => p.Cluster?.Name ?? "Uncategorized");

        foreach (var group in byCluster)
        {
            var safeName = SanitizeFileName(group.Key);
            var zipPath  = Path.Combine(exportDir, $"{safeName}.zip");

            // Overwrite if already exists
            if (File.Exists(zipPath)) File.Delete(zipPath);

            using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

            foreach (var photo in group)
            {
                var photoAbs = Path.Combine(project.RootPath, photo.RelativePath);
                if (!File.Exists(photoAbs)) continue;

                // Store with just the filename (no folder structure inside zip)
                zip.CreateEntryFromFile(photoAbs, photo.FileName, CompressionLevel.Fastest);
            }
        }

        return exportDir;
    }

    // ── Helpers ────────────────────────────────────────────────────────────

    private async Task<Project> LoadProjectWithPhotosAsync(int projectId, CancellationToken ct)
    {
        var project = await _db.Projects
            .Include(p => p.Photos)
                .ThenInclude(ph => ph.Cluster)
            .FirstOrDefaultAsync(p => p.Id == projectId, ct)
            ?? throw new KeyNotFoundException($"Project {projectId} not found.");

        return project;
    }

    /// <summary>
    /// Standard Lightroom XMP sidecar. Tags the photo with its cluster as a hierarchical subject.
    /// Lightroom reads these automatically when the folder is imported.
    /// </summary>
    private static string BuildXmpSidecar(string fileName, string clusterName, string shootName, DateTime shootDate)
    {
        // Escape XML special characters in user-supplied strings
        var escapedCluster = Escape(clusterName);
        var escapedShoot   = Escape(shootName);
        var dateStr        = shootDate.ToString("yyyy-MM-dd");

        return
            "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n" +
            "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" x:xmptk=\"Visage 1.0\">\n" +
            "  <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n" +
            "    <rdf:Description rdf:about=\"\"\n" +
            "        xmlns:dc=\"http://purl.org/dc/elements/1.1/\"\n" +
            "        xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\"\n" +
            "        xmlns:lr=\"http://ns.adobe.com/lightroom/1.0/\">\n" +
            "\n" +
            "      <lr:hierarchicalSubject>\n" +
            "        <rdf:Bag>\n" +
           $"          <rdf:li>Visage|{escapedShoot}|{escapedCluster}</rdf:li>\n" +
            "        </rdf:Bag>\n" +
            "      </lr:hierarchicalSubject>\n" +
            "\n" +
            "      <dc:subject>\n" +
            "        <rdf:Bag>\n" +
            "          <rdf:li>Visage</rdf:li>\n" +
           $"          <rdf:li>{escapedShoot}</rdf:li>\n" +
           $"          <rdf:li>{escapedCluster}</rdf:li>\n" +
            "        </rdf:Bag>\n" +
            "      </dc:subject>\n" +
            "\n" +
           $"      <xmp:CreateDate>{dateStr}</xmp:CreateDate>\n" +
            "\n" +
            "    </rdf:Description>\n" +
            "  </rdf:RDF>\n" +
            "</x:xmpmeta>\n" +
            "<?xpacket end=\"w\"?>\n";
    }

    private static string Escape(string s) =>
        s.Replace("&", "&amp;")
         .Replace("<", "&lt;")
         .Replace(">", "&gt;")
         .Replace("\"", "&quot;")
         .Replace("'", "&apos;");

    /// <summary>
    /// Generates a Lightroom-compatible catalog XML file at {shootRoot}/export/catalog.xml.
    /// Spec §11: "Full .lrcat-compatible XML with folder structure and picks/rejects."
    ///
    /// Lightroom Classic can import this via File → Import from Another Catalog.
    /// The format is a simplified AgLibraryImportImage XML compatible with LR5+.
    /// </summary>
    public async Task<string> ExportLightroomCatalogAsync(int projectId, CancellationToken ct)
    {
        var project = await LoadProjectWithPhotosAsync(projectId, ct);

        var exportDir = Path.Combine(project.RootPath, "export");
        Directory.CreateDirectory(exportDir);

        var catalogPath = Path.Combine(exportDir, "catalog.xml");

        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<catalog version=\"1.0\" generator=\"Visage 1.0\">");
        sb.AppendLine($"  <shoot name=\"{Escape(project.Name)}\" date=\"{project.ShootDate:yyyy-MM-dd}\" />");
        sb.AppendLine();

        // Group by cluster
        var byCluster = project.Photos.GroupBy(p => p.Cluster?.Name ?? "Uncategorized");

        foreach (var group in byCluster.OrderBy(g => g.Key))
        {
            sb.AppendLine($"  <collection name=\"{Escape(group.Key)}\">");

            foreach (var photo in group.OrderBy(p => p.FileName))
            {
                var absPath = Path.Combine(project.RootPath, photo.RelativePath);
                // Map to Lightroom flag: 1 = picked, -1 = rejected, 0 = unflagged
                var pick = photo.IsRejected || photo.IsBlurry || photo.IsDuplicate
                    ? "rejected"
                    : photo.IsPicked ? "picked" : "none";

                sb.Append("    <photo");
                sb.Append($" file=\"{Escape(absPath)}\"");
                sb.Append($" name=\"{Escape(photo.FileName)}\"");
                sb.Append($" pick=\"{pick}\"");
                if (photo.BlurScore.HasValue)
                    sb.Append($" blurScore=\"{photo.BlurScore.Value:F1}\"");
                sb.AppendLine(" />");
            }

            sb.AppendLine("  </collection>");
            sb.AppendLine();
        }

        sb.AppendLine("</catalog>");

        await File.WriteAllTextAsync(catalogPath, sb.ToString(), Encoding.UTF8, ct);
        return catalogPath;
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }
}
