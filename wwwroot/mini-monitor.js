const grid = document.getElementById("mini-monitor-grid");
const empty = document.getElementById("mini-monitor-empty");
const template = document.getElementById("mini-monitor-tile");
const tileMenu = document.getElementById("tile-menu");
const renameTile = document.getElementById("rename-tile");
const renameDialog = document.getElementById("tile-rename-dialog");
const labelInput = document.getElementById("tile-label");
const tiles = new Map();
let settings = null;
let sensors = [];
let suggestedReadings = [];
let draggedTile = null;
let dropTarget = null;
let menuTile = null;
let editingTile = null;

function syncMiniMonitorTiles() {
  const readings = miniMonitorReadings(settings, suggestedReadings);
  for (const [id, tile] of tiles) {
    if (!readings.some((reading) => reading.id === id)) {
      tile.element.remove();
      tiles.delete(id);
    }
  }

  readings.forEach((reading, index) => {
    let tile = tiles.get(reading.id);
    if (!tile) {
      const element = template.content.firstElementChild.cloneNode(true);
      element.dataset.readingId = reading.id;
      tile = {
        element,
        name: element.querySelector("h2"),
        value: element.querySelector("p"),
        line: element.querySelector("polyline"),
        history: [],
        sensorName: ""
      };
      tiles.set(reading.id, tile);
    }
    if (grid.children[index] !== tile.element)
      grid.insertBefore(tile.element, grid.children[index] ?? null);
  });

  empty.hidden = readings.length > 0;
  empty.textContent = settings?.readings?.length === 0
    ? "Choose readings in PulseRig Settings → Widget setup."
    : "Waiting for PulseRig readings…";
  return readings;
}

function renderMiniMonitor(recordSample) {
  const readings = syncMiniMonitorTiles();
  const live = new Map(sensors.map((sensor) => [sensor.id, sensor]));

  for (const reading of readings) {
    const tile = tiles.get(reading.id);
    const sensor = live.get(reading.id);
    const name = miniMonitorLabel(sensor ?? reading);
    const labels = settings?.tileLabels ?? {};
    const label = Object.hasOwn(labels, reading.id) ? labels[reading.id] : name;
    const available = Number.isFinite(sensor?.value);
    tile.sensorName = name;
    tile.name.textContent = label;
    tile.name.hidden = label === "";
    tile.element.classList.toggle("without-heading", label === "");
    tile.element.setAttribute("aria-label", label || name);
    tile.element.title = [sensor?.hardwareName || reading.hardwareName, name]
      .filter(Boolean).join(" — ") + "\nRight-click to rename. Drag to move, or use Alt + Arrow keys.";
    tile.element.classList.toggle("unavailable", !available);
    if (!available) {
      tile.value.textContent = "Unavailable";
      tile.history.length = 0;
      tile.line.removeAttribute("points");
      continue;
    }

    const unit = sensor.unit || "";
    const digits = ["RPM", "MHz", "%", "FPS"].includes(unit) ? 0 : 1;
    const number = sensor.value.toLocaleString(undefined, { maximumFractionDigits: digits });
    tile.value.textContent = unit === "%" ? number + unit : [number, unit].filter(Boolean).join(" ");
    if (recordSample || tile.history.length === 0) {
      tile.history.push(sensor.value);
      if (tile.history.length > 45) tile.history.shift();
    }
    drawMiniMonitorTrend(tile);
  }
}

function openTileMenu(element, x, y) {
  menuTile = element;
  tileMenu.hidden = false;
  tileMenu.style.left = Math.max(0, Math.min(x, window.innerWidth - tileMenu.offsetWidth)) + "px";
  tileMenu.style.top = Math.max(0, Math.min(y, window.innerHeight - tileMenu.offsetHeight)) + "px";
  renameTile.focus({ preventScroll: true });
}

function closeTileMenu(restoreFocus = false) {
  if (restoreFocus) menuTile?.focus({ preventScroll: true });
  menuTile = null;
  tileMenu.hidden = true;
}

function applyTileLabel(label) {
  if (!editingTile || !settings) return;
  const id = editingTile.dataset.readingId;
  const labels = { ...settings.tileLabels, [id]: label };
  if (label === null) delete labels[id];
  settings = { ...settings, tileLabels: labels };
  renderMiniMonitor(false);
  window.chrome?.webview?.postMessage({ rename: { id, label } });
  renameDialog.close();
}

grid.addEventListener("contextmenu", (event) => {
  const tile = event.target.closest("[data-reading-id]");
  if (!tile || !settings) return;
  event.preventDefault();
  const bounds = tile.getBoundingClientRect();
  openTileMenu(tile, event.clientX || bounds.left, event.clientY || bounds.top);
});

document.addEventListener("pointerdown", (event) => {
  if (menuTile && !tileMenu.contains(event.target)) closeTileMenu();
});
document.addEventListener("keydown", (event) => {
  if (menuTile && event.key === "Escape") {
    event.preventDefault();
    closeTileMenu(true);
  }
});
window.addEventListener("resize", () => closeTileMenu());

