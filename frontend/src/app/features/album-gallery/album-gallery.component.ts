import {
  Component, OnInit, inject, signal, computed, DestroyRef
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatSnackBar } from '@angular/material/snack-bar';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { DragDropModule, CdkDragDrop } from '@angular/cdk/drag-drop';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTooltipModule } from '@angular/material/tooltip';
import { ApiService } from '../../core/api.service';
import { ClusterSummary, ProjectDetail } from '../../core/api.models';
import { ClustersStore } from '../../store/clusters.store';
import { ProcessingStore } from '../../store/processing.store';
import {
  VirtualGridComponent, GridPhoto
} from '../../shared/virtual-grid/virtual-grid.component';

@Component({
  selector: 'app-album-gallery',
  standalone: true,
  imports: [
    CommonModule, RouterLink, DragDropModule,
    MatButtonModule, MatIconModule, MatProgressBarModule,
    MatProgressSpinnerModule, MatTooltipModule,
    VirtualGridComponent,
  ],
  template: `
    <div class="gallery-layout">

      <!-- ── Left: cluster panel ─────────────────────────────────────── -->
      <aside class="cluster-panel">
        <div class="panel-header">
          <span class="section-label">Shoot</span>
          <span class="shoot-name" [title]="project?.name">{{ project?.name || '—' }}</span>
        </div>

        <div class="panel-cta">
          <button class="btn btn-primary btn-lg w-full"
                  (click)="startProcessing()"
                  [disabled]="processing() || alreadySorted || !hasPhotos"
                  [matTooltip]="sortBtnTooltip">
            <mat-icon [class.spin]="processing()">auto_awesome</mat-icon>
            <span>{{ sortBtnLabel }}</span>
          </button>

          <div *ngIf="processing()" class="progress-wrap">
            <mat-progress-bar mode="determinate" [value]="progressPct()"></mat-progress-bar>
            <div class="progress-meta">
              <span class="progress-stage">{{ stageLabel() }}</span>
              <span class="progress-count">{{ progressCount() }}</span>
            </div>
          </div>
        </div>

        <div class="panel-section">
          <span class="section-label">Tools</span>
          <a class="side-link" [routerLink]="['/shoots', projectId, 'presort']"
             matTooltip="Optional: pre-group photos into buckets before AI sorting">
            <mat-icon>tune</mat-icon>
            <span>Pre-sort</span>
            <span class="side-sub">optional</span>
          </a>
          <a class="side-link" [routerLink]="['/shoots', projectId, 'vips']">
            <mat-icon>people</mat-icon>
            <span>VIPs</span>
          </a>
          <a class="side-link" [routerLink]="['/shoots', projectId, 'face-labelling']">
            <mat-icon>face</mat-icon>
            <span>Label faces</span>
          </a>
          <a class="side-link" [routerLink]="['/shoots', projectId, 'export']">
            <mat-icon>ios_share</mat-icon>
            <span>Export</span>
          </a>
          <button class="side-link side-link--btn" (click)="undo()" [disabled]="processing()">
            <mat-icon>undo</mat-icon>
            <span>Undo last action</span>
          </button>
        </div>

        <div class="panel-section cluster-section">
          <span class="section-label">Clusters <span class="u-faint">({{ _clusters.length }})</span></span>
          <div class="cluster-list" *ngIf="_clusters.length; else noClusters">
            <div *ngFor="let c of _clusters"
                 class="cluster-item"
                 [class.active]="activeClusterId() === c.id"
                 (click)="selectCluster(c)"
                 cdkDropList
                 cdkDropListSortingDisabled
                 [id]="'cluster-' + c.id"
                 [cdkDropListConnectedTo]="['gallery-grid']"
                 (cdkDropListDropped)="onClusterDrop($event, c)">
              <img *ngIf="c.representativeFacePath"
                   class="c-face-avatar"
                   [src]="faceRepUrl(c.id)"
                   alt=""
                   (error)="$any($event.target).style.display='none'">
              <mat-icon *ngIf="!c.representativeFacePath" class="c-icon">folder</mat-icon>
              <span class="c-name">{{ c.name }}</span>
              <span class="badge-count">{{ c.photoCount }}</span>
            </div>
          </div>
          <ng-template #noClusters>
            <p class="cluster-empty">
              {{ (projectLoaded && !hasPhotos) ? 'No images found in the folder.' : 'No clusters yet. Run Sort to generate them.' }}
            </p>
          </ng-template>
        </div>
      </aside>

      <!-- ── Right: photo grid ───────────────────────────────────────── -->
      <div class="photo-area"
           cdkDropList
           id="gallery-grid"
           [cdkDropListConnectedTo]="clusterDropIds"
           (cdkDropListDropped)="onGridDrop($event)">

        <div class="photo-area-header">
          <div class="u-row">
            <span class="area-title">{{ activeClusterName() || 'Select a cluster' }}</span>
            <span class="chip" *ngIf="gridPhotos().length">
              {{ gridPhotos().length }} photos
            </span>
          </div>
        </div>

        <!-- No images found in the shoot folder -->
        <div *ngIf="projectLoaded && !hasPhotos" class="empty-no-photos">
          <mat-icon>hide_image</mat-icon>
          <div>
            <h3>No images found</h3>
            <p>Add photos to the shoot folder, then reload.</p>
          </div>
        </div>

        <!-- Normal photo content — only rendered when photos exist -->
        <ng-container *ngIf="!projectLoaded || hasPhotos">

          <!-- Skeleton grid -->
          <div *ngIf="loadingPhotos" class="skeleton-grid" aria-busy="true">
            <div class="skeleton skeleton--thumb" *ngFor="let _ of [].constructor(20)"></div>
          </div>

          <app-virtual-grid
            *ngIf="!loadingPhotos && gridPhotos().length"
            [photos]="gridPhotos()"
            (photoOpen)="openLightbox($event)"
            (selectionChange)="selection = $event">
          </app-virtual-grid>

          <div *ngIf="!loadingPhotos && !gridPhotos().length" class="empty-cluster">
            <mat-icon>photo_library</mat-icon>
            <div>
              <h3>No photos in this cluster</h3>
              <p>Drag photos from another cluster to move them here.</p>
            </div>
          </div>

        </ng-container>
      </div>

    </div>
  `,
  styles: [`
    :host {
      display: flex;
      width: 100%;
      height: 100%;
      overflow: hidden;
      background: var(--bg-app);
    }

    .gallery-layout {
      display: flex;
      width: 100%;
      height: 100%;
      overflow: hidden;
    }

    /* ── cluster panel ── */
    .cluster-panel {
      width: 272px;
      min-width: 272px;
      background: var(--bg-surface);
      color: var(--text);
      display: flex;
      flex-direction: column;
      overflow-y: auto;
      border-right: 1px solid var(--border-subtle);
    }

    .panel-header {
      display: flex;
      flex-direction: column;
      gap: 2px;
      padding: var(--space-4) var(--space-4) var(--space-3);
      border-bottom: 1px solid var(--border-subtle);
    }

    .shoot-name {
      font-size: var(--fs-15);
      font-weight: var(--fw-semibold);
      color: var(--text);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }

    .panel-cta {
      padding: var(--space-4);
      display: flex;
      flex-direction: column;
      gap: var(--space-3);
      border-bottom: 1px solid var(--border-subtle);
    }
    .w-full { width: 100%; justify-content: center; }

    .progress-wrap {
      display: flex;
      flex-direction: column;
      gap: 6px;
    }
    .progress-meta {
      display: flex;
      justify-content: space-between;
      font-size: var(--fs-11);
      font-weight: var(--fw-medium);
    }
    .progress-stage { color: var(--accent); }
    .progress-count { color: var(--text-muted); font-variant-numeric: tabular-nums; }

    .panel-section {
      padding: var(--space-3) var(--space-2);
      border-bottom: 1px solid var(--border-subtle);

      &.cluster-section {
        flex: 1;
        min-height: 0;
        display: flex;
        flex-direction: column;
        border-bottom: none;
      }
    }

    /* side nav link (a or button) */
    .side-link {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      padding: 0 var(--space-3);
      height: 34px;
      border-radius: var(--radius-sm);
      color: var(--text-muted);
      font-size: var(--fs-13);
      font-weight: var(--fw-medium);
      cursor: pointer;
      transition: background var(--dur-fast) var(--ease), color var(--dur-fast) var(--ease);

      mat-icon {
        font-size: 18px !important;
        width: 18px !important;
        height: 18px !important;
        color: var(--text-faint);
      }

      .side-sub {
        margin-left: auto;
        font-size: var(--fs-11);
        color: var(--text-faint);
        font-weight: var(--fw-regular);
      }

      &:hover { background: var(--bg-hover); color: var(--text); }
      &:hover mat-icon { color: var(--text); }

      &[disabled], &:disabled { opacity: 0.5; cursor: not-allowed; }
    }
    .side-link--btn {
      width: 100%;
      background: transparent;
      border: none;
      font-family: inherit;
      text-align: left;
    }

    .cluster-list {
      flex: 1;
      padding: 0 4px var(--space-2);
      overflow-y: auto;
      min-height: 0;
    }

    .cluster-item {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      padding: 0 var(--space-3);
      height: 34px;
      cursor: pointer;
      color: var(--text-muted);
      font-size: var(--fs-13);
      border-radius: var(--radius-sm);
      margin-bottom: 2px;
      transition: background var(--dur-fast) var(--ease), color var(--dur-fast) var(--ease);

      .c-face-avatar { width: 24px; height: 24px; border-radius: 50%; object-fit: cover; flex-shrink: 0; border: 1px solid var(--border-subtle); }
      .c-icon { font-size: 18px; width: 18px; height: 18px; color: var(--text-faint); flex-shrink: 0; }
      .c-name { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

      &:hover { background: var(--bg-hover); color: var(--text); }

      &.active {
        background: var(--accent-soft);
        color: var(--accent);
        font-weight: var(--fw-medium);
        .c-icon { color: var(--accent); }
        .badge-count { background: color-mix(in srgb, var(--accent) 18%, transparent); color: var(--accent); }
      }

      &.cdk-drop-list-dragging,
      &.cdk-drop-list-receiving {
        background: var(--accent-soft) !important;
        outline: 2px dashed var(--accent);
        outline-offset: -2px;
        .c-icon { color: var(--accent); }
      }
    }

    .cluster-empty {
      margin: 0;
      padding: var(--space-3) var(--space-3) var(--space-4);
      font-size: var(--fs-12);
      color: var(--text-faint);
    }

    /* ── photo area ── */
    .photo-area {
      flex: 1;
      display: flex;
      flex-direction: column;
      overflow: hidden;
      background: var(--bg-app);
    }

    .photo-area-header {
      padding: var(--space-4) var(--space-6);
      border-bottom: 1px solid var(--border-subtle);
      display: flex;
      align-items: center;
      justify-content: space-between;
      background: var(--bg-surface);
    }
    .area-title {
      font-weight: var(--fw-semibold);
      font-size: var(--fs-15);
      color: var(--text);
    }

    app-virtual-grid { flex: 1; overflow: hidden; }

    .skeleton-grid {
      flex: 1;
      overflow: hidden;
      padding: var(--space-4) var(--space-6);
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(160px, 1fr));
      gap: var(--space-3);
      align-content: start;
    }
    .skeleton-grid .skeleton--thumb { height: 140px; }

    .empty-cluster {
      flex: 1;
      display: flex;
      align-items: center;
      justify-content: center;
      gap: var(--space-4);
      padding: var(--space-8);
      color: var(--text-muted);

      > mat-icon {
        font-size: 40px;
        width: 40px;
        height: 40px;
        color: var(--text-faint);
        flex-shrink: 0;
      }
      h3 { margin: 0 0 4px; font-size: var(--fs-15); color: var(--text); }
      p  { margin: 0; font-size: var(--fs-13); }
    }

    .empty-no-photos {
      flex: 1;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: var(--space-3);
      padding: var(--space-8);
      text-align: center;
      color: var(--text-muted);

      > mat-icon {
        font-size: 56px;
        width: 56px;
        height: 56px;
        color: var(--text-faint);
      }
      h3 { margin: 0 0 4px; font-size: var(--fs-17); color: var(--text); }
      p  { margin: 0; font-size: var(--fs-13); max-width: 280px; }
    }
  `],
})
export class AlbumGalleryComponent implements OnInit {
  private route          = inject(ActivatedRoute);
  private router         = inject(Router);
  private api            = inject(ApiService);
  private clustersStore  = inject(ClustersStore);
  private processingStore = inject(ProcessingStore);
  private destroyRef     = inject(DestroyRef);
  private snack          = inject(MatSnackBar);

