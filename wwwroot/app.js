const state = {
  tab: "overview",
  bootstrap: null,
  telemetry: null,
  history: [], // { ts, cpuTemp, gpuTemp, ramTemp }
  selectedFanId: null,
  draggingPointIdx: -1,
  gameOverlayStatus: ""
};

const THEMES = [
  { id: "neon-rider", name: "Neon Rider", desc: "Twilight slate • Electric cyan & rose", grad: "linear-gradient(135deg,#0b0e16 35%,#5ce1e6 72%,#ff6ec7 100%)" },
  { id: "afterglow", name: "Afterglow", desc: "Dusk obsidian • Rose & ice blue", grad: "linear-gradient(135deg,#0e0b13 35%,#f472b6 70%,#67e8f9 100%)" },
  { id: "minimal-dark", name: "Minimal Dark", desc: "Neutral graphite • Crisp ice blue", grad: "linear-gradient(135deg,#101216 40%,#38bdf8 80%,#818cf8 100%)" },
  { id: "clean-light", name: "Clean Light", desc: "Daylight frost • High-contrast slate", grad: "linear-gradient(135deg,#f2f5f9 40%,#0284c7 80%,#db2777 100%)" }
];

const SWATCHES = ["#5CE1E6", "#FF6EC7", "#7B61FF", "#4ADE80", "#FF9E64", "#FFFFFF"];

const TAB_META = {
  overview: ["Overview", "Consolidated system vitals, active cooling, and lighting"],
  motherboard: ["Motherboard", "SAPPHIRE PURE B850A WIFI 7 • Nuvoton NCT6799D & 5V_ARGB"],
  cpu: ["CPU", "AMD Ryzen 7 9800X3D • Package thermals, SMU power, clocks"],
  gpu: ["GPU", "Gigabyte GeForce RTX 4080 • Thermals, fans, and RGB Fusion 2"],
  ram: ["RAM", "Corsair Vengeance RGB DDR5 • Per-DIMM temps, timings, lighting"],
  fans: ["Fans & Curves", "Interactive PWM fan curves, hysteresis, and mixed-sensor triggers"],
  lighting: ["Lighting", "Motherboard 5V_ARGB, Corsair DDR5, and RTX 4080 lighting sync"],
  storage: ["Storage", "NVMe & SATA drive temperatures, capacity, and wear health"],
  settings: ["Settings", "Themes, polling rate, system tray, and elevated Windows startup"]
};

function post(type, payload = {}) {
  if (window.chrome?.webview) {
    window.chrome.webview.postMessage({ type, payload });
  }
}

window.chrome?.webview?.addEventListener("message", (event) => {
  const msg = event.data;
  if (!msg) return;

  if (msg.type === "bootstrap") {
    state.bootstrap = msg.payload;
    state.telemetry = msg.payload.telemetry;
    applyTheme(msg.payload.config.theme);
    recordHistory(state.telemetry);
    if (!state.selectedFanId && state.telemetry?.fans?.length) {
      state.selectedFanId = state.telemetry.fans[0].controlId;
    }
    renderChrome();
    renderTab();
  } else if (msg.type === "gameOverlayStatus") {
    state.gameOverlayStatus = msg.payload;
    const status = document.getElementById("game-overlay-status");
    if (status) status.textContent = msg.payload;
  } else if (msg.type === "miniMonitorOrder" && state.bootstrap) {
    const config = state.bootstrap.config.miniMonitor;
    const selectedIds = config.readings?.map((reading) => reading.id);
    if (!selectedIds || (selectedIds.length === msg.payload.length &&
        msg.payload.every((reading) => selectedIds.includes(reading.id)))) {
      config.readings = msg.payload;
    }
  } else if (msg.type === "telemetry") {
    state.telemetry = msg.payload;
    recordHistory(state.telemetry);
    updateSidebarStatus();
    if (state.tab === "overview" || state.tab === "cpu" || state.tab === "gpu" || state.tab === "ram" || state.tab === "motherboard" || state.tab === "storage") {
      renderTab();
    } else if (state.tab === "fans") {
      updateFanLiveNumbersOnly();
    } else if (state.tab === "settings") {
      renderReadingPickers();
    }
  }
});

document.addEventListener("DOMContentLoaded", () => {
  document.querySelectorAll(".nav-item").forEach((btn) => {
    btn.addEventListener("click", () => {
      state.tab = btn.dataset.tab;
      document.querySelectorAll(".nav-item").forEach((b) => b.classList.toggle("active", b === btn));
      renderChrome();
      renderTab();
    });
  });

  document.getElementById("btn-restore-fans").addEventListener("click", () => {
    post("restoreAllFans");
  });

  post("ready");
});

function applyTheme(themeId) {
  document.documentElement.setAttribute("data-theme", themeId || "neon-rider");
}

function recordHistory(snap) {
  if (!snap) return;
  const cpu = findVal(snap, "/amdcpu/0/temperature/2") ?? findFirstTemp(snap, "Cpu");
  const gpu = findVal(snap, "/gpu-nvidia/0/temperature/0") ?? findFirstTemp(snap, "Gpu");
  const ram = findVal(snap, "/memory/dimm/1/temperature/0") ?? findFirstTemp(snap, "Memory");
  state.history.push({ ts: Date.now(), cpu, gpu, ram });
  if (state.history.length > 60) state.history.shift();
}

function findVal(snap, id) {
  return snap?.sensors?.find((s) => s.id === id)?.value ?? null;
}

function findFirstTemp(snap, cat) {
  return snap?.sensors?.find((s) => s.category === cat && s.sensorType === "Temperature" && s.value != null)?.value ?? null;
}

function sensorsBy(cat, type = null) {
  return (state.telemetry?.sensors || []).filter((s) => s.category === cat && (!type || s.sensorType === type));
}

function activeProfile() {
  const cfg = state.bootstrap?.config;
  if (!cfg) return null;
  return cfg.profiles.find((p) => p.name === cfg.activeProfile) || cfg.profiles[0];
}

function fanLabel(fan) {
  const custom = state.bootstrap?.config?.customLabels?.[fan.controlId];
  return custom || fan.defaultName;
}

function tempClass(t) {
  if (t == null) return "";
  if (t >= 80) return "temp-hot";
  if (t >= 65) return "temp-warm";
  return "temp-ok";
}

function fmt(val, unit = "", digits = 1) {
  if (val == null) return "—";
  const n = Number(val);
  return `${Number.isInteger(n) ? n : n.toFixed(digits)}${unit ? " " + unit : ""}`;
}

function updateSidebarStatus() {
  const st = state.telemetry?.providerStatus || {};
  document.getElementById("status-sensors").textContent = `Sensors: ${st.sensors || "—"}`;
  document.getElementById("status-lamparray").textContent = `ARGB: ${st.lampArray || "—"}`;
  document.getElementById("status-openrgb").textContent = `OpenRGB: ${st.openRgb || "—"}`;
}

function renderChrome() {
  const [title, sub] = TAB_META[state.tab] || ["PulseRig", ""];
  document.getElementById("page-title").textContent = title;
  document.getElementById("page-subtitle").textContent = sub;
  updateSidebarStatus();

  const pills = document.getElementById("profile-pills");
  const cfg = state.bootstrap?.config;
  if (!cfg) return;
  pills.innerHTML = "";
  cfg.profiles.forEach((p) => {
    const b = document.createElement("button");
    b.className = `pill-btn ${p.name === cfg.activeProfile ? "active" : ""}`;
    b.textContent = p.name;
    b.onclick = () => post("setProfile", { name: p.name });
    pills.appendChild(b);
  });
}

