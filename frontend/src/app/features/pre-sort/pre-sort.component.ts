import {
  Component, OnInit, inject, signal, computed, HostListener, DestroyRef
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { forkJoin, Observable } from 'rxjs';
import { MatSnackBar } from '@angular/material/snack-bar';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import {
  DragDropModule,
  CdkDragDrop,
  moveItemInArray,
  transferArrayItem,
  CdkDrag,
  CdkDropList,
} from '@angular/cdk/drag-drop';
import { ScrollingModule } from '@angular/cdk/scrolling';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatChipsModule } from '@angular/material/chips';
import { MatBadgeModule } from '@angular/material/badge';
import { ApiService, PresortPhoto, BucketDto } from '../../core/api.service';

@Component({
  selector: 'app-pre-sort',
  standalone: true,
  imports: [
    CommonModule, FormsModule, DragDropModule, ScrollingModule,
    MatButtonModule, MatIconModule, MatInputModule, MatFormFieldModule,
    MatTooltipModule, MatProgressSpinnerModule, MatChipsModule, MatBadgeModule,
    CdkDrag, CdkDropList,
  ],
  template: `
    <div class="presort-layout">

      <!-- ── Top bar ──────────────────────────────────────────────────── -->
      <div class="presort-topbar">
        <div class="topbar-left">
          <button class="icon-btn" (click)="back()" aria-label="Back">
            <mat-icon>arrow_back</mat-icon>
          </button>
          <div class="title-wrap">
            <span class="title">Pre-sort</span>
            <span class="subtitle">Assign photos to buckets before AI runs</span>
          </div>
        </div>
        <div class="topbar-right">
          <span class="chip chip-accent" *ngIf="selection().size">
            {{ selection().size }} selected
          </span>
          <button class="btn btn-ghost"
                  (click)="selectAllUnsorted()"
                  matTooltip="Select all unassigned">
            <mat-icon>select_all</mat-icon>
            <span>Select unsorted</span>
          </button>
          <button class="btn btn-primary"
                  (click)="runAi()"
                  [disabled]="running()">
            <mat-spinner *ngIf="running()" diameter="16"></mat-spinner>
            <mat-icon *ngIf="!running()">auto_awesome</mat-icon>
            <span>{{ running() ? 'Running AI…' : 'Run AI on buckets' }}</span>
          </button>
        </div>
      </div>

      <!-- ── Keyboard hint ────────────────────────────────────────────── -->
      <div class="shortcut-hint" *ngIf="buckets().length">
        <mat-icon>keyboard</mat-icon>
        <span>
          Press <kbd class="kbd">1</kbd>–<kbd class="kbd">{{ buckets().length < 9 ? buckets().length : 9 }}</kbd>
          to assign selection to a bucket, <kbd class="kbd">0</kbd> to unassign.
        </span>
      </div>

      <div class="presort-body">

        <!-- ── Left: flat photo grid ──────────────────────────────────── -->
        <div class="photo-panel"
             cdkDropList
             id="photo-pool"
             [cdkDropListData]="unsortedPhotos()"
             [cdkDropListConnectedTo]="bucketDropIds()"
             (cdkDropListDropped)="onDropToPool($event)">

          <div class="photo-panel-header">
            <span class="ph-title">Unsorted</span>
            <span class="badge-count">{{ unsortedPhotos().length }}</span>
          </div>

          <div *ngIf="loading()" class="skeleton-grid" aria-busy="true">
            <div class="skeleton skeleton--thumb" *ngFor="let _ of [].constructor(15)"></div>
          </div>

          <cdk-virtual-scroll-viewport
            *ngIf="!loading()"
            itemSize="170"
            class="photo-grid-viewport">

            <div *cdkVirtualFor="let row of gridRows(); trackBy: trackRow" class="grid-row">
              <div
                *ngFor="let photo of row; trackBy: trackPhoto"
                class="thumb-cell"
                [class.selected]="selection().has(photo.id)"
                [class.assigned]="photo.bucketId !== null"
                cdkDrag
                [cdkDragData]="photo"
                (click)="onThumbClick($event, photo)">

                <img
                  [src]="thumbUrl(photo)"
                  [alt]="photo.fileName"
                  loading="lazy"
                  (error)="onImgError($event)" />

                <span class="sel-check" *ngIf="selection().has(photo.id)">
                  <mat-icon>check</mat-icon>
                </span>

                <span class="bucket-badge" *ngIf="photo.bucketId !== null">
                  {{ bucketLabel(photo.bucketId) }}
                </span>

                <div *cdkDragPlaceholder class="drag-placeholder"></div>
              </div>
            </div>
          </cdk-virtual-scroll-viewport>
        </div>

        <!-- ── Right: bucket panel ────────────────────────────────────── -->
        <aside class="bucket-panel">

          <div class="bucket-panel-header">
            <span class="ph-title">Buckets</span>
            <button class="icon-btn icon-btn--sm"
                    matTooltip="Add bucket"
                    (click)="showAdd = true">
              <mat-icon>add</mat-icon>
            </button>
          </div>

          <div class="add-bucket-row" *ngIf="showAdd">
            <mat-form-field appearance="outline" subscriptSizing="dynamic" class="bucket-name-field">
              <input matInput [(ngModel)]="newBucketName"
                     (keydown.enter)="addBucket()"
                     (keydown.escape)="showAdd = false"
                     placeholder="e.g. Ceremony"
                     autofocus />
            </mat-form-field>
            <button class="icon-btn" (click)="addBucket()" aria-label="Confirm">
              <mat-icon>check</mat-icon>
            </button>
            <button class="icon-btn" (click)="showAdd = false" aria-label="Cancel">
              <mat-icon>close</mat-icon>
            </button>
          </div>

          <div class="bucket-list">
            <div
              *ngFor="let bucket of buckets(); let i = index; trackBy: trackBucket"
              class="bucket-item"
              cdkDropList
              [id]="'bucket-' + bucket.id"
              [cdkDropListData]="bucketPhotosMap()[bucket.id] || []"
              [cdkDropListConnectedTo]="allDropIdsFor(bucket.id)"
              (cdkDropListDropped)="onDropToBucket($event, bucket)">

              <div class="bucket-header">
                <span class="bucket-index">{{ i + 1 }}</span>
                <span class="bucket-name">{{ bucket.name }}</span>
                <span class="badge-count">{{ bucket.photoCount }}</span>
                <button class="icon-btn icon-btn--sm icon-btn--danger"
                        (click)="deleteBucket(bucket)"
                        aria-label="Delete bucket">
                  <mat-icon>delete_outline</mat-icon>
                </button>
              </div>

              <div class="drop-hint">
                <mat-icon>photo_library</mat-icon>
                <span>Drop photos here</span>
              </div>
            </div>

            <div *ngIf="!buckets().length" class="state-panel state-panel--tight">
              <mat-icon>inventory_2</mat-icon>
              <div>
                <h3>No buckets yet</h3>
                <p>Add a bucket to start sorting photos into groups.</p>
              </div>
            </div>
          </div>

        </aside>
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

    .presort-layout {
      display: flex;
      flex-direction: column;
      width: 100%;
      height: 100%;
      overflow: hidden;
    }

    /* top bar */
    .presort-topbar {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-3);
      padding: var(--space-3) var(--space-5);
      border-bottom: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      flex-shrink: 0;

      .topbar-left, .topbar-right {
        display: flex;
        align-items: center;
        gap: var(--space-2);
      }
      .title-wrap {
        display: flex;
        flex-direction: column;
        line-height: 1.2;
        margin-left: var(--space-1);
      }
      .title    { font-size: var(--fs-15); font-weight: var(--fw-semibold); color: var(--text); }
      .subtitle { font-size: var(--fs-12); color: var(--text-muted); }
    }

    .shortcut-hint {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      padding: var(--space-2) var(--space-5);
      font-size: var(--fs-12);
      color: var(--text-muted);
      background: var(--bg-sunken);
      border-bottom: 1px solid var(--border-subtle);
      flex-shrink: 0;

      mat-icon {
        font-size: 16px !important;
        width: 16px !important;
        height: 16px !important;
        color: var(--text-faint);
      }
    }

    /* body */
    .presort-body {
      flex: 1;
      display: flex;
      overflow: hidden;
    }

    /* photo panel */
    .photo-panel {
      flex: 1;
      display: flex;
      flex-direction: column;
      overflow: hidden;
      border-right: 1px solid var(--border-subtle);
      background: var(--bg-app);
    }
    .photo-panel-header {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      padding: var(--space-3) var(--space-5);
      border-bottom: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      flex-shrink: 0;

      .ph-title {
        font-weight: var(--fw-semibold);
        font-size: var(--fs-13);
        color: var(--text);
      }
    }

    .photo-grid-viewport { flex: 1; }

    .grid-row {
      display: flex;
      flex-wrap: nowrap;
      gap: var(--space-2);
      padding: var(--space-2) var(--space-5);
    }

    .thumb-cell {
      position: relative;
      width: 154px;
      height: 154px;
      cursor: pointer;
      border-radius: var(--radius-md);
      overflow: hidden;
      border: 2px solid transparent;
      background: var(--bg-sunken);
      flex-shrink: 0;
      transition: border-color var(--dur-fast) var(--ease),
                  box-shadow var(--dur-fast) var(--ease),
                  opacity var(--dur-fast) var(--ease);

      &.selected {
        border-color: var(--accent);
        box-shadow: 0 0 0 2px color-mix(in srgb, var(--accent) 35%, transparent);
      }
      &.assigned { opacity: 0.62; }

      img {
        width: 100%;
        height: 100%;
        object-fit: cover;
        display: block;
      }

      .sel-check {
        position: absolute;
        top: 6px;
        left: 6px;
        width: 22px;
        height: 22px;
        background: var(--accent);
        border-radius: 50%;
        display: flex;
        align-items: center;
        justify-content: center;
        color: var(--on-accent);
        box-shadow: var(--shadow-e1);

        mat-icon {
          font-size: 16px !important;
          width: 16px !important;
          height: 16px !important;
          line-height: 16px !important;
        }
      }

      .bucket-badge {
        position: absolute;
        bottom: 0;
        left: 0;
        right: 0;
        padding: 3px 6px;
        font-size: 10px;
        font-weight: var(--fw-semibold);
        background: color-mix(in srgb, var(--bg-inverse) 75%, transparent);
        color: #fff;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
        text-align: center;
        letter-spacing: 0.02em;
      }
    }

    .skeleton-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(154px, 1fr));
      gap: var(--space-2);
      padding: var(--space-3) var(--space-5);
      align-content: start;
    }
    .skeleton-grid .skeleton--thumb { height: 154px; }

    .drag-placeholder {
      width: 154px;
      height: 154px;
      border: 2px dashed var(--accent);
      border-radius: var(--radius-md);
      background: var(--accent-soft);
    }

    /* bucket panel */
    .bucket-panel {
      width: 288px;
      min-width: 288px;
      display: flex;
      flex-direction: column;
      overflow-y: auto;
      background: var(--bg-surface);
    }
    .bucket-panel-header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: var(--space-3) var(--space-4);
      border-bottom: 1px solid var(--border-subtle);
      flex-shrink: 0;

      .ph-title {
        font-weight: var(--fw-semibold);
        font-size: var(--fs-13);
        color: var(--text);
      }
    }

    .add-bucket-row {
      display: flex;
      align-items: center;
      gap: var(--space-1);
      padding: var(--space-2) var(--space-3);
      border-bottom: 1px solid var(--border-subtle);

      .bucket-name-field { flex: 1; }
    }

    .bucket-list {
      padding: var(--space-3);
      display: flex;
      flex-direction: column;
      gap: var(--space-2);
    }

    .bucket-item {
      border: 1px dashed var(--border);
      border-radius: var(--radius-md);
      background: var(--bg-surface);
      padding: var(--space-3);
      transition: border-color var(--dur-fast) var(--ease),
                  background var(--dur-fast) var(--ease);

      &.cdk-drop-list-dragging,
      &.cdk-drop-list-receiving {
        border-color: var(--accent);
        background: var(--accent-soft);
      }

      .bucket-header {
        display: flex;
        align-items: center;
        gap: var(--space-2);
        margin-bottom: 6px;

        .bucket-index {
          min-width: 20px;
          height: 20px;
          padding: 0 6px;
          border-radius: var(--radius-pill);
          background: var(--accent);
          color: var(--on-accent);
          font-size: 11px;
          font-weight: var(--fw-bold);
          display: inline-flex;
          align-items: center;
          justify-content: center;
          font-variant-numeric: tabular-nums;
        }
        .bucket-name {
          flex: 1;
          font-size: var(--fs-13);
          font-weight: var(--fw-medium);
          color: var(--text);
          overflow: hidden;
          text-overflow: ellipsis;
          white-space: nowrap;
        }
      }

      .drop-hint {
        display: flex;
        align-items: center;
        gap: var(--space-1);
        color: var(--text-faint);
        font-size: var(--fs-11);
        padding: 4px 0 0;

        mat-icon {
          font-size: 14px !important;
          width: 14px !important;
          height: 14px !important;
        }
      }
    }

    /* Make embedded mat-form-field compact inside add-bucket-row */
    .add-bucket-row ::ng-deep .mat-mdc-form-field-infix { min-height: 36px; padding: 6px 0; }
  `],
})
export class PreSortComponent implements OnInit {
  private route  = inject(ActivatedRoute);
  private router = inject(Router);
  private api    = inject(ApiService);
  private destroyRef = inject(DestroyRef);
  private snack  = inject(MatSnackBar);

