import { Component, OnInit, inject, signal, DestroyRef } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ApiService } from '../../core/api.service';

type ExportMode = 'xmp-sidecars' | 'zip' | 'lrcat';

interface ExportResult {
  mode: ExportMode;
  outputPath: string;
}

@Component({
  selector: 'app-export',
  standalone: true,
  imports: [
    CommonModule, RouterLink,
    MatIconModule, MatProgressSpinnerModule,
  ],
  template: `
    <div class="page">
      <div class="page-inner page-inner--narrow">

        <a class="back-link" [routerLink]="['/shoots', projectId]">
          <mat-icon>arrow_back</mat-icon>
          <span>Back to gallery</span>
        </a>

        <div class="page-header" style="margin-top: 12px;">
          <div>
            <h1>Export</h1>
            <p>Deliver sorted photos to your editor or client.</p>
          </div>
        </div>

        <!-- Sorted folders — always available -->
        <section class="card ex-card">
          <div class="card-body ex-body">
            <div class="ex-icon ex-icon--success">
              <mat-icon>folder_open</mat-icon>
            </div>
            <div class="ex-content">
              <div class="ex-head">
                <h2>Sorted folders</h2>
                <span class="chip chip-success">Ready</span>
              </div>
              <p class="ex-subtitle">Photos are already on disk in named cluster folders.</p>
              <p>
                Open the shoot root in Explorer to deliver them directly — no extra step.
              </p>
              <div class="callout">
                <mat-icon>lightbulb</mat-icon>
                <span>Import the shoot root into Lightroom Classic to see the cluster folder structure automatically.</span>
              </div>
            </div>
          </div>
        </section>

        <!-- XMP sidecars -->
        <section class="card ex-card">
          <div class="card-body ex-body">
            <div class="ex-icon">
              <mat-icon>description</mat-icon>
            </div>
            <div class="ex-content">
              <div class="ex-head">
                <h2>Lightroom XMP sidecars</h2>
              </div>
              <p class="ex-subtitle">One .xmp per photo — picked up automatically on import.</p>
              <p>
                Generates a <code>.xmp</code> sidecar next to each photo, tagged with the cluster
                name as a hierarchical Lightroom keyword. Lightroom reads these when you import
                the folder.
              </p>
              <button class="btn btn-primary"
                      [disabled]="busy()"
                      (click)="runExport('xmp-sidecars')">
                <mat-spinner *ngIf="busy() && activeMode() === 'xmp-sidecars'" diameter="16"></mat-spinner>
                <mat-icon *ngIf="!(busy() && activeMode() === 'xmp-sidecars')">auto_fix_high</mat-icon>
                <span>Generate XMP sidecars</span>
              </button>
            </div>
          </div>
        </section>

        <!-- Lightroom catalog XML -->
        <section class="card ex-card">
          <div class="card-body ex-body">
            <div class="ex-icon">
              <mat-icon>menu_book</mat-icon>
            </div>
            <div class="ex-content">
              <div class="ex-head">
                <h2>Lightroom catalog XML</h2>
              </div>
              <p class="ex-subtitle"><code>catalog.xml</code> — import via File → Import from Another Catalog.</p>
              <p>
                Generates a <code>catalog.xml</code> inside <code>export/</code> with your full
                folder structure, photo paths, and quality flags (blurry/duplicate photos marked
                as rejected).
              </p>
              <button class="btn btn-primary"
                      [disabled]="busy()"
                      (click)="runExport('lrcat')">
                <mat-spinner *ngIf="busy() && activeMode() === 'lrcat'" diameter="16"></mat-spinner>
                <mat-icon *ngIf="!(busy() && activeMode() === 'lrcat')">library_books</mat-icon>
                <span>Generate catalog XML</span>
              </button>
            </div>
          </div>
        </section>

        <!-- ZIP per cluster -->
        <section class="card ex-card">
          <div class="card-body ex-body">
            <div class="ex-icon">
              <mat-icon>archive</mat-icon>
            </div>
            <div class="ex-content">
              <div class="ex-head">
                <h2>ZIP per album</h2>
              </div>
              <p class="ex-subtitle">One .zip per cluster — share via WhatsApp or Google Drive.</p>
              <p>
                Packages each cluster as a separate <code>.zip</code> file inside an
                <code>export/</code> folder in the shoot root.
              </p>
              <button class="btn btn-ghost"
                      [disabled]="busy()"
                      (click)="runExport('zip')">
                <mat-spinner *ngIf="busy() && activeMode() === 'zip'" diameter="16"></mat-spinner>
                <mat-icon *ngIf="!(busy() && activeMode() === 'zip')">archive</mat-icon>
                <span>Create ZIP files</span>
              </button>
            </div>
          </div>
        </section>

        <!-- Error -->
        <div *ngIf="error()" class="callout callout--warn">
          <mat-icon>error_outline</mat-icon>
          <span>{{ error() }}</span>
        </div>

        <!-- Results -->
        <section *ngIf="results().length" class="results-section">
          <span class="section-label">Completed exports</span>
          <div class="result-row" *ngFor="let r of results()">
            <mat-icon class="result-icon">check_circle</mat-icon>
            <div class="result-info">
              <span class="result-mode">{{ modeLabel(r.mode) }}</span>
              <span class="result-path u-mono">{{ r.outputPath }}</span>
            </div>
          </div>
        </section>

      </div>
    </div>
  `,
  styles: [`
    .ex-card { margin-bottom: var(--space-4); }

    .ex-body {
      display: flex;
      gap: var(--space-4);
      align-items: flex-start;
    }

    .ex-icon {
      width: 40px;
      height: 40px;
      border-radius: var(--radius-md);
      background: var(--accent-soft);
      color: var(--accent);
      display: flex;
      align-items: center;
      justify-content: center;
      flex-shrink: 0;

      mat-icon {
        font-size: 22px !important;
        width: 22px !important;
        height: 22px !important;
      }

      &--success {
        background: var(--success-soft);
        color: var(--success);
      }
    }

    .ex-content {
      flex: 1;
      min-width: 0;

      h2 {
        font-size: var(--fs-16);
        font-weight: var(--fw-semibold);
        color: var(--text);
        margin: 0;
      }
      p {
        font-size: var(--fs-13);
        color: var(--text-muted);
        line-height: var(--lh-base);
        margin: 0 0 var(--space-3);
      }
      .ex-subtitle {
        font-size: var(--fs-12);
        color: var(--text-faint);
        margin: 2px 0 var(--space-3);
      }
    }

    .ex-head {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      margin-bottom: 2px;
    }

    .callout { margin-top: var(--space-3); }

    .results-section {
      margin-top: var(--space-6);
      padding-top: var(--space-4);
      border-top: 1px solid var(--border-subtle);
    }

    .result-row {
      display: flex;
      align-items: flex-start;
      gap: var(--space-2);
      padding: var(--space-3) 0;
      border-bottom: 1px solid var(--border-subtle);

      &:last-child { border-bottom: none; }

      .result-icon {
        color: var(--success);
        flex-shrink: 0;
        font-size: 20px;
        width: 20px;
        height: 20px;
      }

      .result-info {
        display: flex;
        flex-direction: column;
        gap: 2px;
        min-width: 0;
        flex: 1;

        .result-mode {
          font-size: var(--fs-13);
          font-weight: var(--fw-semibold);
          color: var(--text);
        }
        .result-path {
          font-size: var(--fs-12);
          color: var(--text-muted);
          word-break: break-all;
        }
      }
    }

    mat-spinner ::ng-deep circle { stroke: var(--on-accent); }
  `],
})
export class ExportComponent implements OnInit {
  private route      = inject(ActivatedRoute);
  private api        = inject(ApiService);
  private destroyRef = inject(DestroyRef);
  private snack      = inject(MatSnackBar);

