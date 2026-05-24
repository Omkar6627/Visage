import { Injectable } from '@angular/core';

/**
 * Bridge to Electron's preload API (see electron/preload.js).
 * Methods return null / false when running outside Electron (e.g. `ng serve`
 * in a plain browser, or the Docker webapp build), so callers can fall back
 * to manual input gracefully on both Windows and Linux hosts.
 */
interface ElectronBridge {
  openFolder(): Promise<string | null>;
}

@Injectable({ providedIn: 'root' })
export class ElectronService {
  private readonly bridge: ElectronBridge | null =
    (globalThis as unknown as { electronAPI?: ElectronBridge }).electronAPI ?? null;

  /** True when running inside the Electron desktop shell. */
  get isElectron(): boolean {
    return this.bridge !== null;
  }

  /**
   * Opens the OS-native folder picker. Works on Windows + Linux + macOS.
   * Returns the absolute path, or null if the user cancelled / not in Electron.
   */
  async pickFolder(): Promise<string | null> {
    if (!this.bridge) return null;
    try {
      return await this.bridge.openFolder();
    } catch {
      return null;
    }
  }
}
