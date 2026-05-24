import { Injectable } from '@angular/core';
import { createStore, withProps, select } from '@ngneat/elf';
import { ProcessingProgress } from '../core/api.models';

interface ProcessingState {
  projectId: number | null;
  stage: string;
  processed: number;
  total: number;
}

/** Holds the live processing progress for the active project. Fed by SignalR. */
@Injectable({ providedIn: 'root' })
export class ProcessingStore {
  private store = createStore(
    { name: 'processing' },
    withProps<ProcessingState>({
      projectId: null,
      stage: 'idle',
      processed: 0,
      total: 0,
    }),
  );

  readonly state$ = this.store.pipe(select(s => s));

  update(p: ProcessingProgress) {
    this.store.update(() => ({
      projectId: p.projectId,
      stage: p.stage,
      processed: p.processed,
      total: p.total,
    }));
  }

  reset() {
    this.store.update(() => ({ projectId: null, stage: 'idle', processed: 0, total: 0 }));
  }
}
