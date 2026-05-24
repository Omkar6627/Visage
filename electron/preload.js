/**
 * Electron preload — runs in a sandboxed renderer context.
 * contextIsolation is ON, nodeIntegration is OFF.
 * Only expose what Angular actually needs via contextBridge.
 *
 * Currently nothing extra is exposed — Angular talks to .NET directly
 * via HTTP on localhost:5050. Keep this file for future IPC hooks
 * (e.g. open folder in Explorer).
 */

const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('electronAPI', {
  /** Open a native folder-picker dialog */
  openFolder: () => ipcRenderer.invoke('open-folder'),
});
