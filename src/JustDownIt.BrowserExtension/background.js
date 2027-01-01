const NATIVE_HOST_NAME = "com.justdownit.nativehost";
const LOCAL_BRIDGE_URL = "http://127.0.0.1:17891/ipc";
const DEFAULT_MIN_SIZE_BYTES = 5 * 1024 * 1024; // 5 MB
const DEFAULT_EXTENSIONS = [
  ".zip", ".rar", ".7z", ".tar", ".gz", ".iso", ".exe", ".msi",
  ".mp4", ".mkv", ".webm", ".mp3", ".flac", ".m4a", ".pdf"
];

const DEFAULT_IGNORED_DOMAINS = ["localhost", "127.0.0.1"];
// One-shot P2P / on-the-fly relay transfer domains where Chrome has already opened and locked
// the single-use stream before onDeterminingFilename fires; cancelling Chrome kills the relay token.
const ONE_SHOT_RELAY_DOMAINS = [
  "send-anywhere.com",
  "sendanywhe.re",
  "send-anywhere.net",
  "estmob.com"
];

let config = {
  extensionEnabled: true,
  interceptEnabled: true,
  videoOverlayEnabled: true,
  minFileSizeBytes: DEFAULT_MIN_SIZE_BYTES,
  monitoredExtensions: DEFAULT_EXTENSIONS,
  ignoredDomains: DEFAULT_IGNORED_DOMAINS,
  disabledScanDomains: [],
  disabledAutoDownloadDomains: [],
  disabledOverlayDomains: []
};

let configLoaded = false;
let lastConfigSyncMs = 0;
let bypassUntilMs = 0;
let desktopConnected = false;
let lastTransport = "offline";
let lastDesktopVersion = "";
const tabStreams = new Map(); // tabId -> Map<streamUrl, streamEntry>
const tabMetadata = new Map(); // tabId -> { pageUrl, host, title, thumbnail, duration, isKnownVideoPage, isYouTube, directSources }
const headerMetadataCache = new Map(); // url -> { filename, mime, size, ts }
const handledDownloadIds = new Set();

function normalizeHost(input) {
  if (!input) {
    return "";
  }
  const str = String(input).trim();
  try {
    if (/^https?:\/\//i.test(str)) {
      return new URL(str).hostname.toLowerCase().replace(/^www\./, "");
    }
  } catch {
    // Fallback to raw hostname normalization.
  }
  return str.toLowerCase().replace(/^\*\.|^\.+|\.+$/g, "").replace(/^www\./, "");
}

function isHostInList(urlOrHost, list) {
  if (!urlOrHost || !Array.isArray(list) || list.length === 0) {
    return false;
  }
  const host = normalizeHost(urlOrHost);
  if (!host) {
    return false;
  }
  return list.some((entry) => {
    const domain = normalizeHost(entry);
    return domain.length > 0 && (host === domain || host.endsWith("." + domain));
  });
}

function toggleHostInList(list, host, shouldAdd) {
  const norm = normalizeHost(host);
  if (!norm) {
    return Array.isArray(list) ? list : [];
  }
  const filtered = (Array.isArray(list) ? list : []).filter((item) => normalizeHost(item) !== norm);
  if (shouldAdd) {
    filtered.push(norm);
  }
  return filtered;
}

