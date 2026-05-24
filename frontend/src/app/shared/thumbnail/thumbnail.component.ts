import {
  Component, Input, ChangeDetectionStrategy, inject
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { ApiService } from '../../core/api.service';
import { GridPhoto } from '../virtual-grid/virtual-grid.component';
import { LazyThumbnailDirective } from './lazy-thumbnail.directive';

@Component({
  selector: 'app-thumbnail',
  standalone: true,
  imports: [CommonModule, LazyThumbnailDirective],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="thumb-wrap" [class.selected]="selected">
      <!-- lazyThumbnail directive: spec §6.1 — IntersectionObserver,
           only requests the thumbnail URL when the element enters the viewport. -->
      <img
        lazyThumbnail
        [lazySrc]="url"
        [alt]="photo.fileName"
        decoding="async"
        (error)="onError($event)"
      />
      <span class="thumb-name">{{ photo.fileName }}</span>
    </div>
  `,
  styles: [`
    .thumb-wrap {
      position: relative;
      width: 160px;
      height: 160px;
      cursor: pointer;
      border-radius: 4px;
      overflow: hidden;
      border: 2px solid transparent;
      background: #e0e0e0;
      flex-shrink: 0;
      transition: border-color 0.1s;

      &.selected { border-color: #1976d2; }

      img {
        width: 100%;
        height: 100%;
        object-fit: cover;
        display: block;
        opacity: 0;
        transition: opacity 0.2s;

        &.thumb-loaded { opacity: 1; }
        /* Show placeholder silhouette while loading */
      }

      .thumb-name {
        position: absolute;
        bottom: 0; left: 0; right: 0;
        padding: 2px 4px;
        font-size: 10px;
        background: rgba(0,0,0,0.5);
        color: #fff;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
        opacity: 0;
        transition: opacity 0.15s;
      }

      &:hover .thumb-name { opacity: 1; }
    }
  `],
})
export class ThumbnailComponent {
  @Input() photo!: GridPhoto;
  @Input() selected = false;

  private api = inject(ApiService);

  get url(): string {
    return this.api.thumbnailUrl(this.photo.shootId, this.photo.fileName);
  }

  onError(e: Event) {
    const img = e.target as HTMLImageElement;
    img.classList.add('thumb-loaded'); // reveal even on error so it doesn't stay invisible
    img.src = 'data:image/svg+xml,<svg xmlns="http://www.w3.org/2000/svg" width="160" height="160"><rect fill="%23ccc" width="160" height="160"/><text x="50%25" y="50%25" dominant-baseline="middle" text-anchor="middle" fill="%23888" font-size="12">?</text></svg>';
  }
}
