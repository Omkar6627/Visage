import { Component, OnInit, inject, signal, computed, DestroyRef } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { forkJoin, of } from 'rxjs';
import { catchError, map } from 'rxjs/operators';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatSnackBar } from '@angular/material/snack-bar';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatChipsModule } from '@angular/material/chips';
import { ApiService } from '../../core/api.service';
import { ClusterSummary } from '../../core/api.models';

interface FaceLabelEntry {
  cluster: ClusterSummary;
  /** Representative thumbnails (up to 3 most central photos in the cluster) */
  repPhotos: string[];
  /** Current name typed by the photographer */
  editName: string;
  /** true = user skipped this cluster */
  skipped: boolean;
  /** true = rename confirmed */
  done: boolean;
  saving: boolean;
  error: string;
}

@Component({
  selector: 'app-face-labelling',
  standalone: true,
  imports: [
    CommonModule, FormsModule, RouterLink,
    MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule,
    MatIconModule, MatProgressSpinnerModule, MatTooltipModule, MatChipsModule,
  ],
  template: `
    <div class="page">
      <div class="page-inner page-inner--narrow">

        <a class="back-link" [routerLink]="['/shoots', projectId]">
          <mat-icon>arrow_back</mat-icon>
          <span>Back to gallery</span>
        </a>

        <div class="page-header" style="margin-top: 12px; margin-bottom: var(--space-5);">
          <div>
            <h1>Face labelling</h1>
            <p>Name the anonymous face clusters. Skip any you don't want to rename.</p>
          </div>
        </div>

        <!-- Progress summary -->
        <div *ngIf="entries().length" class="progress-row">
          <span class="progress-text">
            <strong>{{ doneCount() }}</strong> / {{ entries().length }} labelled
          </span>
          <div class="progress-track">
            <div class="progress-fill"
                 [style.width.%]="doneCount() / entries().length * 100"></div>
          </div>
        </div>

        <!-- Loading skeleton -->
        <div *ngIf="loading()" class="skel-list" aria-busy="true">
          <div class="cluster-card" *ngFor="let _ of [].constructor(3)">
            <div class="thumbs-row">
              <div class="skeleton skel-thumb"></div>
              <div class="skeleton skel-thumb"></div>
              <div class="skeleton skel-thumb"></div>
            </div>
            <div class="skeleton skeleton--title" style="width: 40%"></div>
            <div class="skeleton skeleton--text" style="width: 70%"></div>
          </div>
        </div>

        <!-- Empty state -->
        <div *ngIf="!loading() && entries().length === 0" class="state-panel">
          <mat-icon>face_retouching_off</mat-icon>
          <div>
            <h3>No face clusters found</h3>
            <p>Run AI processing first, then come back here to label faces.</p>
          </div>
          <div class="state-panel__actions">
            <a class="btn btn-primary" [routerLink]="['/shoots', projectId]">
              Back to gallery
            </a>
          </div>
        </div>

        <!-- Cluster cards -->
        <div *ngFor="let entry of entries()" class="cluster-card"
             [class.done]="entry.done"
             [class.skipped]="entry.skipped">

          <!-- Rep thumbnails -->
          <div class="thumbs-row">
            <img *ngFor="let url of entry.repPhotos"
                 [src]="url"
                 class="thumb"
                 alt="face cluster photo"
                 (error)="onThumbError($event)" />
            <div *ngIf="entry.repPhotos.length === 0" class="thumb-placeholder">
              <mat-icon>face</mat-icon>
            </div>
          </div>

          <!-- Info row -->
          <div class="cluster-info">
            <span class="cluster-current">{{ entry.cluster.name }}</span>
            <span class="chip">{{ entry.cluster.photoCount }} photos</span>
          </div>

          <!-- Done state -->
          <div *ngIf="entry.done" class="state-row state-row--done">
            <mat-icon>check_circle</mat-icon>
            <span>Renamed to <strong>{{ entry.cluster.name }}</strong></span>
            <button class="btn btn-subtle btn-sm" (click)="undoEntry(entry)">Undo</button>
          </div>

          <!-- Skipped state -->
          <div *ngIf="entry.skipped && !entry.done" class="state-row state-row--skip">
            <mat-icon>skip_next</mat-icon>
            <span>Skipped — keeping original name</span>
            <button class="btn btn-subtle btn-sm" (click)="entry.skipped = false">Edit</button>
          </div>

          <!-- Edit form -->
          <div *ngIf="!entry.done && !entry.skipped" class="edit-row">
            <mat-form-field appearance="outline" subscriptSizing="dynamic" class="name-input">
              <mat-label>New name</mat-label>
              <input matInput [(ngModel)]="entry.editName"
                     placeholder="e.g. Bride's Friends"
                     [disabled]="entry.saving"
                     (keydown.enter)="save(entry)" />
            </mat-form-field>

            <button class="btn btn-primary"
                    [disabled]="!entry.editName.trim() || entry.saving"
                    (click)="save(entry)">
              <mat-spinner *ngIf="entry.saving" diameter="16"></mat-spinner>
              <mat-icon *ngIf="!entry.saving">save</mat-icon>
              <span>Save</span>
            </button>

            <button class="btn btn-subtle"
                    [disabled]="entry.saving"
                    (click)="skip(entry)">
              Skip
            </button>

            <p *ngIf="entry.error" class="error-inline">{{ entry.error }}</p>
          </div>

        </div>

        <!-- All done CTA -->
        <div *ngIf="!loading() && entries().length > 0 && doneCount() + skippedCount() === entries().length"
             class="callout callout--success done-banner">
          <mat-icon>celebration</mat-icon>
          <span><strong>All clusters labelled!</strong> Nice work.</span>
          <a class="btn btn-primary btn-sm" [routerLink]="['/shoots', projectId]">
            Go to gallery
          </a>
        </div>

      </div>
    </div>
  `,
  styles: [`
    .progress-row {
      display: flex;
      align-items: center;
      gap: var(--space-3);
      margin-bottom: var(--space-6);
      padding: var(--space-3) var(--space-4);
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-md);

      .progress-text {
        font-size: var(--fs-13);
        color: var(--text-muted);
        white-space: nowrap;
        font-variant-numeric: tabular-nums;
        strong { color: var(--text); font-weight: var(--fw-semibold); }
      }
      .progress-track {
        flex: 1;
        height: 6px;
        background: var(--bg-sunken);
        border-radius: var(--radius-pill);
        overflow: hidden;
      }
      .progress-fill {
        height: 100%;
        background: var(--accent);
        border-radius: var(--radius-pill);
        transition: width var(--dur-base) var(--ease);
      }
    }

    .skel-list { display: flex; flex-direction: column; gap: var(--space-4); }
    .skel-thumb {
      width: 88px;
      height: 88px;
      border-radius: var(--radius-md);
    }

    .cluster-card {
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-lg);
      padding: var(--space-4);
      margin-bottom: var(--space-4);
      box-shadow: var(--shadow-e1);
      transition: border-color var(--dur-base) var(--ease), background var(--dur-base) var(--ease);

      &.done {
        border-color: color-mix(in srgb, var(--success) 35%, transparent);
        background: color-mix(in srgb, var(--success) 5%, var(--bg-surface));
      }
      &.skipped { opacity: 0.7; }
    }

    .thumbs-row {
      display: flex;
      gap: var(--space-2);
      margin-bottom: var(--space-3);

      .thumb {
        width: 88px;
        height: 88px;
        object-fit: cover;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
      }
      .thumb-placeholder {
        width: 88px;
        height: 88px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
        background: var(--bg-sunken);
        display: flex;
        align-items: center;
        justify-content: center;

        mat-icon { color: var(--text-faint); font-size: 32px; width: 32px; height: 32px; }
      }
    }

    .cluster-info {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      margin-bottom: var(--space-3);

      .cluster-current {
        font-size: var(--fs-13);
        color: var(--text-muted);
      }
    }

    .state-row {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      font-size: var(--fs-13);
      color: var(--text);

      mat-icon {
        font-size: 18px !important;
        width: 18px !important;
        height: 18px !important;
      }
      button { margin-left: auto; }

      &--done mat-icon { color: var(--success); }
      &--skip mat-icon { color: var(--text-faint); }
    }

    .edit-row {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      flex-wrap: wrap;

      .name-input { flex: 1; min-width: 200px; }
      .error-inline {
        color: var(--danger);
        font-size: var(--fs-12);
        width: 100%;
        margin: 0;
      }
    }

    mat-spinner ::ng-deep circle { stroke: var(--on-accent); }

    .done-banner {
      display: flex;
      align-items: center;
      gap: var(--space-3);
      margin-top: var(--space-4);

      > span { flex: 1; }
    }
  `],
})
export class FaceLabellingComponent implements OnInit {
  private route      = inject(ActivatedRoute);
  private api        = inject(ApiService);
  private destroyRef = inject(DestroyRef);
  private snack      = inject(MatSnackBar);