function parseContentDispositionFilename(headerValue) {
  if (!headerValue) {
    return "";
  }

  const starMatch = headerValue.match(/filename\*\s*=\s*(?:UTF-8''|utf-8'')?([^;\r\n]+)/i);
  if (starMatch && starMatch[1]) {
    let raw = starMatch[1].trim().replace(/^["']|["']$/g, "");
    const parts = raw.split("''");
    if (parts.length === 2) {
      raw = parts[1];
    }
    try {
      raw = decodeURIComponent(raw);
    } catch {
      // Keep raw if malformed.
    }
    const leaf = raw.split(/[\\/]/).pop()?.trim();
    if (leaf) {
      return leaf;
    }
  }

  const basicMatch = headerValue.match(/filename\s*=\s*"([^"]+)"/i) ||
                     headerValue.match(/filename\s*=\s*([^;\r\n]+)/i);
  if (basicMatch && basicMatch[1]) {
    const leaf = basicMatch[1].trim().replace(/^["']|["']$/g, "").split(/[\\/]/).pop()?.trim();
    if (leaf) {
      return leaf;
    }
  }

  return "";
}

function cacheHeaderMetadata(url, filename, mime, size) {
  if (!url) {
    return;
  }
  headerMetadataCache.set(url, {
    filename: filename || "",
    mime: mime || "",
    size: typeof size === "number" && size > 0 ? size : -1,
    ts: Date.now()
  });
  if (headerMetadataCache.size > 200) {
    const oldestKey = headerMetadataCache.keys().next().value;
    if (oldestKey) {
      headerMetadataCache.delete(oldestKey);
    }
  }
}

function getCachedHeaderMetadata(url) {
  if (!url) {
    return null;
  }
  const entry = headerMetadataCache.get(url);
  if (!entry) {
    return null;
  }
  if (Date.now() - entry.ts > 120_000) {
    headerMetadataCache.delete(url);
    return null;
  }
  return entry;
}

async function persistConfig() {
  try {
    await chrome.storage.local.set({ jdiConfig: config });
  } catch {
    // Ignore storage write errors.
  }
}

function applyStoredConfig(s) {
  if (!s || typeof s !== "object") {
    return;
  }
  config.extensionEnabled = s.extensionEnabled ?? true;
  config.interceptEnabled = s.interceptEnabled ?? true;
  config.videoOverlayEnabled = s.videoOverlayEnabled ?? true;
  config.minFileSizeBytes = s.minFileSizeBytes ?? DEFAULT_MIN_SIZE_BYTES;
  if (Array.isArray(s.monitoredExtensions)) config.monitoredExtensions = s.monitoredExtensions;
  if (Array.isArray(s.ignoredDomains)) config.ignoredDomains = s.ignoredDomains;
  if (Array.isArray(s.disabledScanDomains)) config.disabledScanDomains = s.disabledScanDomains;
  if (Array.isArray(s.disabledAutoDownloadDomains)) config.disabledAutoDownloadDomains = s.disabledAutoDownloadDomains;
  if (Array.isArray(s.disabledOverlayDomains)) config.disabledOverlayDomains = s.disabledOverlayDomains;
}

async function ensureConfigLoaded() {
  if (configLoaded) {
    return;
  }
  try {
    const stored = await chrome.storage.local.get("jdiConfig");
    if (stored && stored.jdiConfig) {
      applyStoredConfig(stored.jdiConfig);
    }
  } catch {
    // Ignore storage read errors.
  }
  configLoaded = true;
}

chrome.storage.onChanged.addListener((changes, area) => {
  if (area === "local" && changes.jdiConfig && changes.jdiConfig.newValue) {
    applyStoredConfig(changes.jdiConfig.newValue);
    configLoaded = true;
    updateGlobalBadge();
  }
});

function withTimeout(promise, ms, fallbackValue) {
  let timer = null;
  const timeoutPromise = new Promise((resolve) => {
    timer = setTimeout(() => resolve(fallbackValue), ms);
  });
  return Promise.race([
    Promise.resolve(promise).catch(() => fallbackValue),
    timeoutPromise
  ]).finally(() => {
    if (timer) clearTimeout(timer);
  });
}

async function sendViaLocalBridge(payload, timeoutMs = 1200) {
  const started = Date.now();
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    const res = await fetch(LOCAL_BRIDGE_URL, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
      signal: controller.signal
    });
    if (!res.ok) {
      return { ok: false, error: `HTTP ${res.status}`, latencyMs: Date.now() - started };
    }
    const data = await res.json();
    desktopConnected = true;
    lastTransport = "local-bridge";
    if (data?.version) lastDesktopVersion = data.version;
    return { ok: true, data, latencyMs: Date.now() - started };
  } catch (err) {
    return { ok: false, error: err?.name === "AbortError" ? `Timeout (${timeoutMs}ms)` : (err?.message || "Connection refused"), latencyMs: Date.now() - started };
  } finally {
    clearTimeout(timer);
  }
}

function sendNativeDetailed(payload, timeoutMs = 1500) {
  const started = Date.now();
  return new Promise((resolve) => {
    let settled = false;
    const finish = (result) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      resolve(result);
    };

    const timer = setTimeout(() => {
      finish({
        ok: false,
        error: `Timeout (${timeoutMs}ms)`,
        data: null,
        latencyMs: Date.now() - started
      });
    }, timeoutMs);

    try {
      chrome.runtime.sendNativeMessage(NATIVE_HOST_NAME, payload, (response) => {
        const latencyMs = Date.now() - started;
        if (chrome.runtime.lastError || !response || response.type === "error") {
          finish({
            ok: false,
            error: chrome.runtime.lastError?.message || response?.message || "NativeHost unavailable",
            data: response || null,
            latencyMs
          });
          return;
        }
        desktopConnected = true;
        lastTransport = "native-host";
        if (response?.version) lastDesktopVersion = response.version;
        finish({ ok: true, data: response, latencyMs });
      });
    } catch (err) {
      finish({ ok: false, error: String(err), data: null, latencyMs: Date.now() - started });
    }
  });
}

async function sendToDesktop(payload) {
  const bridge = await sendViaLocalBridge(payload);
  if (bridge.ok && bridge.data && bridge.data.type !== "error") {
    return bridge.data;
  }

  const nativeRes = await sendNativeDetailed(payload);
  if (nativeRes.ok && nativeRes.data && nativeRes.data.type !== "error") {
    return nativeRes.data;
  }

  desktopConnected = false;
  lastTransport = "offline";
  return nativeRes.data || { type: "error", message: nativeRes.error || bridge.error || "Desktop Offline" };
}

async function runConnectionDiagnostics() {
  const pingPayload = { type: "ping", requestId: crypto.randomUUID() };
  const [bridge, nativeRes] = await Promise.all([
    sendViaLocalBridge(pingPayload),
    sendNativeDetailed(pingPayload)
  ]);

  const connected = (bridge.ok && bridge.data?.type === "pong") || (nativeRes.ok && nativeRes.data?.type === "pong");
  const nativeErr = (nativeRes.error || "").toLowerCase();

  let diagnosisCode = "connected";
  let diagnosisSummary = "Đã kết nối ổn định với phần mềm JustDownIt.";
  const steps = [];

  if (!connected) {
    if (nativeErr.includes("not found")) {
      diagnosisCode = "native_host_missing";
      diagnosisSummary = "Chưa đăng ký Native Messaging Host hoặc JustDownIt chưa khởi chạy.";
      steps.push("1. Mở ứng dụng JustDownIt trên Windows.");
      steps.push("2. Vào Cài đặt → Trình duyệt & Web UI → bấm 'Tự dò & Cài đặt tự động'.");
      steps.push("3. Quay lại đây và bấm 'Thử kết nối lại'.");
    } else if (nativeErr.includes("forbidden") || nativeErr.includes("access")) {
      diagnosisCode = "origin_mismatch";
      diagnosisSummary = "Extension ID chưa nằm trong danh sách được phép của NativeHost.";
      steps.push("1. Mở JustDownIt → Cài đặt → Trình duyệt & Web UI.");
      steps.push("2. Bấm 'Tự dò & Cài đặt tự động' để tự đồng bộ lại mã Extension ID.");
    } else {
      diagnosisCode = "app_not_running";
      diagnosisSummary = "Không tìm thấy phần mềm JustDownIt đang chạy trên máy.";
      steps.push("1. Hãy mở ứng dụng JustDownIt (hoặc kiểm tra biểu tượng dưới khay hệ thống).");
      steps.push("2. Kiểm tra tường lửa/Antivirus không chặn cổng cục bộ 127.0.0.1:17891.");
      steps.push("3. Bấm 'Thử kết nối lại' bên dưới.");
    }
  }

  const manifestVersion = chrome.runtime.getManifest()?.version || "0.0.1";
  const desktopExtVer = bridge.data?.extensionVersion || nativeRes.data?.extensionVersion || "";

  return {
    connected,
    transport: bridge.ok && bridge.data?.type === "pong"
      ? "local-bridge"
      : (nativeRes.ok && nativeRes.data?.type === "pong" ? "native-host" : "offline"),
    extensionVersion: manifestVersion,
    desktopVersion: bridge.data?.version || nativeRes.data?.version || lastDesktopVersion || "",
    updateAvailableToReload: Boolean(desktopExtVer && desktopExtVer !== manifestVersion),
    bridge: {
      ok: Boolean(bridge.ok && bridge.data?.type === "pong"),
      latencyMs: bridge.latencyMs,
      detail: bridge.ok ? `OK (${bridge.latencyMs} ms)` : (bridge.error || "Không phản hồi")
    },
    nativeHost: {
      ok: Boolean(nativeRes.ok && nativeRes.data?.type === "pong"),
      latencyMs: nativeRes.latencyMs,
      detail: nativeRes.ok ? `OK (${nativeRes.latencyMs} ms)` : (nativeRes.error || "Chưa kết nối")
    },
    diagnosisCode,
    diagnosisSummary,
    steps
  };
}

