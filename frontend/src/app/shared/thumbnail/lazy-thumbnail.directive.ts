import {
  Directive, ElementRef, Input, OnDestroy, OnInit, Renderer2, inject
} from '@angular/core';

/**
 * Directive: [lazyThumbnail]
 *
 * Spec §6.1: "Use an IntersectionObserver directive to only request thumbnails
 * as they scroll into view."
 *
 * Usage:
 *   <img lazyThumbnail [lazySrc]="thumbnailUrl" alt="..." />
 *
 * The directive sets img.src to a placeholder initially, then swaps in
 * [lazySrc] once the element enters the viewport. A 150px root margin
 * pre-loads thumbnails slightly before they are visible.
 */
@Directive({
  selector: 'img[lazyThumbnail]',
  standalone: true,
})
export class LazyThumbnailDirective implements OnInit, OnDestroy {
  /** The actual thumbnail URL — only requested when element enters viewport. */
  @Input({ required: true }) lazySrc = '';

  /** Placeholder shown while the real thumbnail is loading. */
  @Input() placeholderSrc = 'data:image/svg+xml,%3Csvg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1 1"%3E%3C/svg%3E';

  private el       = inject(ElementRef<HTMLImageElement>);
  private renderer = inject(Renderer2);
  private observer!: IntersectionObserver;
  private loaded = false;

  ngOnInit() {
    // Set placeholder immediately so layout is stable
    this.renderer.setAttribute(this.el.nativeElement, 'src', this.placeholderSrc);
    this.renderer.setAttribute(this.el.nativeElement, 'loading', 'lazy');

    this.observer = new IntersectionObserver(
      entries => {
        for (const entry of entries) {
          if (entry.isIntersecting && !this.loaded) {
            this.load();
          }
        }
      },
      {
        // Pre-load 150px before element enters viewport so there is no
        // visible flash when the user scrolls.
        rootMargin: '150px',
        threshold:  0,
      }
    );

    this.observer.observe(this.el.nativeElement);
  }

  ngOnDestroy() {
    this.observer?.disconnect();
  }

  private load() {
    this.loaded = true;
    this.observer.disconnect();

    const img = this.el.nativeElement;
    img.onload  = () => img.classList.add('thumb-loaded');
    img.onerror = () => img.classList.add('thumb-error');
    this.renderer.setAttribute(img, 'src', this.lazySrc);
  }
}
