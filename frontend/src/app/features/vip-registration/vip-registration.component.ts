import { Component, OnInit, inject, signal, DestroyRef } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatSnackBar } from '@angular/material/snack-bar';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTooltipModule } from '@angular/material/tooltip';
import { ApiService, VipDto } from '../../core/api.service';

@Component({
  selector: 'app-vip-registration',
  standalone: true,
  imports: [
    CommonModule, FormsModule, RouterLink,
    MatFormFieldModule, MatInputModule,
    MatIconModule, MatProgressSpinnerModule, MatTooltipModule,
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
            <h1>VIP registration</h1>
            <p>Upload 1–3 clear face photos for each key person (bride, groom, parents). The AI will create a named album for each VIP.</p>
          </div>
        </div>

        <!-- Registered VIPs -->
        <section *ngIf="vips().length" class="registered-section">
          <div class="reg-head">
            <span class="section-label">Registered ({{ vips().length }})</span>
          </div>

          <div class="vip-chip-list">
            <div *ngFor="let v of vips()" class="vip-chip">
              <mat-icon class="vip-icon">face</mat-icon>
              <span class="vip-name">{{ v.personName }}</span>
              <button class="icon-btn icon-btn--sm icon-btn--danger"
                      matTooltip="Remove VIP"
                      (click)="deleteVip(v)">
                <mat-icon>close</mat-icon>
              </button>
            </div>
          </div>
        </section>

        <!-- Add VIP form -->
        <section class="card add-card">
          <div class="card-header">
            <div>
              <h2>Add a VIP</h2>
              <p>Up to 3 face photos per person.</p>
            </div>
          </div>

          <div class="card-body form-grid">

            <div class="field">
              <label class="field-label" for="vip-name">Person name</label>
              <mat-form-field appearance="outline" subscriptSizing="dynamic" class="w-full">
                <input id="vip-name"
                       matInput
                       [(ngModel)]="personName"
                       placeholder="e.g. Bride, Groom, Mom"
                       [disabled]="saving()" />
              </mat-form-field>
            </div>

            <div class="field">
              <label class="field-label">Face photos</label>
              <div class="drop-zone"
                   [class.has-files]="selectedFiles.length > 0"
                   (click)="fileInput.click()"
                   (dragover)="$event.preventDefault()"
                   (drop)="onDrop($event)">

                <input #fileInput type="file"
                       accept="image/*"
                       multiple
                       style="display:none"
                       (change)="onFileChange($event)" />

                <ng-container *ngIf="selectedFiles.length === 0">
                  <mat-icon class="drop-icon">add_photo_alternate</mat-icon>
                  <span class="drop-label">Click or drag face photo(s) here</span>
                  <span class="drop-hint">JPEG or PNG, up to 3 files</span>
                </ng-container>

                <div *ngIf="selectedFiles.length > 0" class="preview-row">
                  <div *ngFor="let f of selectedFiles; let i = index" class="preview-item">
                    <img [src]="previews[i]" alt="face preview" class="preview-img" />
                    <span class="preview-name" [title]="f.name">{{ f.name }}</span>
                    <button class="preview-remove"
                            (click)="removeFile(i); $event.stopPropagation()"
                            aria-label="Remove photo">
                      <mat-icon>close</mat-icon>
                    </button>
                  </div>
                </div>
              </div>

              <p *ngIf="fileError()" class="field-error">
                <mat-icon>error_outline</mat-icon>
                <span>{{ fileError() }}</span>
              </p>
            </div>

            <div *ngIf="saveError()" class="callout callout--warn">
              <mat-icon>error_outline</mat-icon>
              <span>{{ saveError() }}</span>
            </div>
          </div>

          <div class="card-footer">
            <button class="btn btn-subtle"
                    (click)="clearForm()"
                    [disabled]="saving()">
              Clear
            </button>
            <button class="btn btn-primary"
                    (click)="register()"
                    [disabled]="!canSave() || saving()">
              <mat-spinner *ngIf="saving()" diameter="16"></mat-spinner>
              <mat-icon *ngIf="!saving()">person_add</mat-icon>
              <span>{{ saving() ? 'Saving…' : 'Register VIP' }}</span>
            </button>
          </div>
        </section>

      </div>
    </div>
  `,
  styles: [`
    .form-grid {
      display: flex;
      flex-direction: column;
      gap: var(--space-5);
    }
    .field { display: flex; flex-direction: column; gap: 6px; }
    .w-full { width: 100%; }

    .registered-section { margin-bottom: var(--space-6); }

    .vip-chip-list {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2);
    }
    .vip-chip {
      display: inline-flex;
      align-items: center;
      gap: var(--space-1);
      height: 28px;
      padding: 0 4px 0 var(--space-3);
      border-radius: var(--radius-pill);
      background: var(--accent-soft);
      color: var(--accent);
      font-size: var(--fs-13);
      font-weight: var(--fw-medium);

      .vip-icon {
        font-size: 16px !important;
        width: 16px !important;
        height: 16px !important;
      }
      .vip-name {
        max-width: 18ch;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
    }

    .add-card { margin-bottom: var(--space-4); }
    .card-header h2 { font-size: var(--fs-16); margin: 0; color: var(--text); }
    .card-header p  { margin: 2px 0 0; font-size: var(--fs-12); color: var(--text-muted); }

    .drop-zone {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 4px;
      min-height: 148px;
      padding: var(--space-5);
      border: 1.5px dashed var(--border);
      border-radius: var(--radius-md);
      background: var(--bg-sunken);
      cursor: pointer;
      transition: background var(--dur-fast) var(--ease),
                  border-color var(--dur-fast) var(--ease);
      text-align: center;

      &:hover {
        background: var(--accent-soft);
        border-color: var(--accent);
      }
      &.has-files {
        background: var(--bg-surface);
        border-color: var(--accent);
        border-style: solid;
      }

      .drop-icon {
        font-size: 36px !important;
        width: 36px !important;
        height: 36px !important;
        color: var(--accent);
      }
      .drop-label {
        font-size: var(--fs-13);
        font-weight: var(--fw-medium);
        color: var(--text);
      }
      .drop-hint {
        font-size: var(--fs-12);
        color: var(--text-muted);
      }
    }

    .preview-row {
      display: flex;
      justify-content: center;
      gap: var(--space-3);
      flex-wrap: wrap;
      width: 100%;
    }
    .preview-item {
      position: relative;
      display: flex;
      flex-direction: column;
      align-items: center;
      gap: 4px;

      .preview-img {
        width: 88px;
        height: 88px;
        object-fit: cover;
        border-radius: var(--radius-md);
        border: 2px solid var(--accent);
      }
      .preview-name {
        font-size: 10px;
        color: var(--text-muted);
        max-width: 88px;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .preview-remove {
        position: absolute;
        top: -6px;
        right: -6px;
        width: 22px;
        height: 22px;
        border: 1px solid var(--border);
        border-radius: 50%;
        background: var(--bg-surface);
        color: var(--danger);
        cursor: pointer;
        display: inline-flex;
        align-items: center;
        justify-content: center;
        box-shadow: var(--shadow-e1);

        mat-icon {
          font-size: 14px !important;
          width: 14px !important;
          height: 14px !important;
        }
        &:hover { background: var(--danger-soft); }
      }
    }

    .field-error {
      display: flex;
      align-items: center;
      gap: var(--space-1);
      font-size: var(--fs-12);
      color: var(--danger);
      margin: 4px 0 0;

      mat-icon {
        font-size: 14px !important;
        width: 14px !important;
        height: 14px !important;
      }
    }

    mat-spinner ::ng-deep circle { stroke: var(--on-accent); }
  `],
})
export class VipRegistrationComponent implements OnInit {
  private route       = inject(ActivatedRoute);
  private api         = inject(ApiService);
  private destroyRef  = inject(DestroyRef);
  private snack       = inject(MatSnackBar);

  projectId    = 0;
  personName   = '';
  selectedFiles: File[] = [];
  previews: string[] = [];

  vips        = signal<VipDto[]>([]);
  saving      = signal(false);
  fileError   = signal('');
  saveError   = signal('');
  successMsg  = signal('');

  ngOnInit() {
    this.projectId = Number(this.route.snapshot.paramMap.get('id'));
    this.loadVips();
  }

  loadVips() {
    this.api.listVips(this.projectId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next:  v => this.vips.set(v),
        error: () => this.snack.open('Failed to load VIP list', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }

  canSave(): boolean {
    return this.personName.trim().length > 0 && this.selectedFiles.length > 0;
  }

  onFileChange(event: Event) {
    const input = event.target as HTMLInputElement;
    if (input.files) this.addFiles(Array.from(input.files));
    input.value = '';
  }

  onDrop(event: DragEvent) {
    event.preventDefault();
    const files = event.dataTransfer?.files;
    if (files) this.addFiles(Array.from(files));
  }

  addFiles(files: File[]) {
    this.fileError.set('');
    const combined = [...this.selectedFiles, ...files];
    if (combined.length > 3) {
      this.fileError.set('Maximum 3 face photos per VIP.');
      return;
    }
    this.selectedFiles = combined;
    this.generatePreviews();
  }

  generatePreviews() {
    this.previews = [];
    for (const file of this.selectedFiles) {
      const reader = new FileReader();
      reader.onload = e => this.previews.push(e.target!.result as string);
      reader.readAsDataURL(file);
    }
  }

  removeFile(index: number) {
    this.selectedFiles.splice(index, 1);
    this.previews.splice(index, 1);
  }

  clearForm() {
    this.personName = '';
    this.selectedFiles = [];
    this.previews = [];
    this.fileError.set('');
    this.saveError.set('');
    this.successMsg.set('');
  }

  register() {
    if (!this.canSave()) return;
    this.saving.set(true);
    this.saveError.set('');
    this.successMsg.set('');

    const name = this.personName.trim();
    this.api.registerVip(this.projectId, name, this.selectedFiles)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: created => {
          this.vips.update(v => [...v, ...created]);
          this.saving.set(false);
          this.snack.open(`${name} registered (${created.length} photo${created.length === 1 ? '' : 's'})`, '', {
            duration: 2500, panelClass: 'toast-ok',
          });
          this.clearForm();
        },
        error: err => {
          const msg = err.error?.error ?? 'Registration failed. Check backend.';
          this.saveError.set(msg);
          this.saving.set(false);
          this.snack.open(msg, 'Dismiss', { duration: 4500, panelClass: 'toast-err' });
        },
      });
  }

  deleteVip(vip: VipDto) {
    if (!confirm(`Remove VIP "${vip.personName}"? Their face anchor will be deleted.`)) return;
    this.api.deleteVip(this.projectId, vip.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.vips.update(v => v.filter(x => x.id !== vip.id));
          this.snack.open(`Removed ${vip.personName}`, '', { duration: 2000, panelClass: 'toast-info' });
        },
        error: () => this.snack.open('Failed to remove VIP', 'Dismiss', { duration: 3000, panelClass: 'toast-err' }),
      });
  }
}