async function syncConfigWithDesktop() {
  await ensureConfigLoaded();
  const res = await sendToDesktop({ type: "get_config", requestId: crypto.randomUUID() });
  if (res && res.type === "config_sync") {
    config.minFileSizeBytes = typeof res.minFileSizeBytes === "number" && res.minFileSizeBytes >= 0
      ? res.minFileSizeBytes
      : DEFAULT_MIN_SIZE_BYTES;
    config.monitoredExtensions = Array.isArray(res.monitoredExtensions)
      ? res.monitoredExtensions
      : DEFAULT_EXTENSIONS;
    config.ignoredDomains = Array.isArray(res.ignoredDomains)
      ? res.ignoredDomains
      : DEFAULT_IGNORED_DOMAINS;
    lastConfigSyncMs = Date.now();
    await persistConfig();
  }
}

function getRootDomain(hostname) {
  const parts = (hostname || "").toLowerCase().split(".").filter(Boolean);
  if (parts.length <= 2) {
    return parts.join(".");
  }
  const lastTwo = parts.slice(-2).join(".");
  // Handle common 2-label public suffixes like .co.uk, .com.vn, .com.au
  if (/^(?:co|com|org|net|gov|edu)\.[a-z]{2}$/i.test(lastTwo) && parts.length >= 3) {
    return parts.slice(-3).join(".");
  }
  return lastTwo;
}

async function getCookieHeaderForUrl(url) {
  try {
    const cookieMap = new Map();
    const urlCookies = await chrome.cookies.getAll({ url });
    for (const c of urlCookies || []) {
      if (c && c.name) {
        cookieMap.set(c.name, c.value);
      }
    }

    try {
      const parsed = new URL(url);
      const rootDomain = getRootDomain(parsed.hostname);
      if (rootDomain) {
        const domainCookies = await chrome.cookies.getAll({ domain: rootDomain });
        for (const c of domainCookies || []) {
          if (c && c.name && !cookieMap.has(c.name)) {
            cookieMap.set(c.name, c.value);
          }
        }
      }
    } catch {
      // Ignore invalid URL domain extraction.
    }

    if (cookieMap.size === 0) {
      return "";
    }
    return Array.from(cookieMap.entries()).map(([k, v]) => `${k}=${v}`).join("; ");
  } catch {
    return "";
  }
}

function isAutoDownloadDisabledFor(url, referrer) {
  return (
    isHostInList(url, config.ignoredDomains) ||
    isHostInList(referrer, config.ignoredDomains) ||
    isHostInList(url, config.disabledAutoDownloadDomains) ||
    isHostInList(referrer, config.disabledAutoDownloadDomains)
  );
}

function isScanDisabledFor(urlOrHost) {
  return !config.extensionEnabled || isHostInList(urlOrHost, config.disabledScanDomains);
}

function shouldInterceptDownload(downloadItem) {
  if (!config.extensionEnabled || !config.interceptEnabled) {
    return false;
  }

  if (Date.now() <= bypassUntilMs) {
    return false;
  }

  const url = downloadItem.finalUrl || downloadItem.url || "";
  if (!/^https?:\/\//i.test(url)) {
    return false;
  }

  if (isAutoDownloadDisabledFor(url, downloadItem.referrer || "")) {
    return false;
  }

  // Send Anywhere uses single-use P2P/HTTP relay streams (and on-the-fly ZIP generation).
  // Once Chrome starts the download, intercepting & cancelling Chrome's socket invalidates the
  // relay transfer and causes external download managers to hang at Probing.
  if (
    isHostInList(url, ONE_SHOT_RELAY_DOMAINS) ||
    isHostInList(downloadItem.referrer || "", ONE_SHOT_RELAY_DOMAINS)
  ) {
    return false;
  }

  const mime = (downloadItem.mime || "").toLowerCase();
  if (mime === "text/html" || mime === "application/xhtml+xml") {
    return false;
  }

  const reportedSize = typeof downloadItem.fileSize === "number" && downloadItem.fileSize > 0
    ? downloadItem.fileSize
    : (typeof downloadItem.totalBytes === "number" && downloadItem.totalBytes > 0
      ? downloadItem.totalBytes
      : -1);

  if (reportedSize >= config.minFileSizeBytes) {
    return true;
  }

  const candidateName = (downloadItem.filename || url.split("?")[0] || "").toLowerCase();
  if (config.monitoredExtensions.some((ext) => candidateName.endsWith(ext.toLowerCase()))) {
    return true;
  }

  return reportedSize < 0;
}

