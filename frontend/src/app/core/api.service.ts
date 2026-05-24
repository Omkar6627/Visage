import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  CreateProjectRequest,
  ProcessingStatus,
  ProjectDetail,
  ProjectSummary,
} from './api.models';

export interface PhotoSummary {
  id: number;
  fileName: string;
  clusterId: number | null;
  isPicked?: boolean;
  isRejected?: boolean;
}

export interface PresortPhoto {
  id: number;
  fileName: string;
  bucketId: number | null;
}

export interface BucketDto {
  id: number;
  name: string;
  sortIndex: number;
  photoCount: number;
}

export interface VipDto {
  id: number;
  personName: string;
  sourceRelativePath: string | null;
}

export interface AppSettings {
  vipSimilarityThreshold: number;
  identityThreshold: number;
  blurThreshold: number;
  duplicateHammingThreshold: number;
}

export interface LicenseStatus {
  isValid: boolean;
  state: 'inactive' | 'active' | 'expired';
  plan: 'monthly' | 'credits' | 'lifetime' | null;
  creditsRemaining: number;
  expiresAt: string | null;
}

@Injectable({ providedIn: 'root' })
export class ApiService {
  /** Points at the .NET backend — spec §3.1 requires self-hosted on localhost:5050. */
  readonly baseUrl = 'http://localhost:5050';

  private http = inject(HttpClient);

  listProjects(): Observable<ProjectSummary[]> {
    return this.http.get<ProjectSummary[]>(`${this.baseUrl}/projects`);
  }

  getProject(id: number): Observable<ProjectDetail> {
    return this.http.get<ProjectDetail>(`${this.baseUrl}/projects/${id}`);
  }

  createProject(req: CreateProjectRequest): Observable<ProjectSummary> {
    return this.http.post<ProjectSummary>(`${this.baseUrl}/projects`, req);
  }

  deleteProject(id: number): Observable<void> {
    return this.http.delete<void>(`${this.baseUrl}/projects/${id}`);
  }