function renderTab() {
  const root = document.getElementById("content");
  if (!state.telemetry || !state.bootstrap) {
    root.innerHTML = `<div class="card"><div class="card-title">Connecting to hardware sensors…</div></div>`;
    return;
  }

  switch (state.tab) {
    case "overview": renderOverview(root); break;
    case "motherboard": renderMotherboard(root); break;
    case "cpu": renderCpu(root); break;
    case "gpu": renderGpu(root); break;
    case "ram": renderRam(root); break;
    case "fans": renderFansPage(root); break;
    case "lighting": renderLightingPage(root); break;
    case "storage": renderStoragePage(root); break;
    case "settings": renderSettingsPage(root); break;
  }
}

function renderOverview(root) {
  const snap = state.telemetry;
  const cpuT = findVal(snap, "/amdcpu/0/temperature/2");
  const cpuLoad = findVal(snap, "/amdcpu/0/load/0");
  const cpuPower = findVal(snap, "/amdcpu/0/power/0");
  const gpuT = findVal(snap, "/gpu-nvidia/0/temperature/0");
  const gpuHot = findVal(snap, "/gpu-nvidia/0/temperature/2");
  const gpuLoad = findVal(snap, "/gpu-nvidia/0/load/0");
  const gpuPower = findVal(snap, "/gpu-nvidia/0/power/0");
  const ramT1 = findVal(snap, "/memory/dimm/1/temperature/0");
  const ramT3 = findVal(snap, "/memory/dimm/3/temperature/0");
  const ramLoad = findVal(snap, "/ram/load/0");
  const mbT1 = findVal(snap, "/lpc/nct6799d/0/temperature/1");
  const mbT6 = findVal(snap, "/lpc/nct6799d/0/temperature/6");

  const activeFans = snap.fans.filter((f) => (f.currentRpm || 0) > 0);
  const lightingDevs = state.bootstrap.lightingDevices || [];

  root.innerHTML = `
    <div class="grid-4">
      <div class="card card-accent">
        <div class="card-header">
          <span class="card-title">CPU • Ryzen 7 9800X3D</span>
          <span class="card-tag">${fmt(cpuLoad, "%", 0)}</span>
        </div>
        <div class="metric-big ${tempClass(cpuT)}">${fmt(cpuT, "°C")}</div>
        <div class="metric-sub">
          <span>Power ${fmt(cpuPower, "W")}</span>
          <span>CCD1 ${fmt(findVal(snap, "/amdcpu/0/temperature/3"), "°C")}</span>
        </div>
      </div>

      <div class="card card-pink">
        <div class="card-header">
          <span class="card-title">GPU • RTX 4080</span>
          <span class="card-tag pink">${fmt(gpuLoad, "%", 0)}</span>
        </div>
        <div class="metric-big ${tempClass(gpuT)}">${fmt(gpuT, "°C")}</div>
        <div class="metric-sub">
          <span>Hotspot ${fmt(gpuHot, "°C")}</span>
          <span>Power ${fmt(gpuPower, "W")}</span>
        </div>
      </div>

      <div class="card card-accent">
        <div class="card-header">
          <span class="card-title">RAM • Corsair DDR5</span>
          <span class="card-tag">${fmt(ramLoad, "%", 0)}</span>
        </div>
        <div class="metric-big ${tempClass(ramT1)}">${fmt(ramT1, "°C")}</div>
        <div class="metric-sub">
          <span>DIMM #3 ${fmt(ramT3, "°C")}</span>
          <span>Used ${fmt(findVal(snap, "/ram/data/0"), "GB")}</span>
        </div>
      </div>

      <div class="card card-pink">
        <div class="card-header">
          <span class="card-title">Board • Sapphire B850A</span>
          <span class="card-tag pink">${activeFans.length} Active Fans</span>
        </div>
        <div class="metric-big ${tempClass(mbT1)}">${fmt(mbT1, "°C")}</div>
        <div class="metric-sub">
          <span>Zone 2 ${fmt(mbT6, "°C")}</span>
          <span>Vcore ${fmt(findVal(snap, "/lpc/nct6799d/0/voltage/0"), "V", 2)}</span>
        </div>
      </div>
    </div>

    <div class="grid-2 section-gap">
      <div class="card">
        <div class="card-header">
          <span class="card-title">Thermal Trend (Last 60 Samples)</span>
          <span class="card-tag">CPU vs GPU vs RAM</span>
        </div>
        <div class="canvas-wrap" style="height:220px">
          <canvas id="overview-spark"></canvas>
        </div>
      </div>

      <div class="card">
        <div class="card-header">
          <span class="card-title">Active Cooling &amp; Lighting</span>
          <span class="card-tag pink">${lightingDevs.length} RGB Zones</span>
        </div>
        <div class="kv-list">
          ${activeFans.map((f) => `
            <div class="kv-row">
              <span class="kv-label">${escapeHtml(fanLabel(f))}</span>
              <span class="kv-val">${fmt(f.currentRpm, "RPM", 0)} (${fmt(f.currentPercent, "%", 0)})</span>
            </div>
          `).join("")}
          ${lightingDevs.map((d) => `
            <div class="kv-row">
              <span class="kv-label">${escapeHtml(d.name)}</span>
              <span class="kv-val">${d.backend} • ${d.ledCount} LEDs</span>
            </div>
          `).join("")}
        </div>
      </div>
    </div>
  `;

  drawSparkline(document.getElementById("overview-spark"));
}

function renderMotherboard(root) {
  const snap = state.telemetry;
  const temps = sensorsBy("Motherboard", "Temperature");
  const volts = sensorsBy("Motherboard", "Voltage").slice(0, 8);
  const mbFans = snap.fans.filter((f) => f.category === "Motherboard");
  const mbLights = (state.bootstrap.lightingDevices || []).filter((d) => d.category === "Motherboard");

  root.innerHTML = `
    <div class="grid-2">
      <div class="card card-accent">
        <div class="card-header">
          <span class="card-title">Board Temperatures &amp; Voltages</span>
          <span class="card-tag">Nuvoton NCT6799D</span>
        </div>
        <div class="kv-list">
          ${temps.map((t) => `<div class="kv-row"><span class="kv-label">${escapeHtml(t.name)}</span><span class="kv-val ${tempClass(t.value)}">${fmt(t.value, "°C")}</span></div>`).join("")}
          ${volts.map((v) => `<div class="kv-row"><span class="kv-label">${escapeHtml(v.name)}</span><span class="kv-val">${fmt(v.value, "V", 3)}</span></div>`).join("")}
        </div>
      </div>

      <div class="card card-pink">
        <div class="card-header">
          <span class="card-title">Motherboard Fan Headers (7 PWM)</span>
          <span class="card-tag pink">Quick Control</span>
        </div>
        <div class="fan-list" id="mb-quick-fans"></div>
      </div>
    </div>

    <div class="section-gap" id="mb-lighting-slot"></div>
  `;

  renderQuickFanList(document.getElementById("mb-quick-fans"), mbFans);
  renderLightingCards(document.getElementById("mb-lighting-slot"), mbLights);
}

