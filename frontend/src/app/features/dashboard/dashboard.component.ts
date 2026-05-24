import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ShootsStore } from '../../store/shoots.store';
import { ApiService } from '../../core/api.service';
import { ProjectSummary } from '../../core/api.models';

const PAGE_SIZE = 12;

type LoadState = 'loading' | 'ready' | 'error';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [
    CommonModule, RouterLink,
    MatButtonModule, MatIconModule, MatTooltipModule,
  ],
  template: `
    <div class="page">
      <header class="page-header">
        <div>
          <h1>Shoots</h1>
          <p class="u-muted">All photo shoots on this workstation.</p>
        </div>
        <div class="header-actions">
          <button class="btn btn-ghost"
                  (click)="refresh()"
                  [disabled]="state() === 'loading'"
                  matTooltip="Refresh">
            <mat-icon [class.spin]="state() === 'loading'">refresh</mat-icon>
            <span>Refresh</span>
          </button>
          <a class="btn btn-primary" routerLink="/shoots/new">
            <mat-icon>add</mat-icon>
            <span>New shoot</span>
          </a>
        </div>
      </header>

      <!-- Loading skeletons -->
      <div *ngIf="state() === 'loading'" class="grid" aria-busy="true">
        <div class="card card-skeleton" *ngFor="let i of skeletonSlots">
          <div class="skeleton skeleton--title" style="width: 60%;"></div>
          <div class="skeleton skeleton--text"  style="width: 40%;"></div>
          <div class="skeleton skeleton--thumb" style="margin-top: 14px;"></div>
          <div class="skeleton skeleton--text"  style="width: 70%; margin-top: 14px;"></div>
        </div>
      </div>

      <!-- Error -->
      <div *ngIf="state() === 'error'" class="state-panel state-panel--error">
        <mat-icon>error_outline</mat-icon>
        <div>
          <h3>Couldn't load shoots</h3>
          <p class="u-muted">Check that the backend is running on :5050.</p>
        </div>
        <button class="btn btn-primary" (click)="refresh()">Retry</button>
      </div>

      <!-- Empty -->
      <div *ngIf="state() === 'ready' && total() === 0" class="state-panel">
        <mat-icon>photo_library</mat-icon>
        <div>
          <h3>No shoots yet</h3>
          <p class="u-muted">Create your first shoot to start sorting photos.</p>
        </div>
        <a class="btn btn-primary" routerLink="/shoots/new">
          <mat-icon>add</mat-icon>
          <span>New shoot</span>
        </a>
      </div>

      <!-- Grid -->
      <div *ngIf="state() === 'ready' && total() > 0">
        <div class="grid">
          <article
            *ngFor="let shoot of pageRows(); trackBy: trackId"
            class="card shoot-card"
            tabindex="0"
            role="button"
            [attr.aria-label]="'Open ' + shoot.name"
            (click)="open(shoot)"
            (keydown.enter)="open(shoot)"
            (keydown.space)="open(shoot); $event.preventDefault()">
            <div class="shoot-head">
              <h3 class="shoot-title">{{ shoot.name }}</h3>
              <button class="icon-btn icon-btn--danger"
                      (click)="delete($event, shoot)"
                      matTooltip="Delete shoot"
                      aria-label="Delete shoot">
                <mat-icon>delete_outline</mat-icon>
              </button>
            </div>
            <div class="shoot-meta">
              <span class="chip">
                <mat-icon>event</mat-icon>
                {{ shoot.shootDate | date:'mediumDate' }}
              </span>
            </div>
            <div class="shoot-stats">
              <div class="stat">
                <span class="stat-value">{{ shoot.photoCount | number }}</span>
                <span class="stat-label">Photos</span>
              </div>
              <div class="stat-divider"></div>
              <div class="stat">
                <span class="stat-value">{{ shoot.clusterCount | number }}</span>
                <span class="stat-label">Clusters</span>
              </div>
            </div>
          </article>
        </div>

        <!-- Pagination -->
        <nav class="pager" *ngIf="totalPages() > 1" aria-label="Pagination">
          <button class="btn btn-ghost"
                  (click)="prevPage()"
                  [disabled]="page() === 1">
            <mat-icon>chevron_left</mat-icon> Prev
          </button>
          <span class="pager-status">
            Page <strong>{{ page() }}</strong> of {{ totalPages() }}
            · {{ rangeLabel() }} of {{ total() }}
          </span>
          <button class="btn btn-ghost"
                  (click)="nextPage()"
                  [disabled]="page() === totalPages()">
            Next <mat-icon>chevron_right</mat-icon>
          </button>
        </nav>
      </div>
    </div>
  `,
  styles: [`
    :host { display: block; width: 100%; height: 100%; overflow-y: auto; }

    .page {
      max-width: 1280px;
      margin: 0 auto;
      padding: var(--space-8) var(--space-6) var(--space-10);
    }

    .page-header {
      display: flex;
      align-items: flex-end;
      justify-content: space-between;
      gap: var(--space-4);
      margin-bottom: var(--space-6);

      h1 { margin: 0 0 4px; font-size: var(--fs-24); }
      p  { font-size: var(--fs-13); }
    }

    .header-actions { display: flex; gap: var(--space-2); }

    /* Button system — scoped to tokens, shared look */
    .btn {
      display: inline-flex;
      align-items: center;
      gap: var(--space-2);
      height: 34px;
      padding: 0 var(--space-4);
      border-radius: var(--radius-md);
      border: 1px solid transparent;
      font-family: inherit;
      font-size: var(--fs-13);
      font-weight: var(--fw-medium);
      cursor: pointer;
      transition: background var(--dur-fast) var(--ease),
                  border-color var(--dur-fast) var(--ease),
                  transform var(--dur-fast) var(--ease);

      mat-icon { font-size: 18px; width: 18px; height: 18px; }

      &:disabled { opacity: 0.5; cursor: not-allowed; }
      &:active:not(:disabled) { transform: translateY(1px); }
    }
    .btn-primary {
      background: var(--accent);
      color: var(--on-accent);
      &:hover:not(:disabled) { background: var(--accent-hover); }
    }
    .btn-ghost {
      background: var(--bg-surface);
      color: var(--text);
      border-color: var(--border);
      &:hover:not(:disabled) { background: var(--bg-hover); border-color: var(--border-strong); }
    }

    .icon-btn {
      display: inline-flex;
      align-items: center; justify-content: center;
      width: 28px; height: 28px;
      border-radius: var(--radius-sm);
      border: none;
      background: transparent;
      color: var(--text-muted);
      cursor: pointer;
      transition: background var(--dur-fast) var(--ease), color var(--dur-fast) var(--ease);

      mat-icon { font-size: 18px; width: 18px; height: 18px; }

      &:hover { background: var(--bg-hover); color: var(--text); }
      &--danger:hover { background: var(--danger-soft); color: var(--danger); }
    }

    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(260px, 1fr));
      gap: var(--space-4);
    }

    .card {
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-lg);
      padding: var(--space-4);
      box-shadow: var(--shadow-e1);
    }

    .card-skeleton {
      display: flex; flex-direction: column; gap: 4px;
      min-height: 180px;
    }

    .shoot-card {
      cursor: pointer;
      transition: transform var(--dur-fast) var(--ease),
                  box-shadow var(--dur-base) var(--ease),
                  border-color var(--dur-fast) var(--ease);

      &:hover {
        transform: translateY(-1px);
        box-shadow: var(--shadow-e2);
        border-color: var(--accent-soft-strong);
      }

      &:focus-visible {
        border-color: var(--accent);
        box-shadow: var(--shadow-focus);
      }
    }

    .shoot-head {
      display: flex;
      align-items: flex-start;
      justify-content: space-between;
      gap: var(--space-2);
      margin-bottom: var(--space-2);
    }

    .shoot-title {
      font-size: var(--fs-15);
      font-weight: var(--fw-semibold);
      color: var(--text);
      margin: 0;
      line-height: 1.3;
      overflow: hidden;
      display: -webkit-box;
      -webkit-line-clamp: 2;
      -webkit-box-orient: vertical;
      word-break: break-word;
    }

    .shoot-meta { display: flex; gap: var(--space-2); margin-bottom: var(--space-4); }

    .chip {
      display: inline-flex;
      align-items: center;
      gap: 4px;
      height: 22px;
      padding: 0 8px;
      border-radius: var(--radius-pill);
      background: var(--bg-sunken);
      color: var(--text-muted);
      font-size: var(--fs-11);
      font-weight: var(--fw-medium);

      mat-icon { font-size: 12px; width: 12px; height: 12px; }
    }

    .shoot-stats {
      display: flex;
      align-items: center;
      padding: var(--space-3);
      background: var(--bg-sunken);
      border-radius: var(--radius-md);
      gap: var(--space-3);
    }
    .stat {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      flex: 1;
    }
    .stat-value { font-size: var(--fs-18); font-weight: var(--fw-semibold); color: var(--text); line-height: 1.1; }
    .stat-label { font-size: var(--fs-11); color: var(--text-muted); text-transform: uppercase; letter-spacing: 0.04em; }
    .stat-divider { width: 1px; align-self: stretch; background: var(--border); }

    .state-panel {
      margin-top: var(--space-10);
      display: flex;
      align-items: center;
      gap: var(--space-4);
      padding: var(--space-6);
      background: var(--bg-surface);
      border: 1px dashed var(--border);
      border-radius: var(--radius-lg);

      mat-icon { font-size: 32px; width: 32px; height: 32px; color: var(--text-faint); }
      h3 { margin: 0 0 4px; }

      &--error mat-icon { color: var(--danger); }
    }

    .pager {
      display: flex;
      align-items: center;
      justify-content: center;
      gap: var(--space-3);
      margin-top: var(--space-8);
    }
    .pager-status { font-size: var(--fs-13); color: var(--text-muted); }

    .spin { animation: ws-spin 0.9s linear infinite; }
    @keyframes ws-spin { to { transform: rotate(360deg); } }
  `],
})
export class DashboardComponent implements OnInit {
  private shootsStore = inject(ShootsStore);
  private api         = inject(ApiService);
  private router      = inject(Router);
  private snack       = inject(MatSnackBar);

