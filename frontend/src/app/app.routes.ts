import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    loadComponent: () =>
      import('./features/dashboard/dashboard.component').then(m => m.DashboardComponent),
  },
  {
    path: 'shoots/new',
    loadComponent: () =>
      import('./features/shoot-setup/shoot-setup.component').then(m => m.ShootSetupComponent),
  },
  {
    path: 'shoots/:id',
    loadComponent: () =>
      import('./features/album-gallery/album-gallery.component').then(m => m.AlbumGalleryComponent),
  },
  {
    path: 'shoots/:id/presort',
    loadComponent: () =>
      import('./features/pre-sort/pre-sort.component').then(m => m.PreSortComponent),
  },
  {
    path: 'shoots/:id/lightbox/:clusterId',
    loadComponent: () =>
      import('./features/lightbox/lightbox.component').then(m => m.LightboxComponent),
  },
  {
    path: 'shoots/:id/export',
    loadComponent: () =>
      import('./features/export/export.component').then(m => m.ExportComponent),
  },
  {
    path: 'shoots/:id/vips',
    loadComponent: () =>
      import('./features/vip-registration/vip-registration.component').then(m => m.VipRegistrationComponent),
  },
  {
    path: 'shoots/:id/face-labelling',
    loadComponent: () =>
      import('./features/face-labelling/face-labelling.component').then(m => m.FaceLabellingComponent),
  },
  {
    path: 'settings',
    loadComponent: () =>
      import('./features/settings/settings.component').then(m => m.SettingsComponent),
  },
  { path: '**', redirectTo: '' },
];