renameTile.addEventListener("click", () => {
  if (!menuTile) return;
  editingTile = menuTile;
  const id = editingTile.dataset.readingId;
  const labels = settings?.tileLabels ?? {};
  const label = Object.hasOwn(labels, id) ? labels[id] : tiles.get(id)?.sensorName ?? "";
  labelInput.value = label.slice(0, labelInput.maxLength);
  closeTileMenu();
  renameDialog.showModal();
  labelInput.select();
});

document.getElementById("tile-rename-form").addEventListener("submit", (event) => {
  event.preventDefault();
  applyTileLabel(labelInput.value.trim());
});
document.getElementById("reset-tile-label").addEventListener("click", () => applyTileLabel(null));
document.getElementById("cancel-tile-rename").addEventListener("click", () => renameDialog.close());
renameDialog.addEventListener("close", () => {
  if (editingTile?.isConnected) editingTile.focus({ preventScroll: true });
  editingTile = null;
});

function drawMiniMonitorTrend(tile) {
  if (tile.history.length < 2) return;
  const low = Math.min(...tile.history);
  const high = Math.max(...tile.history);
  tile.line.setAttribute("points", tile.history.map((value, index) => {
    const x = index * 100 / (tile.history.length - 1);
    const y = high === low ? 15 : 27 - 24 * (value - low) / (high - low);
    return x + "," + y;
  }).join(" "));
}

function moveMiniMonitorTile(id, targetId) {
  const readings = [...miniMonitorReadings(settings, suggestedReadings)];
  const from = readings.findIndex((reading) => reading.id === id);
  const to = readings.findIndex((reading) => reading.id === targetId);
  if (from < 0 || to < 0 || from === to) return;

  const [reading] = readings.splice(from, 1);
  readings.splice(to, 0, reading);
  const live = new Map(sensors.map((sensor) => [sensor.id, sensor]));
  const order = readings.map((entry) => live.has(entry.id) ? miniMonitorReading(live.get(entry.id)) : entry);
  settings = { ...settings, readings: order };
  renderMiniMonitor(false);
  window.chrome?.webview?.postMessage({ reorder: order });
}

function markDropTarget(tile) {
  if (dropTarget === tile) return;
  dropTarget?.classList.remove("drop-target");
  dropTarget = tile;
  dropTarget?.classList.add("drop-target");
}

grid.addEventListener("dragstart", (event) => {
  const tile = event.target.closest("[data-reading-id]");
  if (!tile || !event.dataTransfer) return;
  draggedTile = tile;
  tile.classList.add("dragging");
  event.dataTransfer.effectAllowed = "move";
  event.dataTransfer.setData("application/x-pulserig-reading", tile.dataset.readingId);
});

grid.addEventListener("dragover", (event) => {
  if (!draggedTile) return;
  event.preventDefault();
  const tile = event.target.closest("[data-reading-id]");
  const target = tile === draggedTile ? null : tile;
  event.dataTransfer.dropEffect = target ? "move" : "none";
  markDropTarget(target);
});

grid.addEventListener("dragleave", (event) => {
  if (!grid.contains(event.relatedTarget)) markDropTarget(null);
});

grid.addEventListener("drop", (event) => {
  if (!draggedTile) return;
  event.preventDefault();
  const target = event.target.closest("[data-reading-id]");
  if (target) moveMiniMonitorTile(draggedTile.dataset.readingId, target.dataset.readingId);
  draggedTile?.classList.remove("dragging");
  draggedTile = null;
  markDropTarget(null);
});

grid.addEventListener("dragend", () => {
  draggedTile?.classList.remove("dragging");
  draggedTile = null;
  markDropTarget(null);
});

grid.addEventListener("keydown", (event) => {
  if (!event.altKey || !settings) return;
  const tile = event.target.closest("[data-reading-id]");
  if (!tile) return;
  const offset = {
    ArrowLeft: -1, ArrowRight: 1,
    ArrowUp: -settings.columns, ArrowDown: settings.columns
  }[event.key];
  if (!offset) return;
  event.preventDefault();
  const index = Array.from(grid.children).indexOf(tile);
  const target = grid.children[index + offset];
  if (!target) return;
  moveMiniMonitorTile(tile.dataset.readingId, target.dataset.readingId);
  tile.focus();
});

window.chrome?.webview?.addEventListener("message", ({ data }) => {
  if (data?.type === "settings") {
    settings = data.payload.config;
    document.documentElement.dataset.theme = data.payload.theme;
    grid.style.setProperty("--columns", settings.columns);
    grid.style.setProperty("--rows", settings.visibleRows);
    grid.style.setProperty("--row-gaps", ((settings.visibleRows - 1) * 8) + "px");
    renderMiniMonitor(false);
  } else if (data?.type === "telemetry") {
    sensors = data.payload.sensors;
    suggestedReadings = data.payload.suggestedWidgetReadings;
    renderMiniMonitor(true);
  }
});

window.chrome?.webview?.postMessage("ready");