function renderCpu(root) {
  const snap = state.telemetry;
  const temps = sensorsBy("Cpu", "Temperature");
  const powers = sensorsBy("Cpu", "Power");
  const clocks = sensorsBy("Cpu", "Clock").filter((c) => !c.name.includes("Bus"));
  const loads = sensorsBy("Cpu", "Load").filter((l) => l.name !== "CPU Core Max");

  root.innerHTML = `
    <div class="grid-3">
      <div class="card card-accent">
        <div class="card-header"><span class="card-title">Temperatures</span><span class="card-tag">AMD Zen 5</span></div>
        <div class="kv-list">
          ${temps.map((t) => `<div class="kv-row"><span class="kv-label">${escapeHtml(t.name)}</span><span class="kv-val ${tempClass(t.value)}">${fmt(t.value, "°C")}</span></div>`).join("")}
        </div>
      </div>

      <div class="card card-pink">
        <div class="card-header"><span class="card-title">Power Telemetry</span><span class="card-tag pink">SMU</span></div>
        <div class="kv-list">
          ${powers.slice(0, 9).map((p) => `<div class="kv-row"><span class="kv-label">${escapeHtml(p.name)}</span><span class="kv-val">${fmt(p.value, "W")}</span></div>`).join("")}
        </div>
      </div>

      <div class="card card-accent">
        <div class="card-header"><span class="card-title">Core Clocks</span><span class="card-tag">MHz</span></div>
        <div class="kv-list">
          ${clocks.map((c) => `<div class="kv-row"><span class="kv-label">${escapeHtml(c.name)}</span><span class="kv-val">${fmt(c.value, "MHz", 0)}</span></div>`).join("")}
        </div>
      </div>
    </div>

    <div class="card section-gap">
      <div class="card-header"><span class="card-title">Thread Utilization</span></div>
      <div class="grid-4">
        ${loads.map((l) => `
          <div>
            <div class="kv-row" style="border:none;padding:2px 0">
              <span class="kv-label">${escapeHtml(l.name)}</span>
              <span class="kv-val">${fmt(l.value, "%", 0)}</span>
            </div>
            <div class="bar-track"><div class="bar-fill" style="width:${Math.min(100, l.value || 0)}%"></div></div>
          </div>
        `).join("")}
      </div>
    </div>
  `;
}

function renderGpu(root) {
  const snap = state.telemetry;
  const temps = sensorsBy("Gpu", "Temperature");
  const clocks = sensorsBy("Gpu", "Clock");
  const powers = sensorsBy("Gpu", "Power");
  const loads = sensorsBy("Gpu", "Load").filter((l) => !l.name.startsWith("D3D "));
  const vramUsed = findVal(snap, "/gpu-nvidia/0/smalldata/1");
  const vramTotal = findVal(snap, "/gpu-nvidia/0/smalldata/2");
  const gpuFans = snap.fans.filter((f) => f.category === "Gpu");
  const gpuLights = (state.bootstrap.lightingDevices || []).filter((d) => d.category === "Gpu");

  root.innerHTML = `
    <div class="grid-3">
      <div class="card card-pink">
        <div class="card-header"><span class="card-title">Thermals &amp; Power</span><span class="card-tag pink">RTX 4080</span></div>
        <div class="kv-list">
          ${temps.map((t) => `<div class="kv-row"><span class="kv-label">${escapeHtml(t.name)}</span><span class="kv-val ${tempClass(t.value)}">${fmt(t.value, "°C")}</span></div>`).join("")}
          ${powers.map((p) => `<div class="kv-row"><span class="kv-label">${escapeHtml(p.name)}</span><span class="kv-val">${fmt(p.value, "W")}</span></div>`).join("")}
        </div>
      </div>

      <div class="card card-accent">
        <div class="card-header"><span class="card-title">Clocks &amp; Utilization</span><span class="card-tag">VRAM ${fmt(vramUsed, "MB", 0)} / ${fmt(vramTotal, "MB", 0)}</span></div>
        <div class="kv-list">
          ${clocks.map((c) => `<div class="kv-row"><span class="kv-label">${escapeHtml(c.name)}</span><span class="kv-val">${fmt(c.value, "MHz", 0)}</span></div>`).join("")}
          ${loads.map((l) => `<div class="kv-row"><span class="kv-label">${escapeHtml(l.name)}</span><span class="kv-val">${fmt(l.value, "%", 0)}</span></div>`).join("")}
        </div>
      </div>

      <div class="card card-pink">
        <div class="card-header"><span class="card-title">GPU Fans</span><span class="card-tag pink">30–100%</span></div>
        <div class="fan-list" id="gpu-quick-fans"></div>
      </div>
    </div>

    <div class="section-gap" id="gpu-lighting-slot"></div>
  `;

  renderQuickFanList(document.getElementById("gpu-quick-fans"), gpuFans);
  renderLightingCards(document.getElementById("gpu-lighting-slot"), gpuLights);
}

function renderRam(root) {
  const snap = state.telemetry;
  const temps = sensorsBy("Memory", "Temperature").filter((t) => t.name.startsWith("DIMM"));
  const timings = sensorsBy("Memory", "Timing");
  const ramLoad = findVal(snap, "/ram/load/0");
  const ramUsed = findVal(snap, "/ram/data/0");
  const ramAvail = findVal(snap, "/ram/data/1");
  const ramLights = (state.bootstrap.lightingDevices || []).filter((d) => d.category === "Memory");

  root.innerHTML = `
    <div class="grid-2">
      <div class="card card-accent">
        <div class="card-header"><span class="card-title">DIMM Temperatures &amp; Capacity</span><span class="card-tag">${fmt(ramLoad, "%", 0)} Used</span></div>
        <div class="kv-list">
          ${temps.map((t) => `<div class="kv-row"><span class="kv-label">${escapeHtml(t.name)}</span><span class="kv-val ${tempClass(t.value)}">${fmt(t.value, "°C")}</span></div>`).join("")}
          <div class="kv-row"><span class="kv-label">Physical Memory Used</span><span class="kv-val">${fmt(ramUsed, "GB")}</span></div>
          <div class="kv-row"><span class="kv-label">Physical Memory Available</span><span class="kv-val">${fmt(ramAvail, "GB")}</span></div>
        </div>
      </div>

      <div class="card card-pink">
        <div class="card-header"><span class="card-title">DDR5 SPD Timings</span><span class="card-tag pink">CMH32GX5M2B6000Z30</span></div>
        <div class="kv-list">
          ${timings.slice(0, 8).map((t) => `<div class="kv-row"><span class="kv-label">${escapeHtml(t.name)}</span><span class="kv-val">${fmt(t.value, "ns", 2)}</span></div>`).join("")}
        </div>
      </div>
    </div>

    <div class="section-gap" id="ram-lighting-slot"></div>
  `;

  renderLightingCards(document.getElementById("ram-lighting-slot"), ramLights);
}

