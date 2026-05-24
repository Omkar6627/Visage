using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using SixLabors.ImageSharp.Processing;
using Visage.Api.Data;
using Visage.Api.Hubs;
using Visage.MlSpike;

namespace Visage.Api.Services;

/// <summary>
/// End-to-end processing pipeline for a single shoot.
///
/// Stages:
///   0. quality    — blur detection + perceptual hash (near-duplicate detection)
///   1. embed      — CLIP scene embedding per photo
///   1.5 faces     — SCRFD face detection + ArcFace embedding; VIP matching (spec §4.1)
///   2. cluster    — greedy cosine clustering on CLIP embeddings
///   3. persist    — create Cluster rows, assign photos, move files on disk
///
/// Progress is streamed via SignalR ProcessingHub.
/// </summary>
public class ProcessingPipeline
{
    private readonly VisageDbContext        _db;
    private readonly FilesystemService           _fs;
    private readonly ClusteringService           _cluster;
    private readonly QualityFilterService        _quality;
    private readonly AppSettingsService          _appSettings;
    private readonly IHubContext<ProcessingHub>  _hub;
    private readonly ILogger<ProcessingPipeline> _log;
    private readonly ProcessingStateService      _state;
    private readonly EmbeddingService?           _embed;
    private readonly ScrfdDetectorService?       _detector;
    private readonly Visage.MlSpike.FaceEmbeddingService? _faceEmbed;


    public ProcessingPipeline(
        VisageDbContext db,
        FilesystemService fs,
        ClusteringService cluster,
        QualityFilterService quality,
        AppSettingsService appSettings,
        IHubContext<ProcessingHub> hub,
        ILogger<ProcessingPipeline> log,
        ProcessingStateService state,
        EmbeddingService? embed = null,
        ScrfdDetectorService? detector = null,
        Visage.MlSpike.FaceEmbeddingService? faceEmbed = null)
    {
        _db          = db;
        _fs          = fs;
        _cluster     = cluster;
        _quality     = quality;
        _appSettings = appSettings;
        _hub         = hub;
        _log         = log;
        _state       = state;
        _embed       = embed;
        _detector    = detector;
        _faceEmbed   = faceEmbed;
    }

