import {
  Component, OnInit, inject, signal, HostListener, DestroyRef
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatSnackBar } from '@angular/material/snack-bar';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatDialogModule, MatDialog } from '@angular/material/dialog';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ApiService, PhotoSummary } from '../../core/api.service';
import { ClusterSummary } from '../../core/api.models';
import { ClustersStore } from '../../store/clusters.store';

@Component({
  selector: 'app-lightbox',
  standalone: true,
  imports: [
    CommonModule, RouterLink,
    MatButtonModule, MatIconModule, MatTooltipModule, MatDialogModule,
    MatProgressSpinnerModule,
  ],
  template: `
    <div class="lightbox-overlay" (click)="close()">
      <div class="lightbox-panel" (click)="$event.stopPropagation()">

        <!-- Header -->
        <div class="lb-header">
          <span class="lb-filename" [title]="current()?.fileName">{{ current()?.fileName }}</span>
          <div class="lb-actions">
            <button class="lb-icon-btn"
                    matTooltip="Pick (P)"
                    (click)="pick()"
                    [class.active-pick]="isPicked()">
              <mat-icon>check_circle</mat-icon>
            </button>
            <button class="lb-icon-btn"
                    matTooltip="Reject (X)"
                    (click)="reject()"
                    [class.active-reject]="isRejected()">
              <mat-icon>cancel</mat-icon>
            </button>
            <button class="lb-icon-btn"
                    matTooltip="Move to… (M)"
                    (click)="openMoveDialog()"
                    [class.active]="moveOpen">
              <mat-icon>drive_file_move</mat-icon>
            </button>
            <button class="lb-icon-btn" matTooltip="Close (Esc)" (click)="close()">
              <mat-icon>close</mat-icon>
            </button>
          </div>
        </div>

        <!-- Image -->
        <div class="lb-image-wrap">
          <button class="nav-btn nav-prev"
                  (click)="prev()"
                  [disabled]="idx() === 0"
                  aria-label="Previous">
            <mat-icon>chevron_left</mat-icon>
          </button>

          <img *ngIf="current()"
               [src]="imgUrl()"
               [alt]="current()!.fileName"
               class="lb-img" />

          <button class="nav-btn nav-next"
                  (click)="next()"
                  [disabled]="idx() === photos.length - 1"
                  aria-label="Next">
            <mat-icon>chevron_right</mat-icon>
          </button>
        </div>

        <!-- Footer counter + shortcut hints -->
        <div class="lb-footer">
          <span class="lb-counter">{{ idx() + 1 }} / {{ photos.length }}</span>
          <span class="lb-hints">
            <kbd class="lb-kbd">←</kbd><kbd class="lb-kbd">→</kbd> <span>Navigate</span>
            <kbd class="lb-kbd">P</kbd> <span>Pick</span>
            <kbd class="lb-kbd">X</kbd> <span>Reject</span>
            <kbd class="lb-kbd">M</kbd> <span>Move</span>
            <kbd class="lb-kbd">Esc</kbd> <span>Close</span>
          </span>
        </div>

        <!-- Inline move panel (shown when moveOpen) -->
        <div *ngIf="moveOpen" class="move-panel"
             role="dialog"
             aria-label="Move photo to cluster"
             (click)="$event.stopPropagation()">
          <div class="move-header">
            <mat-icon>drive_file_move</mat-icon>
            <span>Move to cluster</span>
          </div>
          <div class="move-list">
            <button class="move-item"
                    *ngFor="let c of clusters$ | async; let i = index"
                    [attr.data-move-idx]="i"
                    (click)="moveTo(c)"
                    [disabled]="c.id === activeClusterId || moving()">
              <mat-icon>folder</mat-icon>
              <span class="move-item-name">{{ c.name }}</span>
              <span *ngIf="c.id === activeClusterId" class="move-item-tag">current</span>
            </button>
          </div>
          <div class="move-footer">
            <button class="lb-text-btn" (click)="moveOpen = false" [disabled]="moving()">
              Cancel
            </button>
          </div>

          <div *ngIf="moving()" class="move-loader" aria-live="polite">
            <mat-spinner diameter="28"></mat-spinner>
            <span>Moving…</span>
          </div>
        </div>

      </div>
    </div>
  `,
  styles: [`
    .lightbox-overlay {
      position: fixed;
      inset: 0;
      background: rgba(10, 12, 18, 0.92);
      backdrop-filter: blur(4px);
      display: flex;
      align-items: center;
      justify-content: center;
      z-index: 1000;
    }

    .lightbox-panel {
      background: #151821;
      color: #e6e8ef;
      border-radius: var(--radius-lg);
      max-width: 95vw;
      max-height: 95vh;
      display: flex;
      flex-direction: column;
      overflow: hidden;
      position: relative;
      min-width: 420px;
      box-shadow: 0 20px 50px rgba(0, 0, 0, 0.5);
    }

    /* header */
    .lb-header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-3);
      padding: var(--space-3) var(--space-4);
      background: #1b1f2b;
      border-bottom: 1px solid rgba(255, 255, 255, 0.06);

      .lb-filename {
        font-size: var(--fs-13);
        font-weight: var(--fw-medium);
        color: #cfd4e0;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
        max-width: 60ch;
      }
      .lb-actions {
        display: flex;
        gap: 2px;
        flex-shrink: 0;
      }
    }

    .lb-icon-btn {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      width: 32px;
      height: 32px;
      border: none;
      border-radius: var(--radius-sm);
      background: transparent;
      color: #aab0bf;
      cursor: pointer;
      transition: background var(--dur-fast) var(--ease), color var(--dur-fast) var(--ease);

      mat-icon {
        font-size: 18px !important;
        width: 18px !important;
        height: 18px !important;
      }

      &:hover { background: rgba(255, 255, 255, 0.08); color: #fff; }
      &:disabled { opacity: 0.4; cursor: not-allowed; }

      &.active          { background: rgba(255, 255, 255, 0.1); color: #fff; }
      &.active-pick     { color: #6ee7a0; background: rgba(110, 231, 160, 0.12); }
      &.active-reject   { color: #f87171; background: rgba(248, 113, 113, 0.12); }
    }

    /* image */
    .lb-image-wrap {
      flex: 1;
      display: flex;
      align-items: center;
      justify-content: center;
      overflow: hidden;
      position: relative;
      min-height: 320px;
      background: #0e1016;
    }

    .lb-img {
      max-width: calc(95vw - 120px);
      max-height: calc(95vh - 140px);
      object-fit: contain;
      display: block;
    }

    .nav-btn {
      position: absolute;
      top: 50%;
      transform: translateY(-50%);
      width: 42px;
      height: 42px;
      border: none;
      border-radius: 50%;
      background: rgba(20, 22, 30, 0.7);
      color: rgba(255, 255, 255, 0.85);
      cursor: pointer;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      transition: background var(--dur-fast) var(--ease), color var(--dur-fast) var(--ease);

      mat-icon {
        font-size: 24px !important;
        width: 24px !important;
        height: 24px !important;
      }

      &:hover:not(:disabled) { background: rgba(30, 32, 42, 0.95); color: #fff; }
      &:disabled { opacity: 0.3; cursor: not-allowed; }

      &.nav-prev { left: var(--space-3); }
      &.nav-next { right: var(--space-3); }
    }

    /* footer */
    .lb-footer {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-3);
      padding: var(--space-2) var(--space-4);
      background: #1b1f2b;
      border-top: 1px solid rgba(255, 255, 255, 0.06);
      font-size: var(--fs-12);
      color: #8d93a3;

      .lb-counter {
        font-variant-numeric: tabular-nums;
        font-weight: var(--fw-medium);
        color: #b8bdcb;
      }
      .lb-hints {
        display: flex;
        gap: var(--space-3);
        align-items: center;
        font-size: var(--fs-11);
        flex-wrap: wrap;
      }
    }

    .lb-kbd {
      display: inline-block;
      min-width: 18px;
      padding: 1px 5px;
      margin-right: 4px;
      border: 1px solid #2a2f3d;
      border-bottom-width: 2px;
      border-radius: var(--radius-xs);
      background: #0f1219;
      font-family: var(--font-mono);
      font-size: 10px;
      color: #a5b4fc;
      text-align: center;
      line-height: 1.2;
    }

    /* move panel */
    .move-panel {
      position: absolute;
      right: var(--space-3);
      top: 52px;
      background: #1e222e;
      border: 1px solid rgba(255, 255, 255, 0.08);
      border-radius: var(--radius-md);
      padding: var(--space-3);
      z-index: 10;
      width: 260px;
      max-width: 80vw;
      display: flex;
      flex-direction: column;
      gap: var(--space-2);
      box-shadow: 0 12px 32px rgba(0, 0, 0, 0.45);
    }

    .move-header {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      font-size: var(--fs-12);
      font-weight: var(--fw-semibold);
      color: #cfd4e0;
      letter-spacing: 0.02em;
      text-transform: uppercase;

      mat-icon {
        font-size: 16px !important;
        width: 16px !important;
        height: 16px !important;
        color: #a5b4fc;
      }
    }

    .move-list {
      display: flex;
      flex-direction: column;
      gap: 2px;
      max-height: 280px;
      overflow-y: auto;
      padding-right: 2px;
    }

    .move-item {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      padding: 0 var(--space-3);
      height: 34px;
      border: none;
      background: transparent;
      color: #cfd4e0;
      font-size: var(--fs-13);
      font-family: inherit;
      border-radius: var(--radius-sm);
      cursor: pointer;
      text-align: left;
      transition: background var(--dur-fast) var(--ease), color var(--dur-fast) var(--ease);

      mat-icon {
        font-size: 16px !important;
        width: 16px !important;
        height: 16px !important;
        color: #8d93a3;
        flex-shrink: 0;
      }
      .move-item-name {
        flex: 1;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .move-item-tag {
        font-size: var(--fs-11);
        color: #8d93a3;
      }

      &:hover:not(:disabled) { background: rgba(255, 255, 255, 0.06); color: #fff; }
      &:disabled { opacity: 0.4; cursor: not-allowed; }
      &:focus-visible { outline: 2px solid #a5b4fc; outline-offset: -2px; }
    }

    .move-footer {
      display: flex;
      justify-content: flex-end;
      padding-top: var(--space-1);
      border-top: 1px solid rgba(255, 255, 255, 0.06);
    }

    .lb-text-btn {
      border: none;
      background: transparent;
      color: #8d93a3;
      font-family: inherit;
      font-size: var(--fs-12);
      padding: 6px 10px;
      border-radius: var(--radius-sm);
      cursor: pointer;
      transition: background var(--dur-fast) var(--ease), color var(--dur-fast) var(--ease);

      &:hover:not(:disabled) { background: rgba(255, 255, 255, 0.06); color: #fff; }
      &:disabled { opacity: 0.4; cursor: not-allowed; }
    }

    .move-loader {
      position: absolute;
      inset: 0;
      display: flex;
      align-items: center;
      justify-content: center;
      gap: var(--space-2);
      background: rgba(30, 34, 46, 0.9);
      border-radius: var(--radius-md);
      color: #fff;
      font-size: var(--fs-13);
    }
    .move-loader ::ng-deep circle { stroke: #a5b4fc; }
  `],
})
export class LightboxComponent implements OnInit {
  private route         = inject(ActivatedRoute);
  private router        = inject(Router);
  private api           = inject(ApiService);
  private clustersStore = inject(ClustersStore);
  private destroyRef    = inject(DestroyRef);
  private snack         = inject(MatSnackBar);