  projectId = 0;
  loading   = signal(true);
  running   = signal(false);

  private _photos: PresortPhoto[] = [];
  buckets = signal<BucketDto[]>([]);

  // Map bucketId → photos assigned to it (for cdkDropListData)
  bucketPhotosMap = signal<Record<number, PresortPhoto[]>>({});

  selection = signal(new Set<number>());
  private _lastClickIdx = -1;

  showAdd        = false;
  newBucketName  = '';

  readonly COLS = 5;

  // ── derived ──────────────────────────────────────────────────────────────

  unsortedPhotos = computed(() =>
    this._photos.filter(p => p.bucketId === null));

  gridRows = computed(() => {
    const photos = this._photos; // show ALL photos (assigned ones dimmed)
    const rows: PresortPhoto[][] = [];
    for (let i = 0; i < photos.length; i += this.COLS) {
      rows.push(photos.slice(i, i + this.COLS));
    }
    return rows;
  });

  bucketDropIds = computed(() => this.buckets().map(b => `bucket-${b.id}`));

  trackRow   = (i: number) => i;
  trackPhoto = (_: number, p: PresortPhoto) => p.id;
  trackBucket = (_: number, b: BucketDto) => b.id;

  ngOnInit() {
    this.projectId = Number(this.route.snapshot.paramMap.get('id'));
    this.loadAll();
  }

