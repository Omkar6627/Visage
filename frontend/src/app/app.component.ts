import { Component, OnInit, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { SignalRService } from './core/signalr.service';
import { ApiService, LicenseStatus } from './core/api.service';
import { Observable, of } from 'rxjs';
import { catchError } from 'rxjs/operators';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [CommonModule, RouterLink, RouterLinkActive, RouterOutlet, MatIconModule],
  templateUrl: './app.component.html',
  styleUrl: './app.component.scss',
})
export class AppComponent implements OnInit {
  private signalR = inject(SignalRService);
  private api     = inject(ApiService);

  licenseStatus$!: Observable<LicenseStatus>;

  async ngOnInit() {
    this.licenseStatus$ = this.api.getLicenseStatus().pipe(
      catchError(() => of({
        isValid: false, state: 'inactive' as const,
        plan: null, creditsRemaining: 0, expiresAt: null,
      }))
    );

    try {
      await this.signalR.connect();
    } catch (err) {
      console.warn('SignalR connect failed (backend not running?)', err);
    }
  }
}