  readonly skeletonSlots = Array.from({ length: 8 });

  state   = signal<LoadState>('loading');
  rows    = signal<ProjectSummary[]>([]);
  page    = signal(1);

  total       = computed(() => this.rows().length);
  totalPages  = computed(() => Math.max(1, Math.ceil(this.total() / PAGE_SIZE)));
  pageRows    = computed(() => {
    const start = (this.page() - 1) * PAGE_SIZE;
    return this.rows().slice(start, start + PAGE_SIZE);
  });
  rangeLabel  = computed(() => {
    const start = (this.page() - 1) * PAGE_SIZE + 1;
    const end   = Math.min(this.page() * PAGE_SIZE, this.total());
    return `${start}–${end}`;
  });

  ngOnInit() { this.refresh(); }

  refresh() {
    this.state.set('loading');
    this.api.listProjects().subscribe({
      next: rows => {
        this.rows.set(rows);
        this.shootsStore.refresh(); // keep store hydrated for other screens
        if (this.page() > this.totalPages()) this.page.set(this.totalPages());
        this.state.set('ready');
      },
      error: () => {
        this.state.set('error');
        this.snack.open('Failed to load shoots', 'Dismiss', {
          duration: 4000,
          panelClass: 'toast-err',
        });
      },
    });
  }

  open(shoot: ProjectSummary) {
    this.router.navigate(['/shoots', shoot.id]);
  }

  delete(event: MouseEvent, shoot: ProjectSummary) {
    event.stopPropagation();
    if (!confirm(`Delete "${shoot.name}"? The database record is removed — files on disk are kept.`)) return;

    this.api.deleteProject(shoot.id).subscribe({
      next: () => {
        this.rows.update(list => list.filter(r => r.id !== shoot.id));
        this.shootsStore.removeOne(shoot.id);
        if (this.page() > this.totalPages()) this.page.set(this.totalPages());
        this.snack.open(`Deleted "${shoot.name}"`, 'Dismiss', {
          duration: 2500,
          panelClass: 'toast-ok',
        });
      },
      error: () => this.snack.open('Failed to delete shoot', 'Dismiss', {
        duration: 4000,
        panelClass: 'toast-err',
      }),
    });
  }

  prevPage() { if (this.page() > 1)              this.page.update(p => p - 1); }
  nextPage() { if (this.page() < this.totalPages()) this.page.update(p => p + 1); }

  trackId = (_: number, row: ProjectSummary) => row.id;
}
