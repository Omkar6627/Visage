using Microsoft.EntityFrameworkCore;
using Serilog;
using Visage.Api.Data;
using Visage.Api.Hubs;
using Visage.Api.Services;
using Visage.MlSpike;

var builder = WebApplication.CreateBuilder(args);

// ── Configuration ──────────────────────────────────────────────────────────
// Local SQLite under %LOCALAPPDATA%/Visage/visage.db
var appDataDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Visage");
Directory.CreateDirectory(appDataDir);

// ── File logging ───────────────────────────────────────────────────────────
var logsDir = Path.Combine(appDataDir, "logs");
Directory.CreateDirectory(logsDir);
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.File(
        path: Path.Combine(logsDir, "visage-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();
builder.Host.UseSerilog();
var dbPath = Path.Combine(appDataDir, "visage.db");

builder.Services.AddDbContext<VisageDbContext>(opts =>
    opts.UseSqlite($"Data Source={dbPath}"));

// ── Services ───────────────────────────────────────────────────────────────
builder.Services.AddScoped<FilesystemService>();
builder.Services.AddScoped<ThumbnailService>();
builder.Services.AddScoped<ProcessingPipeline>();
builder.Services.AddScoped<ExportService>();
builder.Services.AddSingleton<QualityFilterService>();
builder.Services.AddSingleton<AppSettingsService>();
builder.Services.AddSingleton<ClusteringService>();
builder.Services.AddSingleton<LicenseService>();
builder.Services.AddSingleton<ProcessingStateService>();
builder.Services.AddHttpClient();   // IHttpClientFactory for LicenseService

// CLIP model — only register if the ONNX file is present.
// Path is configurable via VISAGE_CLIP_MODEL env var or appsettings.
var clipPath = builder.Configuration["ClipModelPath"]
    ?? Environment.GetEnvironmentVariable("VISAGE_CLIP_MODEL");

if (!string.IsNullOrWhiteSpace(clipPath) && File.Exists(clipPath))
{
    builder.Services.AddSingleton(new EmbeddingService(clipPath));
}

// ArcFace face model — optional, same pattern as CLIP.
var arcFacePath = builder.Configuration["ArcFaceModelPath"]
    ?? Environment.GetEnvironmentVariable("VISAGE_ARCFACE_MODEL");

if (!string.IsNullOrWhiteSpace(arcFacePath) && File.Exists(arcFacePath))
{
    builder.Services.AddSingleton(new FaceEmbeddingService(arcFacePath));
}

// SCRFD face detector — optional, same pattern.
var scrfdPath = builder.Configuration["ScrfdModelPath"]
    ?? Environment.GetEnvironmentVariable("VISAGE_SCRFD_MODEL");

if (!string.IsNullOrWhiteSpace(scrfdPath) && File.Exists(scrfdPath))
{
    builder.Services.AddSingleton(new Visage.Api.Services.ScrfdDetectorService(scrfdPath));
}

// ── Web stack ──────────────────────────────────────────────────────────────
builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Angular dev server will run on a different port — allow CORS for local dev only.
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.SetIsOriginAllowed(_ => true)
     .AllowAnyHeader()
     .AllowAnyMethod()
     .AllowCredentials()));

var app = builder.Build();

// ── Migrate / create DB on startup ─────────────────────────────────────────
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<VisageDbContext>();
    db.Database.EnsureCreated();

    // EnsureCreated does NOT apply new tables to an existing DB. For users
    // upgrading from a single-cluster build to the many-to-many build, create
    // the PhotoClusters table idempotently and backfill one "primary" row per
    // photo that already has a ClusterId. Safe to run on every boot.
    // Add RepresentativeFacePath column — safe to run every boot; SQLite
    // raises an error if the column already exists, which we swallow.
    try { db.Database.ExecuteSqlRaw("ALTER TABLE Clusters ADD COLUMN RepresentativeFacePath TEXT"); }
    catch { /* column already exists */ }

    db.Database.ExecuteSqlRaw(@"
        CREATE TABLE IF NOT EXISTS PhotoClusters (
            Id        INTEGER PRIMARY KEY AUTOINCREMENT,
            PhotoId   INTEGER NOT NULL,
            ClusterId INTEGER NOT NULL,
            IsPrimary INTEGER NOT NULL DEFAULT 0,
            CreatedAt TEXT    NOT NULL,
            FOREIGN KEY (PhotoId)   REFERENCES Photos(Id)   ON DELETE CASCADE,
            FOREIGN KEY (ClusterId) REFERENCES Clusters(Id) ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS IX_PhotoClusters_PhotoId_ClusterId
            ON PhotoClusters (PhotoId, ClusterId);

        INSERT INTO PhotoClusters (PhotoId, ClusterId, IsPrimary, CreatedAt)
        SELECT p.Id, p.ClusterId, 1, CURRENT_TIMESTAMP
        FROM Photos p
        WHERE p.ClusterId IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM PhotoClusters pc
              WHERE pc.PhotoId = p.Id AND pc.ClusterId = p.ClusterId
          );
    ");
}

// ── Apply persisted settings to singletons ─────────────────────────────────
{
    var appSettings = app.Services.GetRequiredService<AppSettingsService>();
    var quality     = app.Services.GetRequiredService<QualityFilterService>();
    quality.BlurThreshold             = appSettings.Current.BlurThreshold;
    quality.DuplicateHammingThreshold = appSettings.Current.DuplicateHammingThreshold;
}

// ── Monthly license re-validation (fire-and-forget on startup) ────────────
_ = Task.Run(async () =>
{
    try
    {
        var license = app.Services.GetRequiredService<LicenseService>();
        await license.RevalidateIfDueAsync(CancellationToken.None);
    }
    catch { /* offline — silently skip */ }
});

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();
app.MapControllers();
app.MapHub<ProcessingHub>("/processingHub");

try
{
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
