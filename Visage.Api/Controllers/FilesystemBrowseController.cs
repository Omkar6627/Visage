using Microsoft.AspNetCore.Mvc;

namespace Visage.Api.Controllers;

/// <summary>
/// Exposes host-filesystem directory listings to the frontend so that the
/// browser build can render its own folder picker (browsers never hand
/// JS an absolute host path, and the pipeline needs one). Safe because
/// Visage is a localhost-only app — same machine as the user.
/// </summary>
[ApiController]
[Route("fs")]
public class FilesystemBrowseController : ControllerBase
{
    /// <summary>
    /// GET /fs/browse?path=...
    ///
    /// - No path / empty path → returns the list of drive roots (Windows) or
    ///   a single "/" entry (Linux/macOS) plus common shortcuts.
    /// - Given path → returns its subdirectories (files ignored: we only pick
    ///   folders for a shoot root).
    /// </summary>
    [HttpGet("browse")]
    public ActionResult<BrowseResponse> Browse([FromQuery] string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Ok(BuildRoots());

        // Normalize: expand ~ and trim.
        path = path.Trim();
        if (path.StartsWith("~"))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = home + path[1..];
        }

        DirectoryInfo dir;
        try { dir = new DirectoryInfo(path); }
        catch (Exception ex) { return BadRequest(new { error = $"Invalid path: {ex.Message}" }); }

        if (!dir.Exists)
            return NotFound(new { error = $"Folder does not exist: {path}" });

        List<BrowseEntry> entries;
        try
        {
            entries = dir.EnumerateDirectories()
                .Where(d => (d.Attributes & FileAttributes.Hidden) == 0
                         && (d.Attributes & FileAttributes.System) == 0)
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new BrowseEntry(
                    Name: d.Name,
                    Path: d.FullName,
                    HasChildren: SafeHasSubdirs(d)))
                .ToList();
        }
        catch (UnauthorizedAccessException)
        {
            return StatusCode(403, new { error = $"Access denied: {path}" });
        }

        return Ok(new BrowseResponse(
            CurrentPath: dir.FullName,
            ParentPath:  dir.Parent?.FullName,
            Separator:   Path.DirectorySeparatorChar.ToString(),
            Entries:     entries));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static BrowseResponse BuildRoots()
    {
        var entries = new List<BrowseEntry>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // Common shortcuts first
        void AddShortcut(string name, Environment.SpecialFolder f)
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p) && Directory.Exists(p))
                entries.Add(new BrowseEntry(name, p, SafeHasSubdirs(new DirectoryInfo(p))));
        }

        AddShortcut("Home",     Environment.SpecialFolder.UserProfile);
        AddShortcut("Desktop",  Environment.SpecialFolder.Desktop);
        AddShortcut("Documents",Environment.SpecialFolder.MyDocuments);
        AddShortcut("Pictures", Environment.SpecialFolder.MyPictures);

        // Then real drives
        try
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
            {
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel)
                    ? d.Name
                    : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})";
                entries.Add(new BrowseEntry(label, d.RootDirectory.FullName,
                    SafeHasSubdirs(d.RootDirectory)));
            }
        }
        catch { /* ignore — some drives may throw */ }

        return new BrowseResponse(
            CurrentPath: "",
            ParentPath:  null,
            Separator:   Path.DirectorySeparatorChar.ToString(),
            Entries:     entries);
    }

    private static bool SafeHasSubdirs(DirectoryInfo d)
    {
        try { return d.EnumerateDirectories().Any(); }
        catch { return false; }
    }
}

// ── DTOs ─────────────────────────────────────────────────────────────────────

public record BrowseResponse(
    string  CurrentPath,
    string? ParentPath,
    string  Separator,
    IReadOnlyList<BrowseEntry> Entries);

public record BrowseEntry(
    string Name,
    string Path,
    bool   HasChildren);