  project: ProjectDetail | null = null;
  clusters$ = this.clustersStore.all$;
  projectLoaded = false;

  activeClusterId  = signal<number | null>(null);
  activeClusterName = computed(() => {
    return this._clusters.find(c => c.id === this.activeClusterId())?.name ?? '';
  });

  gridPhotos  = signal<GridPhoto[]>([]);
  loadingPhotos = false;
  selection   = new Set<number>();

  get clusterDropIds(): string[] {
    return this._clusters.map(c => `cluster-${c.id}`);
  }

  /** True once any cluster contains at least one photo. */
  get hasPhotos(): boolean {
    return this._clusters.some(c => c.photoCount > 0);
  }

  /** True when a sort has already been run (any non-uncategorized cluster exists). */
  get alreadySorted(): boolean {
    return this._clusters.some(c => c.kind === 'scene' || c.kind === 'face');
  }

  get sortBtnLabel(): string {
    if (this.processing()) return 'Sorting…';
    if (this.alreadySorted) return 'Already sorted';
    return 'Sort all photos';
  }

  get sortBtnTooltip(): string {
    if (this.alreadySorted) return 'Photos are already sorted into clusters. Undo to re-sort.';
    if (!this.hasPhotos)    return 'No photos found in the shoot folder.';
    return 'Runs AI on every photo in this shoot. Buckets are optional.';
  }

