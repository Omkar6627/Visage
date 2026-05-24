using Microsoft.EntityFrameworkCore;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;
using Visage.Api.Data;

namespace Visage.Api.Services;

/// <summary>
/// Generates WebP thumbnails on demand and caches them on disk.
/// Cache lives under %LOCALAPPDATA%/Visage/thumbnails/{shootId}/{filename}.webp
/// </summary>
public class ThumbnailService
{
    public const int ThumbnailMaxSide = 320;

    private readonly VisageDbContext _db;
    private readonly string _cacheRoot;

    public ThumbnailService(VisageDbContext db)
    {
        _db = db;
        _cacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Visage",
            "thumbnails");
        Directory.CreateDirectory(_cacheRoot);
    }

    /// <summary>
    /// Returns absolute path to a cached WebP. Generates it on first request.
    /// </summary>
    public async Task<string?> GetOrCreateAsync(int shootId, string fileName, CancellationToken ct)
    {
        var cacheDir  = Path.Combine(_cacheRoot, shootId.ToString());
        Directory.CreateDirectory(cacheDir);

        var webpName  = Path.ChangeExtension(fileName, ".webp");
        var cachePath = Path.Combine(cacheDir, webpName);

        if (File.Exists(cachePath)) return cachePath;

        // Look up the source image via the Photo row.
        var photo = await _db.Photos
            .Include(p => p.Project)
            .FirstOrDefaultAsync(p => p.ProjectId == shootId && p.FileName == fileName, ct);

        if (photo is null) return null;

        var sourceAbs = Path.Combine(photo.Project.RootPath, photo.RelativePath);
        if (!File.Exists(sourceAbs)) return null;

        using var img = await Image.LoadAsync(sourceAbs, ct);
        img.Mutate(x => x.Resize(new ResizeOptions
        {
            Mode = ResizeMode.Max,
            Size = new Size(ThumbnailMaxSide, ThumbnailMaxSide),
        }));

        await img.SaveAsync(cachePath, new WebpEncoder { Quality = 75 }, ct);
        return cachePath;
    }
}