function renderQuickFanList(container, fans) {
  const prof = activeProfile();
  container.innerHTML = "";
  fans.forEach((f) => {
    const rule = prof?.fanRules?.[f.controlId] || { controlId: f.controlId, mode: "Auto", manualPercent: f.currentPercent ?? 50 };
    const row = document.createElement("div");
    row.className = "fan-row";
    row.innerHTML = `
      <div class="fan-row-top">
        <span class="fan-name">${escapeHtml(fanLabel(f))}</span>
        <span class="fan-rpm">${fmt(f.currentRpm, "RPM", 0)} • ${fmt(f.currentPercent, "%", 0)}</span>
      </div>
      <div class="controls-row">
        <select data-act="mode">
          <option value="Auto" ${rule.mode === "Auto" ? "selected" : ""}>BIOS Auto</option>
          <option value="Manual" ${rule.mode === "Manual" ? "selected" : ""}>Manual %</option>
          <option value="Curve" ${rule.mode === "Curve" ? "selected" : ""}>Curve</option>
        </select>
        <input type="range" min="${f.minPercent}" max="${f.maxPercent}" value="${rule.manualPercent ?? 50}" style="flex:1" ${rule.mode !== "Manual" ? "disabled" : ""} />
        <button class="btn" data-act="edit">Edit Curve</button>
      </div>
    `;

    const sel = row.querySelector("select");
    const rng = row.querySelector('input[type="range"]');
    sel.onchange = () => {
      post("updateFanRule", { ...rule, controlId: f.controlId, mode: sel.value, manualPercent: Number(rng.value) });
    };
    rng.onchange = () => {
      post("updateFanRule", { ...rule, controlId: f.controlId, mode: "Manual", manualPercent: Number(rng.value) });
    };
    row.querySelector('[data-act="edit"]').onclick = () => {
      state.selectedFanId = f.controlId;
      state.tab = "fans";
      document.querySelectorAll(".nav-item").forEach((b) => b.classList.toggle("active", b.dataset.tab === "fans"));
      renderChrome();
      renderTab();
    };
    container.appendChild(row);
  });
}

function renderFansPage(root) {
  const snap = state.telemetry;
  const prof = activeProfile();
  const fans = snap.fans;
  const selected = fans.find((f) => f.controlId === state.selectedFanId) || fans[0];
  if (!selected) return;
  state.selectedFanId = selected.controlId;

  const tempSensors = snap.sensors.filter((s) => s.sensorType === "Temperature" && s.value != null);
  const rule = structuredClone(prof?.fanRules?.[selected.controlId] || {
    controlId: selected.controlId,
    customName: fanLabel(selected),
    mode: "Auto",
    manualPercent: Math.round(selected.currentPercent ?? 50),
    sourceSensorId: "/amdcpu/0/temperature/2",
    secondarySensorId: "",
    hysteresisC: 2.0,
    rampStepPercent: 6.0,
    points: [
      { temp: 35, percent: Math.max(selected.minPercent, 30) },
      { temp: 55, percent: 50 },
      { temp: 72, percent: 75 },
      { temp: 85, percent: 100 }
    ]
  });

  root.innerHTML = `
    <div class="grid-curve">
      <div class="card">
        <div class="card-header">
          <span class="card-title">PWM Channels</span>
          <span class="card-tag">${fans.length}</span>
        </div>
        <div class="fan-list" id="fan-channel-list">
          ${fans.map((f) => {
            const r = prof?.fanRules?.[f.controlId];
            return `
              <div class="fan-row ${f.controlId === selected.controlId ? "selected" : ""}" data-fid="${escapeHtml(f.controlId)}">
                <div class="fan-row-top">
                  <span class="fan-name">${escapeHtml(fanLabel(f))}</span>
                  <span class="card-tag ${r?.mode === "Curve" ? "pink" : ""}">${r?.mode || "Auto"}</span>
                </div>
                <div class="fan-rpm" data-live-fan="${escapeHtml(f.controlId)}">${fmt(f.currentRpm, "RPM", 0)} • ${fmt(f.currentPercent, "%", 0)}</div>
              </div>
            `;
          }).join("")}
        </div>
      </div>

      <div class="card card-accent">
        <div class="card-header">
          <span class="card-title">Channel Configuration — ${escapeHtml(fanLabel(selected))}</span>
          <span class="card-tag pink" id="selected-fan-live">${fmt(selected.currentRpm, "RPM", 0)} • ${fmt(selected.currentPercent, "%", 0)}</span>
        </div>

        <div class="controls-row" style="margin-bottom:12px">
          <label style="font-size:12px;color:var(--text-muted)">Label</label>
          <input class="input" id="fan-label-input" value="${escapeHtml(fanLabel(selected))}" style="width:200px" />

          <label style="font-size:12px;color:var(--text-muted)">Mode</label>
          <select id="fan-mode-select">
            <option value="Auto" ${rule.mode === "Auto" ? "selected" : ""}>BIOS Auto</option>
            <option value="Manual" ${rule.mode === "Manual" ? "selected" : ""}>Manual Fixed %</option>
            <option value="Curve" ${rule.mode === "Curve" ? "selected" : ""}>Smart Curve</option>
          </select>

          <button class="btn btn-primary" id="btn-save-fan">Apply Rule</button>
        </div>

        <div class="controls-row" style="margin-bottom:12px">
          <label style="font-size:12px;color:var(--text-muted)">Primary Temp</label>
          <select id="fan-src-1" style="max-width:240px">
            ${tempSensors.map((s) => `<option value="${escapeHtml(s.id)}" ${s.id === rule.sourceSensorId ? "selected" : ""}>${escapeHtml(s.category + ": " + s.name)} (${fmt(s.value, "°C")})</option>`).join("")}
          </select>

          <label style="font-size:12px;color:var(--text-muted)">Max With (Optional)</label>
          <select id="fan-src-2" style="max-width:220px">
            <option value="">None (Single Sensor)</option>
            ${tempSensors.map((s) => `<option value="${escapeHtml(s.id)}" ${s.id === rule.secondarySensorId ? "selected" : ""}>${escapeHtml(s.category + ": " + s.name)}</option>`).join("")}
          </select>
        </div>

        <div class="controls-row" style="margin-bottom:14px">
          <label style="font-size:12px;color:var(--text-muted)">Manual Duty: <strong id="manual-val-lbl">${Math.round(rule.manualPercent)}%</strong></label>
          <input type="range" id="fan-manual-rng" min="${selected.minPercent}" max="${selected.maxPercent}" value="${rule.manualPercent}" />

          <label style="font-size:12px;color:var(--text-muted)">Hysteresis: <strong id="hyst-lbl">${rule.hysteresisC}°C</strong></label>
          <input type="range" id="fan-hyst-rng" min="0" max="8" step="0.5" value="${rule.hysteresisC}" />

          <label style="font-size:12px;color:var(--text-muted)">Ramp Limit: <strong id="ramp-lbl">${rule.rampStepPercent}%</strong></label>
          <input type="range" id="fan-ramp-rng" min="1" max="30" step="1" value="${rule.rampStepPercent}" />
        </div>

        <div class="canvas-wrap">
          <canvas id="curve-canvas"></canvas>
        </div>
        <div class="metric-sub" style="margin-top:8px">
          <span>Drag points to adjust curve • Double-click canvas to add point • Right-click a point to remove</span>
        </div>
      </div>
    </div>
  `;

  root.querySelectorAll("[data-fid]").forEach((el) => {
    el.onclick = () => {
      state.selectedFanId = el.dataset.fid;
      renderTab();
    };
  });

  const canvas = document.getElementById("curve-canvas");
  const manualRng = document.getElementById("fan-manual-rng");
  const hystRng = document.getElementById("fan-hyst-rng");
  const rampRng = document.getElementById("fan-ramp-rng");

  manualRng.oninput = () => document.getElementById("manual-val-lbl").textContent = `${manualRng.value}%`;
  hystRng.oninput = () => document.getElementById("hyst-lbl").textContent = `${hystRng.value}°C`;
  rampRng.oninput = () => document.getElementById("ramp-lbl").textContent = `${rampRng.value}%`;

  const saveRule = () => {
    rule.customName = document.getElementById("fan-label-input").value.trim();
    rule.mode = document.getElementById("fan-mode-select").value;
    rule.manualPercent = Number(manualRng.value);
    rule.sourceSensorId = document.getElementById("fan-src-1").value;
    rule.secondarySensorId = document.getElementById("fan-src-2").value || null;
    rule.hysteresisC = Number(hystRng.value);
    rule.rampStepPercent = Number(rampRng.value);
    post("updateFanRule", rule);
  };

  document.getElementById("btn-save-fan").onclick = saveRule;
  setupCurveCanvas(canvas, rule, selected.minPercent, selected.maxPercent);
}

