/* ============ BartZilla frontend ============ */
(() => {
"use strict";

const $ = (sel, root = document) => root.querySelector(sel);
const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];

const state = {
  isLocal: ["localhost", "127.0.0.1", "::1", "[::1]"].includes(location.hostname),
  info: null,
  peers: [],
  peer: null,          // { host, port, machineName, requiresPin, instanceId }
  pin: "",             // PIN for current peer
  pinCache: {},        // instanceId -> pin (localStorage backed)
  panes: {
    local: makePaneState(),
    remote: makePaneState()
  },
  transfers: [],
  overall: { speedBytesPerSec: 0, etaSeconds: 0, activeCount: 0, queuedCount: 0, totalBytes: 0, transferredBytes: 0 },
  activeTab: "active",
  dragPayload: null,
  clipboard: null,     // { mode: 'cut'|'copy', side, entries }
  es: null,
  mobile: { path: "", entries: [], unlocked: false }
};

function makePaneState() {
  return {
    path: "",
    entries: [],
    drives: [],
    activeDrive: "",
    filter: "",
    sortKey: "name",
    sortDir: 1,
    selection: new Set(),
    lastClickedIndex: -1,
    loading: false
  };
}

/* ================= API helpers ================= */

async function apiFetch(url, options = {}, usePin = false) {
  const headers = options.headers || {};
  if (usePin && state.pin) headers["X-BartZilla-Pin"] = state.pin;
  const res = await fetch(url, { ...options, headers });
  if (res.status === 401) {
    const err = new Error("PIN required");
    err.code = "pin_required";
    throw err;
  }
  return res;
}

async function apiJson(url, options = {}, usePin = false) {
  const res = await apiFetch(url, options, usePin);
  if (!res.ok) {
    let msg = `HTTP ${res.status}`;
    try { const j = await res.json(); if (j.error) msg = j.error; } catch { }
    throw new Error(msg);
  }
  return res.json();
}

function remoteUrl(path) {
  if (!state.peer) throw new Error("No remote peer connected.");
  return `http://${state.peer.host}:${state.peer.port}${path}`;
}

/* ================= Formatting ================= */

function formatBytes(bytes) {
  if (bytes == null || isNaN(bytes)) return "—";
  if (bytes === 0) return "0 B";
  const units = ["B", "KB", "MB", "GB", "TB"];
  const i = Math.min(Math.floor(Math.log(bytes) / Math.log(1024)), units.length - 1);
  const val = bytes / Math.pow(1024, i);
  return `${val >= 100 ? val.toFixed(0) : val >= 10 ? val.toFixed(1) : val.toFixed(2)} ${units[i]}`;
}

function formatSpeed(bps) {
  if (!bps || bps <= 0) return "0 MB/s";
  return `${(bps / (1024 * 1024)).toFixed(1)} MB/s`;
}

function formatEta(sec) {
  if (!sec || sec <= 0 || !isFinite(sec)) return "—";
  sec = Math.round(sec);
  if (sec < 60) return `${sec}s`;
  if (sec < 3600) return `${Math.floor(sec / 60)}m ${sec % 60}s`;
  return `${Math.floor(sec / 3600)}h ${Math.floor((sec % 3600) / 60)}m`;
}

function formatDate(iso) {
  if (!iso) return "—";
  try {
    const d = new Date(iso);
    return d.toLocaleDateString(undefined, { year: "2-digit", month: "short", day: "numeric" }) +
      " " + d.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" });
  } catch { return "—"; }
}

function fileIcon(entry) {
  if (entry.isDir) return "📁";
  const ext = (entry.name.split(".").pop() || "").toLowerCase();
  const icons = {
    zip: "🗜️", rar: "🗜️", "7z": "🗜️", gz: "🗜️", tar: "🗜️",
    exe: "⚙️", msi: "⚙️", bat: "⚙️", ps1: "⚙️",
    mp3: "🎵", wav: "🎵", flac: "🎵",
    mp4: "🎬", mkv: "🎬", avi: "🎬", mov: "🎬",
    jpg: "🖼️", jpeg: "🖼️", png: "🖼️", gif: "🖼️", svg: "🖼️", webp: "🖼️",
    pdf: "📕", doc: "📘", docx: "📘", txt: "📄", md: "📄",
    cs: "🧩", js: "🧩", ts: "🧩", py: "🧩", html: "🧩", css: "🧩", json: "🧩"
  };
  return icons[ext] || "📄";
}

function escapeHtml(s) {
  return String(s).replace(/[&<>"']/g, c => ({
    "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
  })[c]);
}

/* ================= Toasts ================= */

function toast(msg, isError = false) {
  const el = document.createElement("div");
  el.className = "toast" + (isError ? " error" : "");
  el.textContent = msg;
  $("#toastContainer").appendChild(el);
  setTimeout(() => { el.style.opacity = "0"; el.style.transition = "opacity 0.3s"; }, 3200);
  setTimeout(() => el.remove(), 3600);
}

/* ================= Modals ================= */

function openModal(id) { $("#" + id).hidden = false; }
function closeModal(id) { $("#" + id).hidden = true; }

function promptDialog(title, defaultValue = "") {
  return new Promise(resolve => {
    const modal = $("#promptModal");
    $("#promptTitle").textContent = title;
    const input = $("#promptInput");
    input.value = defaultValue;
    modal.hidden = false;
    setTimeout(() => { input.focus(); input.select(); }, 30);

    const ok = $("#promptOkBtn"), cancel = $("#promptCancelBtn");
    const done = (val) => {
      ok.removeEventListener("click", onOk);
      cancel.removeEventListener("click", onCancel);
      input.removeEventListener("keydown", onKey);
      modal.hidden = true;
      resolve(val);
    };
    const onOk = () => done(input.value.trim() || null);
    const onCancel = () => done(null);
    const onKey = (e) => {
      if (e.key === "Enter") onOk();
      if (e.key === "Escape") onCancel();
    };
    ok.addEventListener("click", onOk);
    cancel.addEventListener("click", onCancel);
    input.addEventListener("keydown", onKey);
  });
}

function confirmDialog(title, text) {
  return new Promise(resolve => {
    const modal = $("#confirmModal");
    $("#confirmTitle").textContent = title;
    $("#confirmText").textContent = text;
    modal.hidden = false;
    const ok = $("#confirmOkBtn"), cancel = $("#confirmCancelBtn");
    const done = (val) => {
      ok.removeEventListener("click", onOk);
      cancel.removeEventListener("click", onCancel);
      modal.hidden = true;
      resolve(val);
    };
    const onOk = () => done(true);
    const onCancel = () => done(false);
    ok.addEventListener("click", onOk);
    cancel.addEventListener("click", onCancel);
  });
}

function askPin(peerLabel, hint = "") {
  return new Promise(resolve => {
    const modal = $("#pinModal");
    $("#pinModalTitle").textContent = `Enter PIN — ${peerLabel}`;
    $("#pinHint").textContent = hint;
    const input = $("#pinInput");
    input.value = "";
    modal.hidden = false;
    setTimeout(() => input.focus(), 30);

    const ok = $("#pinOkBtn"), cancel = $("#pinCancelBtn");
    const done = (val) => {
      ok.removeEventListener("click", onOk);
      cancel.removeEventListener("click", onCancel);
      input.removeEventListener("keydown", onKey);
      modal.hidden = true;
      resolve(val);
    };
    const onOk = () => done(input.value);
    const onCancel = () => done(null);
    const onKey = (e) => {
      if (e.key === "Enter") onOk();
      if (e.key === "Escape") onCancel();
    };
    ok.addEventListener("click", onOk);
    cancel.addEventListener("click", onCancel);
    input.addEventListener("keydown", onKey);
  });
}

