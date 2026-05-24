# Visage

On-device AI photo culling and sorting for photographers. Visage takes a folder of 1,500–3,000 images and, in minutes, clusters them by scene, groups them by the people in them, filters out blurry / eyes-closed / near-duplicate frames, and organises the actual filesystem folders so the output works in any tool (Lightroom, Finder, Explorer).

**Everything runs locally.** All AI inference happens on the photographer's machine through ONNX Runtime for .NET — no Python, and photos are never uploaded to any cloud service.

---

## What it does

- **Scene clustering** — CLIP image embeddings group shots into scenes (ceremony, reception, portraits, candids, …).
- **Face grouping** — SCRFD face detection + ArcFace identity embeddings cluster photos by person.
- **VIP face registration** — register key people up front (or label them afterwards) so their photos are pulled into named folders automatically.
- **Quality filtering** — pure-C# detection of blur, closed eyes, and near-duplicates, with the photographer in control of thresholds.
- **Manual pre-sort** — drag-and-drop bucket assignment and multi-select before the AI runs, so human intent leads.
- **Filesystem organisation** — moves files into a clean folder structure. The original import is copied to an untouched `_originals` backup first, and every move is logged so any action is reversible.
- **Export** — XMP sidecars and per-cluster ZIP export.

---

## Tech stack

| Layer | Technology |
|---|---|
| Frontend | Angular 17 (standalone components, signals/Elf state), CDK virtual scroll + drag-drop |
| Desktop shell | Electron 30 — wraps the Angular app and launches the .NET backend on startup |
| Backend | ASP.NET Core (.NET 6) Web API + SignalR for live processing progress |
| ML runtime | ONNX Runtime for .NET — CLIP, ArcFace, SCRFD. No Python anywhere |
| Imaging | SixLabors.ImageSharp (thumbnails, preprocessing) |
| Database | SQLite via EF Core (local, per-machine) |
| Licensing | LemonSqueezy key validation with a locally-cached signed token (offline after activation) |
| Installer | WiX (Windows), bundling Electron + self-contained .NET + ONNX models |

---

## Architecture

Three layers, connected locally:

```
Angular UI  <-- HTTP + SignalR -->  .NET API  <-- in-process -->  ONNX ML
   (Electron renderer)            (ASP.NET Core)              (CLIP / ArcFace / SCRFD)
```

```
Visage.sln
  Visage.Api            # ASP.NET Core API, SignalR hub, services, EF Core/SQLite
  Visage.MlSpike        # ONNX embedding + face-recognition core (the hard part, validated first)
  Visage.MlSpike.Tests  # Unit tests for embedding math and face matching
  electron/             # Desktop shell: launches the backend, hosts the Angular build
  frontend/             # Angular 17 app (dashboard, shoot setup, album gallery, lightbox, …)
  installer/            # WiX installer definition + build script
```

### Backend modules
- **Controllers:** Projects, Photos, Clusters, PreSort, Processing, Export, Thumbnails, FilesystemBrowse, License, AppSettings, Vips.
- **Services:** ProcessingPipeline + ProcessingState (orchestration), ClusteringService, QualityFilterService, ScrfdDetectorService, ThumbnailService, FilesystemService, ExportService, LicenseService.
- **Real-time:** `ProcessingHub` (SignalR) streams progress to the UI during a long sort.

### Frontend screens
Dashboard, Shoot Setup, VIP Registration, Pre-sort, Album Gallery (cluster panel + virtual grid + drag-drop), Lightbox (keyboard pick/reject/move), Face Labelling, Export, Settings.

### Design rules baked into the code
- `_originals` backup is created before any processing and is never modified.
- SQLite stores **relative** paths and mirrors the filesystem — the filesystem is the source of truth, reconciled on project open.
- Every file move (AI- or user-initiated) is logged so it can be undone.
- Photo grids always use virtual scrolling — never more than ~30 thumbnails in the DOM.
- Fully offline after the first license activation.

---

## Roadmap

The product was built in independently-testable layers:

1. **ML core** — CLIP + ArcFace embedding services in `Visage.MlSpike`, validated with similarity tests before any UI existed.
2. **Backend skeleton** — EF Core/SQLite entities, project CRUD, filesystem scan + watcher, on-demand WebP thumbnails, SignalR progress, the processing pipeline.
3. **Angular frontend** — state stores, virtual grid, dashboard / shoot-setup / VIP screens, album gallery with drag-drop, lightbox.
4. **Pre-sort UI** — flat virtual grid + buckets, multi-select, keyboard assignment, real-time persistence.
5. **Licensing** — LemonSqueezy activation, local token validation, license-gated processing, settings screen.
6. **Export + installer** — XMP sidecars, per-cluster ZIP, Electron packaging, WiX installer for clean-machine installs.

### Future layers (v2+)
- **RAW support** — CR2 / NEF / ARW via LibRaw (v1 is JPEG-only).
- **GPU acceleration** — ONNX CUDA execution provider with graceful CPU fallback (never a hard requirement).
- **Client/share links** — opt-in shareable galleries; the folder structure is already designed so this can be added without breaking existing shoots.
- **macOS builds** — paths use `Path.Combine` throughout and `FileSystemWatcher` behaviour is validated cross-platform to keep the Mac target open.

---

## Running locally

### Backend
```bash
cd Visage.Api
ASPNETCORE_ENVIRONMENT=Development dotnet run --urls http://localhost:5050
```
- Swagger UI at `http://localhost:5050/swagger`.
- Model paths and dev settings live in `Visage.Api/appsettings.Development.json`. License checks can be stubbed for local dev via the `VISAGE_LICENSE_STUB` environment variable.

### Frontend
```bash
cd frontend
npx ng serve --port 4200
```

### Desktop (Electron)
With the backend running on `:5050` and `ng serve` on `:4200`:
```bash
cd electron
npm start
```

### Tests
```bash
dotnet test Visage.sln
```

---

## ML models

All models are ONNX, run in-process via ONNX Runtime for .NET, and are MIT-licensed (free for commercial use): **CLIP ViT-B/32** (scene embeddings), **ArcFace ResNet-50** (face identity), and **SCRFD** (face detection). Model files are not committed to the repo — they are downloaded/placed locally and bundled by the installer.