  processingState$ = this.processingStore.state$;
  processing    = signal(false);
  progressPct   = signal(0);
  stageLabel    = signal('');
  progressCount = signal('');

  /** Human-readable labels for pipeline stages (backend uses short internal names). */
  private readonly STAGE_LABELS: Record<string, string> = {
    quality: 'Checking quality',
    embed:   'Generating embeddings',
    faces:   'Detecting faces',
    cluster: 'Grouping by person',
    persist: 'Saving',
    done:    'Done',
  };

  _clusters: ClusterSummary[] = [];
  projectId = 0;

  ngOnInit() {
    // Subscribe to the live paramMap so navigating shoot→shoot (same component
    // instance, no destroy) reloads data for the new project automatically.
    this.route.paramMap
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(params => {
        const id = Number(params.get('id'));
        if (id === this.projectId) return;
        this.projectId = id;
        this.resetProjectState();
        this.loadProject();
      });

    this.processingStore.state$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(s => {
        if (s.projectId !== this.projectId) return;
        this.processing.set(s.stage !== 'idle' && s.stage !== 'done');
        this.progressPct.set(s.total ? Math.round((s.processed / s.total) * 100) : 0);
        this.stageLabel.set(this.STAGE_LABELS[s.stage] ?? s.stage);
        this.progressCount.set(s.total ? `${s.processed} / ${s.total}` : '');
        if (s.stage === 'done') {
          this.clustersStore.loadFor(this.projectId);
          if (this.activeClusterId()) this.loadPhotos(this.activeClusterId()!);
        }
      });

    this.clustersStore.all$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(clusters => {
        this._clusters = clusters;
        const stillExists = clusters.some(c => c.id === this.activeClusterId());
        if (clusters.length && (!this.activeClusterId() || !stillExists)) {
          this.selectCluster(clusters[0]);
        }
      });
  }