/* ================= PIN handling for remote ================= */

function cachedPin(peer) {
  if (!peer) return "";
  try {
    const cache = JSON.parse(localStorage.getItem("bz_pins") || "{}");
    return cache[peer.instanceId || peer.host] || "";
  } catch { return ""; }
}

function storePin(peer, pin) {
  if (!peer) return;
  try {
    const cache = JSON.parse(localStorage.getItem("bz_pins") || "{}");
    cache[peer.instanceId || peer.host] = pin;
    localStorage.setItem("bz_pins", JSON.stringify(cache));
  } catch { }
}

async function withRemotePin(fn) {
  // Runs fn, prompting for PIN on 401 and retrying once.
  try {
    return await fn();
  } catch (err) {
    if (err.code === "pin_required" && state.peer) {
      const pin = await askPin(state.peer.machineName || state.peer.host,
        `The PC "${state.peer.machineName || state.peer.host}" requires a PIN.`);
      if (pin == null) throw new Error("PIN cancelled.");
      state.pin = pin;
      try {
        const result = await fn();
        storePin(state.peer, pin);
        return result;
      } catch (err2) {
        if (err2.code === "pin_required") { state.pin = ""; throw new Error("Incorrect PIN."); }
        throw err2;
      }
    }
    throw err;
  }
}

/* ================= Local pane ================= */

async function loadLocalDrives() {
  try {
    const drives = await apiJson("/api/fs/drives");
    state.panes.local.drives = drives;
    renderDrives("local");
    if (!state.panes.local.path) {
      const first = drives.find(d => d.name.toUpperCase() === "C:\\") || drives[0];
      if (first) navigate("local", first.name);
    }
  } catch (err) {
    toast("Could not load drives: " + err.message, true);
  }
}

async function loadLocalList(path) {
  const pane = state.panes.local;
  pane.loading = true;
  try {
    const data = await apiJson(`/api/fs/list?path=${encodeURIComponent(path)}`);
    pane.path = data.path;
    pane.entries = data.entries;
    pane.selection.clear();
    pane.lastClickedIndex = -1;
    renderPane("local");
  } catch (err) {
    toast(err.message, true);
  }
  finally { pane.loading = false; }
}

/* ================= Remote pane ================= */

async function loadRemoteDrives() {
  if (!state.peer) return;
  try {
    const drives = await withRemotePin(() => apiJson(remoteUrl("/api/fs/drives"), {}, true));
    state.panes.remote.drives = drives;
    renderDrives("remote");
    const first = drives.find(d => d.name.toUpperCase() === "C:\\") || drives[0];
    if (first) navigate("remote", first.name);
    else { state.panes.remote.path = ""; renderPane("remote"); }
  } catch (err) {
    if (err.code !== "pin_required") {
      toast("Remote drives: " + err.message, true);
    }
  }
}

async function loadRemoteList(path) {
  if (!state.peer) return;
  const pane = state.panes.remote;
  pane.loading = true;
  try {
    const data = await withRemotePin(() => apiJson(remoteUrl(`/api/fs/list?path=${encodeURIComponent(path)}`), {}, true));
    pane.path = data.path;
    pane.entries = data.entries;
    pane.selection.clear();
    pane.lastClickedIndex = -1;
    renderPane("remote");
  } catch (err) {
    if (err.code !== "pin_required") toast(err.message, true);
  }
  finally { pane.loading = false; }
}

function navigate(side, path) {
  if (side === "local") loadLocalList(path);
  else loadRemoteList(path);
}

/* ================= Rendering ================= */

function renderDrives(side) {
  const pane = state.panes[side];
  const container = $(side === "local" ? "#localDrives" : "#remoteDrives");
  container.innerHTML = "";
  for (const drive of pane.drives) {
    const pill = document.createElement("div");
    pill.className = "drive-pill" + (pane.path && pane.path.toUpperCase().startsWith(drive.name.toUpperCase()) ? " active" : "");
    const freePct = drive.totalBytes > 0 ? (drive.freeBytes / drive.totalBytes) * 100 : 0;
    const usedPct = 100 - freePct;
    const fillClass = freePct < 5 ? "critical" : freePct < 15 ? "low" : "";
    pill.innerHTML = `
      <span class="drive-name" title="${escapeHtml(drive.label)}">${escapeHtml(drive.name)}</span>
      <div class="free-bar"><div class="free-bar-fill ${fillClass}" style="width:${usedPct.toFixed(1)}%"></div></div>
      <span class="drive-space">${formatBytes(drive.freeBytes)} free</span>`;
    pill.addEventListener("click", () => navigate(side, drive.name));
    container.appendChild(pill);
  }
}

function renderBreadcrumb(side) {
  const pane = state.panes[side];
  const container = $(side === "local" ? "#localBreadcrumb" : "#remoteBreadcrumb");
  container.innerHTML = "";
  if (!pane.path) return;

  const parts = pane.path.split(/[\\/]/).filter(Boolean);
  // parts[0] is "C:" for C:\foo
  let acc = "";
  const rootLabel = parts[0] ? parts[0] + "\\" : "/";
  acc = rootLabel;

  const rootCrumb = document.createElement("span");
  rootCrumb.className = "crumb";
  rootCrumb.textContent = rootLabel;
  rootCrumb.addEventListener("click", () => navigate(side, rootLabel));
  container.appendChild(rootCrumb);

  for (let i = 1; i < parts.length; i++) {
    const sep = document.createElement("span");
    sep.className = "crumb-sep";
    sep.textContent = "›";
    container.appendChild(sep);

    acc += parts[i] + "\\";
    const isLast = i === parts.length - 1;
    const crumb = document.createElement("span");
    crumb.className = isLast ? "crumb-current" : "crumb";
    crumb.textContent = parts[i];
    if (!isLast) crumb.addEventListener("click", () => navigate(side, acc.slice(0, -1)));
    container.appendChild(crumb);
  }
}

function renderBookmarks(side) {
  if (side !== "local") return;
  const container = $("#localBookmarks");
  const bookmarks = [
    { label: "🖥 Desktop", path: joinPath(userProfile(), "Desktop") },
    { label: "⬇ Downloads", path: joinPath(userProfile(), "Downloads") },
    { label: "📄 Documents", path: joinPath(userProfile(), "Documents") },
    { label: "💻 Projects", path: joinPath(userProfile(), "Projects") }
  ];
  container.innerHTML = "";
  for (const bm of bookmarks) {
    const el = document.createElement("span");
    el.className = "bookmark";
    el.textContent = bm.label;
    el.addEventListener("click", () => navigate("local", bm.path));
    container.appendChild(el);
  }
}

function userProfile() {
  // The server can tell us via info; fallback to a generic path.
  return state.info?.userProfile || "C:\\";
}

function joinPath(base, name) {
  if (!base) return name;
  return base.replace(/[\\/]+$/, "") + "\\" + name;
}