function updateFanLiveNumbersOnly() {
  const snap = state.telemetry;
  if (!snap) return;
  snap.fans.forEach((f) => {
    const el = document.querySelector(`[data-live-fan="${CSS.escape(f.controlId)}"]`);
    if (el) el.textContent = `${fmt(f.currentRpm, "RPM", 0)} • ${fmt(f.currentPercent, "%", 0)}`;
    if (f.controlId === state.selectedFanId) {
      const sel = document.getElementById("selected-fan-live");
      if (sel) sel.textContent = `${fmt(f.currentRpm, "RPM", 0)} • ${fmt(f.currentPercent, "%", 0)}`;
    }
  });
}

function renderLightingPage(root) {
  const prof = activeProfile();
  const devs = state.bootstrap.lightingDevices || [];
  const sync = prof?.lightingSyncAll ?? true;
  const master = prof?.masterLighting || {
    deviceId: "master",
    effect: "NeonWave",
    primaryColor: "#5CE1E6",
    secondaryColor: "#FF6EC7",
    brightness: 85,
    speed: 40,
    tempSensorId: "/amdcpu/0/temperature/2",
    tempCoolC: 40,
    tempHotC: 80
  };

  root.innerHTML = `
    <div class="card card-accent">
      <div class="card-header">
        <span class="card-title">Unified Lighting Sync</span>
        <div class="controls-row">
          <label style="font-size:12.5px;display:flex;align-items:center;gap:6px;cursor:pointer">
            <input type="checkbox" id="chk-sync-all" ${sync ? "checked" : ""} />
            Sync All Hardware
          </label>
          <button class="btn" id="btn-rescan-rgb">Rescan Devices</button>
        </div>
      </div>
      <div id="master-lighting-slot"></div>
    </div>

    <div class="section-gap">
      <div class="grid-2" id="device-lighting-grid"></div>
    </div>
  `;

  document.getElementById("chk-sync-all").onchange = (e) => {
    post("updateLighting", { syncAll: e.target.checked, master });
  };
  document.getElementById("btn-rescan-rgb").onclick = () => post("reconnectLighting");

  renderLightingEditor(document.getElementById("master-lighting-slot"), master, [], true);
  renderLightingCards(document.getElementById("device-lighting-grid"), devs);
}

function renderLightingCards(container, devs) {
  const prof = activeProfile();
  container.innerHTML = "";
  if (!devs.length) {
    container.innerHTML = `<div class="card"><div class="card-title">No lighting controllers detected for this section.</div></div>`;
    return;
  }

  devs.forEach((dev) => {
    const cfg = prof?.lightingSyncAll
      ? prof.masterLighting
      : (prof?.deviceLighting?.[dev.id] || { ...prof?.masterLighting, deviceId: dev.id });

    const card = document.createElement("div");
    card.className = "card card-pink";
    card.innerHTML = `
      <div class="card-header">
        <span class="card-title">${escapeHtml(dev.name)}</span>
        <span class="card-tag">${dev.backend} • ${dev.ledCount} LEDs</span>
      </div>
      <div class="led-strip-preview" data-preview="${escapeHtml(dev.id)}"></div>
      <div class="editor-slot"></div>
    `;
    renderLedPreview(card.querySelector(".led-strip-preview"), cfg, Math.min(28, Math.max(8, dev.ledCount)));
    renderLightingEditor(card.querySelector(".editor-slot"), { ...cfg, deviceId: dev.id }, dev.hardwareModes || [], false);
    container.appendChild(card);
  });
}

function renderLightingEditor(container, cfg, hardwareModes, isMaster) {
  const tempSensors = (state.telemetry?.sensors || []).filter((s) => s.sensorType === "Temperature" && s.value != null);
  const effects = ["Off", "Static", "Breathing", "NeonWave", "Gradient", "TempReactive"];
  if (!isMaster && hardwareModes.length) effects.push("HardwareMode");

  const div = document.createElement("div");
  div.innerHTML = `
    <div class="controls-row" style="margin-bottom:10px">
      <label style="font-size:12px;color:var(--text-muted)">Effect</label>
      <select class="eff-sel">
        ${effects.map((e) => `<option value="${e}" ${cfg.effect === e ? "selected" : ""}>${e}</option>`).join("")}
      </select>

      ${cfg.effect === "HardwareMode" && hardwareModes.length ? `
        <select class="hw-mode-sel">
          ${hardwareModes.map((m) => `<option value="${escapeHtml(m)}" ${cfg.hardwareModeName === m ? "selected" : ""}>${escapeHtml(m)}</option>`).join("")}
        </select>
      ` : ""}

      <label style="font-size:12px;color:var(--text-muted)">Primary</label>
      <input type="color" class="col-1" value="${cfg.primaryColor || "#5CE1E6"}" />
      <label style="font-size:12px;color:var(--text-muted)">Secondary</label>
      <input type="color" class="col-2" value="${cfg.secondaryColor || "#FF6EC7"}" />

      <div class="swatches">
        ${SWATCHES.map((hex) => `<button class="swatch" style="background:${hex}" data-hex="${hex}" title="${hex}"></button>`).join("")}
      </div>
    </div>

    <div class="controls-row">
      <label style="font-size:12px;color:var(--text-muted)">Brightness: <strong>${cfg.brightness}%</strong></label>
      <input type="range" class="bri-rng" min="0" max="100" value="${cfg.brightness}" />
      <label style="font-size:12px;color:var(--text-muted)">Speed: <strong>${cfg.speed}%</strong></label>
      <input type="range" class="spd-rng" min="0" max="100" value="${cfg.speed}" />
      ${cfg.effect === "TempReactive" ? `
        <select class="temp-src" style="max-width:210px">
          ${tempSensors.map((s) => `<option value="${escapeHtml(s.id)}" ${s.id === cfg.tempSensorId ? "selected" : ""}>${escapeHtml(s.category + ": " + s.name)}</option>`).join("")}
        </select>
      ` : ""}
    </div>
  `;

  const pushUpdate = () => {
    const next = {
      ...cfg,
      effect: div.querySelector(".eff-sel").value,
      hardwareModeName: div.querySelector(".hw-mode-sel")?.value || cfg.hardwareModeName,
      primaryColor: div.querySelector(".col-1").value,
      secondaryColor: div.querySelector(".col-2").value,
      brightness: Number(div.querySelector(".bri-rng").value),
      speed: Number(div.querySelector(".spd-rng").value),
      tempSensorId: div.querySelector(".temp-src")?.value || cfg.tempSensorId
    };
    if (isMaster) {
      post("updateLighting", { master: next });
    } else {
      post("updateLighting", { syncAll: false, device: next });
    }
  };

  div.querySelectorAll("select, input").forEach((el) => {
    el.onchange = pushUpdate;
  });
  div.querySelectorAll(".swatch").forEach((btn) => {
    btn.onclick = () => {
      div.querySelector(".col-1").value = btn.dataset.hex;
      pushUpdate();
    };
  });

  container.innerHTML = "";
  container.appendChild(div);
}