  loadAll() {
    this.loading.set(true);
    forkJoin({
      photos:  this.api.getPresortPhotos(this.projectId),
      buckets: this.api.getBuckets(this.projectId),
    })
    .pipe(takeUntilDestroyed(this.destroyRef))
    .subscribe({
      next: ({ photos, buckets }) => {
        this._photos = photos;
        this.buckets.set(buckets);
        this.rebuildBucketMap();
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
        this.snack.open('Failed to load pre-sort data', 'Dismiss', { duration: 4000, panelClass: 'toast-err' });
      },
    });
  }

  private rebuildBucketMap() {
    const map: Record<number, PresortPhoto[]> = {};
    for (const b of this.buckets()) map[b.id] = [];
    for (const p of this._photos) {
      if (p.bucketId !== null && map[p.bucketId]) map[p.bucketId].push(p);
    }
    this.bucketPhotosMap.set(map);
  }

  // ── selection ─────────────────────────────────────────────────────────────

  onThumbClick(event: MouseEvent, photo: PresortPhoto) {
    const flat  = this._photos;
    const idx   = flat.findIndex(p => p.id === photo.id);
    const sel   = new Set(this.selection());

    if (event.shiftKey && this._lastClickIdx >= 0) {
      const [a, b] = [Math.min(idx, this._lastClickIdx), Math.max(idx, this._lastClickIdx)];
      for (let i = a; i <= b; i++) sel.add(flat[i].id);
    } else if (event.ctrlKey || event.metaKey) {
      sel.has(photo.id) ? sel.delete(photo.id) : sel.add(photo.id);
    } else {
      sel.clear();
      sel.add(photo.id);
    }

    this._lastClickIdx = idx;
    this.selection.set(sel);
  }

