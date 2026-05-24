import { Component, inject, DestroyRef } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatNativeDateModule } from '@angular/material/core';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ApiService } from '../../core/api.service';
import { ElectronService } from '../../core/electron.service';
import { ShootsStore } from '../../store/shoots.store';

@Component({
  selector: 'app-shoot-setup',
  standalone: true,
  imports: [
    CommonModule, ReactiveFormsModule, RouterLink,
    MatButtonModule, MatFormFieldModule, MatInputModule,
    MatDatepickerModule, MatNativeDateModule, MatProgressSpinnerModule, MatIconModule,
  ],
  template: `
    <div class="page">
      <div class="page-inner page-inner--narrow">
        <a class="back-link" routerLink="/">
          <mat-icon>arrow_back</mat-icon>
          <span>All shoots</span>
        </a>

        <div class="page-header" style="margin-top: 12px;">
          <div>
            <h1>New shoot</h1>
            <p>Create a workspace for a new photo shoot.</p>
          </div>
        </div>

        <form class="card" [formGroup]="form" (ngSubmit)="submit()">
          <div class="card-body form-grid">

            <div class="field">
              <label class="field-label" for="f-name">Shoot name</label>
              <mat-form-field appearance="outline" subscriptSizing="dynamic" class="w-full">
                <input id="f-name" matInput formControlName="name"
                       placeholder="e.g. Smith Wedding — April 2026">
                <mat-error *ngIf="form.get('name')?.hasError('required')">Required</mat-error>
              </mat-form-field>
            </div>

            <div class="field">
              <label class="field-label" for="f-date">Shoot date</label>
              <mat-form-field appearance="outline" subscriptSizing="dynamic" class="w-full">
                <input id="f-date" matInput [matDatepicker]="dp" formControlName="date">
                <mat-datepicker-toggle matIconSuffix [for]="dp"></mat-datepicker-toggle>
                <mat-datepicker #dp></mat-datepicker>
              </mat-form-field>
            </div>

            <div class="field">
              <label class="field-label" for="f-path">Root folder</label>
              <div class="folder-row">
                <mat-form-field appearance="outline" subscriptSizing="dynamic" class="w-full">
                  <mat-icon matPrefix>folder</mat-icon>
                  <input id="f-path" matInput formControlName="rootPath"
                         placeholder="C:/Shoots/SmithWedding">
                  <mat-error *ngIf="form.get('rootPath')?.hasError('required')">Required</mat-error>
                </mat-form-field>

                <button *ngIf="electron.isElectron"
                        type="button"
                        class="btn btn-ghost"
                        (click)="browseFolder()">
                  <mat-icon>folder_open</mat-icon>
                  <span>Browse…</span>
                </button>
              </div>
              <p class="hint">
                {{ electron.isElectron
                    ? 'Pick a folder, or type the full path manually.'
                    : 'Full absolute path to the folder containing the photos.' }}
              </p>
            </div>

            <div *ngIf="error" class="callout callout--warn">
              <mat-icon>error_outline</mat-icon>
              <span>{{ error }}</span>
            </div>
          </div>

          <div class="card-footer">
            <a class="btn btn-subtle" routerLink="/">Cancel</a>
            <button class="btn btn-primary" type="submit" [disabled]="saving">
              <mat-spinner *ngIf="saving" diameter="16"></mat-spinner>
              <mat-icon *ngIf="!saving">add</mat-icon>
              <span>{{ saving ? 'Creating…' : 'Create shoot' }}</span>
            </button>
          </div>
        </form>
      </div>
    </div>
  `,
  styles: [`
    .page-inner { padding-top: var(--space-6); }

    .form-grid {
      display: flex;
      flex-direction: column;
      gap: var(--space-5);
    }

    .field { display: flex; flex-direction: column; gap: 6px; }
    .w-full { width: 100%; }

    .folder-row {
      display: flex;
      gap: var(--space-2);
      align-items: flex-start;

      mat-form-field { flex: 1; }
      .btn { margin-top: 4px; }
    }

    .hint {
      font-size: var(--fs-12);
      color: var(--text-muted);
      margin: 0;
    }

    mat-spinner ::ng-deep circle { stroke: var(--on-accent); }
  `],
})
export class ShootSetupComponent {
  private fb          = inject(FormBuilder);
  private api         = inject(ApiService);
  private shootsStore = inject(ShootsStore);
  private router      = inject(Router);
  private destroyRef  = inject(DestroyRef);
  private snack       = inject(MatSnackBar);
  protected electron  = inject(ElectronService);

  saving = false;
  error  = '';

  form = this.fb.group({
    name:     ['', Validators.required],
    date:     [new Date(), Validators.required],
    rootPath: ['', Validators.required],
  });

  async browseFolder() {
    const picked = await this.electron.pickFolder();
    if (picked) this.form.patchValue({ rootPath: picked });
  }

  submit() {
    if (this.form.invalid) { this.form.markAllAsTouched(); return; }

    this.saving = true;
    this.error  = '';

    const raw = this.form.value;
    this.api.createProject({
      name:     raw.name!,
      date:     (raw.date instanceof Date ? raw.date : new Date(raw.date!)).toISOString(),
      rootPath: raw.rootPath!,
    })
    .pipe(takeUntilDestroyed(this.destroyRef))
    .subscribe({
      next: shoot => {
        this.shootsStore.addOne(shoot);
        this.snack.open(`Shoot "${shoot.name}" created`, 'Dismiss', {
          duration: 2500, panelClass: 'toast-ok',
        });
        this.router.navigate(['/shoots', shoot.id]);
      },
      error: err => {
        this.saving = false;
        this.error  = err.error?.error ?? err.error?.title ?? err.message ?? 'Failed to create shoot.';
        this.snack.open(this.error, 'Dismiss', {
          duration: 4500, panelClass: 'toast-err',
        });
      },
    });
  }
}