    /// <summary>
    /// Run the full AI pipeline for a project.
    /// </summary>
    /// <param name="onlyPhotoIds">
    /// Optional photo-ID filter. When non-null/non-empty, the pipeline processes only the
    /// given photos (used by pre-sort to run the pipeline scoped to a single bucket so that
    /// clustering stays within bucket boundaries, per spec §10).
    /// </param>
    public async Task RunAsync(
        int projectId,
        CancellationToken ct,
        IReadOnlyCollection<int>? onlyPhotoIds = null)
    {
        var project = await _db.Projects.FindAsync(new object?[] { projectId }, ct)
            ?? throw new InvalidOperationException($"Project {projectId} not found");

        var query = _db.Photos.Where(p => p.ProjectId == projectId);
        if (onlyPhotoIds is { Count: > 0 })
        {
            var ids = onlyPhotoIds.ToArray();
            query = query.Where(p => ids.Contains(p.Id));
        }
        var photos = await query.ToListAsync(ct);

        if (photos.Count == 0) return;

        // ── Stage 0: quality filters (blur + pHash) ─────────────────────────
        await Progress(projectId, "quality", 0, photos.Count);

        var qualityData = new List<PhotoQuality>(photos.Count);

        for (int i = 0; i < photos.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var photo = photos[i];
            var abs   = Path.Combine(project.RootPath, photo.RelativePath);

            if (File.Exists(abs))
            {
                try
                {
                    var blur  = _quality.ComputeBlurScore(abs);
                    var phash = _quality.ComputePerceptualHash(abs);

                    photo.BlurScore      = blur;
                    photo.PerceptualHash = phash;
                    photo.IsBlurry       = blur < _quality.BlurThreshold;

                    qualityData.Add(new PhotoQuality(photo.Id, blur, phash));
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Quality filter failed for {PhotoId}", photo.Id);
                    qualityData.Add(new PhotoQuality(photo.Id, 999, 0));
                }
            }

            if ((i + 1) % 10 == 0 || i == photos.Count - 1)
                await Progress(projectId, "quality", i + 1, photos.Count);
        }

        // Mark near-duplicates
        var duplicateIds = _quality.FindDuplicates(qualityData);
        foreach (var photo in photos)
            photo.IsDuplicate = duplicateIds.Contains(photo.Id);

        await _db.SaveChangesAsync(ct);

        // ── Stage 1: embed ──────────────────────────────────────────────────
        await Progress(projectId, "embed", 0, photos.Count);

        var embeddings = new List<float[]>(photos.Count);

        for (int i = 0; i < photos.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var photo = photos[i];
            var abs   = Path.Combine(project.RootPath, photo.RelativePath);

            if (_embed is null)
            {
                // No model registered (e.g. tests) — use deterministic dummy embedding.
                embeddings.Add(DummyEmbedding(photo.Id));
            }
            else
            {
                var emb = _embed.GetEmbedding(abs);
                EmbeddingMath.L2Normalize(emb);
                photo.SceneEmbedding = FloatsToBytes(emb);
                embeddings.Add(emb);
            }

            if ((i + 1) % 10 == 0 || i == photos.Count - 1)
                await Progress(projectId, "embed", i + 1, photos.Count);
        }

        await _db.SaveChangesAsync(ct);

        // ── Stage 1.5: Face detection — identity collection + VIP matching ──
        // Runs whenever SCRFD + ArcFace models are loaded, regardless of whether
        // the photographer has registered any VIPs.
        //
        // Two outputs:
        //   scenes                — one PersonScene per unique detected person (centroid + rep face)
        //   photoSceneAssignments — photo array index → scenes that person appears in
        //   vipMatches            — photoId → VIP cluster IDs (virtual album memberships)
        var vipMatches            = new Dictionary<int, HashSet<int>>();                        // photoId → VIP cluster IDs
        var scenes                = new List<PersonScene>();                                   // one centroid per unique detected person
        var photoSceneAssignments = new Dictionary<int, List<(int SceneIdx, float Score)>>(); // photo idx → scene assignments

        if (_detector is not null && _faceEmbed is not null)
        {
            await Progress(projectId, "faces", 0, photos.Count);

            var vipAnchors = await _db.Vips
                .Where(v => v.ProjectId == projectId)
                .ToListAsync(ct);

            var vipEmbeddings = vipAnchors
                .Select(v => (v.PersonName, Vec: BytesToFloats(v.FaceEmbedding)))
                .ToList();

            // Create named VIP clusters up-front (only when VIPs are registered)
            var vipClusters = new Dictionary<string, Cluster>();
            if (vipAnchors.Count > 0)
            {
                foreach (var name in vipEmbeddings.Select(v => v.PersonName).Distinct())
                {
                    var folderName = $"05_{SanitizeName(name)}";
                    if (!vipClusters.ContainsKey(name))
                    {
                        var existing = await _db.Clusters.FirstOrDefaultAsync(
                            c => c.ProjectId == projectId && c.Name == folderName, ct);

                        if (existing is null)
                        {
                            existing = new Cluster
                            {
                                ProjectId = projectId,
                                Name      = folderName,
                                SortIndex = 5,
                                Kind      = "face",
                            };
                            _db.Clusters.Add(existing);
                        }

                        vipClusters[name] = existing;
                    }
                }
                await _db.SaveChangesAsync(ct);
            }

            // Face detection loop — always runs (not gated on VIP count).
            // Previously this block only ran inside `if (vipAnchors.Count > 0)`,
            // which meant face embeddings were never collected for clustering when
            // no VIPs had been registered.
            using var tempDir = new TempDirectory();

            for (int i = 0; i < photos.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var photo = photos[i];
                var abs   = Path.Combine(project.RootPath, photo.RelativePath);
                if (!File.Exists(abs)) continue;

                try
                {
                    using var img = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgb24>(abs);
                    var faces = _detector.Detect(img);

                    foreach (var face in faces)
                    {
                        var cropPath = Path.Combine(tempDir.Path, $"{photo.Id}_{face.GetHashCode()}.jpg");
                        CropFace(img, face, cropPath);

                        var faceVec = _faceEmbed.GetEmbedding(cropPath);
                        Visage.MlSpike.EmbeddingMath.L2Normalize(faceVec);

                        // Greedy nearest-centroid match: find the scene whose centroid is
                        // most similar to this face embedding. If similarity exceeds the
                        // identity threshold, this is a known person — otherwise create
                        // a new scene and save the face crop as its representative image.
                        int bestSceneIdx = -1;
                        float bestSim    = _appSettings.Current.IdentityThreshold;
                        for (int si = 0; si < scenes.Count; si++)
                        {
                            float s = Visage.MlSpike.EmbeddingMath.CosineSimilarity(faceVec, scenes[si].Centroid);
                            if (s > bestSim) { bestSim = s; bestSceneIdx = si; }
                        }

                        if (bestSceneIdx >= 0)
                        {
                            // Known person — update running-average centroid (stays on unit sphere)
                            var cent = scenes[bestSceneIdx].Centroid;
                            for (int d = 0; d < cent.Length; d++) cent[d] = (cent[d] + faceVec[d]) * 0.5f;
                            Visage.MlSpike.EmbeddingMath.L2Normalize(cent);
                        }
                        else
                        {
                            // New person — save face crop as representative image for this scene
                            bestSceneIdx = scenes.Count;
                            var repDir  = Path.Combine(project.RootPath, FilesystemService.FaceRepsFolder);
                            Directory.CreateDirectory(repDir);
                            var repFile = $"Person_{bestSceneIdx + 1:D2}.jpg";
                            File.Copy(cropPath, Path.Combine(repDir, repFile), overwrite: true);
                            var repRel  = $"{FilesystemService.FaceRepsFolder}/{repFile}";
                            scenes.Add(new PersonScene((float[])faceVec.Clone(), repRel));
                        }

                        // Record photo → scene assignment (keep highest detection score per scene)
                        if (!photoSceneAssignments.TryGetValue(i, out var assignList))
                            photoSceneAssignments[i] = assignList = new List<(int, float)>();
                        int existingAssign = assignList.FindIndex(x => x.SceneIdx == bestSceneIdx);
                        if (existingAssign < 0)
                            assignList.Add((bestSceneIdx, face.Score));
                        else if (face.Score > assignList[existingAssign].Score)
                            assignList[existingAssign] = (bestSceneIdx, face.Score);

                        // VIP matching — only when VIPs are registered
                        if (vipEmbeddings.Count > 0)
                        {
                            string? bestVip   = null;
                            float   bestScore = _appSettings.Current.VipSimilarityThreshold;

                            foreach (var (vipName, vipVec) in vipEmbeddings)
                            {
                                var sim = Visage.MlSpike.EmbeddingMath.CosineSimilarity(faceVec, vipVec);
                                if (sim > bestScore) { bestScore = sim; bestVip = vipName; }
                            }

                            if (bestVip is not null)
                            {
                                if (!vipMatches.TryGetValue(photo.Id, out var set))
                                    vipMatches[photo.Id] = set = new HashSet<int>();
                                set.Add(vipClusters[bestVip].Id);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Face detection failed for photo {Id}", photo.Id);
                }

                if ((i + 1) % 10 == 0 || i == photos.Count - 1)
                    await Progress(projectId, "faces", i + 1, photos.Count);
            }
        }

        // ── Stage 2: identity map already built inline in Stage 1.5 ────────
        // scenes[] and photoSceneAssignments are populated during face detection.
        // Nothing to do here except emit progress and fall through to Stage 3.
        await Progress(projectId, "cluster", 0, photos.Count);

        // ── Stage 3: persist & move files ───────────────────────────────────
        await Progress(projectId, "persist", 0, photos.Count);

        if (photoSceneAssignments.Count > 0)
        {
            // ── Face-based multi-label assignment ────────────────────────────
            // scenes[] has one entry per unique detected person (created inline
            // during Stage 1.5). Each entry has a centroid and a representative
            // face crop image. Create one Cluster row per scene, then assign
            // each photo to every scene whose person appears in that photo.
            var sceneToCluster = new Dictionary<int, Cluster>();
            for (int si = 0; si < scenes.Count; si++)
            {
                var row = new Cluster
                {
                    ProjectId              = projectId,
                    Name                   = $"Person_{si + 1:D2}",
                    SortIndex              = si + 1,
                    Kind                   = "face",
                    RepresentativeFacePath = scenes[si].RepFacePath,
                };
                _db.Clusters.Add(row);
                sceneToCluster[si] = row;
            }

            Cluster? othersCluster = null;
            bool anyNoFace = Enumerable.Range(0, photos.Count).Any(i => !photoSceneAssignments.ContainsKey(i));
            if (anyNoFace)
            {
                othersCluster = new Cluster
                {
                    ProjectId = projectId,
                    Name      = "Others",
                    SortIndex = scenes.Count + 1,
                    Kind      = "scene",
                };
                _db.Clusters.Add(othersCluster);
            }

            await _db.SaveChangesAsync(ct);

            // Write custom Windows folder icons so File Explorer shows the person's face.
            for (int si = 0; si < scenes.Count; si++)
            {
                var personFolder = Path.Combine(project.RootPath, $"Person_{si + 1:D2}");
                Directory.CreateDirectory(personFolder);
                var faceJpeg = Path.Combine(project.RootPath, scenes[si].RepFacePath);
                if (File.Exists(faceJpeg))
                    WritePersonFolderIcon(personFolder, faceJpeg);
            }

            var existingVipLinks = new HashSet<(int PhotoId, int ClusterId)>();
            if (vipMatches.Count > 0)
            {
                var vipPhotoIds   = vipMatches.Keys.ToList();
                var vipClusterIds = vipMatches.Values.SelectMany(s => s).Distinct().ToList();
                var rows = await _db.PhotoClusters
                    .Where(pc => vipPhotoIds.Contains(pc.PhotoId) && vipClusterIds.Contains(pc.ClusterId))
                    .Select(pc => new { pc.PhotoId, pc.ClusterId })
                    .ToListAsync(ct);
                foreach (var r in rows) existingVipLinks.Add((r.PhotoId, r.ClusterId));
            }

            for (int i = 0; i < photos.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var photo = photos[i];

                try
                {
                    if (photoSceneAssignments.TryGetValue(i, out var photoScenes) && photoScenes.Count > 0)
                    {
                        // Primary scene = highest detection-score face (physical disk home).
                        photoScenes.Sort((a, b) => b.Score.CompareTo(a.Score));
                        var primaryCluster = sceneToCluster[photoScenes[0].SceneIdx];

                        await _fs.MovePhotoAsync(photo.Id, primaryCluster.Id, ct, saveChanges: false);

                        // Secondary scenes: same photo appears in every other person's cluster.
                        for (int k = 1; k < photoScenes.Count; k++)
                        {
                            _db.PhotoClusters.Add(new PhotoCluster
                            {
                                PhotoId   = photo.Id,
                                ClusterId = sceneToCluster[photoScenes[k].SceneIdx].Id,
                                IsPrimary = false,
                                CreatedAt = DateTime.UtcNow,
                            });
                        }

                        if (vipMatches.TryGetValue(photo.Id, out var photoVipIds))
                            foreach (var vcid in photoVipIds)
                                if (vcid != primaryCluster.Id && existingVipLinks.Add((photo.Id, vcid)))
                                    _db.PhotoClusters.Add(new PhotoCluster
                                    {
                                        PhotoId   = photo.Id,
                                        ClusterId = vcid,
                                        IsPrimary = false,
                                        CreatedAt = DateTime.UtcNow,
                                    });
                    }
                    else
                    {
                        await _fs.MovePhotoAsync(photo.Id, othersCluster!.Id, ct, saveChanges: false);
                    }
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Move failed for photo {PhotoId}", photo.Id);
                }

                if ((i + 1) % 10 == 0 || i == photos.Count - 1)
                    await Progress(projectId, "persist", i + 1, photos.Count);

                if ((i + 1) % 50 == 0 || i == photos.Count - 1)
                    await _db.SaveChangesAsync(ct);
            }

            foreach (var (_, row) in sceneToCluster)
            {
                var count = await _db.PhotoClusters.CountAsync(pc => pc.ClusterId == row.Id, ct);
                await _hub.Clients.All.SendAsync("ClusterReady",
                    new ClusterReady(projectId, row.Id, row.Name, count), ct);
            }
            if (othersCluster is not null)
            {
                var count = await _db.PhotoClusters.CountAsync(pc => pc.ClusterId == othersCluster.Id, ct);
                await _hub.Clients.All.SendAsync("ClusterReady",
                    new ClusterReady(projectId, othersCluster.Id, othersCluster.Name, count), ct);
            }
            foreach (var vcid in vipMatches.Values.SelectMany(s => s).Distinct())
            {
                var vipCluster = await _db.Clusters.FindAsync(new object?[] { vcid }, ct);
                if (vipCluster is null) continue;
                var count = await _db.PhotoClusters.CountAsync(pc => pc.ClusterId == vcid, ct);
                await _hub.Clients.All.SendAsync("ClusterReady",
                    new ClusterReady(projectId, vcid, vipCluster.Name, count), ct);
            }
        }
        else
        {
            // ── CLIP scene clustering fallback ───────────────────────────────
            // Used when face models are not configured. Groups photos by visual
            // scene similarity into Scene_01, Scene_02, … clusters.
            var assignments  = _cluster.AssignClusters(embeddings);
            int clusterCount = assignments.Count == 0 ? 0 : assignments.Max() + 1;

            var clusterRows = new Dictionary<int, Cluster>();
            for (int ci = 0; ci < clusterCount; ci++)
            {
                var row = new Cluster
                {
                    ProjectId = projectId,
                    Name      = $"{ci + 1:D2}_Scene_{ci + 1}",
                    SortIndex = ci + 1,
                    Kind      = "scene",
                };
                _db.Clusters.Add(row);
                clusterRows[ci] = row;
            }
            await _db.SaveChangesAsync(ct);

            var existingVipLinks = new HashSet<(int PhotoId, int ClusterId)>();
            if (vipMatches.Count > 0)
            {
                var vipPhotoIds   = vipMatches.Keys.ToList();
                var vipClusterIds = vipMatches.Values.SelectMany(s => s).Distinct().ToList();
                var rows = await _db.PhotoClusters
                    .Where(pc => vipPhotoIds.Contains(pc.PhotoId) && vipClusterIds.Contains(pc.ClusterId))
                    .Select(pc => new { pc.PhotoId, pc.ClusterId })
                    .ToListAsync(ct);
                foreach (var r in rows) existingVipLinks.Add((r.PhotoId, r.ClusterId));
            }

            for (int i = 0; i < photos.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var photo          = photos[i];
                int sceneClusterId = clusterRows[assignments[i]].Id;

                try
                {
                    await _fs.MovePhotoAsync(photo.Id, sceneClusterId, ct, saveChanges: false);

                    if (vipMatches.TryGetValue(photo.Id, out var photoVipIds))
                        foreach (var vcid in photoVipIds)
                            if (vcid != sceneClusterId && existingVipLinks.Add((photo.Id, vcid)))
                                _db.PhotoClusters.Add(new PhotoCluster
                                {
                                    PhotoId   = photo.Id,
                                    ClusterId = vcid,
                                    IsPrimary = false,
                                    CreatedAt = DateTime.UtcNow,
                                });
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Move failed for photo {PhotoId}", photo.Id);
                }

                if ((i + 1) % 10 == 0 || i == photos.Count - 1)
                    await Progress(projectId, "persist", i + 1, photos.Count);

                if ((i + 1) % 50 == 0 || i == photos.Count - 1)
                    await _db.SaveChangesAsync(ct);
            }

            foreach (var (_, row) in clusterRows)
            {
                var count = await _db.PhotoClusters.CountAsync(pc => pc.ClusterId == row.Id, ct);
                await _hub.Clients.All.SendAsync("ClusterReady",
                    new ClusterReady(projectId, row.Id, row.Name, count), ct);
            }

            foreach (var vcid in vipMatches.Values.SelectMany(s => s).Distinct())
            {
                var vipCluster = await _db.Clusters.FindAsync(new object?[] { vcid }, ct);
                if (vipCluster is null) continue;
                var count = await _db.PhotoClusters.CountAsync(pc => pc.ClusterId == vcid, ct);
                await _hub.Clients.All.SendAsync("ClusterReady",
                    new ClusterReady(projectId, vcid, vipCluster.Name, count), ct);
            }
        }

        await Progress(projectId, "done", photos.Count, photos.Count);
    }

    private Task Progress(int projectId, string stage, int processed, int total)
    {
        _state.Report(projectId, stage, processed, total);
        return _hub.Clients.All.SendAsync(
            "ProcessingProgress",
            new ProcessingProgress(projectId, stage, processed, total));
    }

    private static byte[] FloatsToBytes(float[] v)
    {
        var bytes = new byte[v.Length * sizeof(float)];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] BytesToFloats(byte[] b)
    {
        var v = new float[b.Length / sizeof(float)];
        Buffer.BlockCopy(b, 0, v, 0, b.Length);
        return v;
    }

    private static float[] DummyEmbedding(int seed)
    {
        var rng = new Random(seed);
        var v = new float[512];
        for (int i = 0; i < v.Length; i++) v[i] = (float)rng.NextDouble();
        EmbeddingMath.L2Normalize(v);
        return v;
    }

    /// <summary>
    /// Crop the face region from an image and save to a temp JPEG for ArcFace input.
    /// Pads to square before saving so ArcFace resize is clean.
    /// </summary>
    private static void CropFace(
        SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgb24> img,
        FaceBox face, string destPath)
    {
        int x1 = (int)Math.Max(0, face.X1);
        int y1 = (int)Math.Max(0, face.Y1);
        int x2 = (int)Math.Min(img.Width,  face.X2);
        int y2 = (int)Math.Min(img.Height, face.Y2);
        int w  = Math.Max(1, x2 - x1);
        int h  = Math.Max(1, y2 - y1);

        // Create a new image from the face crop region, then resize to 112×112
        using var face112 = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgb24>(w, h);
        img.ProcessPixelRows(face112, (srcAcc, dstAcc) =>
        {
            for (int row = 0; row < h; row++)
            {
                var srcSpan = srcAcc.GetRowSpan(y1 + row);
                var dstSpan = dstAcc.GetRowSpan(row);
                srcSpan.Slice(x1, w).CopyTo(dstSpan);
            }
        });

        face112.Mutate(ctx =>
        {
            ctx.Resize(new SixLabors.ImageSharp.Processing.ResizeOptions
            {
                Size = new SixLabors.ImageSharp.Size(112, 112),
                Mode = SixLabors.ImageSharp.Processing.ResizeMode.Stretch,
            });
        });

        using var stream = System.IO.File.Create(destPath);
        face112.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder());
    }

    /// <summary>Dispatches to the OS-appropriate folder-icon writer (non-critical, swallows all errors).</summary>
    private static void WritePersonFolderIcon(string folderPath, string faceJpegPath)
    {
        try
        {
            if      (OperatingSystem.IsWindows()) WriteWindowsFolderIcon(folderPath, faceJpegPath);
            else if (OperatingSystem.IsLinux())   WriteLinuxFolderIcon(folderPath, faceJpegPath);
            else if (OperatingSystem.IsMacOS())   WriteMacOsFolderIcon(folderPath, faceJpegPath);
        }
        catch { /* non-critical — skip silently */ }
    }

    /// <summary>
    /// Windows: FolderIcon.ico (PNG-in-ICO, Vista+) + desktop.ini.
    /// File Explorer shows the person's face as the folder thumbnail.
    /// Also works in Google Drive / OneDrive synced folders on Windows.
    /// </summary>
    private static void WriteWindowsFolderIcon(string folderPath, string faceJpegPath)
    {
        // Resize face to 256×256 and encode as PNG in memory.
        using var img = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(faceJpegPath);
        img.Mutate(ctx => ctx.Resize(new SixLabors.ImageSharp.Processing.ResizeOptions
        {
            Size = new SixLabors.ImageSharp.Size(256, 256),
            Mode = SixLabors.ImageSharp.Processing.ResizeMode.Stretch,
        }));
        using var pngStream = new MemoryStream();
        img.Save(pngStream, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        var pngBytes = pngStream.ToArray();

        // ICO file: ICONDIR (6 bytes) + ICONDIRENTRY (16 bytes) + PNG data.
        var icoPath = Path.Combine(folderPath, "FolderIcon.ico");
        using (var fs = File.Create(icoPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((short)0);          // reserved
            bw.Write((short)1);          // type = ICO
            bw.Write((short)1);          // image count
            bw.Write((byte)0);           // width  (0 → 256)
            bw.Write((byte)0);           // height (0 → 256)
            bw.Write((byte)0);           // color count
            bw.Write((byte)0);           // reserved
            bw.Write((short)1);          // planes
            bw.Write((short)32);         // bit depth
            bw.Write(pngBytes.Length);   // image data size
            bw.Write(6 + 16);            // offset to image data
            bw.Write(pngBytes);
        }

        var iniPath = Path.Combine(folderPath, "desktop.ini");
        File.WriteAllText(iniPath, "[.ShellClassInfo]\r\nIconResource=FolderIcon.ico,0\r\n",
            System.Text.Encoding.UTF8);

        File.SetAttributes(iniPath, FileAttributes.Hidden | FileAttributes.System);
        File.SetAttributes(folderPath, File.GetAttributes(folderPath) | FileAttributes.ReadOnly | FileAttributes.System);
    }

    /// <summary>
    /// Linux: .directory file — read by KDE Dolphin and partially by GNOME Nautilus.
    /// Also attempts to set GIO metadata for Nautilus (requires 'gio' CLI on PATH).
    /// </summary>
    private static void WriteLinuxFolderIcon(string folderPath, string faceJpegPath)
    {
        // .directory file — KDE/Dolphin picks this up immediately.
        var dirFile = Path.Combine(folderPath, ".directory");
        File.WriteAllText(dirFile,
            $"[Desktop Entry]\nIcon={faceJpegPath}\n",
            System.Text.Encoding.UTF8);

        // GIO metadata — GNOME Nautilus picks this up when the folder is opened.
        // Fails silently if 'gio' is not installed or the filesystem doesn't support xattrs.
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("gio",
                $"set -t string \"{folderPath}\" metadata::custom-icon \"file://{faceJpegPath}\"")
            {
                UseShellExecute  = false,
                CreateNoWindow   = true,
                RedirectStandardError = true,
            });
            proc?.WaitForExit(5_000);
        }
        catch { /* gio not available */ }
    }

    /// <summary>
    /// macOS: uses osascript (AppleScript + Cocoa) to call NSWorkspace.setIcon(_:forFile:options:).
    /// Works in Finder and in iCloud Drive / Google Drive mounted volumes on macOS.
    /// Requires macOS 10.10+ (Yosemite) for 'use framework'.
    /// </summary>
    private static void WriteMacOsFolderIcon(string folderPath, string faceJpegPath)
    {
        var script = $@"use framework ""Cocoa""
set theImage to current application's NSImage's alloc()'s initWithContentsOfFile_(""{faceJpegPath}"")
current application's NSWorkspace's sharedWorkspace()'s setIcon_forFile_options_(theImage, ""{folderPath}"", 0)";

        using var proc = Process.Start(new ProcessStartInfo("osascript")
        {
            ArgumentList          = { "-e", script },
            UseShellExecute       = false,
            CreateNoWindow        = true,
            RedirectStandardError = true,
        });
        proc?.WaitForExit(10_000);
    }

    private static string SanitizeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Replace(' ', '_');
    }
}

/// <summary>A unique person detected across the photo set — one per distinct face identity.</summary>
internal sealed class PersonScene
{
    public float[] Centroid    { get; }
    public string  RepFacePath { get; }
    public PersonScene(float[] centroid, string repFacePath) { Centroid = centroid; RepFacePath = repFacePath; }
}

/// <summary>Disposable temp directory that cleans itself up on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), $"ws-{Guid.NewGuid():N}");

    public TempDirectory() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}
