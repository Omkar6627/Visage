using System.ComponentModel.DataAnnotations;

namespace Visage.Api.Data;

/// <summary>
/// A manual pre-sort bucket — created by the photographer before AI runs.
/// Spec §10: "Unsorted" is the implicit default; named buckets are user-created.
/// </summary>
public class Bucket
{
    public int Id { get; set; }

    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;

    [Required, MaxLength(200)]
    public string Name { get; set; } = "";

    /// <summary>Display order in the bucket panel.</summary>
    public int SortIndex { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<BucketPhoto> BucketPhotos { get; set; } = new();
}

/// <summary>
/// Join table: which photos are assigned to which pre-sort bucket.
/// Saved in real time (spec §10.2) so a crash loses nothing.
/// </summary>
public class BucketPhoto
{
    public int Id { get; set; }

    public int BucketId { get; set; }
    public Bucket Bucket { get; set; } = null!;

    public int PhotoId { get; set; }
    public Photo Photo { get; set; } = null!;
}

/// <summary>
/// A wedding shoot project — the root entity.
/// </summary>
public class Project
{
    public int Id { get; set; }

    [Required, MaxLength(200)]
    public string Name { get; set; } = "";

    public DateTime ShootDate { get; set; }

    /// <summary>Absolute path to shoot root folder on disk.</summary>
    [Required]
    public string RootPath { get; set; } = "";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<Cluster>       Clusters         { get; set; } = new();
    public List<Photo>         Photos           { get; set; } = new();
    public List<VipAnchor>     Vips             { get; set; } = new();
    public List<FileTransaction> FileTransactions { get; set; } = new();
}

/// <summary>
/// A named photo group — either a scene cluster ("01_Ceremony") or a face album ("Bride_Family").
/// Maps 1:1 to a subfolder in the shoot root.
/// </summary>
public class Cluster
{
    public int Id { get; set; }

    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;

    [Required, MaxLength(200)]
    public string Name { get; set; } = "";

    /// <summary>Two-digit prefix that controls Explorer/Finder sort order. -1 = Uncategorized.</summary>
    public int SortIndex { get; set; }

    /// <summary>"scene" | "face" | "uncategorized"</summary>
    public string Kind { get; set; } = "scene";

    /// <summary>
    /// Relative path (from project root) to a 112×112 face crop saved when this
    /// cluster was first created. Null for scene/uncategorized clusters.
    /// Stored under _faces/ which is excluded from reconciliation.
    /// </summary>
    public string? RepresentativeFacePath { get; set; }

    public List<Photo> Photos { get; set; } = new();
}

/// <summary>
/// A single photo. Relative path only — spec requires NEVER storing absolute paths.
/// </summary>
public class Photo
{
    public int Id { get; set; }

    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;

    public int? ClusterId { get; set; }
    public Cluster? Cluster { get; set; }

    /// <summary>Path relative to the shoot root. Spec: NEVER absolute.</summary>
    [Required]
    public string RelativePath { get; set; } = "";

    /// <summary>Original filename as it lives in _originals/. For display + export.</summary>
    [Required]
    public string FileName { get; set; } = "";

    public long   SizeBytes   { get; set; }
    public int    Width       { get; set; }
    public int    Height      { get; set; }

    /// <summary>CLIP scene embedding, 512 floats packed as bytes (2 KB).</summary>
    public byte[]? SceneEmbedding { get; set; }

    /// <summary>Laplacian variance blur score. Lower = blurrier.</summary>
    public double? BlurScore { get; set; }

    /// <summary>Perceptual hash for near-duplicate detection.</summary>
    public ulong? PerceptualHash { get; set; }

    public bool IsBlurry    { get; set; }
    public bool IsDuplicate { get; set; }

    /// <summary>Photographer marked this photo as a pick (P key in Lightbox).</summary>
    public bool IsPicked   { get; set; }

    /// <summary>Photographer marked this photo as rejected (X key in Lightbox).</summary>
    public bool IsRejected { get; set; }
}

/// <summary>
/// Many-to-many membership: a photo can belong to multiple clusters.
///
/// One row per (photo, cluster) pair. Exactly one row per photo has
/// <see cref="IsPrimary"/> = true — that row mirrors <see cref="Photo.ClusterId"/>
/// and determines where the photo physically lives on disk.
///
/// Additional rows (IsPrimary = false) represent VIP album memberships: a photo
/// of the bride, groom, and uncle all labelled is a primary row in its scene
/// cluster plus three secondary rows in the bride / groom / uncle VIP clusters.
/// No disk duplication — the VIP albums are virtual views backed by these rows.
/// </summary>
public class PhotoCluster
{
    public int Id { get; set; }

    public int PhotoId { get; set; }
    public Photo Photo { get; set; } = null!;

    public int ClusterId { get; set; }
    public Cluster Cluster { get; set; } = null!;

    /// <summary>
    /// True for the photo's "home" cluster (where the file sits on disk).
    /// False for additional memberships such as VIP albums.
    /// </summary>
    public bool IsPrimary { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A registered VIP (bride, groom, parent). 1–3 anchor face photos per person.
/// Each anchor row is one face embedding.
/// </summary>
public class VipAnchor
{
    public int Id { get; set; }

    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;

    [Required, MaxLength(200)]
    public string PersonName { get; set; } = "";

    /// <summary>512-dim ArcFace embedding packed as bytes.</summary>
    [Required]
    public byte[] FaceEmbedding { get; set; } = Array.Empty<byte>();

    /// <summary>Source anchor photo path (relative to shoot root), for display in UI.</summary>
    public string? SourceRelativePath { get; set; }
}

/// <summary>
/// Audit log for every file move. Ctrl+Z walks backwards through this table.
/// </summary>
public class FileTransaction
{
    public int Id { get; set; }

    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;

    public int? PhotoId { get; set; }
    public Photo? Photo { get; set; }

    /// <summary>"move" | "rename" | "merge"</summary>
    public string Operation { get; set; } = "move";

    public string FromRelativePath { get; set; } = "";
    public string ToRelativePath   { get; set; } = "";

    /// <summary>true until Undo reverses it.</summary>
    public bool Active { get; set; } = true;

    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}
