using Microsoft.EntityFrameworkCore;

namespace Visage.Api.Data;

public class VisageDbContext : DbContext
{
    public VisageDbContext(DbContextOptions<VisageDbContext> options) : base(options) { }

    public DbSet<Project>         Projects         => Set<Project>();
    public DbSet<Cluster>         Clusters         => Set<Cluster>();
    public DbSet<Photo>           Photos           => Set<Photo>();
    public DbSet<VipAnchor>       Vips             => Set<VipAnchor>();
    public DbSet<FileTransaction> FileTransactions => Set<FileTransaction>();
    public DbSet<Bucket>          Buckets          => Set<Bucket>();
    public DbSet<BucketPhoto>     BucketPhotos     => Set<BucketPhoto>();
    public DbSet<PhotoCluster>    PhotoClusters    => Set<PhotoCluster>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Cluster>()
            .HasIndex(c => new { c.ProjectId, c.Name })
            .IsUnique();

        b.Entity<Photo>()
            .HasIndex(p => new { p.ProjectId, p.RelativePath })
            .IsUnique();

        b.Entity<Photo>()
            .HasOne(p => p.Cluster)
            .WithMany(c => c.Photos)
            .OnDelete(DeleteBehavior.SetNull);

        b.Entity<VipAnchor>()
            .HasIndex(v => new { v.ProjectId, v.PersonName });

        b.Entity<FileTransaction>()
            .HasIndex(t => new { t.ProjectId, t.OccurredAt });

        b.Entity<BucketPhoto>()
            .HasIndex(bp => new { bp.BucketId, bp.PhotoId })
            .IsUnique();

        // A photo can appear in many clusters but at most once per cluster.
        b.Entity<PhotoCluster>()
            .HasIndex(pc => new { pc.PhotoId, pc.ClusterId })
            .IsUnique();

        b.Entity<PhotoCluster>()
            .HasOne(pc => pc.Photo).WithMany()
            .HasForeignKey(pc => pc.PhotoId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<PhotoCluster>()
            .HasOne(pc => pc.Cluster).WithMany()
            .HasForeignKey(pc => pc.ClusterId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