  photos: PhotoSummary[]  = [];
  clusters$ = this.clustersStore.all$;
  activeClusterId = 0;
  projectId = 0;

  idx       = signal(0);
  current   = signal<PhotoSummary | null>(null);
  moveOpen  = false;
  moving    = signal(false);

  private _picked   = new Set<number>();
  private _rejected = new Set<number>();

  isPicked  = signal(false);
  isRejected = signal(false);

  ngOnInit() {
    this.projectId       = Number(this.route.snapshot.paramMap.get('id'));
    this.activeClusterId = Number(this.route.snapshot.paramMap.get('clusterId'));
    const startId        = Number(this.route.snapshot.queryParamMap.get('photoId'));

    this.api.getClusterPhotos(this.projectId, this.activeClusterId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: photos => {
          this.photos = photos;
          // Pre-seed pick/reject state from server-side flags
          for (const p of photos) {
            if (p.isPicked)   this._picked.add(p.id);
            if (p.isRejected) this._rejected.add(p.id);
          }
          const startIdx = photos.findIndex(p => p.id === startId);
          this.navigate(startIdx >= 0 ? startIdx : 0);
        },
        error: () => this.snack.open('Failed to load photos', 'Dismiss', { duration: 4000, panelClass: 'toast-err' }),
      });
  }

  @HostListener('window:keydown', ['$event'])
  onKey(e: KeyboardEvent) {
    // Escape closes move-panel first if it's open; otherwise closes lightbox
    if (e.key === 'Escape' && this.moveOpen) {
      this.moveOpen = false;
      e.stopPropagation();
      return;
    }
    // Don't hijack arrow keys while user is tabbing within the move-panel
    if (this.moveOpen && (e.key === 'ArrowLeft' || e.key === 'ArrowRight')) return;

    switch (e.key) {
      case 'ArrowLeft':  this.prev(); break;
      case 'ArrowRight': this.next(); break;
      case 'p':
      case 'P':          this.pick();   break;
      case 'x':
      case 'X':          this.reject(); break;
      case 'm':
      case 'M':          this.openMoveDialog(); break;
      case 'Escape':     this.close();  break;
    }
  }

  navigate(i: number) {
    if (i < 0 || i >= this.photos.length) return;
    this.idx.set(i);
    this.current.set(this.photos[i]);
    this.isPicked.set(this._picked.has(this.photos[i].id));
    this.isRejected.set(this._rejected.has(this.photos[i].id));
  }

  prev() { this.navigate(this.idx() - 1); }
  next() { this.navigate(this.idx() + 1); }

  /** Full-resolution image URL — spec §6.1: lightbox shows full-res, not thumbnail. */
  imgUrl(): string {
    const photo = this.current();
    if (!photo) return '';
    return this.api.photoImageUrl(photo.id);
  }

  pick() {
    const photo = this.current(); if (!photo) return;
    const newVal = !this._picked.has(photo.id);
    if (newVal) {
      this._picked.add(photo.id);
      this._rejected.delete(photo.id);
    } else {
      this._picked.delete(photo.id);
    }
    this.isPicked.set(newVal);
    this.isRejected.set(false);
    // Persist immediately
    this.api.flagPhoto(photo.id, newVal, false)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        error: () => this.snack.open('Failed to save pick state', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  reject() {
    const photo = this.current(); if (!photo) return;
    const newVal = !this._rejected.has(photo.id);
    if (newVal) {
      this._rejected.add(photo.id);
      this._picked.delete(photo.id);
    } else {
      this._rejected.delete(photo.id);
    }
    this.isRejected.set(newVal);
    this.isPicked.set(false);
    // Persist immediately
    this.api.flagPhoto(photo.id, false, newVal)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        error: () => this.snack.open('Failed to save reject state', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  openMoveDialog() {
    this.moveOpen = !this.moveOpen;
    if (this.moveOpen) {
      // Focus first enabled cluster button after the panel renders so the
      // user can immediately press Enter to move to it.
      queueMicrotask(() => {
        const firstEnabled = document.querySelector<HTMLButtonElement>(
          '.move-panel .move-list button:not([disabled])'
        );
        firstEnabled?.focus();
      });
    }
  }

  moveTo(cluster: ClusterSummary) {
    const photo = this.current(); if (!photo) return;
    if (this.moving()) return;
    this.moving.set(true);
    this.api.movePhoto(photo.id, cluster.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.moving.set(false);
          this.moveOpen = false;
          this.snack.open(`Moved to ${cluster.name}`, 'Dismiss', { duration: 2500, panelClass: 'toast-ok' });
          this.photos = this.photos.filter(p => p.id !== photo.id);
          if (this.photos.length === 0) { this.close(); return; }
          this.navigate(Math.min(this.idx(), this.photos.length - 1));
        },
        error: () => {
          this.moving.set(false);
          this.snack.open('Failed to move photo', 'Dismiss', { duration: 4000, panelClass: 'toast-err' });
        },
      });
  }

  close() {
    this.router.navigate(['/shoots', this.projectId]);
  }
}
