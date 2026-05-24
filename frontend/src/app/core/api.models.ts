// Mirror of DTOs from Visage.Api/Contracts.
// Keep names aligned with the C# records.

export interface ProjectSummary {
  id: number;
  name: string;
  shootDate: string;
  rootPath: string;
  photoCount: number;
  clusterCount: number;
}

export interface ClusterSummary {
  id: number;
  name: string;
  sortIndex: number;
  kind: 'scene' | 'face' | 'uncategorized';
  photoCount: number;
  representativeFacePath?: string | null;
}

export interface ProjectDetail {
  id: number;
  name: string;
  shootDate: string;
  rootPath: string;
  clusters: ClusterSummary[];
}

export interface CreateProjectRequest {
  name: string;
  date: string; // ISO
  rootPath: string;
}

// Shape of SignalR events pushed by Visage.Api/Hubs/ProcessingHub.cs
export interface ProcessingProgress {
  projectId: number;
  stage: 'quality' | 'embed' | 'cluster' | 'persist' | 'done' | string;
  processed: number;
  total: number;
}

/** GET /projects/{id}/processing/status — used to restore the progress UI on refresh. */
export interface ProcessingStatus {
  running: boolean;
  scope?: string;
  stage?: string;
  processed?: number;
  total?: number;
  startedAt?: string;
}

export interface ClusterReadyEvent {
  projectId: number;
  clusterId: number;
  name: string;
  photoCount: number;
}