function renderLedPreview(el, cfg, pips) {
  if (!el) return;
  el.innerHTML = "";
  for (let i = 0; i < pips; i++) {
    const pip = document.createElement("div");
    pip.className = "led-pip";
    if (cfg.effect === "Off") {
      pip.style.background = "#1a1f2b";
    } else if (cfg.effect === "Gradient" || cfg.effect === "NeonWave" || cfg.effect === "TempReactive") {
      const t = pips === 1 ? 0.5 : i / (pips - 1);
      pip.style.background = lerpHex(cfg.primaryColor || "#5CE1E6", cfg.secondaryColor || "#FF6EC7", t);
    } else {
      pip.style.background = cfg.primaryColor || "#5CE1E6";
    }
    pip.style.opacity = String(Math.max(0.15, (cfg.brightness ?? 85) / 100));
    el.appendChild(pip);
  }
}

function renderStoragePage(root) {
  const snap = state.telemetry;
  const drives = [...new Set(snap.sensors.filter((s) => s.category === "Storage").map((s) => s.hardwareName))];

  root.innerHTML = `
    <div class="grid-3">
      ${drives.map((name) => {
        const list = snap.sensors.filter((s) => s.category === "Storage" && s.hardwareName === name);
        const temp = list.find((s) => s.sensorType === "Temperature")?.value;
        const used = list.find((s) => s.name === "Used Space")?.value;
        const spare = list.find((s) => s.name === "Available Spare")?.value;
        const wear = list.find((s) => s.name === "Percentage Used")?.value;
        return `
          <div class="card card-accent">
            <div class="card-header">
              <span class="card-title">${escapeHtml(name)}</span>
              <span class="card-tag ${tempClass(temp)}">${fmt(temp, "°C", 0)}</span>
            </div>
            <div class="kv-list">
              <div class="kv-row"><span class="kv-label">Space Used</span><span class="kv-val">${fmt(used, "%")}</span></div>
              ${spare != null ? `<div class="kv-row"><span class="kv-label">Available Spare</span><span class="kv-val">${fmt(spare, "%", 0)}</span></div>` : ""}
              ${wear != null ? `<div class="kv-row"><span class="kv-label">Wear Used</span><span class="kv-val">${fmt(wear, "%", 0)}</span></div>` : ""}
            </div>
            <div class="bar-track"><div class="bar-fill" style="width:${Math.min(100, used || 0)}%"></div></div>
          </div>
        `;
      }).join("")}
    </div>
  `;
}

function renderSettingsPage(root) {
  const cfg = state.bootstrap.config;
  const widget = cfg.miniMonitor;
  const overlay = cfg.gameOverlay;
  const corners = [
    ["top-left", "Top left"], ["top-right", "Top right"],
    ["bottom-left", "Bottom left"], ["bottom-right", "Bottom right"]
  ];
  const gridOptions = (selected) => Array.from({ length: 8 }, (_, index) => {
    const value = index + 1;
    return `<option value="${value}" ${value === selected ? "selected" : ""}>${value}</option>`;
  }).join("");
  root.innerHTML = `
    <div class="card">
      <div class="card-header"><span class="card-title">Appearance &amp; Theme</span></div>
      <div class="theme-grid">
        ${THEMES.map((t) => `
          <button class="theme-card ${cfg.theme === t.id ? "active" : ""}" data-theme-id="${t.id}">
            <div class="theme-preview" style="background:${t.grad}"></div>
            <div class="fan-name">${t.name}</div>
            <div class="brand-sub" style="margin-top:3px">${t.desc}</div>
          </button>
        `).join("")}
      </div>
    </div>

    <section class="card section-gap" aria-labelledby="widget-setup-title">
      <div class="card-header">
        <span class="card-title" id="widget-setup-title">Widget setup</span>
        <button class="btn btn-ghost" id="show-mini-monitor">Show mini monitor</button>
      </div>
      <div class="controls-row widget-grid-options">
        <label>Columns <select id="widget-columns">${gridOptions(widget.columns)}</select></label>
        <label>Visible rows <select id="widget-rows">${gridOptions(widget.visibleRows)}</select></label>
        <label><input type="checkbox" id="widget-on-top" ${widget.alwaysOnTop ? "checked" : ""}> Always on top</label>
      </div>
      <div class="brand-sub">Choose the readings to display. Extra tiles scroll within the window.</div>
      <div class="widget-readings" id="widget-readings"></div>
    </section>

    <section class="card section-gap" aria-labelledby="game-overlay-title">
      <div class="card-header"><span class="card-title" id="game-overlay-title">Game overlay</span></div>
      <div class="brand-sub">Press Ctrl + Shift + F11 while a windowed or borderless game is active.
        Select Game FPS in Widget setup to see it in the mini monitor during capture.</div>
      <p id="game-overlay-status" class="brand-sub" role="status">${escapeHtml(state.gameOverlayStatus)}</p>
      <div class="controls-row widget-grid-options">
        <label>Corner
          <select id="overlay-corner">
            ${corners.map(([value, label]) =>
              `<option value="${value}" ${overlay.corner === value ? "selected" : ""}>${label}</option>`).join("")}
          </select>
        </label>
        <label>Horizontal inset (px)
          <input type="number" id="overlay-horizontal-inset" min="0" max="4096" step="1" value="${Number(overlay.horizontalInset)}">
        </label>
        <label>Vertical inset (px)
          <input type="number" id="overlay-vertical-inset" min="0" max="4096" step="1" value="${Number(overlay.verticalInset)}">
        </label>
      </div>
      <label><input type="checkbox" id="overlay-use-widget" aria-controls="overlay-readings"
        ${overlay.useWidgetReadings ? "checked" : ""}> Use widget readings and include FPS</label>
      <div class="widget-readings" id="overlay-readings" aria-label="Game overlay readings"
        ${overlay.useWidgetReadings ? "hidden" : ""}></div>
    </section>

    <div class="card section-gap">
      <div class="card-header"><span class="card-title">App Behavior &amp; Backends</span></div>
      <div class="toggle-row">
        <div>
          <div class="fan-name">Minimize to System Tray on Close</div>
          <div class="brand-sub">Keep fan curves and RGB lighting running silently in the background</div>
        </div>
        <input type="checkbox" id="set-min-tray" ${cfg.minimizeToTray ? "checked" : ""} />
      </div>
      <div class="toggle-row">
        <div>
          <div class="fan-name">Start Minimized</div>
          <div class="brand-sub">Launch straight into the system tray</div>
        </div>
        <input type="checkbox" id="set-start-min" ${cfg.startMinimized ? "checked" : ""} />
      </div>
      <div class="toggle-row">
        <div>
          <div class="fan-name">Start with Windows (Elevated Task)</div>
          <div class="brand-sub">Registers a Task Scheduler logon task with highest privileges (no UAC prompt)</div>
        </div>
        <input type="checkbox" id="set-startup" ${cfg.startWithWindows ? "checked" : ""} />
      </div>
      <div class="toggle-row">
        <div>
          <div class="fan-name">Sensor Polling Interval</div>
          <div class="brand-sub">How often temperatures and fan RPMs refresh</div>
        </div>
        <select id="set-poll">
          ${[500, 1000, 1500, 2000, 3000].map((ms) => `<option value="${ms}" ${cfg.pollIntervalMs === ms ? "selected" : ""}>${ms} ms</option>`).join("")}
        </select>
      </div>
    </div>
  `;

  root.querySelectorAll("[data-theme-id]").forEach((btn) => {
    btn.onclick = () => {
      const theme = btn.dataset.themeId;
      applyTheme(theme);
      post("updateSettings", { theme });
    };
  });

  document.getElementById("set-min-tray").onchange = (e) => post("updateSettings", { minimizeToTray: e.target.checked });
  document.getElementById("set-start-min").onchange = (e) => post("updateSettings", { startMinimized: e.target.checked });
  document.getElementById("set-startup").onchange = (e) => post("updateSettings", { startWithWindows: e.target.checked });
  document.getElementById("set-poll").onchange = (e) => post("updateSettings", { pollIntervalMs: Number(e.target.value) });
  document.getElementById("show-mini-monitor").onclick = () => post("showMiniMonitor");
  document.getElementById("widget-columns").onchange = (e) => updateWidgetSetup({ columns: Number(e.target.value) });
  document.getElementById("widget-rows").onchange = (e) => updateWidgetSetup({ visibleRows: Number(e.target.value) });
  document.getElementById("widget-on-top").onchange = (e) => updateWidgetSetup({ alwaysOnTop: e.target.checked });
  document.getElementById("overlay-corner").onchange = (e) => updateGameOverlay({ corner: e.target.value });
  for (const [id, key] of [
    ["overlay-horizontal-inset", "horizontalInset"], ["overlay-vertical-inset", "verticalInset"]
  ]) {
    document.getElementById(id).onchange = (e) => {
      const input = e.target;
      const inset = Math.min(Number(input.max), Math.max(0, Math.round(Number(input.value) || 0)));
      input.value = inset;
      updateGameOverlay({ [key]: inset });
    };
  }
  document.getElementById("overlay-use-widget").onchange = (e) => {
    const useWidgetReadings = e.target.checked;
    const saved = state.bootstrap.config.gameOverlay.readings;
    updateGameOverlay({ useWidgetReadings, readings: saved ?? (useWidgetReadings ? null : linkedOverlayReadings()) });
    const host = document.getElementById("overlay-readings");
    host.hidden = useWidgetReadings;
    delete host.dataset.sensorSignature;
    renderReadingPickers();
  };
  renderReadingPickers();
}