function getFilteredEntries(side) {
  const pane = state.panes[side];
  let entries = pane.entries;
  if (pane.filter) {
    const f = pane.filter.toLowerCase();
    entries = entries.filter(e => e.name.toLowerCase().includes(f));
  }
  const sorted = [...entries].sort((a, b) => {
    let cmp = 0;
    if (pane.sortKey === "name") cmp = a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: "base" });
    else if (pane.sortKey === "size") cmp = (a.isDir ? -1 : a.size) - (b.isDir ? -1 : b.size);
    else if (pane.sortKey === "modified") cmp = (a.modifiedUtc || "").localeCompare(b.modifiedUtc || "");
    // Folders always first
    if (a.isDir !== b.isDir) return a.isDir ? -1 : 1;
    return cmp * pane.sortDir;
  });
  return sorted;
}

function renderPane(side) {
  const pane = state.panes[side];
  const paneEl = $(side === "local" ? "#localPane" : "#remotePane");
  const tbody = $("[data-role='filelist']", paneEl);
  const emptyEl = $("[data-role='empty']", paneEl);
  const statusEl = $("[data-role='status']", paneEl);

  renderBreadcrumb(side);

  const entries = getFilteredEntries(side);
  tbody.innerHTML = "";

  if (entries.length === 0 && !pane.loading) {
    emptyEl.hidden = false;
    if (side === "remote" && !state.peer) {
      $(".empty-text", emptyEl).innerHTML = "Waiting for peers on your LAN…<br><small>Run BartZilla on another PC, or enter an IP above.</small>";
    } else if (pane.filter) {
      $(".empty-text", emptyEl).textContent = "No matches.";
    } else {
      $(".empty-text", emptyEl).textContent = "Empty folder";
    }
  } else {
    emptyEl.hidden = true;
  }

  for (let i = 0; i < entries.length; i++) {
    const entry = entries[i];
    const tr = document.createElement("tr");
    tr.dataset.index = i;
    tr.dataset.path = entry.fullPath;
    tr.draggable = true;
    if (pane.selection.has(entry.fullPath)) tr.classList.add("selected");
    if (state.clipboard && state.clipboard.mode === "cut" &&
        state.clipboard.entries.some(e => e.fullPath === entry.fullPath)) {
      tr.classList.add("cut");
    }

    tr.innerHTML = `
      <td class="col-check"><input type="checkbox" ${pane.selection.has(entry.fullPath) ? "checked" : ""}></td>
      <td class="td-name"><span class="file-icon">${fileIcon(entry)}</span><span class="${entry.isDir ? "file-name-dir" : ""}">${escapeHtml(entry.name)}</span></td>
      <td class="td-size">${entry.isDir ? "" : formatBytes(entry.size)}</td>
      <td class="td-modified">${formatDate(entry.modifiedUtc)}</td>`;

    // Selection
    tr.addEventListener("click", (e) => {
      if (e.target.type === "checkbox") {
        toggleSelection(side, entry, i);
        return;
      }
      if (e.ctrlKey || e.metaKey) toggleSelection(side, entry, i);
      else if (e.shiftKey && pane.lastClickedIndex >= 0) selectRange(side, i);
      else {
        pane.selection.clear();
        pane.selection.add(entry.fullPath);
        pane.lastClickedIndex = i;
        renderPane(side);
      }
    });

    // Double click: open dir or download
    tr.addEventListener("dblclick", () => {
      if (entry.isDir) navigate(side, entry.fullPath);
      else downloadEntry(side, entry);
    });

    // Context menu
    tr.addEventListener("contextmenu", (e) => {
      e.preventDefault();
      if (!pane.selection.has(entry.fullPath)) {
        pane.selection.clear();
        pane.selection.add(entry.fullPath);
        pane.lastClickedIndex = i;
        renderPane(side);
      }
      showContextMenu(e.clientX, e.clientY, side, entry);
    });

    // Drag source
    tr.addEventListener("dragstart", (e) => {
      const paths = pane.selection.has(entry.fullPath)
        ? [...pane.selection]
        : [entry.fullPath];
      state.dragPayload = {
        side,
        entries: pane.entries.filter(en => paths.includes(en.fullPath))
      };
      e.dataTransfer.effectAllowed = "copyMove";
      e.dataTransfer.setData("text/plain", paths.join("\n"));
    });

    tbody.appendChild(tr);
  }

  // Drop targets on rows (folders) and wrap (background)
  const wrap = $(".file-list-wrap", paneEl);
  wrap.ondragover = (e) => { e.preventDefault(); e.dataTransfer.dropEffect = "copy"; };
  wrap.ondrop = (e) => {
    e.preventDefault();
    handleDrop(side, pane.path, e);
  };
  $$("tr", tbody).forEach(tr => {
    tr.ondragover = (e) => {
      const idx = +tr.dataset.index;
      if (entries[idx]?.isDir) { e.preventDefault(); tr.classList.add("drag-over"); }
    };
    tr.ondragleave = () => tr.classList.remove("drag-over");
    tr.ondrop = (e) => {
      const idx = +tr.dataset.index;
      if (entries[idx]?.isDir) {
        e.preventDefault();
        e.stopPropagation();
        tr.classList.remove("drag-over");
        handleDrop(side, entries[idx].fullPath, e);
      }
    };
  });

  statusEl.textContent = pane.path
    ? `${entries.length} item${entries.length === 1 ? "" : "s"}${pane.selection.size ? ` · ${pane.selection.size} selected` : ""}`
    : "";
}

function toggleSelection(side, entry, index) {
  const pane = state.panes[side];
  if (pane.selection.has(entry.fullPath)) pane.selection.delete(entry.fullPath);
  else pane.selection.add(entry.fullPath);
  pane.lastClickedIndex = index;
  renderPane(side);
}

function selectRange(side, toIndex) {
  const pane = state.panes[side];
  const entries = getFilteredEntries(side);
  const from = Math.min(pane.lastClickedIndex, toIndex);
  const to = Math.max(pane.lastClickedIndex, toIndex);
  for (let i = from; i <= to; i++) {
    if (entries[i]) pane.selection.add(entries[i].fullPath);
  }
  renderPane(side);
}

/* ================= Drag & drop between panes ================= */

async function handleDrop(targetSide, targetPath, e) {
  const payload = state.dragPayload;
  state.dragPayload = null;
  if (!payload) return;
  if (payload.side === targetSide) return; // same-pane move not supported via DnD

  const targetPane = state.panes[targetSide];
  const items = payload.entries.map(en => ({
    sourcePath: en.fullPath,
    destPath: joinPath(targetPath, en.name),
    isFolder: en.isDir
  }));

  if (payload.side === "local") {
    // local -> remote: upload
    await enqueueTransfers("upload", items);
  } else {
    // remote -> local: download
    await enqueueTransfers("download", items);
  }
  // Refresh both panes after a moment
  setTimeout(() => {
    navigate("local", state.panes.local.path);
    if (state.peer) navigate("remote", state.panes.remote.path);
  }, 800);
}

