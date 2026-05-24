import {
  Component, Input, Output, EventEmitter, ChangeDetectionStrategy
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { ScrollingModule, CdkVirtualScrollViewport } from '@angular/cdk/scrolling';
import { DragDropModule } from '@angular/cdk/drag-drop';
import { ViewChild } from '@angular/core';
import { ThumbnailComponent } from '../thumbnail/thumbnail.component';
import { MatIconModule } from '@angular/material/icon';

export interface GridPhoto {
  id: number;
  fileName: string;
  shootId: number;
}

/**
 * Mandatory CDK virtual-scroll photo grid.
 * Spec §6.1: Never render more than ~30 thumbnails in the DOM at once.
 */
@Component({
  selector: 'app-virtual-grid',
  standalone: true,
  imports: [CommonModule, ScrollingModule, DragDropModule, ThumbnailComponent, MatIconModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <cdk-virtual-scroll-viewport
      class="grid-viewport"
      [itemSize]="rowHeight"
      [minBufferPx]="rowHeight * 3"
      [maxBufferPx]="rowHeight * 6">

      <div *cdkVirtualFor="let row of rows; trackBy: trackRow" class="grid-row">
        <app-thumbnail
          *ngFor="let photo of row; trackBy: trackPhoto"
          cdkDrag
          [cdkDragData]="photo"
          [photo]="photo"
          [selected]="selectedIds.has(photo.id)"
          (click)="onPhotoClick($event, photo)"
          (dblclick)="photoOpen.emit(photo)">
          <div *cdkDragPreview class="drag-preview">
            <mat-icon>photo</mat-icon>
            <span>{{ photo.fileName }}</span>
          </div>
        </app-thumbnail>
      </div>
    </cdk-virtual-scroll-viewport>
  `,
  styles: [`
    :host { display: block; height: 100%; }

    .grid-viewport {
      height: 100%;
      width: 100%;
    }

    .grid-row {
      display: flex;
      flex-wrap: nowrap;
      gap: 4px;
      padding: 2px 4px;
    }

    .drag-preview {
      display: flex;
      align-items: center;
      gap: 6px;
      background: #1976d2;
      color: #fff;
      padding: 6px 12px;
      border-radius: 4px;
      font-size: 12px;
      box-shadow: 0 4px 12px rgba(0,0,0,0.3);
      max-width: 180px;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
      mat-icon { font-size: 16px; width: 16px; height: 16px; }
    }
  `],
})
export class VirtualGridComponent {
  @Input() set photos(v: GridPhoto[]) { this._photos = v; this.buildRows(); }
  @Input() cols = 5;
  @Input() rowHeight = 180;

  @Output() photoOpen    = new EventEmitter<GridPhoto>();
  @Output() selectionChange = new EventEmitter<Set<number>>();

  @ViewChild(CdkVirtualScrollViewport) viewport?: CdkVirtualScrollViewport;

  _photos: GridPhoto[] = [];
  rows: GridPhoto[][] = [];
  selectedIds = new Set<number>();
  private lastClickedId: number | null = null;

  trackRow = (i: number) => i;
  trackPhoto = (_: number, p: GridPhoto) => p.id;

  private buildRows() {
    this.rows = [];
    for (let i = 0; i < this._photos.length; i += this.cols) {
      this.rows.push(this._photos.slice(i, i + this.cols));
    }
  }

  onPhotoClick(event: MouseEvent, photo: GridPhoto) {
    const flat = this._photos;
    const idx  = flat.findIndex(p => p.id === photo.id);

    if (event.shiftKey && this.lastClickedId !== null) {
      // Shift+click: range select
      const lastIdx = flat.findIndex(p => p.id === this.lastClickedId);
      const [a, b]  = [Math.min(idx, lastIdx), Math.max(idx, lastIdx)];
      for (let i = a; i <= b; i++) this.selectedIds.add(flat[i].id);
    } else if (event.ctrlKey || event.metaKey) {
      // Ctrl/Cmd+click: toggle
      this.selectedIds.has(photo.id)
        ? this.selectedIds.delete(photo.id)
        : this.selectedIds.add(photo.id);
    } else {
      // Plain click: select only this one
      this.selectedIds.clear();
      this.selectedIds.add(photo.id);
    }

    this.lastClickedId = photo.id;
    this.selectionChange.emit(new Set(this.selectedIds));
  }

  clearSelection() {
    this.selectedIds.clear();
    this.selectionChange.emit(new Set());
  }
}