function updateGlobalBadge(tabId) {
  if (!config.extensionEnabled) {
    chrome.action.setBadgeText({ text: "OFF" });
    chrome.action.setBadgeBackgroundColor({ color: "#475569" });
    return;
  }

  if (typeof tabId === "number" && tabId >= 0) {
    const count = getCombinedMediaForTab(tabId).length;
    chrome.action.setBadgeText({ tabId, text: count > 0 ? String(count) : "" });
    chrome.action.setBadgeBackgroundColor({ tabId, color: "#0D9488" });
  } else {
    chrome.action.setBadgeText({ text: "" });
  }
}

chrome.runtime.onInstalled.addListener(() => {
  ensureConfigLoaded().then(() => {
    updateGlobalBadge();
    syncConfigWithDesktop();
  });
});

chrome.runtime.onStartup.addListener(() => {
  ensureConfigLoaded().then(() => {
    updateGlobalBadge();
    syncConfigWithDesktop();
  });
});

async function interceptBrowserDownload(downloadItem, explicitFilename) {
  if (!downloadItem || handledDownloadIds.has(downloadItem.id)) {
    return;
  }

  await ensureConfigLoaded();
  if (!shouldInterceptDownload(downloadItem)) {
    return;
  }

  handledDownloadIds.add(downloadItem.id);
  if (handledDownloadIds.size > 200) {
    const oldest = handledDownloadIds.values().next().value;
    if (oldest !== undefined) {
      handledDownloadIds.delete(oldest);
    }
  }

  const targetUrl = downloadItem.finalUrl || downloadItem.url;
  try {
    await chrome.downloads.pause(downloadItem.id);
  } catch {
    // Ignore if pause not applicable.
  }

  const cached = getCachedHeaderMetadata(targetUrl) || getCachedHeaderMetadata(downloadItem.url);
  const resolvedFilename =
    (explicitFilename && explicitFilename.trim()) ||
    (downloadItem.filename && downloadItem.filename.split(/[\\/]/).pop()?.trim()) ||
    (cached && cached.filename) ||
    "";

  const reportedSize = typeof downloadItem.fileSize === "number" && downloadItem.fileSize > 0
    ? downloadItem.fileSize
    : (typeof downloadItem.totalBytes === "number" && downloadItem.totalBytes > 0
      ? downloadItem.totalBytes
      : (cached && cached.size > 0 ? cached.size : -1));

  const resolvedMime = downloadItem.mime || (cached && cached.mime) || "";
  const cookies = await getCookieHeaderForUrl(targetUrl);

  const ack = await sendToDesktop({
    type: "add_download",
    requestId: crypto.randomUUID(),
    url: targetUrl,
    filename: resolvedFilename,
    cookies,
    userAgent: navigator.userAgent,
    referer: downloadItem.referrer || "",
    mimeType: resolvedMime,
    fileSize: reportedSize
  });

  if (ack && ack.ok) {
    try {
      await chrome.downloads.cancel(downloadItem.id);
      await chrome.downloads.erase({ id: downloadItem.id });
    } catch {
      // Ignore cleanup failure.
    }
  } else {
    try {
      await chrome.downloads.resume(downloadItem.id);
    } catch {
      // Ignore if resume not supported.
    }
  }
}

if (chrome.downloads && chrome.downloads.onDeterminingFilename) {
  chrome.downloads.onDeterminingFilename.addListener((downloadItem, suggest) => {
    const leafName = downloadItem.filename
      ? downloadItem.filename.split(/[\\/]/).pop()?.trim() || ""
      : "";
    interceptBrowserDownload(downloadItem, leafName);
    suggest();
  });
} else {
  chrome.downloads.onCreated.addListener((downloadItem) => {
    interceptBrowserDownload(downloadItem, "");
  });
}

function normalizeDirectStreamUrl(url) {
  if (!url) return "";
  try {
    const parsed = new URL(url);
    const host = parsed.hostname.toLowerCase();
    // Facebook/Instagram CDN delivers progressive/DASH video chunks with bytestart & byteend query params;
    // stripping them yields the clean full video URL.
    if (host.endsWith(".fbcdn.net") || host.endsWith(".cdninstagram.com")) {
      if (parsed.searchParams.has("bytestart") || parsed.searchParams.has("byteend")) {
        parsed.searchParams.delete("bytestart");
        parsed.searchParams.delete("byteend");
        return parsed.toString();
      }
    }
  } catch {
    // Keep original URL if parsing fails.
  }
  return url;
}

function inferMediaExtension(url, contentType, streamType) {
  const lowerUrl = (url || "").toLowerCase();
  const lowerMime = (contentType || "").toLowerCase();

  const extMatch = lowerUrl.match(/\.(mp4|m4v|mkv|webm|mov|flv|mp3|m4a|flac|aac|ogg|oga|opus|wav|weba|wma|aiff|alac)(\?|$)/i);
  if (extMatch && extMatch[1]) {
    return `.${extMatch[1].toLowerCase()}`;
  }
  if (lowerMime.includes("audio/mpeg") || lowerMime.includes("audio/mp3")) return ".mp3";
  if (lowerMime.includes("audio/flac") || lowerMime.includes("audio/x-flac")) return ".flac";
  if (lowerMime.includes("audio/mp4") || lowerMime.includes("audio/x-m4a")) return ".m4a";
  if (lowerMime.includes("audio/aac")) return ".aac";
  if (lowerMime.includes("audio/ogg")) return ".ogg";
  if (lowerMime.includes("audio/opus")) return ".opus";
  if (lowerMime.includes("audio/wav") || lowerMime.includes("audio/x-wav") || lowerMime.includes("audio/vnd.wave")) return ".wav";
  if (lowerMime.includes("audio/x-ms-wma")) return ".wma";
  if (lowerMime.includes("audio/aiff") || lowerMime.includes("audio/x-aiff")) return ".aiff";
  if (lowerMime.includes("audio/webm")) return ".weba";
  if (lowerMime.includes("video/webm")) return ".webm";
  if (lowerMime.includes("video/x-matroska")) return ".mkv";
  return streamType === "audio" ? ".mp3" : ".mp4";
}