  private resetProjectState() {
    this.project      = null;
    this.projectLoaded = false;
    this._clusters    = [];
    this.gridPhotos.set([]);
    this.activeClusterId.set(null);
    this.processing.set(false);
    this.progressPct.set(0);
    this.stageLabel.set('');
    this.progressCount.set('');
  }

  private loadProject() {
    this.api.getProject(this.projectId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: p => {
          this.project = p;
          this._clusters = p.clusters;
          this.projectLoaded = true;
          this.clustersStore.loadFor(this.projectId);
          if (p.clusters.length) this.selectCluster(p.clusters[0]);
        },
        error: () => this.snack.open('Failed to load project', 'Dismiss', { duration: 4000, panelClass: 'toast-err' }),
      });

    // Restore progress UI after refresh / reconnect.
    this.api.getProcessingStatus(this.projectId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: s => {
          if (!s.running) return;
          this.processingStore.update({
            projectId: this.projectId,
            stage:     s.stage ?? 'queued',
            processed: s.processed ?? 0,
            total:     s.total ?? 0,
          });
        },
        error: () => { /* status probe — silent */ },
      });
  }

  faceRepUrl(clusterId: number): string {
    return `${this.api.baseUrl}/projects/${this.projectId}/clusters/${clusterId}/face-rep`;
  }

  selectCluster(cluster: ClusterSummary) {
    this.activeClusterId.set(cluster.id);
    this.loadPhotos(cluster.id);
  }

  loadPhotos(clusterId: number) {
    this.loadingPhotos = true;
    this.api.getClusterPhotos(this.projectId, clusterId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: photos => {
          this.gridPhotos.set(photos.map(p => ({
            id:       p.id,
            fileName: p.fileName,
            shootId:  this.projectId,
          })));
          this.loadingPhotos = false;
        },
        error: () => {
          this.loadingPhotos = false;
          this.snack.open('Failed to load photos', 'Dismiss', { duration: 4000, panelClass: 'toast-err' });
        },
      });
  }

  startProcessing() {
    if (this.processing()) {
      this.snack.open('Processing is already running', '', {
        duration: 2500, panelClass: 'toast-info',
      });
      return;
    }
    this.processing.set(true);
    this.api.startProcessing(this.projectId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        error: err => {
          // 409 → server rejected because a run is already in flight. Re-hydrate
          // from the status endpoint so the banner reflects the existing run.
          if (err?.status === 409) {
            this.snack.open('Processing is already running', '', {
              duration: 2500, panelClass: 'toast-info',
            });
            this.api.getProcessingStatus(this.projectId)
              .pipe(takeUntilDestroyed(this.destroyRef))
              .subscribe(s => {
                if (s.running) {
                  this.processingStore.update({
                    projectId: this.projectId,
                    stage:     s.stage ?? 'queued',
                    processed: s.processed ?? 0,
                    total:     s.total ?? 0,
                  });
                }
              });
            return;
          }
          this.processing.set(false);
          const msg = err?.error?.error ?? 'Failed to start processing';
          this.snack.open(msg, 'Dismiss', { duration: 5000, panelClass: 'toast-err' });
        },
      });
  }

  undo() {
    this.api.undo(this.projectId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          if (this.activeClusterId()) this.loadPhotos(this.activeClusterId()!);
          this.clustersStore.loadFor(this.projectId);
          this.snack.open('Last action undone', '', { duration: 2000, panelClass: 'toast-info' });
        },
        error: () => this.snack.open('Nothing to undo', 'Dismiss', { duration: 3000, panelClass: 'toast-info' }),
      });
  }

  openLightbox(photo: GridPhoto) {
    this.router.navigate(['/shoots', this.projectId, 'lightbox', this.activeClusterId()],
      { queryParams: { photoId: photo.id } });
  }

  /** Photo dragged from a cluster sidebar item back into the main grid (same cluster = no-op). */
  onGridDrop(event: CdkDragDrop<GridPhoto[]>) {
    if (event.previousContainer === event.container) return;
    const photo = event.item.data as GridPhoto;
    if (!photo) return;
    const targetClusterId = this.activeClusterId();
    if (!targetClusterId) return;
    this.api.movePhoto(photo.id, targetClusterId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.loadPhotos(targetClusterId);
          this.clustersStore.loadFor(this.projectId);
        },
        error: () => this.snack.open('Failed to move photo', 'Dismiss', { duration: 4000, panelClass: 'toast-err' }),
      });
  }

  /** Photo dragged from main grid onto a cluster sidebar item. */
  onClusterDrop(event: CdkDragDrop<ClusterSummary>, targetCluster: ClusterSummary) {
    const photo = event.item.data as GridPhoto;
    if (!photo) return;
    if (targetCluster.id === this.activeClusterId()) return; // already in this cluster
    this.api.movePhoto(photo.id, targetCluster.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          // Remove photo from the current grid view immediately for responsiveness
          this.gridPhotos.update(photos => photos.filter(p => p.id !== photo.id));
          this.clustersStore.loadFor(this.projectId);
          this.snack.open(`Moved to ${targetCluster.name}`, 'Undo', { duration: 3000, panelClass: 'toast-ok' })
            .onAction()
            .pipe(takeUntilDestroyed(this.destroyRef))
            .subscribe(() => this.undo());
        },
        error: () => this.snack.open('Failed to move photo', 'Dismiss', { duration: 4000, panelClass: 'toast-err' }),
      });
  }
}
