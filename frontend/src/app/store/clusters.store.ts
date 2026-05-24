import { Injectable, inject } from '@angular/core';
import { createStore } from '@ngneat/elf';
import {
  withEntities,
  selectAllEntities,
  setEntities,
} from '@ngneat/elf-entities';
import { ApiService } from '../core/api.service';
import { ClusterSummary } from '../core/api.models';

/** Elf store for the current project's cluster list. */
@Injectable({ providedIn: 'root' })
export class ClustersStore {
  private api = inject(ApiService);

  private store = createStore(
    { name: 'clusters' },
    withEntities<ClusterSummary>(),
  );

  readonly all$ = this.store.pipe(selectAllEntities());

  loadFor(projectId: number) {
    this.api.getProject(projectId).subscribe(p => {
      this.store.update(setEntities(p.clusters));
    });
  }
}