function updateWidgetSetup(changes) {
  const next = { ...state.bootstrap.config.miniMonitor, ...changes };
  state.bootstrap.config.miniMonitor = next;
  post("updateMiniMonitor", next);
}

function updateGameOverlay(changes) {
  const next = { ...state.bootstrap.config.gameOverlay, ...changes };
  state.bootstrap.config.gameOverlay = next;
  post("updateGameOverlay", next);
}

function linkedOverlayReadings() {
  const selected = miniMonitorReadings(state.bootstrap.config.miniMonitor, state.telemetry?.suggestedWidgetReadings);
  const fps = state.telemetry?.sensors.find((sensor) => sensor.id === "pulserig:game-fps");
  return fps && !selected.some((reading) => reading.id === fps.id) ? [miniMonitorReading(fps), ...selected] : selected;
}

function renderReadingPickers() {
  const sensors = state.telemetry?.sensors ?? [];
  const signature = JSON.stringify(sensors.map((sensor) => [
    sensor.id, sensor.name, sensor.hardwareName, sensor.category,
    sensor.sensorType, sensor.unit, Number.isFinite(sensor.value)
  ]));
  renderReadingPicker(document.getElementById("widget-readings"), sensors, signature,
    () => miniMonitorReadings(state.bootstrap.config.miniMonitor, state.telemetry?.suggestedWidgetReadings),
    (readings) => updateWidgetSetup({ readings }));
  renderReadingPicker(document.getElementById("overlay-readings"), sensors, signature,
    () => state.bootstrap.config.gameOverlay.readings ?? linkedOverlayReadings(),
    (readings) => updateGameOverlay({ readings }));
}

function renderReadingPicker(host, sensors, signature, getSelected, saveSelection) {
  if (!host || host.hidden || signature === host.dataset.sensorSignature) return;
  host.dataset.sensorSignature = signature;
  const scrollTop = host.scrollTop;
  const openGroups = new Map(Array.from(host.querySelectorAll("details"), (group) => [
    group.dataset.sensorGroup, group.open
  ]));
  host.replaceChildren();

  const live = new Map(sensors.map((sensor) => [sensor.id, sensor]));
  const selected = getSelected();
  const selectedIds = new Set(selected.map((reading) => reading.id));
  const options = [
    ...live.values(),
    ...selected.filter((reading) => !live.has(reading.id))
  ];
  const devices = new Map();
  const categoryNames = { Cpu: "CPU", Gpu: "GPU", Memory: "RAM" };

  for (const option of options) {
    const category = categoryNames[option.category] || option.category;
    const hardware = [category, option.hardwareName !== category ? option.hardwareName : ""]
      .filter(Boolean).join(" — ") || "Other hardware";
    let device = devices.get(hardware);
    if (!device) {
      device = new Map();
      devices.set(hardware, device);
    }
    const type = miniMonitorType(option) || "Other readings";
    if (!device.has(type)) device.set(type, []);
    device.get(type).push(option);
  }

  const typeOrder = ["Temperature", "Usage", "Clock speed", "Fan speed"];
  const devicePriority = (name) => name.startsWith("CPU") ? 0 : name.startsWith("GPU") ? 1 : 2;
  const orderedDevices = [...devices].sort(([left], [right]) => devicePriority(left) - devicePriority(right));
  for (const [hardware, types] of orderedDevices) {
    const device = document.createElement("section");
    const heading = document.createElement("h3");
    heading.textContent = hardware;
    device.append(heading);
    host.append(device);

    const orderedTypes = [...typeOrder.filter((type) => types.has(type)),
      ...Array.from(types.keys()).filter((type) => !typeOrder.includes(type)).sort()];
    for (const type of orderedTypes) {
      const readings = types.get(type);
      const details = document.createElement("details");
      const summary = document.createElement("summary");
      const group = document.createElement("div");
      const key = JSON.stringify([hardware, type]);
      details.dataset.sensorGroup = key;
      details.open = openGroups.get(key) ?? readings.some((reading) => selectedIds.has(reading.id));
      summary.textContent = type;
      summary.title = hardware;
      group.className = "widget-reading-options";
      group.setAttribute("role", "group");
      group.setAttribute("aria-label", hardware + " — " + type);
      details.append(summary, group);
      device.append(details);

      for (const option of readings) {
        const label = document.createElement("label");
        const checkbox = document.createElement("input");
        checkbox.type = "checkbox";
        checkbox.checked = selectedIds.has(option.id);
        checkbox.onchange = () => {
          const next = getSelected().filter((reading) => reading.id !== option.id);
          if (checkbox.checked) next.push(miniMonitorReading(option));
          saveSelection(next);
        };
        const unit = option.unit ? ` (${option.unit})` : "";
        const status = live.has(option.id) && Number.isFinite(option.value) ? "" : " — unavailable";
        label.append(checkbox, document.createTextNode(option.name + unit + status));
        group.append(label);
      }
    }
  }

  if (!options.length) {
    const hint = document.createElement("p");
    hint.className = "brand-sub";
    hint.textContent = "Waiting for PulseRig to detect hardware readings.";
    host.append(hint);
  }
  host.scrollTop = scrollTop;
}