function isAudioOrientedUrlOrHost(url, mime, streamType) {
  if (streamType === "audio") return true;
  const lowerUrl = (url || "").toLowerCase();
  const lowerMime = (mime || "").toLowerCase();
  if (lowerMime.startsWith("audio/") && !lowerMime.includes("mpegurl")) return true;
  if (/\.(mp3|m4a|flac|aac|ogg|oga|opus|wav|weba|wma|aiff|alac)(\?|$)/i.test(lowerUrl)) return true;
  if (/(sndcdn\.com|soundcloud\.com|zingmp3\.vn|zmdcdn\.me|nhaccuatui\.com|nixcdn\.com|bandcamp\.com|bcbits\.com|mixcloud\.com|audiomack\.com|music\.163\.com|chiasenhac\.vn)/i.test(lowerUrl)) {
    return !/\/video-clip\//i.test(lowerUrl);
  }
  return false;
}

function detectStreamType(url, contentType, contentLength = -1) {
  const lowerUrl = (url || "").toLowerCase();
  const lowerMime = (contentType || "").toLowerCase();

  if (/\.(jpg|jpeg|png|webp|gif|svg|ico|css|js|mjs|woff2?|ttf|otf|map|vtt|srt|json|xml)(\?|$)/i.test(lowerUrl)) {
    return null;
  }

  if (/(?:1s_blank|blank|empty|spacer)\.mp4(\?|$)/i.test(lowerUrl)) {
    return null;
  }

  if (lowerUrl.includes(".m3u8") || lowerMime.includes("mpegurl")) {
    return "hls";
  }

  if (lowerUrl.includes(".mpd") || lowerMime.includes("dash+xml")) {
    return "dash";
  }

  // Skip tiny UI click/notification sounds (< 12 KB) or tiny init/probe video chunks when Content-Length is known
  const isTinyAudioEffect = typeof contentLength === "number" && contentLength > 0 && contentLength < 12_000;
  const isTinyVideoChunk = typeof contentLength === "number" && contentLength > 0 && contentLength < 120_000;

  const isAudioExt = /\.(mp3|m4a|flac|aac|ogg|oga|opus|wav|weba|wma|aiff|alac)(\?|$)/i.test(lowerUrl);
  const isAudioMime = lowerMime.startsWith("audio/");
  const isKnownAudioCdn =
    /(?:mp3-s\d+-zmp3\.zmdcdn\.me|stream\.nixcdn\.com|cf-media\.sndcdn\.com|audio\.sndcdn\.com|t4\.bcbits\.com\/stream\/)/i.test(lowerUrl);

  if (isAudioMime || isAudioExt || isKnownAudioCdn) {
    // Ignore HLS/DASH tiny .aac/.m4s audio segment chunks or tiny notification pings
    if (isTinyAudioEffect && !isKnownAudioCdn) {
      return null;
    }
    if (/(?:seg[-_]?\d+|chunk[-_]?\d+|frag[-_]?\d+)\.(?:aac|m4s)(\?|$)/i.test(lowerUrl)) {
      return null;
    }
    return "audio";
  }

  const isFbCdnVideo =
    (lowerUrl.includes(".fbcdn.net/") || lowerUrl.includes(".cdninstagram.com/")) &&
    (lowerUrl.includes(".mp4") || lowerMime.startsWith("video/")) &&
    !lowerMime.startsWith("audio/");

  if (
    lowerMime.startsWith("video/") ||
    isFbCdnVideo ||
    /\.(mp4|m4v|mkv|webm|mov|flv|ogv|ts)(\?|$)/i.test(lowerUrl) ||
    lowerUrl.includes("mime_type=video_mp4") ||
    lowerUrl.includes("/video/tos/")
  ) {
    if (isTinyVideoChunk && !/\.(ts)(\?|$)/i.test(lowerUrl) && !isFbCdnVideo) {
      return null;
    }
    return "video";
  }

  return null;
}