async function enqueueTransfers(direction, items) {
  if (!state.peer) { toast("Connect to a remote PC first.", true); return; }
  if (items.length === 0) return;

  // Expand folders via walk
  const expanded = [];
  for (const item of items) {
    if (!item.isFolder) { expanded.push(item); continue; }
    try {
      let files;
      if (direction === "upload") {
        // walk local folder
        const data = await apiJson(`/api/fs/walk?path=${encodeURIComponent(item.sourcePath)}`);
        files = data.files.map(f => ({
          sourcePath: joinPath(item.sourcePath, f.relativePath),
          destPath: joinPath(item.destPath, f.relativePath),
          isFolder: false
        }));
      } else {
        // walk remote folder
        const data = await withRemotePin(() => apiJson(remoteUrl(`/api/fs/walk?path=${encodeURIComponent(item.sourcePath)}`), {}, true));
        files = data.files.map(f => ({
          sourcePath: joinPath(item.sourcePath, f.relativePath),
          destPath: joinPath(item.destPath, f.relativePath),
          isFolder: false
        }));
      }
      if (files.length === 0) toast(`Folder "${item.sourcePath}" is empty.`, true);
      expanded.push(...files);
    } catch (err) {
      toast(`Could not read folder: ${err.message}`, true);
    }
  }

  if (expanded.length === 0) return;

  try {
    await apiJson("/api/transfers/enqueue", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        direction,
        host: state.peer.host,
        port: state.peer.port,
        pin: state.pin,
        items: expanded
      })
    });
    toast(`Queued ${expanded.length} file${expanded.length === 1 ? "" : "s"}.`);
    refreshTransfers();
  } catch (err) {
    toast("Queue failed: " + err.message, true);
  }
}

/* ================= Transfers: download single entry ================= */

async function downloadEntry(side, entry) {
  if (side === "local") {
    // Local file: just open it via the OS
    window.open(`/api/fs/download?path=${encodeURIComponent(entry.fullPath)}`, "_blank");
    return;
  }
  // Remote file: queue a download to the user's Downloads folder
  if (!state.peer) return;
  const destDir = state.info?.userProfile ? joinPath(state.info.userProfile, "Downloads") : "C:\\Downloads";
  await enqueueTransfers("download", [{
    sourcePath: entry.fullPath,
    destPath: joinPath(destDir, entry.name),
    isFolder: false
  }]);
}

/* ================= Context menu ================= */

function showContextMenu(x, y, side, entry) {
  const menu = $("#contextMenu");
  menu.innerHTML = "";
  menu.hidden = false;

  const addItem = (label, fn, danger = false) => {
    const el = document.createElement("div");
    el.className = "context-menu-item" + (danger ? " danger" : "");
    el.textContent = label;
    el.addEventListener("click", () => { hideContextMenu(); fn(); });
    menu.appendChild(el);
  };
  const addSep = () => {
    const el = document.createElement("div");
    el.className = "context-menu-sep";
    menu.appendChild(el);
  };

  if (entry) {
    if (entry.isDir) {
      addItem("📂 Open", () => navigate(side, entry.fullPath));
    } else {
      addItem("⬇️ Download", () => downloadEntry(side, entry));
    }
    addSep();
    addItem("✏️ Rename", () => renameEntry(side, entry));
    addItem("📋 Copy path", () => {
      navigator.clipboard.writeText(entry.fullPath).then(() => toast("Path copied."));
    });
    addSep();
    addItem("🗑️ Delete", () => deleteEntry(side, entry), true);
  }

  // Position
  const mw = menu.offsetWidth, mh = menu.offsetHeight;
  menu.style.left = Math.min(x, window.innerWidth - mw - 8) + "px";
  menu.style.top = Math.min(y, window.innerHeight - mh - 8) + "px";
}

function downloadUrlFor(side, entry) {
  if (side === "local") return `/api/fs/download?path=${encodeURIComponent(entry.fullPath)}`;
  return remoteUrl(`/api/fs/download?path=${encodeURIComponent(entry.fullPath)}`);
}

function hideContextMenu() { $("#contextMenu").hidden = true; }

document.addEventListener("click", hideContextMenu);
document.addEventListener("scroll", hideContextMenu, true);

/* ================= Pane toolbar actions ================= */

async function paneAction(side, action) {
  const pane = state.panes[side];
  if (action === "refresh") {
    if (side === "local") { loadLocalDrives(); if (pane.path) loadLocalList(pane.path); }
    else { loadRemoteDrives(); }
    return;
  }
  if (!pane.path) return;

  if (action === "mkdir") {
    const name = await promptDialog("New Folder", "New Folder");
    if (!name) return;
    const path = joinPath(pane.path, name);
    try {
      if (side === "local") await apiJson("/api/fs/mkdir", postJson({ path }));
      else await withRemotePin(() => apiJson(remoteUrl("/api/fs/mkdir"), postJson({ path }), true));
      toast("Folder created.");
      navigate(side, pane.path);
    } catch (err) { toast(err.message, true); }
    return;
  }

  if (action === "rename") {
    if (pane.selection.size !== 1) { toast("Select exactly one item to rename.", true); return; }
    const path = [...pane.selection][0];
    const entry = pane.entries.find(e => e.fullPath === path);
    if (entry) await renameEntry(side, entry);
    return;
  }

  if (action === "delete") {
    if (pane.selection.size === 0) { toast("Select items to delete.", true); return; }
    const paths = [...pane.selection];
    const names = paths.map(p => p.split("\\").pop()).join(", ");
    const ok = await confirmDialog("Delete items",
      `Delete ${paths.length} item${paths.length === 1 ? "" : "s"}?\n\n${names}\n\nThis cannot be undone.`);
    if (!ok) return;
    let failed = 0;
    for (const p of paths) {
      try {
        if (side === "local") await apiJson(`/api/fs/delete?path=${encodeURIComponent(p)}`, { method: "DELETE" });
        else await withRemotePin(() => apiJson(remoteUrl(`/api/fs/delete?path=${encodeURIComponent(p)}`), { method: "DELETE" }, true));
      } catch { failed++; }
    }
    toast(failed ? `Deleted with ${failed} error(s).` : "Deleted.");
    navigate(side, pane.path);
    return;
  }

  if (action === "transfer") {
    await transferSelection(side);
    return;
  }
}

function postJson(body) {
  return { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) };
}

async function renameEntry(side, entry) {
  const pane = state.panes[side];
  const newName = await promptDialog(`Rename "${entry.name}"`, entry.name);
  if (!newName || newName === entry.name) return;
  const newPath = joinPath(Path_dirname(entry.fullPath), newName);
  try {
    if (side === "local") {
      await apiJson("/api/fs/rename", postJson({ oldPath: entry.fullPath, newPath }));
    } else {
      await withRemotePin(() => apiJson(remoteUrl("/api/fs/rename"), postJson({ oldPath: entry.fullPath, newPath }), true));
    }
    toast("Renamed.");
    navigate(side, pane.path);
  } catch (err) { toast(err.message, true); }
}

function Path_dirname(fullPath) {
  const idx = Math.max(fullPath.lastIndexOf("\\"), fullPath.lastIndexOf("/"));
  return idx > 0 ? fullPath.slice(0, idx) : fullPath;
}

async function deleteEntry(side, entry) {
  const pane = state.panes[side];
  const ok = await confirmDialog("Delete", `Delete "${entry.name}"?${entry.isDir ? "\nAll contents will be removed." : ""}\n\nThis cannot be undone.`);
  if (!ok) return;
  try {
    if (side === "local") await apiJson(`/api/fs/delete?path=${encodeURIComponent(entry.fullPath)}`, { method: "DELETE" });
    else await withRemotePin(() => apiJson(remoteUrl(`/api/fs/delete?path=${encodeURIComponent(entry.fullPath)}`), { method: "DELETE" }, true));
    toast("Deleted.");
    navigate(side, pane.path);
  } catch (err) { toast(err.message, true); }
}

