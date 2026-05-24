import { Component, OnInit, inject, signal, DestroyRef } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSliderModule } from '@angular/material/slider';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { ApiService, LicenseStatus, AppSettings } from '../../core/api.service';

@Component({
  selector: 'app-settings',
  standalone: true,
  imports: [
    CommonModule, FormsModule,
    MatFormFieldModule, MatInputModule,
    MatIconModule, MatProgressSpinnerModule,
    MatSliderModule, MatSnackBarModule,
  ],
  template: `
    <div class="page">
      <div class="page-inner page-inner--narrow">

        <div class="page-header">
          <div>
            <h1>Settings</h1>
            <p>Manage your license and fine-tune AI behavior.</p>
          </div>
        </div>

        <!-- ── License card ────────────────────────────────────────── -->
        <section class="card settings-card">
          <div class="card-header">
            <div>
              <h2>License</h2>
              <p>Activation, plan, and device management.</p>
            </div>
          </div>

          <div class="card-body">
            <div *ngIf="loading()" class="loading-row">
              <mat-spinner diameter="20"></mat-spinner>
              <span>Checking license…</span>
            </div>

            <div *ngIf="!loading() && status() as s" class="license-status">

              <div class="status-row">
                <span class="status-label">Status</span>
                <span class="chip"
                      [class.chip-success]="s.isValid"
                      [class.chip-danger]="!s.isValid">
                  <mat-icon>{{ s.isValid ? 'check_circle' : 'cancel' }}</mat-icon>
                  {{ s.state | titlecase }}
                </span>
              </div>

              <div class="status-row" *ngIf="s.plan">
                <span class="status-label">Plan</span>
                <span class="plan-name">{{ planLabel(s.plan) }}</span>
              </div>

              <div class="status-row" *ngIf="s.plan === 'credits'">
                <span class="status-label">Credits remaining</span>
                <span class="credits" [class.credits--low]="s.creditsRemaining <= 1">
                  {{ s.creditsRemaining }}
                </span>
              </div>

              <div class="status-row" *ngIf="s.expiresAt">
                <span class="status-label">Valid until</span>
                <span class="status-value">{{ s.expiresAt | date:'mediumDate' }}</span>
              </div>

              <div *ngIf="s.isValid" class="deactivate-row">
                <div class="deactivate-copy">
                  <strong>Using another computer?</strong>
                  <span>Release this device to free the seat for a new machine.</span>
                </div>
                <button class="btn btn-danger-ghost"
                        (click)="deactivate()"
                        [disabled]="deactivating()">
                  <mat-spinner *ngIf="deactivating()" diameter="16"></mat-spinner>
                  <mat-icon *ngIf="!deactivating()">logout</mat-icon>
                  <span>{{ deactivating() ? 'Releasing…' : 'Move to another device' }}</span>
                </button>
              </div>
            </div>

            <div class="activate-section" *ngIf="!status()?.isValid && !loading()">
              <p class="activate-hint">
                Enter your license key from <strong>LemonSqueezy</strong>.
              </p>

              <div class="activate-row">
                <mat-form-field appearance="outline" subscriptSizing="dynamic" class="key-field">
                  <mat-label>License key</mat-label>
                  <input matInput [(ngModel)]="licenseKey"
                         placeholder="XXXX-XXXX-XXXX-XXXX"
                         [disabled]="activating()" />
                </mat-form-field>

                <button class="btn btn-primary"
                        (click)="activate()"
                        [disabled]="!licenseKey.trim() || activating()">
                  <mat-spinner *ngIf="activating()" diameter="16"></mat-spinner>
                  <mat-icon *ngIf="!activating()">key</mat-icon>
                  <span>{{ activating() ? 'Activating…' : 'Activate' }}</span>
                </button>
              </div>

              <div *ngIf="activateError()" class="callout callout--warn">
                <mat-icon>error_outline</mat-icon>
                <span>{{ activateError() }}</span>
              </div>
              <div *ngIf="activateSuccess()" class="callout callout--success">
                <mat-icon>check_circle</mat-icon>
                <span>License activated successfully.</span>
              </div>
            </div>
          </div>
        </section>

        <!-- ── AI Thresholds card ──────────────────────────────────── -->
        <section class="card settings-card" *ngIf="appSettings() as s">
          <div class="card-header">
            <div>
              <h2>AI thresholds</h2>
              <p>Changes take effect on the next processing run.</p>
            </div>
          </div>

          <div class="card-body">
            <div class="threshold-row">
              <div class="threshold-label">
                <span class="label-text">VIP face similarity</span>
                <span class="label-hint">
                  Cosine similarity required to match a face to a registered VIP.
                  Lower = more permissive. Default: 0.60.
                </span>
              </div>
              <div class="slider-wrap">
                <mat-slider min="0.3" max="0.95" step="0.05" class="threshold-slider">
                  <input matSliderThumb
                         [(ngModel)]="vipThreshold"
                         (ngModelChange)="settingsDirty = true" />
                </mat-slider>
                <span class="slider-value">{{ vipThreshold | number:'1.2-2' }}</span>
              </div>
            </div>

            <div class="threshold-row">
              <div class="threshold-label">
                <span class="label-text">Person identity sensitivity</span>
                <span class="label-hint">
                  ArcFace cosine threshold for grouping faces into the same person.
                  Lower = more tolerant of side profiles &amp; head turns (recommended: 0.38).
                  Higher = stricter — only near-frontal matches. Default: 0.38.
                </span>
              </div>
              <div class="slider-wrap">
                <mat-slider min="0.20" max="0.70" step="0.01" class="threshold-slider">
                  <input matSliderThumb
                         [(ngModel)]="identityThreshold"
                         (ngModelChange)="settingsDirty = true" />
                </mat-slider>
                <span class="slider-value">{{ identityThreshold | number:'1.2-2' }}</span>
              </div>
            </div>

            <div class="threshold-row">
              <div class="threshold-label">
                <span class="label-text">Blur detection sensitivity</span>
                <span class="label-hint">
                  Laplacian variance below this value is considered blurry.
                  Lower = only flag very blurry photos. Default: 80.
                </span>
              </div>
              <div class="slider-wrap">
                <mat-slider min="10" max="300" step="5" class="threshold-slider">
                  <input matSliderThumb
                         [(ngModel)]="blurThreshold"
                         (ngModelChange)="settingsDirty = true" />
                </mat-slider>
                <span class="slider-value">{{ blurThreshold }}</span>
              </div>
            </div>

            <div class="threshold-row">
              <div class="threshold-label">
                <span class="label-text">Near-duplicate sensitivity</span>
                <span class="label-hint">
                  Perceptual hash Hamming distance at or below this = duplicate.
                  Higher = flag more photos as duplicates. Default: 8.
                </span>
              </div>
              <div class="slider-wrap">
                <mat-slider min="2" max="20" step="1" class="threshold-slider">
                  <input matSliderThumb
                         [(ngModel)]="hammingThreshold"
                         (ngModelChange)="settingsDirty = true" />
                </mat-slider>
                <span class="slider-value">{{ hammingThreshold }}</span>
              </div>
            </div>
          </div>

          <div class="card-footer">
            <button class="btn btn-subtle" (click)="resetThresholds()">
              Reset to defaults
            </button>
            <button class="btn btn-primary"
                    [disabled]="!settingsDirty || savingSettings()"
                    (click)="saveSettings()">
              <mat-spinner *ngIf="savingSettings()" diameter="16"></mat-spinner>
              <mat-icon *ngIf="!savingSettings()">save</mat-icon>
              <span>{{ savingSettings() ? 'Saving…' : 'Save' }}</span>
            </button>
          </div>
        </section>

        <!-- ── Processing info card ────────────────────────────────── -->
        <section class="card settings-card">
          <div class="card-header">
            <div>
              <h2>Processing</h2>
              <p>What happens to your photos when you run the AI.</p>
            </div>
          </div>
          <div class="card-body">
            <div class="note">
              <mat-icon>lock</mat-icon>
              <span>All AI inference runs <strong>locally on this machine</strong>. No photos are sent to any server.</span>
            </div>
            <div class="note">
              <mat-icon>memory</mat-icon>
              <span>GPU acceleration (CUDA) is used automatically if available — falls back to CPU gracefully.</span>
            </div>
            <div class="note">
              <mat-icon>folder_open</mat-icon>
              <span>Originals are copied to <code>_originals/</code> before any processing. They are never modified.</span>
            </div>
          </div>
        </section>

      </div>
    </div>
  `,
  styles: [`
    .settings-card { margin-bottom: var(--space-4); }
    .card-header h2 { font-size: var(--fs-16); margin: 0; color: var(--text); }
    .card-header p  { margin: 2px 0 0; font-size: var(--fs-12); color: var(--text-muted); }

    .loading-row {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      color: var(--text-muted);
      font-size: var(--fs-13);
      padding: var(--space-2) 0;
    }

    .license-status {
      display: flex;
      flex-direction: column;
      gap: var(--space-1);
    }

    .status-row {
      display: flex;
      align-items: center;
      gap: var(--space-4);
      padding: 6px 0;
      font-size: var(--fs-13);

      .status-label {
        width: 160px;
        color: var(--text-muted);
        font-size: var(--fs-12);
        text-transform: uppercase;
        letter-spacing: 0.04em;
        font-weight: var(--fw-medium);
      }
      .status-value { color: var(--text); }
      .plan-name    { color: var(--text); font-weight: var(--fw-medium); }
    }

    .credits {
      font-weight: var(--fw-bold);
      font-size: var(--fs-18);
      color: var(--accent);
      font-variant-numeric: tabular-nums;

      &--low { color: var(--danger); }
    }

    .deactivate-row {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-4);
      padding: var(--space-3) var(--space-4);
      background: var(--warn-soft);
      border: 1px solid color-mix(in srgb, var(--warn) 25%, transparent);
      border-radius: var(--radius-md);
      margin-top: var(--space-3);

      .deactivate-copy {
        display: flex;
        flex-direction: column;
        gap: 2px;
        font-size: var(--fs-13);
        color: var(--text);
        strong { font-weight: var(--fw-semibold); }
        span { color: var(--text-muted); font-size: var(--fs-12); }
      }
    }

    .activate-section {
      padding-top: var(--space-2);
      display: flex;
      flex-direction: column;
      gap: var(--space-3);
    }
    .activate-hint {
      font-size: var(--fs-13);
      color: var(--text-muted);
      margin: 0;
    }
    .activate-row {
      display: flex;
      align-items: flex-start;
      gap: var(--space-2);

      .key-field { flex: 1; }
      .btn { margin-top: 4px; }
    }

    /* thresholds */
    .threshold-row {
      display: flex;
      align-items: flex-start;
      gap: var(--space-4);
      padding: var(--space-3) 0;
      border-bottom: 1px solid var(--border-subtle);

      &:last-child { border-bottom: none; }
    }

    .threshold-label {
      flex: 1;
      display: flex;
      flex-direction: column;
      gap: 2px;

      .label-text {
        font-size: var(--fs-13);
        font-weight: var(--fw-medium);
        color: var(--text);
      }
      .label-hint {
        font-size: var(--fs-12);
        color: var(--text-muted);
        line-height: var(--lh-base);
      }
    }

    .slider-wrap {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      min-width: 220px;

      .threshold-slider { flex: 1; }
      .slider-value {
        font-size: var(--fs-13);
        font-weight: var(--fw-semibold);
        min-width: 40px;
        text-align: right;
        color: var(--text);
        font-variant-numeric: tabular-nums;
      }
    }

    /* info notes */
    .note {
      display: flex;
      align-items: flex-start;
      gap: var(--space-2);
      font-size: var(--fs-13);
      color: var(--text);
      line-height: var(--lh-base);
      padding: var(--space-2) 0;

      mat-icon {
        font-size: 18px !important;
        width: 18px !important;
        height: 18px !important;
        color: var(--accent);
        flex-shrink: 0;
        margin-top: 1px;
      }
    }

    .chip mat-icon {
      font-size: 12px !important;
      width: 12px !important;
      height: 12px !important;
    }

    mat-spinner ::ng-deep circle { stroke: var(--on-accent); }
  `],
})
export class SettingsComponent implements OnInit {
  private api        = inject(ApiService);
  private snack      = inject(MatSnackBar);
  private destroyRef = inject(DestroyRef);