function drawSparkline(canvas) {
  if (!canvas) return;
  const rect = canvas.getBoundingClientRect();
  canvas.width = Math.max(300, rect.width * devicePixelRatio);
  canvas.height = Math.max(160, rect.height * devicePixelRatio);
  const ctx = canvas.getContext("2d");
  const w = canvas.width;
  const h = canvas.height;
  const pad = 28 * devicePixelRatio;

  ctx.clearRect(0, 0, w, h);
  ctx.strokeStyle = "rgba(147,161,184,0.14)";
  ctx.lineWidth = 1;
  for (let t = 30; t <= 90; t += 15) {
    const y = h - pad - ((t - 20) / 80) * (h - pad * 2);
    ctx.beginPath();
    ctx.moveTo(pad, y);
    ctx.lineTo(w - 14, y);
    ctx.stroke();
    ctx.fillStyle = "rgba(147,161,184,0.7)";
    ctx.font = `${11 * devicePixelRatio}px Segoe UI`;
    ctx.fillText(`${t}°`, 4 * devicePixelRatio, y + 4);
  }

  const drawSeries = (key, color) => {
    const pts = state.history;
    if (pts.length < 2) return;
    ctx.strokeStyle = color;
    ctx.lineWidth = 2.2 * devicePixelRatio;
    ctx.beginPath();
    pts.forEach((p, idx) => {
      const x = pad + (idx / Math.max(1, pts.length - 1)) * (w - pad - 14);
      const val = Math.min(100, Math.max(20, p[key] ?? 40));
      const y = h - pad - ((val - 20) / 80) * (h - pad * 2);
      if (idx === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    });
    ctx.stroke();
  };

  const styles = getComputedStyle(document.documentElement);
  drawSeries("cpu", styles.getPropertyValue("--accent").trim());
  drawSeries("gpu", styles.getPropertyValue("--accent-2").trim());
  drawSeries("ram", "#fbbf24");
}

function setupCurveCanvas(canvas, rule, minPct, maxPct) {
  const pad = 42;

  const toCanvas = (temp, pct, w, h) => ({
    x: pad + ((temp - 20) / 80) * (w - pad * 1.5),
    y: h - pad - (pct / 100) * (h - pad * 1.5)
  });

  const toData = (x, y, w, h) => ({
    temp: Math.round(Math.min(100, Math.max(20, 20 + ((x - pad) / (w - pad * 1.5)) * 80))),
    percent: Math.round(Math.min(maxPct, Math.max(minPct, ((h - pad - y) / (h - pad * 1.5)) * 100)))
  });

  const draw = () => {
    const rect = canvas.getBoundingClientRect();
    canvas.width = Math.max(400, rect.width);
    canvas.height = Math.max(280, rect.height);
    const w = canvas.width;
    const h = canvas.height;
    const ctx = canvas.getContext("2d");
    const styles = getComputedStyle(document.documentElement);
    const c1 = styles.getPropertyValue("--accent").trim();
    const c2 = styles.getPropertyValue("--accent-2").trim();

    ctx.clearRect(0, 0, w, h);

    ctx.strokeStyle = "rgba(147,161,184,0.14)";
    ctx.fillStyle = "rgba(147,161,184,0.75)";
    ctx.font = "11px Segoe UI";
    for (let t = 20; t <= 100; t += 10) {
      const p = toCanvas(t, 0, w, h);
      ctx.beginPath(); ctx.moveTo(p.x, pad * 0.5); ctx.lineTo(p.x, h - pad); ctx.stroke();
      ctx.fillText(`${t}°C`, p.x - 12, h - 16);
    }
    for (let pct = 0; pct <= 100; pct += 20) {
      const p = toCanvas(20, pct, w, h);
      ctx.beginPath(); ctx.moveTo(pad, p.y); ctx.lineTo(w - pad * 0.5, p.y); ctx.stroke();
      ctx.fillText(`${pct}%`, 8, p.y + 4);
    }

    rule.points.sort((a, b) => a.temp - b.temp);
    const grad = ctx.createLinearGradient(0, 0, w, 0);
    grad.addColorStop(0, c1);
    grad.addColorStop(1, c2);
    ctx.strokeStyle = grad;
    ctx.lineWidth = 3;
    ctx.beginPath();

    const first = toCanvas(20, rule.points[0]?.percent ?? minPct, w, h);
    ctx.moveTo(first.x, first.y);
    rule.points.forEach((pt) => {
      const p = toCanvas(pt.temp, pt.percent, w, h);
      ctx.lineTo(p.x, p.y);
    });
    const last = toCanvas(100, rule.points[rule.points.length - 1]?.percent ?? 100, w, h);
    ctx.lineTo(last.x, last.y);
    ctx.stroke();

    rule.points.forEach((pt) => {
      const p = toCanvas(pt.temp, pt.percent, w, h);
      ctx.fillStyle = c1;
      ctx.beginPath();
      ctx.arc(p.x, p.y, 7, 0, Math.PI * 2);
      ctx.fill();
      ctx.strokeStyle = "#0b0e16";
      ctx.lineWidth = 2;
      ctx.stroke();
    });
  };

  canvas.onmousedown = (e) => {
    const r = canvas.getBoundingClientRect();
    const mx = e.clientX - r.left;
    const my = e.clientY - r.top;
    if (e.button === 2) return;
    state.draggingPointIdx = rule.points.findIndex((pt) => {
      const p = toCanvas(pt.temp, pt.percent, canvas.width, canvas.height);
      return Math.hypot(p.x - mx, p.y - my) < 12;
    });
  };

  canvas.onmousemove = (e) => {
    if (state.draggingPointIdx < 0) return;
    const r = canvas.getBoundingClientRect();
    const d = toData(e.clientX - r.left, e.clientY - r.top, canvas.width, canvas.height);
    rule.points[state.draggingPointIdx].temp = d.temp;
    rule.points[state.draggingPointIdx].percent = d.percent;
    draw();
  };

  window.onmouseup = () => {
    state.draggingPointIdx = -1;
  };

  canvas.ondblclick = (e) => {
    if (rule.points.length >= 8) return;
    const r = canvas.getBoundingClientRect();
    rule.points.push(toData(e.clientX - r.left, e.clientY - r.top, canvas.width, canvas.height));
    draw();
  };

  canvas.oncontextmenu = (e) => {
    e.preventDefault();
    if (rule.points.length <= 2) return;
    const r = canvas.getBoundingClientRect();
    const mx = e.clientX - r.left;
    const my = e.clientY - r.top;
    const idx = rule.points.findIndex((pt) => {
      const p = toCanvas(pt.temp, pt.percent, canvas.width, canvas.height);
      return Math.hypot(p.x - mx, p.y - my) < 12;
    });
    if (idx >= 0) {
      rule.points.splice(idx, 1);
      draw();
    }
  };

  draw();
}

function lerpHex(a, b, t) {
  const pa = parseInt(a.replace("#", ""), 16);
  const pb = parseInt(b.replace("#", ""), 16);
  const r = Math.round(((pa >> 16) & 255) * (1 - t) + ((pb >> 16) & 255) * t);
  const g = Math.round(((pa >> 8) & 255) * (1 - t) + ((pb >> 8) & 255) * t);
  const bl = Math.round((pa & 255) * (1 - t) + (pb & 255) * t);
  return `rgb(${r},${g},${bl})`;
}

function escapeHtml(s) {
  return String(s ?? "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}