async function transferSelection(side) {
  const pane = state.panes[side];
  if (pane.selection.size === 0) { toast("Select files or folders first.", true); return; }
  if (!state.peer) { toast("Connect to a remote PC first.", true); return; }

  const direction = side === "local" ? "upload" : "download";
  const targetPath = side === "local" ? state.panes.remote.path : state.panes.local.path;
  if (!targetPath) { toast("Target folder is not available.", true); return; }

  const items = pane.entries
    .filter(e => pane.selection.has(e.fullPath))
    .map(e => ({
      sourcePath: e.fullPath,
      destPath: joinPath(targetPath, e.name),
      isFolder: e.isDir
    }));

  await enqueueTransfers(direction, items);
}

/* ================= Peer discovery ================= */

async function refreshPeers() {
  try {
    const peers = await apiJson("/api/peers");
    state.peers = peers;
    renderPeerSelect();
  } catch { }
}

function renderPeerSelect() {
  const select = $("#peerSelect");
  const current = select.value;
  select.innerHTML = "";

  const placeholder = document.createElement("option");
  placeholder.value = "";
  placeholder.textContent = state.peers.length ? "Select a peer…" : "Waiting for peers…";
  select.appendChild(placeholder);

  for (const peer of state.peers) {
    const opt = document.createElement("option");
    opt.value = peer.instanceId;
    opt.textContent = `${peer.machineName} (${peer.host})${peer.requiresPin ? " 🔒" : ""}`;
    select.appendChild(opt);
  }

  if (current && state.peers.some(p => p.instanceId === current)) select.value = current;
}

async function connectToPeer(instanceId) {
  const peer = state.peers.find(p => p.instanceId === instanceId);
  if (!peer) return;
  state.peer = peer;
  state.pin = cachedPin(peer);
  state.panes.remote = makePaneState();
  $("#remotePaneTitle").textContent = peer.machineName || peer.host;
  renderPane("remote");
  await loadRemoteDrives();
}

