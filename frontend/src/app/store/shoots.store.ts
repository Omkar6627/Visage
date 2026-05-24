import { Injectable, inject } from '@angular/core';
import { createStore } from '@ngneat/elf';
import {
  withEntities,
  selectAllEntities,
  setEntities,
  addEntities,
  deleteEntities,
  selectEntity,
} from '@ngneat/elf-entities';
import { map } from 'rxjs/operators';
import { ApiService } from '../core/api.service';
import { ProjectSummary } from '../core/api.models';

/** Elf store for the shoot project list. */
@Injectable({ providedIn: 'root' })
export class ShootsStore {
  private api = inject(ApiService);

  private store = createStore(
    { name: 'shoots' },
    withEntities<ProjectSummary>(),
  );

  readonly all$ = this.store.pipe(selectAllEntities());

  selectOne(id: number) {
    return this.store.pipe(selectEntity(id));
  }

  refresh() {
    this.api.listProjects().subscribe(rows => {
      this.store.update(setEntities(rows));
    });
  }

  addOne(row: ProjectSummary) {
    this.store.update(addEntities(row));
  }

  removeOne(id: number) {
    this.store.update(deleteEntities(id));
  }
}