  loading         = signal(true);
  activating      = signal(false);
  deactivating    = signal(false);
  savingSettings  = signal(false);
  status          = signal<LicenseStatus | null>(null);
  appSettings     = signal<AppSettings | null>(null);
  activateError   = signal('');
  activateSuccess = signal(false);
  licenseKey      = '';
  settingsDirty   = false;

  vipThreshold      = 0.60;
  identityThreshold = 0.38;
  blurThreshold     = 80;
  hammingThreshold  = 8;

  ngOnInit() {
    this.refresh();
    this.loadSettings();
  }

  refresh() {
    this.loading.set(true);
    this.api.getLicenseStatus()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next:  s  => { this.status.set(s); this.loading.set(false); },
        error: () => {
          this.loading.set(false);
          this.snack.open('Could not check license status', 'Dismiss', { duration: 3000, panelClass: 'toast-err' });
        },
      });
  }

  loadSettings() {
    this.api.getAppSettings()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: s => {
          this.appSettings.set(s);
          this.vipThreshold       = s.vipSimilarityThreshold;
          this.identityThreshold  = s.identityThreshold;
          this.blurThreshold      = s.blurThreshold;
          this.hammingThreshold   = s.duplicateHammingThreshold;
          this.settingsDirty    = false;
        },
        error: () => this.snack.open('Failed to load settings', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  saveSettings() {
    this.savingSettings.set(true);
    const payload: AppSettings = {
      vipSimilarityThreshold:    this.vipThreshold,
      identityThreshold:         this.identityThreshold,
      blurThreshold:             this.blurThreshold,
      duplicateHammingThreshold: this.hammingThreshold,
    };

    this.api.saveAppSettings(payload)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: s => {
          this.appSettings.set(s);
          this.settingsDirty = false;
          this.savingSettings.set(false);
          this.snack.open('Settings saved', '', { duration: 2000, panelClass: 'toast-ok' });
        },
        error: () => {
          this.savingSettings.set(false);
          this.snack.open('Failed to save settings', 'Dismiss', { duration: 3000, panelClass: 'toast-err' });
        },
      });
  }

  resetThresholds() {
    this.vipThreshold       = 0.60;
    this.identityThreshold  = 0.38;
    this.blurThreshold      = 80;
    this.hammingThreshold   = 8;
    this.settingsDirty      = true;
  }

  activate() {
    this.activating.set(true);
    this.activateError.set('');
    this.activateSuccess.set(false);

    this.api.activateLicense(this.licenseKey.trim())
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: s => {
          this.status.set(s);
          this.activating.set(false);
          this.activateSuccess.set(true);
          this.licenseKey = '';
          this.snack.open('License activated', '', { duration: 2500, panelClass: 'toast-ok' });
        },
        error: err => {
          this.activating.set(false);
          this.activateError.set(err.error?.error ?? 'Activation failed. Check your key and internet connection.');
        },
      });
  }

  deactivate() {
    const ok = confirm(
      'Release this device?\n\n' +
      'This frees the activation slot on LemonSqueezy so you can use this ' +
      'license key on a different computer. You can re-activate on this machine ' +
      'later by entering the key again.'
    );
    if (!ok) return;

    this.deactivating.set(true);
    this.api.deactivateLicense()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: s => {
          this.status.set(s);
          this.deactivating.set(false);
          this.activateSuccess.set(false);
          this.snack.open('Device released. You can now activate on another machine.', '', {
            duration: 3500, panelClass: 'toast-info',
          });
        },
        error: err => {
          this.deactivating.set(false);
          this.snack.open(
            err.error?.error ?? 'Failed to release device. Try again when online.',
            'Dismiss', { duration: 4000, panelClass: 'toast-err' });
        },
      });
  }

  planLabel(plan: string | null): string {
    switch (plan) {
      case 'monthly':  return 'Monthly Subscription';
      case 'credits':  return 'Per-Shoot Credits';
      case 'lifetime': return 'Lifetime License';
      default: return plan ?? '';
    }
  }
}