async function manualConnect() {
  const input = $("#manualIpInput");
  let host = input.value.trim();
  if (!host) return;
  host = host.replace(/^https?:\/\//, "").split("/")[0].split(":")[0];
  const port = 8765;

  try {
    // Probe the peer's /api/info to validate & learn if PIN is required.
    const res = await fetch(`http://${host}:${port}/api/info`, { signal: AbortSignal.timeout(4000) });
    const info = await res.json();
    const peer = {
      host, port,
      machineName: info.machineName || host,
      requiresPin: info.requiresPin,
      instanceId: "manual-" + host
    };
    // Register as manual peer so it shows in the dropdown.
    await apiJson("/api/peers/manual", postJson({ host, port, name: peer.machineName }));
    await refreshPeers();
    state.peer = peer;
    state.pin = cachedPin(peer);
    $("#peerSelect").value = peer.instanceId;
    $("#remotePaneTitle").textContent = peer.machineName;
    state.panes.remote = makePaneState();
    await loadRemoteDrives();
    toast(`Connected to ${peer.machineName}.`);
  } catch (err) {
    toast(`Could not reach ${host}: ${err.message}`, true);
  }
}

/* ================= Transfer queue UI ================= */

async function refreshTransfers() {
  try {
    const data = await apiJson("/api/transfers");
    state.transfers = data.transfers;
    state.overall = data.overall;
    renderTransfers();
  } catch { }
}

function connectSSE() {
  if (state.es) { state.es.close(); }
  try {
    state.es = new EventSource("/api/transfers/events");
    state.es.onmessage = (e) => {
      try {
        const data = JSON.parse(e.data);
        state.transfers = data.transfers || [];
        state.overall = data.overall || state.overall;
        renderTransfers();
      } catch { }
    };
    state.es.onerror = () => {
      // Fall back to polling if SSE drops.
      state.es.close();
      state.es = null;
      setInterval(refreshTransfers, 1500);
    };
  } catch {
    setInterval(refreshTransfers, 1500);
  }
}

function renderTransfers() {
  const list = $("#transferList");
  const all = state.transfers;

  const active = all.filter(t => ["queued", "active"].includes(t.status));
  const completed = all.filter(t => ["completed", "skipped"].includes(t.status));
  const failed = all.filter(t => ["failed", "cancelled"].includes(t.status));

  $("#badgeActive").textContent = active.length;
  $("#badgeCompleted").textContent = completed.length;
  $("#badgeFailed").textContent = failed.length;

  // Overall stats
  $("#overallSpeed").textContent = formatSpeed(state.overall.speedBytesPerSec);
  $("#overallEta").textContent = state.overall.etaSeconds > 0 ? "ETA " + formatEta(state.overall.etaSeconds) : "—";
  const pct = state.overall.totalBytes > 0
    ? (state.overall.transferredBytes / state.overall.totalBytes) * 100 : 0;
  $("#overallBarFill").style.width = pct.toFixed(1) + "%";

  let items;
  if (state.activeTab === "active") items = active;
  else if (state.activeTab === "completed") items = completed;
  else items = failed;

  list.innerHTML = "";
  if (items.length === 0) {
    const empty = document.createElement("div");
    empty.className = "transfer-empty";
    empty.textContent = state.activeTab === "active" ? "No active transfers." :
      state.activeTab === "completed" ? "No completed transfers yet." : "No failed transfers. 🎉";
    list.appendChild(empty);
    return;
  }

  for (const t of items) {
    const el = document.createElement("div");
    el.className = `transfer-item ${t.status}`;
    const p = t.totalBytes > 0 ? Math.min(100, (t.transferredBytes / t.totalBytes) * 100) : (t.status === "completed" ? 100 : 0);

    const statusIcon = {
      queued: "⏳", active: "🔄", completed: "✅", skipped: "⏭️", failed: "❌", cancelled: "🚫"
    }[t.status] || "•";

    const dirLabel = t.direction === "upload" ? "⬆" : "⬇";
    const meta = [];
    if (t.status === "active") {
      meta.push(formatSpeed(t.speedBytesPerSec));
      if (t.etaSeconds > 0) meta.push("ETA " + formatEta(t.etaSeconds));
    }
    meta.push(`${formatBytes(t.transferredBytes)} / ${formatBytes(t.totalBytes)}`);
    if (t.error) meta.push(t.error);

    el.innerHTML = `
      <span class="transfer-status-icon" title="${t.status}">${statusIcon}</span>
      <div class="transfer-info">
        <div class="transfer-name" title="${escapeHtml(t.sourcePath)} → ${escapeHtml(t.destPath)}">${dirLabel} ${escapeHtml(t.fileName)}</div>
        <div class="transfer-meta">${meta.map(escapeHtml).join(" · ")}</div>
      </div>
      <div class="transfer-progress"><div class="transfer-progress-fill" style="width:${p.toFixed(1)}%"></div></div>
      <div class="transfer-actions"></div>`;

    const actions = $(".transfer-actions", el);
    if (["queued", "active"].includes(t.status)) {
      const cancelBtn = document.createElement("button");
      cancelBtn.className = "btn btn-small";
      cancelBtn.textContent = "Cancel";
      cancelBtn.addEventListener("click", () => transferAction("cancel", t.id));
      actions.appendChild(cancelBtn);
    }
    if (["failed", "cancelled"].includes(t.status)) {
      const retryBtn = document.createElement("button");
      retryBtn.className = "btn btn-small";
      retryBtn.textContent = "Retry";
      retryBtn.addEventListener("click", () => transferAction("retry", t.id));
      actions.appendChild(retryBtn);
    }

    list.appendChild(el);
  }
}

async function transferAction(action, id) {
  try {
    await apiJson(`/api/transfers/${action}`, postJson({ id }));
    refreshTransfers();
  } catch (err) { toast(err.message, true); }
}

/* ================= Settings ================= */

async function openSettings() {
  try {
    const s = await apiJson("/api/settings");
    $("#setPort").value = s.port;
    $("#setPin").value = s.pin;
    $("#setConflict").value = s.conflictPolicy;
    $("#setMinimizeTray").checked = s.minimizeToTray;
    $("#setStartMinimized").checked = s.startMinimized;
    openModal("settingsModal");
  } catch (err) { toast(err.message, true); }
}

async function saveSettings() {
  try {
    await apiJson("/api/settings", postJson({
      port: parseInt($("#setPort").value, 10) || 8765,
      pin: $("#setPin").value,
      conflictPolicy: $("#setConflict").value,
      minimizeToTray: $("#setMinimizeTray").checked,
      startMinimized: $("#setStartMinimized").checked
    }));
    toast("Settings saved." + ($("#setPort").value != state.info?.port ? " Restart to apply port change." : ""));
    closeModal("settingsModal");
  } catch (err) { toast(err.message, true); }
}

// Exposed for the WinForms tray "Settings" menu item.
window.BartZillaOpenSettings = openSettings;

/* ================= Phone QR modal ================= */

const phoneState = { ips: [], selectedIp: "", pin: "" };

async function openPhoneModal() {
  openModal("phoneModal");

  // Load LAN IPs (server sorts real home LAN ranges first) and the home PIN
  // (loopback-only /api/settings — the Phone modal only exists in the desktop UI).
  try {
    const [ips, settings] = await Promise.all([apiJson("/api/lanips"), apiJson("/api/settings")]);
    phoneState.ips = ips;
    phoneState.pin = settings.pin || "";
  } catch {
    phoneState.ips = [];
  }
  if (!phoneState.ips.length) phoneState.ips = [location.hostname];

  const sel = $("#phoneIpSelect");
  sel.innerHTML = "";
  for (const ip of phoneState.ips) {
    const opt = document.createElement("option");
    opt.value = ip;
    opt.textContent = ip;
    sel.appendChild(opt);
  }
  sel.value = phoneState.selectedIp && phoneState.ips.includes(phoneState.selectedIp)
    ? phoneState.selectedIp : phoneState.ips[0];
  $("#phoneIpRow").hidden = phoneState.ips.length < 2;

  // Default target folder: the Left Pane's current folder.
  const folderInput = $("#phoneFolderInput");
  if (!folderInput.value) folderInput.value = state.panes.local.path || "";

  refreshPhoneQr();
}

function buildPhoneUrl() {
  const ip = $("#phoneIpSelect").value || phoneState.ips[0] || location.hostname;
  const port = state.info?.port || location.port || 80;
  let url = `http://${ip}:${port}/`;

  const folder = $("#phoneFolderInput").value.trim();
  if ($("#phonePinToggle").checked) {
    const pin = phoneState.pin;
    const parts = [];
    if (pin) parts.push(`pin=${encodeURIComponent(pin)}`);
    if (folder) parts.push(`path=${encodeURIComponent(folder)}`);
    if (parts.length) url += "#" + parts.join("&");
  }
  return url;
}

function refreshPhoneQr() {
  const url = buildPhoneUrl();
  $("#phoneUrlText").textContent = url;
  $("#phoneQr").innerHTML =
    `<img src="/api/qr?text=${encodeURIComponent(url)}" alt="QR code" width="232" height="232">`;
}

async function copyPhoneUrl() {
  const url = $("#phoneUrlText").textContent;
  try {
    await navigator.clipboard.writeText(url);
    toast("URL copied to clipboard.");
  } catch {
    // Fallback for non-secure contexts (http:// on LAN IPs).
    const ta = document.createElement("textarea");
    ta.value = url;
    document.body.appendChild(ta);
    ta.select();
    try { document.execCommand("copy"); toast("URL copied to clipboard."); }
    catch { toast("Copy failed — select the URL manually.", true); }
    ta.remove();
  }
}

/* ================= Mobile fallback ================= */

function initMobile() {
  $("#splitView").hidden = true;
  $("#transferPanel").hidden = true;
  $("#topbar").hidden = true;
  $("#mobileView").hidden = false;
  $("#mobileHost").textContent = state.info?.machineName || location.hostname;

  // ---- QR-link hash: #pin=<PIN>&path=<encodedFolder> ----
  // The PIN lives in the fragment so it never reaches server query strings.
  // Save it to localStorage, then scrub the hash from the address bar.
  let hashPin = "", hashPath = "";
  if (location.hash.length > 1) {
    const params = new URLSearchParams(location.hash.slice(1));
    hashPin = params.get("pin") || "";
    hashPath = params.get("path") || "";
    if (hashPin || hashPath) {
      try { history.replaceState(null, "", location.pathname + location.search); } catch { }
    }
  }
  if (hashPin) {
    try { localStorage.setItem("bz_mobile_pin", hashPin); } catch { }
  }

  // Quick folder pills (upload target + browse shortcut).
  $$("#mobileQuickPills .pill-chip").forEach(chip => {
    chip.addEventListener("click", () => {
      const target = joinPath(userProfile(), chip.dataset.folder);
      if (state.mobile.unlocked) mobileNavigate(target);
      else { state.mobile.pendingPath = target; }
    });
  });

  if (state.info?.requiresPin) {
    const savedPin = hashPin || (() => { try { return localStorage.getItem("bz_mobile_pin") || ""; } catch { return ""; } })();
    if (savedPin) {
      // Auto-unlock with the PIN from the QR link (or a previous visit).
      state.pin = savedPin;
      mobileAutoUnlock(hashPath);
    } else {
      $("#mobilePinBox").hidden = false;
      $("#mobilePinBtn").addEventListener("click", mobileUnlock);
      $("#mobilePinInput").addEventListener("keydown", e => { if (e.key === "Enter") mobileUnlock(); });
    }
  } else {
    state.mobile.unlocked = true;
    mobileNavigate(hashPath || "");
  }

  // Upload zone
  const zone = $("#mobileUploadZone");
  const fileInput = $("#mobileFileInput");
  $("#mobilePickBtn").addEventListener("click", () => fileInput.click());
  fileInput.addEventListener("change", () => {
    if (fileInput.files.length) mobileUpload([...fileInput.files]);
    fileInput.value = "";
  });
  zone.addEventListener("dragover", e => { e.preventDefault(); zone.classList.add("drag-over"); });
  zone.addEventListener("dragleave", () => zone.classList.remove("drag-over"));
  zone.addEventListener("drop", e => {
    e.preventDefault();
    zone.classList.remove("drag-over");
    if (e.dataTransfer.files.length) mobileUpload([...e.dataTransfer.files]);
  });
}

async function mobileAutoUnlock(path) {
  try {
    await mobileLoadList(path || "");
    state.mobile.unlocked = true;
    $("#mobilePinBox").hidden = true;
    if (path) toast(`Unlocked — folder set to ${path}`);
  } catch (err) {
    if (err.code === "pin_required") {
      // Stale/incorrect saved PIN — fall back to manual entry.
      try { localStorage.removeItem("bz_mobile_pin"); } catch { }
      state.pin = "";
      $("#mobilePinBox").hidden = false;
      $("#mobilePinBtn").addEventListener("click", mobileUnlock);
      $("#mobilePinInput").addEventListener("keydown", e => { if (e.key === "Enter") mobileUnlock(); });
    } else {
      toast(err.message, true);
    }
  }
}

async function mobileUnlock() {
  const pin = $("#mobilePinInput").value;
  state.pin = pin;
  try {
    await mobileLoadList(state.mobile.pendingPath || state.mobile.path);
    state.mobile.unlocked = true;
    try { localStorage.setItem("bz_mobile_pin", pin); } catch { }
    $("#mobilePinBox").hidden = true;
  } catch (err) {
    toast(err.code === "pin_required" ? "Incorrect PIN." : err.message, true);
  }
}

async function mobileLoadList(path) {
  const data = await apiJson(`/api/fs/list?path=${encodeURIComponent(path)}`, {}, true);
  state.mobile.path = data.path;
  state.mobile.entries = data.entries;
  renderMobile();
}

function mobileNavigate(path) {
  mobileLoadList(path).catch(err => {
    if (err.code === "pin_required" && state.info?.requiresPin) {
      $("#mobilePinBox").hidden = false;
    } else toast(err.message, true);
  });
}

function renderMobile() {
  const bc = $("#mobileBreadcrumb");
  bc.textContent = state.mobile.path || "/";
  const list = $("#mobileList");
  list.innerHTML = "";

  // Up button
  if (state.mobile.path && state.mobile.path.length > 3) {
    const up = document.createElement("div");
    up.className = "mobile-entry";
    up.innerHTML = `<span class="m-name">⬆ ..</span>`;
    up.style.cursor = "pointer";
    up.addEventListener("click", () => mobileNavigate(Path_dirname(state.mobile.path)));
    list.appendChild(up);
  }

  for (const entry of state.mobile.entries) {
    const el = document.createElement("div");
    el.className = "mobile-entry";
    el.innerHTML = `
      <span class="file-icon">${fileIcon(entry)}</span>
      <span class="m-name ${entry.isDir ? "file-name-dir" : ""}">${escapeHtml(entry.name)}</span>
      <span class="m-size">${entry.isDir ? "" : formatBytes(entry.size)}</span>`;

    if (entry.isDir) {
      el.style.cursor = "pointer";
      el.addEventListener("click", () => mobileNavigate(entry.fullPath));
    } else {
      const dl = document.createElement("button");
      dl.textContent = "⬇";
      dl.title = "Download";
      dl.addEventListener("click", () => {
        window.open(`/api/fs/download?path=${encodeURIComponent(entry.fullPath)}`, "_blank");
      });
      el.appendChild(dl);

      const zip = document.createElement("button");
      zip.textContent = "🗜";
      zip.title = "Download as zip";
      zip.hidden = true;
      el.appendChild(zip);
    }
    list.appendChild(el);
  }

  if (state.mobile.entries.length === 0) {
    list.innerHTML = `<div class="transfer-empty">Empty folder</div>`;
  }
}

function mobileUploadOne(file, dest, barFill, barLabel) {
  // XHR (not fetch) so we get live upload.onprogress events.
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    const url = `/api/fs/upload?path=${encodeURIComponent(dest)}&mtime=${file.lastModified}`;
    xhr.open("PUT", url);
    if (state.pin) xhr.setRequestHeader("X-BartZilla-Pin", state.pin);
    xhr.upload.onprogress = (e) => {
      if (!e.lengthComputable) return;
      const pct = Math.round((e.loaded / e.total) * 100);
      barFill.style.width = pct + "%";
      barLabel.textContent = pct >= 100 ? "Finishing…" : `${pct}%`;
    };
    xhr.onload = () => {
      if (xhr.status >= 200 && xhr.status < 300) {
        barFill.style.width = "100%";
        barLabel.textContent = "✓";
        resolve();
      } else if (xhr.status === 401) {
        const err = new Error("PIN required");
        err.code = "pin_required";
        reject(err);
      } else {
        reject(new Error(`HTTP ${xhr.status}`));
      }
    };
    xhr.onerror = () => reject(new Error("Network error"));
    xhr.send(file);
  });
}