  projectId = 0;

  busy       = signal(false);
  activeMode = signal<ExportMode | null>(null);
  results    = signal<ExportResult[]>([]);
  error      = signal('');

  ngOnInit() {
    this.projectId = Number(this.route.snapshot.paramMap.get('id'));
  }

  runExport(mode: ExportMode) {
    this.busy.set(true);
    this.activeMode.set(mode);
    this.error.set('');

    this.api.exportProject(this.projectId, mode)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: res => {
          this.results.update(prev => [{ mode, outputPath: res.outputPath }, ...prev]);
          this.busy.set(false);
          this.activeMode.set(null);
          this.snack.open(`${this.modeLabel(mode)} ready`, '', {
            duration: 3000, panelClass: 'toast-ok',
          });
        },
        error: err => {
          const msg = err.error?.error ?? 'Export failed. Check backend logs.';
          this.error.set(msg);
          this.busy.set(false);
          this.activeMode.set(null);
          this.snack.open(msg, 'Dismiss', { duration: 4500, panelClass: 'toast-err' });
        },
      });
  }

  modeLabel(mode: ExportMode): string {
    if (mode === 'xmp-sidecars') return 'Lightroom XMP Sidecars';
    if (mode === 'lrcat')        return 'Lightroom Catalog XML';
    return 'ZIP per Album';
  }
}