  projectId = 0;
  loading   = signal(true);
  entries   = signal<FaceLabelEntry[]>([]);

  doneCount    = computed(() => this.entries().filter(e => e.done).length);
  skippedCount = computed(() => this.entries().filter(e => e.skipped).length);

  ngOnInit() {
    this.projectId = Number(this.route.snapshot.paramMap.get('id'));
    this.load();
  }

  load() {
    this.loading.set(true);
    this.api.getProject(this.projectId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: project => {
          // Only face-kind clusters that haven't been named by VIP matching
          // (names starting with "Unknown" or containing "face" cluster kind)
          const faceClusters = project.clusters.filter(
            c => c.kind === 'face' || c.name.toLowerCase().includes('unknown')
          );

          const built: FaceLabelEntry[] = faceClusters.map(c => ({
            cluster:   c,
            repPhotos: [],
            editName:  '',
            skipped:   false,
            done:      false,
            saving:    false,
            error:     '',
          }));

          this.entries.set(built);
          this.loading.set(false);

          // Kick off representative-thumbnail lookup for each cluster
          this.loadRepresentatives(built);
        },
        error: () => {
          this.loading.set(false);
          this.snack.open('Failed to load face clusters', 'Dismiss', { duration: 3000, panelClass: 'toast-err' });
        },
      });
  }

  /**
   * For each entry, fetch the first 3 photos of its cluster and set repPhotos to their
   * thumbnail URLs. Spec §4.2 — photographer needs visual context to name the cluster.
   */
  private loadRepresentatives(built: FaceLabelEntry[]) {
    const lookups = built.map(entry =>
      this.api.getClusterPhotos(this.projectId, entry.cluster.id).pipe(
        map(photos => photos.slice(0, 3).map(p => this.api.thumbnailUrl(this.projectId, p.fileName))),
        catchError(() => of([] as string[])),
        map(urls => ({ clusterId: entry.cluster.id, urls }))
      )
    );

    if (!lookups.length) return;

    forkJoin(lookups)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(results => {
        this.entries.update(list =>
          list.map(e => {
            const hit = results.find(r => r.clusterId === e.cluster.id);
            return hit ? { ...e, repPhotos: hit.urls } : e;
          })
        );
      });
  }

  save(entry: FaceLabelEntry) {
    if (!entry.editName.trim()) return;
    entry.saving = true;
    entry.error  = '';

    this.api.renameCluster(entry.cluster.id, entry.editName.trim())
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          entry.cluster = { ...entry.cluster, name: entry.editName.trim() };
          entry.done    = true;
          entry.saving  = false;
          this.entries.update(v => [...v]); // trigger change detection
          this.snack.open(`Renamed to "${entry.cluster.name}"`, '', { duration: 2000, panelClass: 'toast-ok' });
        },
        error: err => {
          entry.error  = err.error?.error ?? 'Rename failed.';
          entry.saving = false;
          this.entries.update(v => [...v]);
        },
      });
  }

  skip(entry: FaceLabelEntry) {
    entry.skipped = true;
    this.entries.update(v => [...v]);
  }

  undoEntry(entry: FaceLabelEntry) {
    entry.done    = false;
    entry.editName = '';
    this.entries.update(v => [...v]);
  }

  onThumbError(event: Event) {
    (event.target as HTMLImageElement).style.display = 'none';
  }
}