async function mobileUpload(files) {
  const listEl = $("#mobileUploadList");
  const bannerEl = $("#mobileUploadBanner");
  bannerEl.hidden = true;
  listEl.hidden = false;
  listEl.innerHTML = "";

  const targetFolder = state.mobile.path || "";
  let done = 0;
  let failed = 0;

  for (const file of files) {
    const row = document.createElement("div");
    row.className = "mobile-upload-row";
    row.innerHTML = `
      <div class="mobile-upload-row-name">${escapeHtml(file.name)}</div>
      <div class="mobile-progress"><div class="mobile-progress-fill"></div></div>
      <div class="mobile-upload-row-label">0%</div>`;
    listEl.appendChild(row);
    const barFill = $(".mobile-progress-fill", row);
    const barLabel = $(".mobile-upload-row-label", row);

    try {
      await mobileUploadOne(file, joinPath(targetFolder, file.name), barFill, barLabel);
      done++;
      row.classList.add("ok");
    } catch (err) {
      failed++;
      row.classList.add("err");
      barLabel.textContent = err.code === "pin_required" ? "PIN required" : "Failed";
      if (err.code === "pin_required") {
        $("#mobilePinBox").hidden = false;
        toast("PIN required — enter it above, then upload again.", true);
        break;
      }
    }
  }

  if (done > 0) {
    bannerEl.textContent = `✅ Uploaded ${done} file${done === 1 ? "" : "s"} to ${targetFolder || "this PC"}`;
    bannerEl.hidden = false;
    setTimeout(() => { bannerEl.hidden = true; }, 6000);
  }
  if (failed > 0 && done === 0) toast(`${failed} upload${failed === 1 ? "" : "s"} failed.`, true);

  mobileLoadList(state.mobile.path).catch(() => { });
}

/* ================= Splitter ================= */

function initSplitter() {
  const splitter = $("#splitter");
  const splitView = $("#splitView");
  const localPane = $("#localPane");
  const remotePane = $("#remotePane");
  let dragging = false;

  splitter.addEventListener("mousedown", (e) => {
    dragging = true;
    e.preventDefault();
    document.body.style.cursor = "col-resize";
    document.body.style.userSelect = "none";
  });

  document.addEventListener("mousemove", (e) => {
    if (!dragging) return;
    const rect = splitView.getBoundingClientRect();
    let x = e.clientX - rect.left - 10;
    const min = 220;
    x = Math.max(min, Math.min(x, rect.width - min - 8));
    localPane.style.flex = "none";
    remotePane.style.flex = "none";
    localPane.style.width = x + "px";
    remotePane.style.width = (rect.width - x - 8 - 20) + "px";
  });

  document.addEventListener("mouseup", () => {
    if (!dragging) return;
    dragging = false;
    document.body.style.cursor = "";
    document.body.style.userSelect = "";
  });
}