function getCombinedMediaForTab(tabId, tabUrlFallback = "") {
  const meta = tabMetadata.get(tabId) || null;
  const tabHost = normalizeHost(meta?.pageUrl || tabUrlFallback);
  if (tabHost && isScanDisabledFor(tabHost)) {
    return [];
  }

  const results = [];
  const seenUrls = new Set();

  // 1. Sniffed network streams enriched with page thumbnail & video title (playlists first, segments last)
  if (tabStreams.has(tabId)) {
    const rawSniffed = Array.from(tabStreams.get(tabId).values());
    const hasPlaylist = rawSniffed.some((s) => s.type === "hls" || s.type === "dash");
    const rank = (s) => {
      if (s.type === "hls") return 3;
      if (s.type === "dash") return 2;
      if (/\.(ts|m4s)(\?|$)/i.test(s.url || "")) return 0;
      return 1;
    };
    rawSniffed.sort((a, b) => rank(b) - rank(a));

    for (const s of rawSniffed) {
      if (hasPlaylist && /\.(ts|m4s)(\?|$)/i.test(s.url || "")) {
        continue;
      }
      seenUrls.add(s.url);
      const isAudio = isAudioOrientedUrlOrHost(s.url, s.mime, s.type);
      const ext = inferMediaExtension(s.url, s.mime, isAudio ? "audio" : s.type);
      const baseTitle = s.title || meta?.title || s.filename || "";
      results.push({
        ...s,
        mediaKind: isAudio ? "audio" : "video",
        filename: s.filename || (baseTitle ? `${baseTitle}${ext}` : ""),
        title: baseTitle,
        thumbnail: s.thumbnail || meta?.thumbnail || "",
        duration: s.duration || meta?.duration || "",
        pageUrl: s.referer || s.pageUrl || meta?.pageUrl || tabUrlFallback || ""
      });
    }
  }

  // 2. Direct HTML5 <video>/<audio> or DOM-embedded HLS/DASH/Audio sources found by content.js
  if (meta && Array.isArray(meta.directSources)) {
    for (const src of meta.directSources) {
      if (!src.url || seenUrls.has(src.url)) {
        continue;
      }
      seenUrls.add(src.url);
      const srcType =
        src.type ||
        (/\.m3u8(\?|$)/i.test(src.url)
          ? "hls"
          : /\.mpd(\?|$)/i.test(src.url)
            ? "dash"
            : /\.(mp3|m4a|flac|aac|ogg|oga|opus|wav|weba|wma|aiff|alac)(\?|$)/i.test(src.url)
              ? "audio"
              : "video");
      const isAudio = isAudioOrientedUrlOrHost(src.url, src.mime, srcType);
      const ext = inferMediaExtension(src.url, src.mime, isAudio ? "audio" : srcType);
      results.push({
        url: src.url,
        type: srcType,
        mediaKind: isAudio ? "audio" : "video",
        mime: src.mime || (srcType === "hls" ? "application/vnd.apple.mpegurl" : (isAudio ? "audio/mpeg" : "video/mp4")),
        filename: meta.title ? `${meta.title}${ext}` : "",
        title: meta.title || "",
        thumbnail: meta.thumbnail || "",
        duration: meta.duration || "",
        quality: src.quality || "",
        pageUrl: meta.pageUrl || tabUrlFallback || "",
        fileSize: -1
      });
    }
  }

  // 3. Known video/audio platforms (YouTube, Vimeo, TikTok, Facebook, Bilibili, SoundCloud, ZingMP3, Bandcamp...)
  // Skip prepending raw webpage URL when we already detected real HLS/DASH/MP4/MP3 streams on a generic site
  // or on Facebook Stories (which redirect yt-dlp to login.php).
  const isFbStoryPage = Boolean(meta?.pageUrl && /facebook\.com\/stories\//i.test(meta.pageUrl));
  const shouldPrependPageCard =
    meta &&
    meta.isKnownVideoPage &&
    meta.pageUrl &&
    !seenUrls.has(meta.pageUrl) &&
    !(isFbStoryPage && results.length > 0) &&
    (Boolean(meta.isDedicatedPlatformPage) || results.length === 0);

  if (shouldPrependPageCard) {
    const isAudioPage = Boolean(meta.isAudioPlatform) || isAudioOrientedUrlOrHost(meta.pageUrl, "", "");
    results.unshift({
      url: meta.pageUrl,
      type: meta.isYouTube ? "youtube" : (isAudioPage ? "audio" : "video"),
      mediaKind: isAudioPage ? "audio" : "video",
      mime: isAudioPage ? "audio/mpeg" : "video/mp4",
      filename: meta.title ? `${meta.title}${isAudioPage ? ".mp3" : ".mp4"}` : "",
      title: meta.title || meta.pageUrl,
      thumbnail: meta.thumbnail || "",
      duration: meta.duration || "",
      pageUrl: meta.pageUrl,
      fileSize: -1
    });
  }

  return results;
}

chrome.webRequest.onHeadersReceived.addListener(
  (details) => {
    const headers = details.responseHeaders || [];
    const ctHeader = headers.find((h) => h.name && h.name.toLowerCase() === "content-type");
    const cdHeader = headers.find((h) => h.name && h.name.toLowerCase() === "content-disposition");
    const clHeader = headers.find((h) => h.name && h.name.toLowerCase() === "content-length");

    const cdFilename = parseContentDispositionFilename(cdHeader?.value || "");
    const contentLength = clHeader?.value ? parseInt(clHeader.value, 10) : -1;

    if (cdFilename || (ctHeader?.value && details.url)) {
      cacheHeaderMetadata(details.url, cdFilename, ctHeader?.value || "", contentLength);
    }

    if (details.tabId < 0 || !config.extensionEnabled) {
      return;
    }

    const pageMeta = tabMetadata.get(details.tabId);
    const checkHost = pageMeta?.pageUrl || details.initiator || details.documentUrl || details.url;
    if (isScanDisabledFor(checkHost)) {
      return;
    }

    const normalizedUrl = normalizeDirectStreamUrl(details.url);
    const streamType = detectStreamType(normalizedUrl, ctHeader?.value, contentLength);
    if (!streamType) {
      return;
    }

    if (!tabStreams.has(details.tabId)) {
      tabStreams.set(details.tabId, new Map());
    }

    const frameReferer =
      (details.documentUrl && /^https?:\/\//i.test(details.documentUrl) ? details.documentUrl : "") ||
      (details.initiator && /^https?:\/\//i.test(details.initiator) ? details.initiator : "") ||
      pageMeta?.pageUrl ||
      "";

    const map = tabStreams.get(details.tabId);
    if (!map.has(normalizedUrl)) {
      map.set(normalizedUrl, {
        url: normalizedUrl,
        type: streamType,
        mediaKind: isAudioOrientedUrlOrHost(normalizedUrl, ctHeader?.value || "", streamType) ? "audio" : "video",
        mime: ctHeader?.value || "",
        filename: cdFilename || "",
        title: pageMeta?.title || cdFilename || "",
        thumbnail: pageMeta?.thumbnail || "",
        duration: pageMeta?.duration || "",
        pageUrl: pageMeta?.pageUrl || "",
        referer: frameReferer,
        fileSize: normalizedUrl === details.url && contentLength > 0 ? contentLength : -1,
        detectedAt: Date.now()
      });

      updateGlobalBadge(details.tabId);
    }
  },
  { urls: ["<all_urls>"] },
  ["responseHeaders"]
);

chrome.tabs.onRemoved.addListener((tabId) => {
  tabStreams.delete(tabId);
  tabMetadata.delete(tabId);
});

chrome.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (changeInfo.url) {
    tabStreams.delete(tabId);
    tabMetadata.delete(tabId);
    updateGlobalBadge(tabId);
  }
});

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (!msg || !msg.action) {
    return false;
  }

  if (msg.action === "MARK_BYPASS") {
    bypassUntilMs = Date.now() + (msg.durationMs || 2500);
    sendResponse({ ok: true });
    return false;
  }

  if (msg.action === "PAGE_MEDIA_METADATA") {
    const tabId = sender?.tab?.id;
    if (typeof tabId === "number" && tabId >= 0 && msg.metadata) {
      const host = normalizeHost(msg.metadata.pageUrl || msg.metadata.host);
      if (!isScanDisabledFor(host)) {
        tabMetadata.set(tabId, msg.metadata);
        updateGlobalBadge(tabId);
      }
    }
    sendResponse({ ok: true });
    return false;
  }

  if (msg.action === "GET_STATE") {
    (async () => {
      try {
        await ensureConfigLoaded();
        const diagnostics = await runConnectionDiagnostics();
        if (diagnostics.connected && Date.now() - lastConfigSyncMs > 15_000) {
          await withTimeout(syncConfigWithDesktop(), 1200, null);
        }

        const tabs = await withTimeout(chrome.tabs.query({ active: true, currentWindow: true }), 800, []);
        const activeTab = Array.isArray(tabs) ? tabs[0] : null;
        const activeUrl = activeTab?.url || "";
        const currentHost = normalizeHost(activeUrl);

        // Refresh live page video metadata on demand (bounded to 500ms so sleeping tabs never hang popup)
        if (activeTab?.id && /^https?:\/\//i.test(activeUrl) && !isScanDisabledFor(currentHost)) {
          const fresh = await withTimeout(
            chrome.tabs.sendMessage(activeTab.id, { action: "COLLECT_PAGE_MEDIA" }),
            500,
            null
          );
          if (fresh && fresh.metadata) {
            tabMetadata.set(activeTab.id, fresh.metadata);
          }
        }

        const streams = activeTab?.id ? getCombinedMediaForTab(activeTab.id, activeUrl) : [];
        if (activeTab?.id) {
          updateGlobalBadge(activeTab.id);
        }

        sendResponse({
          desktopConnected: diagnostics.connected,
          transport: diagnostics.transport,
          diagnostics,
          extensionId: chrome.runtime?.id || "",
          extensionVersion: chrome.runtime.getManifest()?.version || "0.0.1",
          extensionEnabled: config.extensionEnabled,
          interceptEnabled: config.interceptEnabled,
          videoOverlayEnabled: config.videoOverlayEnabled,
          currentHost,
          isSiteScanDisabled: Boolean(currentHost && isHostInList(currentHost, config.disabledScanDomains)),
          isSiteAutoDownloadDisabled: Boolean(currentHost && isHostInList(currentHost, config.disabledAutoDownloadDomains)),
          isSiteOverlayDisabled: Boolean(currentHost && isHostInList(currentHost, config.disabledOverlayDomains)),
          streams
        });
      } catch (err) {
        sendResponse({
          desktopConnected: false,
          transport: "offline",
          diagnostics: {
            connected: false,
            transport: "offline",
            extensionVersion: chrome.runtime.getManifest()?.version || "0.0.1",
            desktopVersion: "",
            updateAvailableToReload: false,
            bridge: { ok: false, latencyMs: 0, detail: String(err) },
            nativeHost: { ok: false, latencyMs: 0, detail: "Chưa kiểm tra" },
            diagnosisCode: "worker_error",
            diagnosisSummary: "Lỗi nội bộ Service Worker khi kiểm tra trạng thái.",
            steps: [
              "1. Bấm 'Tải lại Extension' bên dưới để khởi động lại Service Worker.",
              "2. Kiểm tra phần mềm JustDownIt đang chạy trên Windows."
            ]
          },
          extensionId: chrome.runtime?.id || "",
          extensionVersion: chrome.runtime.getManifest()?.version || "0.0.1",
          extensionEnabled: config.extensionEnabled,
          interceptEnabled: config.interceptEnabled,
          currentHost: "",
          isSiteScanDisabled: false,
          isSiteAutoDownloadDisabled: false,
          streams: []
        });
      }
    })();
    return true;
  }

  if (msg.action === "RUN_DIAGNOSTICS") {
    (async () => {
      try {
        await ensureConfigLoaded();
        const diagnostics = await runConnectionDiagnostics();
        sendResponse({ diagnostics });
      } catch (err) {
        sendResponse({
          diagnostics: {
            connected: false,
            transport: "offline",
            bridge: { ok: false, latencyMs: 0, detail: String(err) },
            nativeHost: { ok: false, latencyMs: 0, detail: "Lỗi kiểm tra" },
            diagnosisCode: "diag_error",
            diagnosisSummary: "Không thể chạy chẩn đoán kết nối.",
            steps: ["1. Bấm 'Tải lại Extension' và thử lại."]
          }
        });
      }
    })();
    return true;
  }

  if (msg.action === "TOGGLE_EXTENSION") {
    (async () => {
      try {
        await ensureConfigLoaded();
        config.extensionEnabled = Boolean(msg.enabled);
        await persistConfig();
        const tabs = await withTimeout(chrome.tabs.query({ active: true, currentWindow: true }), 500, []);
        updateGlobalBadge(Array.isArray(tabs) ? tabs[0]?.id : undefined);
        sendResponse({ ok: true, extensionEnabled: config.extensionEnabled });
      } catch (err) {
        sendResponse({ ok: false, extensionEnabled: config.extensionEnabled, error: String(err) });
      }
    })();
    return true;
  }

  if (msg.action === "TOGGLE_INTERCEPT") {
    (async () => {
      try {
        await ensureConfigLoaded();
        config.interceptEnabled = Boolean(msg.enabled);
        await persistConfig();
        sendResponse({ ok: true, interceptEnabled: config.interceptEnabled });
      } catch (err) {
        sendResponse({ ok: false, interceptEnabled: config.interceptEnabled, error: String(err) });
      }
    })();
    return true;
  }

  if (msg.action === "TOGGLE_SITE_SCAN") {
    (async () => {
      try {
        await ensureConfigLoaded();
        const host = normalizeHost(msg.host);
        const disabled = Boolean(msg.disabled);
        config.disabledScanDomains = toggleHostInList(config.disabledScanDomains, host, disabled);
        await persistConfig();
        const tabs = await withTimeout(chrome.tabs.query({ active: true, currentWindow: true }), 500, []);
        const activeTab = Array.isArray(tabs) ? tabs[0] : null;
        if (disabled && activeTab?.id) {
          tabStreams.delete(activeTab.id);
          tabMetadata.delete(activeTab.id);
        }
        if (activeTab?.id) {
          updateGlobalBadge(activeTab.id);
        }
        sendResponse({ ok: true, isSiteScanDisabled: disabled });
      } catch (err) {
        sendResponse({ ok: false, isSiteScanDisabled: Boolean(msg.disabled), error: String(err) });
      }
    })();
    return true;
  }

  if (msg.action === "TOGGLE_SITE_AUTO_DOWNLOAD") {
    (async () => {
      try {
        await ensureConfigLoaded();
        const host = normalizeHost(msg.host);
        const disabled = Boolean(msg.disabled);
        config.disabledAutoDownloadDomains = toggleHostInList(config.disabledAutoDownloadDomains, host, disabled);
        await persistConfig();
        sendResponse({ ok: true, isSiteAutoDownloadDisabled: disabled });
      } catch (err) {
        sendResponse({ ok: false, isSiteAutoDownloadDisabled: Boolean(msg.disabled), error: String(err) });
      }
    })();
    return true;
  }

  if (msg.action === "RELOAD_EXTENSION") {
    sendResponse({ ok: true });
    setTimeout(() => chrome.runtime.reload(), 120);
    return false;
  }

  if (msg.action === "GET_TAB_STREAMS") {
    const tabId = sender?.tab?.id;
    const streams = typeof tabId === "number" && tabId >= 0
      ? getCombinedMediaForTab(tabId, sender?.tab?.url || "")
      : [];
    sendResponse({ streams });
    return false;
  }

  if (msg.action === "TOGGLE_VIDEO_OVERLAY") {
    (async () => {
      try {
        await ensureConfigLoaded();
        config.videoOverlayEnabled = Boolean(msg.enabled);
        await persistConfig();
        sendResponse({ ok: true, videoOverlayEnabled: config.videoOverlayEnabled });
      } catch (err) {
        sendResponse({ ok: false, error: String(err) });
      }
    })();
    return true;
  }

  if (msg.action === "DISABLE_OVERLAY_SITE") {
    (async () => {
      try {
        await ensureConfigLoaded();
        const host = normalizeHost(msg.host);
        config.disabledOverlayDomains = toggleHostInList(config.disabledOverlayDomains, host, true);
        await persistConfig();
        sendResponse({ ok: true });
      } catch (err) {
        sendResponse({ ok: false, error: String(err) });
      }
    })();
    return true;
  }

  async function getMergedCookies(primaryUrl, refererUrl) {
    const c1 = await getCookieHeaderForUrl(primaryUrl);
    if (!refererUrl || refererUrl === primaryUrl) {
      return c1;
    }
    // Only merge referer cookies when both URLs share the same root domain.
    // Sending huge main-website cookies (e.g. session/analytics) to third-party HLS/CDN hosts
    // causes strict edge servers (OpenResty/Nginx/Cloudflare) to reject with HTTP 400 Bad Request.
    try {
      const root1 = getRootDomain(new URL(primaryUrl).hostname);
      const root2 = getRootDomain(new URL(refererUrl).hostname);
      if (!root1 || !root2 || root1 !== root2) {
        return c1;
      }
    } catch {
      return c1;
    }
    const c2 = await getCookieHeaderForUrl(refererUrl);
    if (!c2) return c1;
    if (!c1) return c2;
    const map = new Map();
    for (const part of `${c2}; ${c1}`.split(";")) {
      const trimmed = part.trim();
      const eq = trimmed.indexOf("=");
      if (eq > 0) {
        map.set(trimmed.slice(0, eq).trim(), trimmed.slice(eq + 1).trim());
      }
    }
    return Array.from(map.entries()).map(([k, v]) => `${k}=${v}`).join("; ");
  }

  if (msg.action === "DOWNLOAD_VIDEO_OVERLAY") {
    (async () => {
      try {
        const cached = getCachedHeaderMetadata(msg.url);
        const cookies = await getMergedCookies(msg.url, msg.referer);
        const isDirect = msg.formatPreset === "direct";
        const ext = inferMediaExtension(msg.url, cached?.mime || "", msg.streamType || "");
        const ack = await sendToDesktop({
          type: isDirect ? "add_download" : "download_media",
          requestId: crypto.randomUUID(),
          url: msg.url,
          pageTitle: msg.title || "",
          streamType: msg.streamType || (isDirect ? "video" : "media"),
          formatPreset: msg.formatPreset || "picker",
          filename: msg.title ? `${msg.title}${ext}` : ((cached && cached.filename) || ""),
          cookies,
          userAgent: navigator.userAgent,
          referer: msg.referer || "",
          mimeType: (cached && cached.mime) || ""
        });
        sendResponse(ack);
      } catch (err) {
        sendResponse({ ok: false, message: String(err) });
      }
    })();
    return true;
  }

  if (msg.action === "DOWNLOAD_STREAM") {
    (async () => {
      try {
        const cached = getCachedHeaderMetadata(msg.url);
        const cookies = await getMergedCookies(msg.url, msg.referer);
        const ack = await sendToDesktop({
          type: "add_download",
          requestId: crypto.randomUUID(),
          url: msg.url,
          pageTitle: msg.title || "",
          streamType: msg.streamType || "",
          filename: msg.filename || (cached && cached.filename) || "",
          cookies,
          userAgent: navigator.userAgent,
          referer: msg.referer || "",
          mimeType: msg.mimeType || (cached && cached.mime) || "",
          fileSize: typeof msg.fileSize === "number" && msg.fileSize > 0
            ? msg.fileSize
            : (cached && cached.size > 0 ? cached.size : -1)
        });
        sendResponse(ack);
      } catch (err) {
        sendResponse({ ok: false, message: String(err) });
      }
    })();
    return true;
  }

  return false;
});
