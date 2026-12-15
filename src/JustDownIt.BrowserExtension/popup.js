document.addEventListener("DOMContentLoaded", () => {
  const badge = document.getElementById("connection-badge");
  const extVersionEl = document.getElementById("ext-version");
  const masterToggle = document.getElementById("master-toggle");
  const interceptToggle = document.getElementById("intercept-toggle");
  const overlayToggle = document.getElementById("overlay-toggle");
  const disableScanToggle = document.getElementById("disable-scan-toggle");
  const disableAutoDlToggle = document.getElementById("disable-autodl-toggle");
  const controlsCard = document.getElementById("controls-card");
  const siteRulesBlock = document.getElementById("site-rules-block");
  const currentHostEl = document.getElementById("current-host");

  const diagToggleBtn = document.getElementById("diag-toggle-btn");
  const diagPanel = document.getElementById("diagnostics-panel");
  const diagSummary = document.getElementById("diag-summary");
  const diagBridge = document.getElementById("diag-bridge-status");
  const diagNative = document.getElementById("diag-native-status");
  const diagSteps = document.getElementById("diag-steps");
  const diagRetryBtn = document.getElementById("diag-retry-btn");
  const diagReloadBtn = document.getElementById("diag-reload-btn");
  const extIdEl = document.getElementById("extension-id");
  const copyBtn = document.getElementById("copy-ext-id");

  const updateBanner = document.getElementById("update-banner");
  const reloadUpdateBtn = document.getElementById("reload-update-btn");

  const list = document.getElementById("streams-list");
  const empty = document.getElementById("empty-streams");
  const streamsCount = document.getElementById("streams-count");
  const filterTabBtns = Array.from(document.querySelectorAll(".filter-tab"));

  let activeHost = "";
  let userOpenedDiagnostics = false;
  let uiMutationEpoch = 0;
  let activeMediaFilter = "all";
  let lastRenderState = { streams: [], isScanDisabled: false, isMasterEnabled: true };

  for (const tabBtn of filterTabBtns) {
    tabBtn.addEventListener("click", () => {
      activeMediaFilter = tabBtn.dataset.filter || "all";
      for (const b of filterTabBtns) {
        b.classList.toggle("active", b === tabBtn);
      }
      renderStreams(lastRenderState.streams, lastRenderState.isScanDisabled, lastRenderState.isMasterEnabled);
    });
  }

  const LOCAL_BRIDGE_URL = "http://127.0.0.1:17891/ipc";

  function sendBgMessage(payload, timeoutMs = 3000) {
    return new Promise((resolve) => {
      let settled = false;
      const finish = (val) => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        resolve(val);
      };

      const timer = setTimeout(() => {
        finish({ __error: `Timeout (${timeoutMs}ms)` });
      }, timeoutMs);

      try {
        chrome.runtime.sendMessage(payload, (response) => {
          const lastErr = chrome.runtime.lastError;
          if (lastErr) {
            finish({ __error: lastErr.message || "Service Worker unavailable" });
            return;
          }
          finish(response ?? { __error: "Empty response from background" });
        });
      } catch (err) {
        finish({ __error: String(err) });
      }
    });
  }

  async function probeLocalBridgeDirectly() {
    const started = Date.now();
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 1400);
    try {
      const res = await fetch(LOCAL_BRIDGE_URL, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ type: "ping", requestId: "popup-fallback-" + started }),
        signal: controller.signal
      });
      if (!res.ok) {
        return { ok: false, error: `HTTP ${res.status}`, latencyMs: Date.now() - started };
      }
      const data = await res.json();
      return { ok: data?.type === "pong", data, latencyMs: Date.now() - started };
    } catch (err) {
      return {
        ok: false,
        error: err?.name === "AbortError" ? "Timeout (1.4s)" : (err?.message || "Connection refused"),
        latencyMs: Date.now() - started
      };
    } finally {
      clearTimeout(timer);
    }
  }

  async function loadStoredConfig() {
    try {
      const stored = await chrome.storage.local.get("jdiConfig");
      return stored?.jdiConfig || {};
    } catch {
      return {};
    }
  }

  async function patchStoredConfig(patchFn) {
    try {
      const current = await loadStoredConfig();
      const next = {
        extensionEnabled: true,
        interceptEnabled: true,
        disabledScanDomains: [],
        disabledAutoDownloadDomains: [],
        ...current
      };
      patchFn(next);
      await chrome.storage.local.set({ jdiConfig: next });
    } catch {
      // Ignore storage write errors.
    }
  }

  function normalizeHost(input) {
    if (!input) return "";
    const str = String(input).trim();
    try {
      if (/^https?:\/\//i.test(str)) {
        return new URL(str).hostname.toLowerCase().replace(/^www\./, "");
      }
    } catch {
      // Fallback.
    }
    return str.toLowerCase().replace(/^\*\.|^\.+|\.+$/g, "").replace(/^www\./, "");
  }

  function toggleHostInList(list, host, shouldAdd) {
    const norm = normalizeHost(host);
    const arr = Array.isArray(list) ? list : [];
    if (!norm) return arr;
    const filtered = arr.filter((item) => normalizeHost(item) !== norm);
    if (shouldAdd) filtered.push(norm);
    return filtered;
  }

  function isHostInList(host, list) {
    const norm = normalizeHost(host);
    if (!norm || !Array.isArray(list)) return false;
    return list.some((entry) => {
      const d = normalizeHost(entry);
      return d.length > 0 && (norm === d || norm.endsWith("." + d));
    });
  }

  function formatBytes(bytes) {
    if (typeof bytes !== "number" || bytes <= 0) return "";
    const units = ["B", "KB", "MB", "GB"];
    let val = bytes;
    let idx = 0;
    while (val >= 1024 && idx < units.length - 1) {
      val /= 1024;
      idx++;
    }
    return `${val.toFixed(idx === 0 ? 0 : 1)} ${units[idx]}`;
  }

  function renderDiagnostics(diag) {
    if (!diag) return;

    if (diag.connected) {
      badge.textContent = "Đã kết nối";
      badge.className = "badge online";
    } else {
      badge.textContent = "Chưa kết nối";
      badge.className = "badge offline";
    }

    if (diag.updateAvailableToReload) {
      updateBanner.classList.remove("hidden");
    } else {
      updateBanner.classList.add("hidden");
    }

    // Auto-show self-debug panel whenever Desktop is unreachable (or user toggled it manually)
    if (!diag.connected || userOpenedDiagnostics) {
      diagPanel.classList.remove("hidden");
    } else {
      diagPanel.classList.add("hidden");
    }

    diagSummary.textContent = diag.diagnosisSummary || "";
    diagBridge.textContent = diag.bridge?.detail || "—";
    diagBridge.className = `diag-pill ${diag.bridge?.ok ? "ok" : "fail"}`;

    diagNative.textContent = diag.nativeHost?.detail || "—";
    diagNative.className = `diag-pill ${diag.nativeHost?.ok ? "ok" : "fail"}`;

    diagSteps.innerHTML = "";
    const steps = Array.isArray(diag.steps) ? diag.steps : [];
    diagSteps.style.display = steps.length > 0 ? "block" : "none";
    for (const step of steps) {
      const li = document.createElement("li");
      li.textContent = step;
      diagSteps.appendChild(li);
    }
  }

  function renderStreams(streams, isScanDisabled, isMasterEnabled) {
    lastRenderState = { streams, isScanDisabled, isMasterEnabled };
    const allItems = Array.isArray(streams) ? streams : [];
    const items = activeMediaFilter === "all"
      ? allItems
      : allItems.filter((s) => {
          const isAudio = s.mediaKind === "audio" || s.type === "audio" || (s.mime || "").toLowerCase().startsWith("audio/");
          return activeMediaFilter === "audio" ? isAudio : !isAudio;
        });
    streamsCount.textContent = String(items.length);
    list.innerHTML = "";

    if (!isMasterEnabled) {
      empty.textContent = "Tiện ích đang tắt. Bật công tắc ở góc trên phải để kích hoạt lại.";
      empty.style.display = "block";
      return;
    }

    if (isScanDisabled) {
      empty.textContent = `Đã tắt tự động quét link cho trang ${activeHost}.`;
      empty.style.display = "block";
      return;
    }

    if (items.length === 0) {
      empty.textContent =
        activeMediaFilter === "audio"
          ? "Chưa phát hiện tệp âm thanh (MP3/M4A/FLAC/OGG/HLS Audio) trên tab này. Hãy bấm phát nhạc để bắt luồng."
          : activeMediaFilter === "video"
            ? "Chưa phát hiện video hoặc luồng HLS/DASH/MP4 trên tab này."
            : "Chưa phát hiện video hoặc âm thanh (HLS/DASH/MP4/MP3/FLAC) trên tab này.";
      empty.style.display = "block";
      return;
    }

    empty.style.display = "none";
    for (const s of items) {
      const isAudio = s.mediaKind === "audio" || s.type === "audio" || (s.mime || "").toLowerCase().startsWith("audio/");
      const li = document.createElement("li");
      li.className = "video-card";

      const thumbWrap = document.createElement("div");
      thumbWrap.className = "thumb-wrap";

      if (s.thumbnail) {
        const img = document.createElement("img");
        img.className = "thumb-img";
        img.src = s.thumbnail;
        img.alt = s.title || (isAudio ? "Audio" : "Video");
        img.addEventListener("error", () => {
          img.remove();
          const fb = document.createElement("span");
          fb.className = "thumb-fallback";
          fb.textContent = isAudio ? "🎵" : "🎬";
          thumbWrap.appendChild(fb);
        });
        thumbWrap.appendChild(img);
      } else {
        const fb = document.createElement("span");
        fb.className = "thumb-fallback";
        fb.textContent = isAudio ? "🎵" : "🎬";
        thumbWrap.appendChild(fb);
      }

      const typeBadge = document.createElement("span");
      typeBadge.className = isAudio ? "thumb-type audio" : "thumb-type";
      const extFromUrl = (s.url || "").match(/\.(mp3|m4a|flac|ogg|opus|wav|aac|mp4|webm|mkv)(\?|$)/i)?.[1];
      typeBadge.textContent = (extFromUrl || s.type || (isAudio ? "audio" : "video")).toUpperCase();
      thumbWrap.appendChild(typeBadge);

      if (s.duration) {
        const durBadge = document.createElement("span");
        durBadge.className = "thumb-duration";
        durBadge.textContent = s.duration;
        thumbWrap.appendChild(durBadge);
      }

      const info = document.createElement("div");
      info.className = "video-info";

      const titleEl = document.createElement("div");
      titleEl.className = "video-title";
      titleEl.textContent = s.title || s.filename || s.url;
      titleEl.title = s.title || s.filename || s.url;

      const metaParts = [];
      if (s.quality) metaParts.push(s.quality);
      const sizeStr = formatBytes(s.fileSize);
      if (sizeStr) metaParts.push(sizeStr);
      try {
        metaParts.push(new URL(s.url).hostname);
      } catch {
        // Ignore invalid URL.
      }

      const metaEl = document.createElement("div");
      metaEl.className = "video-meta";
      metaEl.textContent = metaParts.join(" · ");

      info.appendChild(titleEl);
      info.appendChild(metaEl);

      const btn = document.createElement("button");
      btn.className = "btn-primary";
      btn.type = "button";
      btn.textContent = "Tải về";
      btn.addEventListener("click", () => {
        btn.disabled = true;
        btn.textContent = "Đang gửi...";
        const defaultExt = extFromUrl ? `.${extFromUrl.toLowerCase()}` : (isAudio ? ".mp3" : ".mp4");
        chrome.runtime.sendMessage(
          {
            action: "DOWNLOAD_STREAM",
            url: s.url,
            title: s.title || "",
            streamType: s.type || (isAudio ? "audio" : "video"),
            filename: s.filename || (s.title ? `${s.title}${defaultExt}` : ""),
            referer: s.referer || s.pageUrl || "",
            mimeType: s.mime || "",
            fileSize: s.fileSize || -1
          },
          (ack) => {
            if (ack && ack.ok) {
              btn.textContent = "Đã gửi ✓";
            } else {
              btn.disabled = false;
              btn.textContent = "Thử lại";
              userOpenedDiagnostics = true;
              refreshState();
            }
          }
        );
      });

      li.appendChild(thumbWrap);
      li.appendChild(info);
      li.appendChild(btn);
      list.appendChild(li);
    }
  }

  function applyMasterDimState(enabled) {
    if (enabled) {
      controlsCard.classList.remove("disabled-dim");
    } else {
      controlsCard.classList.add("disabled-dim");
    }
  }

  async function hydrateLocalControlsImmediately() {
    if (extIdEl && chrome.runtime?.id) {
      extIdEl.textContent = chrome.runtime.id;
    }
    const manifestVer = chrome.runtime?.getManifest?.()?.version;
    if (extVersionEl && manifestVer) {
      extVersionEl.textContent = `v${manifestVer}`;
    }

    const stored = await loadStoredConfig();
    const masterEnabled = stored.extensionEnabled ?? true;
    const interceptEnabled = stored.interceptEnabled ?? true;
    const overlayEnabled = stored.videoOverlayEnabled ?? true;
    masterToggle.checked = Boolean(masterEnabled);
    interceptToggle.checked = Boolean(interceptEnabled);
    if (overlayToggle) overlayToggle.checked = Boolean(overlayEnabled);
    applyMasterDimState(Boolean(masterEnabled));

    try {
      const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
      const host = normalizeHost(tabs?.[0]?.url || "");
      activeHost = host;
      if (host) {
        siteRulesBlock.classList.remove("hidden");
        currentHostEl.textContent = host;
        disableScanToggle.checked = isHostInList(host, stored.disabledScanDomains);
        disableAutoDlToggle.checked = isHostInList(host, stored.disabledAutoDownloadDomains);
      } else {
        siteRulesBlock.classList.add("hidden");
      }
    } catch {
      // Ignore if tabs query fails.
    }
  }

  async function refreshState() {
    const startEpoch = uiMutationEpoch;
    const state = await sendBgMessage({ action: "GET_STATE" }, 3000);

    if (!state || state.__error) {
      // Background Service Worker did not respond in time: never stay stuck at "Đang kiểm tra..."!
      const direct = await probeLocalBridgeDirectly();
      const swError = state?.__error || "Service Worker chưa sẵn sàng";
      renderDiagnostics({
        connected: direct.ok,
        transport: direct.ok ? "local-bridge" : "offline",
        updateAvailableToReload: false,
        bridge: {
          ok: direct.ok,
          latencyMs: direct.latencyMs,
          detail: direct.ok ? `OK (${direct.latencyMs} ms)` : (direct.error || "Không phản hồi")
        },
        nativeHost: {
          ok: false,
          latencyMs: 0,
          detail: `SW: ${swError}`
        },
        diagnosisCode: direct.ok ? "worker_restarting" : "app_not_running",
        diagnosisSummary: direct.ok
          ? "Đã kết nối trực tiếp tới JustDownIt nhưng Service Worker cần tải lại."
          : `Không kết nối được JustDownIt (${swError}).`,
        steps: direct.ok
          ? ["1. Bấm 'Tải lại Extension' bên dưới để khởi động lại Service Worker."]
          : [
              "1. Mở ứng dụng JustDownIt trên Windows.",
              "2. Vào Cài đặt → Trình duyệt & Web UI → bấm 'Tự dò & Cài đặt tự động'.",
              "3. Bấm 'Tải lại Extension' hoặc 'Thử lại' bên dưới."
            ]
      });
      renderStreams([], disableScanToggle.checked, masterToggle.checked);
      return;
    }

    if (extIdEl && state.extensionId) {
      extIdEl.textContent = state.extensionId;
    }
    if (extVersionEl && state.extensionVersion) {
      extVersionEl.textContent = `v${state.extensionVersion}`;
    }

    // Only apply toggle states if the user hasn't flipped a switch while GET_STATE was in flight
    if (startEpoch === uiMutationEpoch) {
      masterToggle.checked = Boolean(state.extensionEnabled);
      interceptToggle.checked = Boolean(state.interceptEnabled);
      if (overlayToggle) overlayToggle.checked = state.videoOverlayEnabled ?? true;
      applyMasterDimState(Boolean(state.extensionEnabled));
    }

    activeHost = state.currentHost || activeHost || "";
    if (activeHost) {
      siteRulesBlock.classList.remove("hidden");
      currentHostEl.textContent = activeHost;
      if (startEpoch === uiMutationEpoch) {
        disableScanToggle.checked = Boolean(state.isSiteScanDisabled);
        disableAutoDlToggle.checked = Boolean(state.isSiteAutoDownloadDisabled);
      }
    } else {
      siteRulesBlock.classList.add("hidden");
    }

    renderDiagnostics(state.diagnostics);
    renderStreams(state.streams, disableScanToggle.checked, masterToggle.checked);
  }

  diagToggleBtn.addEventListener("click", async () => {
    userOpenedDiagnostics = !userOpenedDiagnostics;
    if (userOpenedDiagnostics) {
      diagPanel.classList.remove("hidden");
      const res = await sendBgMessage({ action: "RUN_DIAGNOSTICS" }, 3000);
      if (res && !res.__error && res.diagnostics) {
        renderDiagnostics(res.diagnostics);
      } else {
        refreshState();
      }
    } else {
      diagPanel.classList.add("hidden");
    }
  });

  diagRetryBtn.addEventListener("click", async () => {
    diagRetryBtn.disabled = true;
    diagRetryBtn.textContent = "Đang dò...";
    const res = await sendBgMessage({ action: "RUN_DIAGNOSTICS" }, 3000);
    diagRetryBtn.disabled = false;
    diagRetryBtn.textContent = "Thử lại";
    if (res && !res.__error && res.diagnostics) {
      if (res.diagnostics.connected) {
        userOpenedDiagnostics = false;
      }
      renderDiagnostics(res.diagnostics);
    } else {
      await refreshState();
    }
  });

  const handleReload = () => {
    try {
      chrome.runtime.reload();
    } catch {
      chrome.runtime.sendMessage({ action: "RELOAD_EXTENSION" });
    }
    window.close();
  };
  diagReloadBtn.addEventListener("click", handleReload);
  reloadUpdateBtn.addEventListener("click", handleReload);

  copyBtn.addEventListener("click", async () => {
    const value = extIdEl.textContent || "";
    if (!value || value === "...") return;
    try {
      await navigator.clipboard.writeText(value);
      copyBtn.textContent = "✓ Đã chép";
      setTimeout(() => {
        copyBtn.textContent = "📋 Sao chép ID";
      }, 1200);
    } catch {
      // Ignore clipboard errors.
    }
  });

  masterToggle.addEventListener("change", async () => {
    uiMutationEpoch++;
    const enabled = masterToggle.checked;
    applyMasterDimState(enabled);
    await patchStoredConfig((c) => { c.extensionEnabled = enabled; });
    await sendBgMessage({ action: "TOGGLE_EXTENSION", enabled }, 1500);
    refreshState();
  });

  interceptToggle.addEventListener("change", async () => {
    uiMutationEpoch++;
    const enabled = interceptToggle.checked;
    await patchStoredConfig((c) => { c.interceptEnabled = enabled; });
    await sendBgMessage({ action: "TOGGLE_INTERCEPT", enabled }, 1500);
  });

  if (overlayToggle) {
    overlayToggle.addEventListener("change", async () => {
      uiMutationEpoch++;
      const enabled = overlayToggle.checked;
      await patchStoredConfig((c) => { c.videoOverlayEnabled = enabled; });
      await sendBgMessage({ action: "TOGGLE_VIDEO_OVERLAY", enabled }, 1500);
    });
  }

  disableScanToggle.addEventListener("change", async () => {
    if (!activeHost) return;
    uiMutationEpoch++;
    const disabled = disableScanToggle.checked;
    await patchStoredConfig((c) => {
      c.disabledScanDomains = toggleHostInList(c.disabledScanDomains, activeHost, disabled);
    });
    await sendBgMessage({ action: "TOGGLE_SITE_SCAN", host: activeHost, disabled }, 1500);
    refreshState();
  });

  disableAutoDlToggle.addEventListener("change", async () => {
    if (!activeHost) return;
    uiMutationEpoch++;
    const disabled = disableAutoDlToggle.checked;
    await patchStoredConfig((c) => {
      c.disabledAutoDownloadDomains = toggleHostInList(c.disabledAutoDownloadDomains, activeHost, disabled);
    });
    await sendBgMessage({ action: "TOGGLE_SITE_AUTO_DOWNLOAD", host: activeHost, disabled }, 1500);
  });

  hydrateLocalControlsImmediately().then(() => refreshState());
});