/* ================= Event wiring ================= */

function wireEvents() {
  // Pane toolbar buttons
  for (const side of ["local", "remote"]) {
    const paneEl = $(side === "local" ? "#localPane" : "#remotePane");
    $$(".pane-toolbar .btn", paneEl).forEach(btn => {
      btn.addEventListener("click", () => paneAction(side, btn.dataset.action));
    });
    const transferBtn = $("[data-action='transfer']", paneEl);
    if (transferBtn) {
      transferBtn.addEventListener("click", () => transferSelection(side));
    }
    // Filter
    const filter = $("[data-role='filter']", paneEl);
    filter.addEventListener("input", () => {
      state.panes[side].filter = filter.value;
      renderPane(side);
    });
    // Sortable headers
    $$("th.sortable", paneEl).forEach(th => {
      th.addEventListener("click", () => {
        const pane = state.panes[side];
        const key = th.dataset.sort;
        if (pane.sortKey === key) pane.sortDir *= -1;
        else { pane.sortKey = key; pane.sortDir = 1; }
        renderPane(side);
      });
    });
    // Background context menu (paste / new folder / refresh)
    const wrap = $(".file-list-wrap", paneEl);
    wrap.addEventListener("contextmenu", (e) => {
      if (e.target.closest("tr")) return; // row menu handles itself
      e.preventDefault();
      showBackgroundMenu(e.clientX, e.clientY, side);
    });
  }

  // Peer select
  $("#peerSelect").addEventListener("change", (e) => {
    if (e.target.value) connectToPeer(e.target.value);
  });

  // Manual connect
  $("#manualConnectBtn").addEventListener("click", manualConnect);
  $("#manualIpInput").addEventListener("keydown", e => { if (e.key === "Enter") manualConnect(); });

  // Settings
  $("#settingsBtn").addEventListener("click", openSettings);
  $("#saveSettingsBtn").addEventListener("click", saveSettings);

  // Phone QR modal
  $("#phoneBtn").addEventListener("click", openPhoneModal);
  $("#phoneIpSelect").addEventListener("change", (e) => { phoneState.selectedIp = e.target.value; refreshPhoneQr(); });
  $("#phoneFolderInput").addEventListener("input", refreshPhoneQr);
  $("#phonePinToggle").addEventListener("change", refreshPhoneQr);
  $("#phoneCopyBtn").addEventListener("click", copyPhoneUrl);
  $$("#phoneModal .pill-chip").forEach(chip => {
    chip.addEventListener("click", () => {
      $("#phoneFolderInput").value = joinPath(userProfile(), chip.dataset.folder);
      refreshPhoneQr();
    });
  });
  $$(".modal-close, [data-close]").forEach(btn => {
    btn.addEventListener("click", () => closeModal(btn.dataset.close));
  });

  // Transfer tabs
  $$(".tab").forEach(tab => {
    tab.addEventListener("click", () => {
      state.activeTab = tab.dataset.tab;
      $$(".tab").forEach(t => t.classList.toggle("active", t === tab));
      renderTransfers();
    });
  });

  $("#clearFinishedBtn").addEventListener("click", async () => {
    await apiJson("/api/transfers/clear", { method: "POST" });
    refreshTransfers();
  });

  $("#toggleTransfersBtn").addEventListener("click", () => {
    const panel = $("#transferPanel");
    panel.classList.toggle("collapsed");
    $("#toggleTransfersBtn").textContent = panel.classList.contains("collapsed") ? "▴" : "▾";
  });

  // Global keyboard shortcuts
  document.addEventListener("keydown", (e) => {
    if (e.target.matches("input, select, textarea")) return;
    if (e.key === "F5") { e.preventDefault(); paneAction("local", "refresh"); if (state.peer) paneAction("remote", "refresh"); }
    if (e.key === "Delete") { paneAction("local", "delete"); }
    if (e.ctrlKey && e.key === "c") { /* browser default */ }
  });

  // Close modals on overlay click
  for (const id of ["settingsModal", "promptModal", "confirmModal", "phoneModal"]) {
    $("#" + id).addEventListener("click", (e) => {
      if (e.target.id === id) closeModal(id);
    });
  }
}

function showBackgroundMenu(x, y, side) {
  const menu = $("#contextMenu");
  menu.innerHTML = "";
  menu.hidden = false;

  const addItem = (label, fn, danger = false) => {
    const el = document.createElement("div");
    el.className = "context-menu-item" + (danger ? " danger" : "");
    el.textContent = label;
    el.addEventListener("click", () => { hideContextMenu(); fn(); });
    menu.appendChild(el);
  };

  addItem("🔄 Refresh", () => paneAction(side, "refresh"));
  addItem("📁+ New Folder", () => paneAction(side, "mkdir"));
  if (state.clipboard) {
    addItem(state.clipboard.mode === "cut" ? "📋 Paste (move)" : "📋 Paste (copy)",
      () => pasteClipboard(side));
  }

  const mw = menu.offsetWidth, mh = menu.offsetHeight;
  menu.style.left = Math.min(x, window.innerWidth - mw - 8) + "px";
  menu.style.top = Math.min(y, window.innerHeight - mh - 8) + "px";
}

async function pasteClipboard(side) {
  if (!state.clipboard) return;
  const { mode, side: fromSide, entries } = state.clipboard;
  const targetPath = state.panes[side].path;
  if (!targetPath) return;

  if (fromSide === "local" && side === "remote") {
    await enqueueTransfers("upload", entries.map(e => ({
      sourcePath: e.fullPath, destPath: joinPath(targetPath, e.name), isFolder: e.isDir
    })));
  } else if (fromSide === "remote" && side === "local") {
    await enqueueTransfers("download", entries.map(e => ({
      sourcePath: e.fullPath, destPath: joinPath(targetPath, e.name), isFolder: e.isDir
    })));
  } else {
    toast("Cross-PC paste requires a connected peer.", true);
    return;
  }

  if (mode === "cut") {
    // Delete sources after transfer completes (best effort)
    setTimeout(async () => {
      for (const e of entries) {
        try {
          if (fromSide === "local") await apiJson(`/api/fs/delete?path=${encodeURIComponent(e.fullPath)}`, { method: "DELETE" });
        } catch { }
      }
      state.clipboard = null;
      navigate(fromSide, state.panes[fromSide].path);
    }, 3000);
  }
}

/* ================= Init ================= */

async function init() {
  try {
    state.info = await apiJson("/api/info");
  } catch {
    state.info = { machineName: "Unknown", requiresPin: false };
  }

  if (!state.isLocal) {
    initMobile();
    return;
  }

  // Desktop mode
  $("#localHostText").textContent = `${state.info.machineName} · ${(state.info.localIps || [])[0] || "localhost"}`;

  wireEvents();
  initSplitter();
  renderBookmarks("local");

  await loadLocalDrives();
  await refreshPeers();
  setInterval(refreshPeers, 3000);

  // Auto-connect to first discovered peer
  const autoConnect = setInterval(() => {
    if (!state.peer && state.peers.length > 0) {
      clearInterval(autoConnect);
      const first = state.peers[0];
      $("#peerSelect").value = first.instanceId;
      connectToPeer(first.instanceId);
    }
  }, 1000);

  connectSSE();
  setInterval(refreshTransfers, 2000); // safety net alongside SSE
}

document.addEventListener("DOMContentLoaded", init);
})();