  startProcessing(id: number): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/projects/${id}/process`, {});
  }

  getProcessingStatus(id: number): Observable<ProcessingStatus> {
    return this.http.get<ProcessingStatus>(
      `${this.baseUrl}/projects/${id}/processing/status`,
      { headers: { 'X-Skip-Error-Toast': '1' } },
    );
  }

  undo(id: number): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/projects/${id}/undo`, {});
  }

  getClusterPhotos(projectId: number, clusterId: number): Observable<PhotoSummary[]> {
    return this.http.get<PhotoSummary[]>(
      `${this.baseUrl}/projects/${projectId}/clusters/${clusterId}/photos`
    );
  }

  movePhoto(photoId: number, targetClusterId: number): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/photos/${photoId}/move`, { targetClusterId });
  }

  // ── Pre-sort ──────────────────────────────────────────────────────────────

  getPresortPhotos(projectId: number): Observable<PresortPhoto[]> {
    return this.http.get<PresortPhoto[]>(`${this.baseUrl}/projects/${projectId}/presort/photos`);
  }

  getBuckets(projectId: number): Observable<BucketDto[]> {
    return this.http.get<BucketDto[]>(`${this.baseUrl}/projects/${projectId}/presort/buckets`);
  }

  createBucket(projectId: number, name: string): Observable<BucketDto> {
    return this.http.post<BucketDto>(
      `${this.baseUrl}/projects/${projectId}/presort/buckets`, { name });
  }

  deleteBucket(projectId: number, bucketId: number): Observable<void> {
    return this.http.delete<void>(
      `${this.baseUrl}/projects/${projectId}/presort/buckets/${bucketId}`);
  }

  assignPhotos(projectId: number, bucketId: number, photoIds: number[]): Observable<void> {
    return this.http.post<void>(
      `${this.baseUrl}/projects/${projectId}/presort/buckets/${bucketId}/assign`,
      { photoIds });
  }

  unassignPhotos(projectId: number, bucketId: number, photoIds: number[]): Observable<void> {
    return this.http.post<void>(
      `${this.baseUrl}/projects/${projectId}/presort/buckets/${bucketId}/unassign`,
      { photoIds });
  }

  runPresortAi(projectId: number): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/projects/${projectId}/presort/run`, {});
  }

  // ── License ───────────────────────────────────────────────────────────────

  getLicenseStatus(): Observable<LicenseStatus> {
    // Status probe: an invalid/missing license is a normal state, not an error.
    // Opt out of the global error-toast interceptor for this request.
    return this.http.get<LicenseStatus>(`${this.baseUrl}/license/status`, {
      headers: { 'X-Skip-Error-Toast': '1' },
    });
  }

  activateLicense(licenseKey: string): Observable<LicenseStatus> {
    return this.http.post<LicenseStatus>(`${this.baseUrl}/license/activate`, { licenseKey });
  }

  /**
   * Release this machine's activation slot on LemonSqueezy so the same key
   * can be used on another device. Returns the (now-inactive) license status.
   */
  deactivateLicense(): Observable<LicenseStatus> {
    return this.http.post<LicenseStatus>(`${this.baseUrl}/license/deactivate`, {});
  }

  // ── Photo flags + full-res ───────────────────────────────────────────────

  flagPhoto(photoId: number, isPicked?: boolean, isRejected?: boolean): Observable<{ isPicked: boolean; isRejected: boolean }> {
    return this.http.post<{ isPicked: boolean; isRejected: boolean }>(
      `${this.baseUrl}/photos/${photoId}/flag`,
      { isPicked: isPicked ?? null, isRejected: isRejected ?? null }
    );
  }

  /** Full-resolution image URL (served directly from disk by the backend). */
  photoImageUrl(photoId: number): string {
    return `${this.baseUrl}/photos/${photoId}/image`;
  }

  // ── VIP registration ─────────────────────────────────────────────────────

  listVips(projectId: number): Observable<VipDto[]> {
    return this.http.get<VipDto[]>(`${this.baseUrl}/projects/${projectId}/vips`);
  }

  registerVip(projectId: number, name: string, photos: File[]): Observable<VipDto[]> {
    const form = new FormData();
    form.append('name', name);
    photos.forEach(f => form.append('photos', f, f.name));
    return this.http.post<VipDto[]>(`${this.baseUrl}/projects/${projectId}/vips`, form);
  }

  deleteVip(projectId: number, vipId: number): Observable<void> {
    return this.http.delete<void>(`${this.baseUrl}/projects/${projectId}/vips/${vipId}`);
  }

  // ── Clusters (face labelling) ─────────────────────────────────────────────

  renameCluster(clusterId: number, name: string): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/clusters/${clusterId}/rename`, { name });
  }

  // ── Export ────────────────────────────────────────────────────────────────

  /** mode: 'xmp-sidecars' | 'zip' | 'lrcat' */
  exportProject(projectId: number, mode: 'xmp-sidecars' | 'zip' | 'lrcat'): Observable<{ outputPath: string }> {
    return this.http.post<{ outputPath: string }>(
      `${this.baseUrl}/projects/${projectId}/export`, { mode });
  }

  /** Merge source cluster into target (spec §7). */
  mergeClusters(sourceClusterId: number, targetClusterId: number): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/clusters/merge`,
      { sourceClusterId, targetClusterId });
  }

  // ── App settings ────────────────────────────────────────────────────────

  getAppSettings(): Observable<AppSettings> {
    return this.http.get<AppSettings>(`${this.baseUrl}/settings`);
  }

  saveAppSettings(s: AppSettings): Observable<AppSettings> {
    return this.http.put<AppSettings>(`${this.baseUrl}/settings`, s);
  }

  /** Relative URL to the WebP thumbnail endpoint. Photographer paths are NEVER exposed. */
  thumbnailUrl(shootId: number, fileName: string): string {
    return `${this.baseUrl}/thumbnails/${shootId}/${encodeURIComponent(fileName)}`;
  }
}