  selectAllUnsorted() {
    const sel = new Set(this.unsortedPhotos().map(p => p.id));
    this.selection.set(sel);
  }

  // ── keyboard shortcuts 1–9 assign to bucket, 0 = unassign ────────────────

  @HostListener('window:keydown', ['$event'])
  onKey(e: KeyboardEvent) {
    if ((e.target as HTMLElement).tagName === 'INPUT') return;

    const digit = parseInt(e.key, 10);
    if (isNaN(digit)) return;

    const sel = Array.from(this.selection());
    if (!sel.length) return;

    if (digit === 0) {
      // Unassign from all buckets
      const grouped = this.groupByBucket(sel);
      const calls   = Object.entries(grouped).map(([bid, ids]) =>
        this.api.unassignPhotos(this.projectId, Number(bid), ids));
      this.execAll(calls, sel, null);
      return;
    }

    const bucket = this.buckets()[digit - 1];
    if (!bucket) return;

    this.api.assignPhotos(this.projectId, bucket.id, sel)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => this.applyAssignment(sel, bucket.id),
        error: () => this.snack.open('Failed to assign photos', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  private groupByBucket(photoIds: number[]): Record<number, number[]> {
    const map: Record<number, number[]> = {};
    for (const pid of photoIds) {
      const photo = this._photos.find(p => p.id === pid);
      if (photo?.bucketId != null) {
        (map[photo.bucketId] ??= []).push(pid);
      }
    }
    return map;
  }

  private execAll(obs: Observable<unknown>[], sel: number[], bucketId: number | null) {
    if (!obs.length) { this.applyAssignment(sel, bucketId); return; }
    forkJoin(obs)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => this.applyAssignment(sel, bucketId),
        error: () => this.snack.open('Failed to update assignments', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  private applyAssignment(photoIds: number[], bucketId: number | null) {
    for (const p of this._photos) {
      if (photoIds.includes(p.id)) p.bucketId = bucketId;
    }
    // Update bucket counts
    const updated = this.buckets().map(b => ({
      ...b,
      photoCount: this._photos.filter(p => p.bucketId === b.id).length,
    }));
    this.buckets.set(updated);
    this.rebuildBucketMap();
    this.selection.set(new Set()); // clear selection after assign
  }

  // ── drag-drop ─────────────────────────────────────────────────────────────

  onDropToBucket(event: CdkDragDrop<PresortPhoto[]>, bucket: BucketDto) {
    const photo: PresortPhoto = event.item.data;
    if (!photo) return;

    const ids = this.selection().has(photo.id)
      ? Array.from(this.selection())
      : [photo.id];

    this.api.assignPhotos(this.projectId, bucket.id, ids)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => this.applyAssignment(ids, bucket.id),
        error: () => this.snack.open('Failed to move photos', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  onDropToPool(event: CdkDragDrop<PresortPhoto[]>) {
    const photo: PresortPhoto = event.item.data;
    if (!photo || photo.bucketId === null) return;

    const ids = this.selection().has(photo.id)
      ? Array.from(this.selection())
      : [photo.id];

    const grouped = this.groupByBucket(ids);
    const calls   = Object.entries(grouped).map(([bid, pids]) =>
      this.api.unassignPhotos(this.projectId, Number(bid), pids));
    this.execAll(calls, ids, null);
  }

  otherBucketDropIds(currentId: number): string[] {
    return this.buckets()
      .filter(b => b.id !== currentId)
      .map(b => `bucket-${b.id}`);
  }

  allDropIdsFor(currentBucketId: number): string[] {
    return ['photo-pool', ...this.otherBucketDropIds(currentBucketId)];
  }

  // ── buckets ───────────────────────────────────────────────────────────────

  addBucket() {
    const name = this.newBucketName.trim();
    if (!name) return;
    this.api.createBucket(this.projectId, name)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: b => {
          this.buckets.update(list => [...list, b]);
          this.bucketPhotosMap.update(m => ({ ...m, [b.id]: [] }));
          this.newBucketName = '';
          this.showAdd = false;
        },
        error: () => this.snack.open('Failed to create bucket', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  deleteBucket(bucket: BucketDto) {
    if (!confirm(`Delete bucket "${bucket.name}"? Photos will return to Unsorted.`)) return;
    this.api.deleteBucket(this.projectId, bucket.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          // Unassign photos that were in this bucket
          for (const p of this._photos) {
            if (p.bucketId === bucket.id) p.bucketId = null;
          }
          this.buckets.update(list => list.filter(b => b.id !== bucket.id));
          this.rebuildBucketMap();
        },
        error: () => this.snack.open('Failed to delete bucket', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  bucketLabel(bucketId: number): string {
    return this.buckets().find(b => b.id === bucketId)?.name ?? '';
  }

  // ── run AI ────────────────────────────────────────────────────────────────

  runAi() {
    this.running.set(true);
    this.api.runPresortAi(this.projectId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => this.router.navigate(['/shoots', this.projectId]),
        error: err => {
          this.running.set(false);
          if (err?.status === 409) {
            // Already running. Hop over to the gallery where the progress
            // banner is live rather than repeating the error here.
            this.snack.open('Processing is already running — opening gallery', '', {
              duration: 2500, panelClass: 'toast-info',
            });
            this.router.navigate(['/shoots', this.projectId]);
            return;
          }
          const msg = err?.error?.error ?? 'Failed to start AI processing';
          this.snack.open(msg, 'Dismiss', { duration: 5000, panelClass: 'toast-err' });
        },
      });
  }

  back() {
    this.router.navigate(['/shoots', this.projectId]);
  }

  // ── helpers ───────────────────────────────────────────────────────────────

  thumbUrl(photo: PresortPhoto): string {
    return this.api.thumbnailUrl(this.projectId, photo.fileName);
  }

  onImgError(e: Event) {
    const img = e.target as HTMLImageElement;
    img.src = 'data:image/svg+xml,<svg xmlns="http://www.w3.org/2000/svg" width="154" height="154"><rect fill="%23ccc" width="154" height="154"/></svg>';
  }
}
