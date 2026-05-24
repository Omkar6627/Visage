/**
 * Electron main process — Visage desktop shell.
 *
 * On startup:
 *   1. Launches the .NET backend (Visage.Api) on localhost:5050
 *   2. Opens a BrowserWindow loading the Angular app (bundled dist/ or dev server)
 *   3. Kills the .NET process cleanly when the window is closed.
 *
 * Spec §3.1 — Electron launches .NET on startup, kills on close.
 */

const { app, BrowserWindow, shell, dialog, ipcMain } = require('electron');
const path   = require('path');
const { spawn, execSync } = require('child_process');
const http   = require('http');

// ── Paths ────────────────────────────────────────────────────────────────────

// In production (packaged), resources/ sits next to the app.asar:
//   resources/backend/Visage.Api.exe
//   resources/dist/browser/index.html
const RESOURCES = app.isPackaged
  ? path.join(process.resourcesPath)
  : path.join(__dirname, '..');

const BACKEND_EXE = app.isPackaged
  ? path.join(RESOURCES, 'backend', 'Visage.Api.exe')
  : null; // dev: dotnet run handles it

const DIST_INDEX = path.join(RESOURCES, 'frontend', 'dist', 'browser', 'index.html');

const BACKEND_URL  = 'http://localhost:5050';
const FRONTEND_DEV = 'http://localhost:4200'; // ng serve

// ── State ────────────────────────────────────────────────────────────────────
let backendProcess = null;
let mainWindow     = null;

// ── Backend management ───────────────────────────────────────────────────────

function startBackend() {
  if (!app.isPackaged) {
    console.log('[electron] Dev mode — expecting .NET backend already running on :5050');
    return;
  }

  console.log('[electron] Starting .NET backend:', BACKEND_EXE);

  backendProcess = spawn(BACKEND_EXE, [], {
    cwd:   path.dirname(BACKEND_EXE),
    stdio: 'pipe',
    windowsHide: true,
  });

  backendProcess.stdout.on('data', d => process.stdout.write(`[backend] ${d}`));
  backendProcess.stderr.on('data', d => process.stderr.write(`[backend] ${d}`));

  backendProcess.on('exit', code => {
    console.log(`[electron] Backend exited with code ${code}`);
    backendProcess = null;
  });
}

function stopBackend() {
  if (!backendProcess) return;
  console.log('[electron] Stopping backend…');
  try {
    // Windows: taskkill ensures child processes are also killed
    if (process.platform === 'win32') {
      execSync(`taskkill /pid ${backendProcess.pid} /T /F`);
    } else {
      backendProcess.kill('SIGTERM');
    }
  } catch { /* already gone */ }
  backendProcess = null;
}

// ── Wait for backend readiness ────────────────────────────────────────────────

function waitForBackend(maxMs = 30_000, intervalMs = 500) {
  return new Promise((resolve, reject) => {
    const deadline = Date.now() + maxMs;

    function ping() {
      http.get(`${BACKEND_URL}/license/status`, res => {
        res.resume(); // drain
        resolve();
      }).on('error', () => {
        if (Date.now() >= deadline) {
          reject(new Error('Backend did not start within 30 s'));
        } else {
          setTimeout(ping, intervalMs);
        }
      });
    }

    ping();
  });
}

// ── Window ────────────────────────────────────────────────────────────────────

function createWindow() {
  mainWindow = new BrowserWindow({
    width:  1280,
    height: 840,
    minWidth:  900,
    minHeight: 600,
    title: 'Visage',
    backgroundColor: '#fafafa',
    webPreferences: {
      preload:          path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration:  false,
    },
    // Hide until loaded to avoid white flash
    show: false,
  });

  mainWindow.once('ready-to-show', () => mainWindow.show());

  // Open external links in the OS browser, not in Electron
  mainWindow.webContents.setWindowOpenHandler(({ url }) => {
    shell.openExternal(url);
    return { action: 'deny' };
  });

  const loadUrl = app.isPackaged
    ? `file://${DIST_INDEX}`
    : FRONTEND_DEV;

  mainWindow.loadURL(loadUrl);

  mainWindow.on('closed', () => {
    mainWindow = null;
  });
}

// ── IPC handlers ──────────────────────────────────────────────────────────────

// Native folder picker — used by shoot setup and any other folder-selection UI.
// Works on Windows, Linux and macOS (Electron delegates to the OS dialog).
ipcMain.handle('open-folder', async () => {
  const win = BrowserWindow.getFocusedWindow() ?? mainWindow;
  const result = await dialog.showOpenDialog(win, {
    title: 'Select shoot folder',
    properties: ['openDirectory', 'createDirectory', 'dontAddToRecent'],
  });
  if (result.canceled || result.filePaths.length === 0) return null;
  return result.filePaths[0];
});

// ── App lifecycle ─────────────────────────────────────────────────────────────

app.whenReady().then(async () => {
  startBackend();

  try {
    await waitForBackend();
  } catch (err) {
    console.error('[electron] Backend not ready:', err.message);
    // Show the window anyway — Angular will show "backend not running" state
  }

  createWindow();

  app.on('activate', () => {
    // macOS: re-create window when dock icon clicked and no windows open
    if (BrowserWindow.getAllWindows().length === 0) createWindow();
  });
});

app.on('window-all-closed', () => {
  stopBackend();
  // On macOS convention is to keep the app running after windows close,
  // but for a local utility we exit cleanly on all platforms.
  app.quit();
});

app.on('before-quit', () => {
  stopBackend();
});
