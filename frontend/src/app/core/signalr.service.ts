import { Injectable, inject, NgZone } from '@angular/core';
import * as signalR from '@microsoft/signalr';
import { ApiService } from './api.service';
import { ProcessingStore } from '../store/processing.store';
import { ClustersStore } from '../store/clusters.store';
import { ClusterReadyEvent, ProcessingProgress } from './api.models';

interface FilesystemChangedEvent { projectId: number; kind: string; path: string; }

/** Singleton connection to /processingHub on the .NET backend. */
@Injectable({ providedIn: 'root' })
export class SignalRService {
  private api            = inject(ApiService);
  private processingStore = inject(ProcessingStore);
  private clustersStore  = inject(ClustersStore);
  private ngZone         = inject(NgZone);

  private connection?: signalR.HubConnection;

  // Debounce filesystem events: external copy/drop can fire hundreds of events
  // in a few hundred ms. We batch them into a single cluster-store reload per project.
  private fsDebounceTimers = new Map<number, ReturnType<typeof setTimeout>>();
  private static readonly FS_DEBOUNCE_MS = 1000;

  /** Lazily connect. Safe to call repeatedly. */
  async connect(): Promise<void> {
    if (this.connection?.state === signalR.HubConnectionState.Connected) return;

    this.connection = new signalR.HubConnectionBuilder()
      .withUrl(`${this.api.baseUrl}/processingHub`)
      .withAutomaticReconnect()
      .build();

    // SignalR WebSocket callbacks run outside Angular's zone — wrap every
    // handler in ngZone.run() so signal updates and store emissions trigger
    // Angular change detection correctly.
    this.connection.on('ProcessingProgress', (p: ProcessingProgress) => {
      this.ngZone.run(() => this.processingStore.update(p));
    });

    this.connection.on('ClusterReady', (e: ClusterReadyEvent) => {
      this.ngZone.run(() => this.clustersStore.loadFor(e.projectId));
    });

    this.connection.on('FilesystemChanged', (e: FilesystemChangedEvent) => {
      if (!e?.projectId) return;
      this.ngZone.run(() => {
        const existing = this.fsDebounceTimers.get(e.projectId);
        if (existing) clearTimeout(existing);
        const t = setTimeout(() => {
          this.clustersStore.loadFor(e.projectId);
          this.fsDebounceTimers.delete(e.projectId);
        }, SignalRService.FS_DEBOUNCE_MS);
        this.fsDebounceTimers.set(e.projectId, t);
      });
    });

    await this.connection.start();
  }

  async disconnect(): Promise<void> {
    await this.connection?.stop();
  }
}
