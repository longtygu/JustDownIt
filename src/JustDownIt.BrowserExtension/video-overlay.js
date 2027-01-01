// JustDownIt Floating Corner Video Download Overlay (inspired by MDM's video.js)
// Injects a sleek, isolated Shadow DOM dark frosted-glass split pill on the corner of every
// real <video> (including inside open Shadow DOMs, social feeds, Reels/Shorts, and iframes)
// and <audio controls> across all websites.
(() => {
  const prev = globalThis.__jdiVideoOverlay;
  if (prev && typeof prev.teardown === "function") {
    prev.teardown();
  }
  for (const old of document.querySelectorAll("jdi-video-overlay")) {
    old.remove();
  }

  const MIN_W = 150;
  const MIN_H = 100;
  const MIN_AREA = 18_000;
  const MIN_AUDIO_H = 24;
  const DECORATIVE_LOOP_S = 4;
  const IDLE_MS = 2800;
  const LEAVE_MS = 900;
  const INSET = 10;

  let settings = {
    extensionEnabled: true,
    videoOverlayEnabled: true,
    disabledScanDomains: [],
    disabledOverlayDomains: []
  };

  let activeTarget = null;
  let menuOpen = false;
  let pillHovered = false;
  let idleTimer = null;
  let leaveTimer = null;
  let feedbackTimer = null;
  let rescanTimer = null;
  let cornerPref = "tr"; // "tr" | "tl" | "br" | "bl"
  let destroyed = false;
  let cachedTabStreams = [];
  const hiddenElements = new WeakSet();

  const KNOWN_VIDEO_SITE_RE =
    /(youtube\.com|youtu\.be|tiktok\.com|vimeo\.com|facebook\.com|fb\.watch|bilibili\.com|bilibili\.tv|b23\.tv|iqiyi\.com|iq\.com|youku\.com|v\.qq\.com|wetv\.vip|mgtv\.com|acfun\.cn|sohu\.com|viki\.com|dailymotion\.com|twitch\.tv|x\.com|twitter\.com|instagram\.com|reddit\.com|soundcloud\.com|zingmp3\.vn|nhaccuatui\.com|bandcamp\.com|mixcloud\.com|audiomack\.com|music\.163\.com|y\.qq\.com|podcasts\.apple\.com|chiasenhac\.vn|rumble\.com|odysee\.com|kick\.com|threads\.net|pinterest\.com|linkedin\.com|douyin\.com|xiaohongshu\.com|weibo\.com|nicovideo\.jp|streamable\.com|ok\.ru|vk\.com)/i;

  function normalizeHost(input) {
    if (!input) return "";
    try {
      const h = /^https?:\/\//i.test(input) ? new URL(input).hostname : String(input);
      return h.toLowerCase().replace(/^www\./, "");
    } catch {
      return String(input).toLowerCase().replace(/^www\./, "");
    }
  }

  function isHostInList(host, list) {
    if (!host || !Array.isArray(list)) return false;
    return list.some((entry) => {
      const d = normalizeHost(entry);
      return d && (host === d || host.endsWith("." + d));
    });
  }

  function currentHost() {
    return normalizeHost(window.location.hostname || window.location.href);
  }

  function isOverlayAllowedHere() {
    const host = currentHost();
    if (!settings.extensionEnabled || !settings.videoOverlayEnabled) return false;
    if (isHostInList(host, settings.disabledScanDomains)) return false;
    if (isHostInList(host, settings.disabledOverlayDomains)) return false;
    return true;
  }

  // Recursively collect <video>, Bilibili's custom <bwp-video>, and <audio controls>/<audio src> across light DOM and open Shadow Roots
  // (covers Reddit <shreddit-player>, Vimeo, Bilibili, Cloudflare Stream, custom web players).
  function collectMediaElements(root = document, out = [], depth = 0) {
    if (!root || depth > 8) return out;
    try {
      const media = root.querySelectorAll("video, bwp-video, audio[controls], audio[src]");
      for (const el of media) {
        out.push(el);
      }

      const all = root.querySelectorAll("*");
      for (const el of all) {
        if (el.shadowRoot && el.tagName !== "JDI-VIDEO-OVERLAY") {
          collectMediaElements(el.shadowRoot, out, depth + 1);
        }
      }
    } catch {
      // Ignore inaccessible roots.
    }
    return out;
  }

  function isLikelyBackgroundDecoration(el, rect, style) {
    // Explicit aria-hidden decorative background videos with pointer-events: none
    if (el.getAttribute("aria-hidden") === "true" && style.pointerEvents === "none" && el.muted && el.loop && !el.controls) {
      return true;
    }

    // Tiny silent looping GIF-like clips (<= 4s, no controls, small box) on non-video sites
    const host = currentHost();
    if (
      !KNOWN_VIDEO_SITE_RE.test(host) &&
      el.muted &&
      el.loop &&
      !el.controls &&
      Number.isFinite(el.duration) &&
      el.duration > 0 &&
      el.duration <= DECORATIVE_LOOP_S &&
      Math.max(rect.width, rect.height) < 320
    ) {
      return true;
    }

    return false;
  }

  function isEligibleMedia(el) {
    if (!el || hiddenElements.has(el) || !el.isConnected) return false;
    const tag = el.tagName;
    if (tag !== "VIDEO" && tag !== "AUDIO" && tag !== "BWP-VIDEO") return false;

    const rect = el.getBoundingClientRect();
    if (tag === "AUDIO") {
      return (el.controls || Boolean(el.currentSrc || el.src)) && rect.width >= 120 && rect.height >= MIN_AUDIO_H;
    }

    if (rect.width < MIN_W || rect.height < MIN_H || rect.width * rect.height < MIN_AREA) {
      return false;
    }

    if (rect.bottom <= 0 || rect.top >= window.innerHeight || rect.right <= 0 || rect.left >= window.innerWidth) {
      return false;
    }

    const style = window.getComputedStyle(el);
    if (style.display === "none" || style.visibility === "hidden" || parseFloat(style.opacity || "1") < 0.05) {
      return false;
    }

    if (isLikelyBackgroundDecoration(el, rect, style)) {
      return false;
    }

    return true;
  }

  function normalizeDirectStreamUrl(url) {
    if (!url) return "";
    try {
      const parsed = new URL(url);
      const h = parsed.hostname.toLowerCase();
      if (h.endsWith(".fbcdn.net") || h.endsWith(".cdninstagram.com")) {
        if (parsed.searchParams.has("bytestart") || parsed.searchParams.has("byteend")) {
          parsed.searchParams.delete("bytestart");
          parsed.searchParams.delete("byteend");
          return parsed.toString();
        }
      }
    } catch {
      // Keep original URL.
    }
    return url;
  }

  function isBlankPlaceholderUrl(url) {
    return /(?:1s_blank|blank|empty|spacer)\.mp4(\?|$)/i.test(url || "");
  }

  function extractDomEmbeddedStream() {
    const selectors = [
      '.streaming-server.btn-active[data-link]',
      '.streaming-server.current[data-link]',
      '[data-type="m3u8"][data-link]',
      '[data-type="mpd"][data-link]',
      '[data-link*=".m3u8"]',
      '[data-src*=".m3u8"]',
      '[data-file*=".m3u8"]',
      '[data-m3u8]'
    ];
    for (const sel of selectors) {
      let nodes;
      try {
        nodes = document.querySelectorAll(sel);
      } catch {
        continue;
      }
      for (const node of nodes) {
        const raw =
          node.getAttribute("data-link") ||
          node.getAttribute("data-m3u8") ||
          node.getAttribute("data-src") ||
          node.getAttribute("data-file") ||
          "";
        if (!raw) continue;
        let abs = "";
        try {
          abs = new URL(raw.trim().replace(/^http:\/\//i, window.location.protocol === "https:" ? "https://" : "http://"), window.location.href).href;
        } catch {
          continue;
        }
        if (/^https?:\/\//i.test(abs) && (/\.(m3u8|mpd)(\?|$)/i.test(abs) || node.getAttribute("data-type") === "m3u8")) {
          return abs;
        }
      }
    }
    return "";
  }

  function pickBestSniffedStream(streams, pageUrl) {
    if (!Array.isArray(streams) || streams.length === 0) return null;
    const valid = streams.filter(
      (s) => s && typeof s.url === "string" && /^https?:\/\//i.test(s.url) && s.url !== pageUrl && !isBlankPlaceholderUrl(s.url)
    );
    if (valid.length === 0) return null;

    // Prefer HLS/DASH master playlists first, then direct video files (avoiding tiny .ts/.m4s segment chunks)
    const score = (s) => {
      const u = s.url.toLowerCase();
      if (s.type === "hls" || u.includes(".m3u8")) {
        const isVariant = /\/(?:\d+kb|\d+p|hls|chunklist|tracks)/i.test(u);
        return isVariant ? 98 : 102;
      }
      if (s.type === "dash" || u.includes(".mpd")) return 95;
      if (/\.(ts|m4s)(\?|$)/i.test(u)) return 10;
      if (u.includes(".fbcdn.net/") && u.includes(".mp4")) return 88;
      if (s.type === "video" || /\.(mp4|webm|mkv)(\?|$)/i.test(u)) {
        return 70 + (typeof s.fileSize === "number" && s.fileSize > 1_000_000 ? 15 : 0);
      }
      if (s.type === "audio" || /\.(mp3|m4a|flac|aac|ogg|oga|opus|wav|weba|wma|aiff|alac)(\?|$)/i.test(u)) {
        return 68 + (typeof s.fileSize === "number" && s.fileSize > 250_000 ? 12 : 0);
      }
      return 30;
    };

    valid.sort((a, b) => score(b) - score(a));
    return valid[0];
  }

  function canonicalizePlatformUrl(urlStr, host) {
    if (!urlStr) return "";
    try {
      const u = new URL(urlStr);
      // Bilibili: strip tracking query params while preserving multi-part episode parameter (?p=N)
      if (/(?:^|\.)bilibili\.com$/i.test(host) && /\/video\/(?:BV[0-9A-Za-z]+|av\d+)/i.test(u.pathname)) {
        const part = u.searchParams.get("p");
        u.search = part && /^\d+$/.test(part) ? `?p=${part}` : "";
        u.hash = "";
        return u.toString();
      }
      // Douyin feed/search modal -> canonical direct video permalink
      if (/(?:^|\.)douyin\.com$/i.test(host)) {
        const modalId = u.searchParams.get("modal_id");
        if (modalId && /^\d{15,22}$/.test(modalId)) {
          return `https://www.douyin.com/video/${modalId}`;
        }
      }
    } catch {
      // Keep original URL.
    }
    return urlStr;
  }

  function isSpecificPlatformVideoUrl(urlStr, host) {
    if (!urlStr) return false;
    if (/(?:^|\.)youtube\.com$|^youtu\.be$/i.test(host)) {
      return /(?:[?&]v=[A-Za-z0-9_-]{6,}|\/(?:shorts|live|embed)\/[A-Za-z0-9_-]{6,}|youtu\.be\/[A-Za-z0-9_-]{6,})/i.test(urlStr);
    }
    if (/(?:^|\.)tiktok\.com$/i.test(host)) {
      return /(?:\/@[^/?#]+\/(?:video|photo)\/\d+|\/video\/\d+|\/t\/[A-Za-z0-9]+)/i.test(urlStr);
    }
    if (/(?:^|\.)facebook\.com$|^fb\.watch$/i.test(host)) {
      return /(?:\/reel\/\d+|\/videos\/\d+|[?&]v=\d+|\/share\/[rv]\/|fb\.watch\/)/i.test(urlStr);
    }
    if (/(?:^|\.)instagram\.com$/i.test(host)) {
      return /\/(?:reel|p|tv)\/[A-Za-z0-9_-]+/i.test(urlStr);
    }
    if (/(?:^|\.)(?:x|twitter)\.com$/i.test(host)) {
      return /\/status\/\d+/i.test(urlStr);
    }
    if (/(?:^|\.)reddit\.com$/i.test(host)) {
      return /\/comments\/[a-z0-9]+/i.test(urlStr);
    }
    if (/(?:^|\.)bilibili\.com$|^b23\.tv$/i.test(host)) {
      return /(?:\/video\/(?:BV[0-9A-Za-z]+|av\d+)|\/bangumi\/play\/(?:ep|ss)\d+|\/cheese\/play\/(?:ep|ss)\d+|\/list\/|b23\.tv\/[A-Za-z0-9]+)/i.test(urlStr);
    }
    if (/(?:^|\.)bilibili\.tv$/i.test(host)) {
      return /\/(?:video|play)\/\d+/i.test(urlStr);
    }
    if (/(?:^|\.)iqiyi\.com$/i.test(host)) {
      return /\/(?:v|w|a)_[A-Za-z0-9]+\.html/i.test(urlStr);
    }
    if (/(?:^|\.)iq\.com$/i.test(host)) {
      return /\/(?:play|album)\//i.test(urlStr);
    }
    if (/(?:^|\.)youku\.com$/i.test(host)) {
      return /(?:\/v_show\/id_[A-Za-z0-9=]+|\/mid_video\/id_[A-Za-z0-9=]+|[?&]vid=[A-Za-z0-9=]+)/i.test(urlStr);
    }
    if (/(?:^|\.)v\.qq\.com$/i.test(host)) {
      return /\/x\/(?:cover|page)\/[A-Za-z0-9_-]+/i.test(urlStr);
    }
    if (/(?:^|\.)wetv\.vip$/i.test(host)) {
      return /\/play\/[A-Za-z0-9_-]+/i.test(urlStr);
    }
    if (/(?:^|\.)mgtv\.com$/i.test(host)) {
      return /\/b\/\d+\/\d+\.html/i.test(urlStr);
    }
    if (/(?:^|\.)acfun\.cn$/i.test(host)) {
      return /\/(?:v\/ac\d+|bangumi\/aa\d+)/i.test(urlStr);
    }
    if (/(?:^|\.)sohu\.com$/i.test(host)) {
      return /\/(?:v|n)\/[A-Za-z0-9=_-]+/i.test(urlStr);
    }
    if (/(?:^|\.)viki\.com$/i.test(host)) {
      return /\/videos\/\d+/i.test(urlStr);
    }
    if (/(?:^|\.)douyin\.com$/i.test(host)) {
      return /(?:\/video\/\d+|[?&]modal_id=\d+)/i.test(urlStr);
    }
    if (/(?:^|\.)xiaohongshu\.com$/i.test(host)) {
      return /\/(?:explore|discovery\/item)\/[A-Za-z0-9]+/i.test(urlStr);
    }
    if (/(?:^|\.)soundcloud\.com$/i.test(host)) {
      return /soundcloud\.com\/[^/?#]+\/(?!sets\/?$|tracks\/?$|albums\/?$|reposts\/?$|likes\/?$)[^/?#]+/i.test(urlStr);
    }
    if (/(?:^|\.)zingmp3\.vn$/i.test(host)) {
      return /\/(?:bai-hat|album|playlist|video-clip)\//i.test(urlStr);
    }
    if (/(?:^|\.)nhaccuatui\.com$/i.test(host)) {
      return /\/(?:bai-hat|playlist|video)\//i.test(urlStr);
    }
    if (/(?:^|\.)bandcamp\.com$/i.test(host)) {
      return /\/(?:track|album)\//i.test(urlStr);
    }
    if (/(?:^|\.)mixcloud\.com$/i.test(host)) {
      return /mixcloud\.com\/[^/?#]+\/[^/?#]+/i.test(urlStr);
    }
    if (/(?:^|\.)audiomack\.com$/i.test(host)) {
      return /\/(?:song|album)\//i.test(urlStr);
    }
    return true;
  }

  function resolveFeedCardContext(el, pageUrl, host) {
    let resolvedUrl = "";
    let cardTitle = "";
    if (!el) return { resolvedUrl, cardTitle };

    const isTikTok = /(?:^|\.)tiktok\.com$/i.test(host);
    const isFacebook = /(?:^|\.)facebook\.com$/i.test(host);
    const isInstagram = /(?:^|\.)instagram\.com$/i.test(host);
    const isX = /(?:^|\.)(?:x|twitter)\.com$/i.test(host);
    const isReddit = /(?:^|\.)reddit\.com$/i.test(host);
    const isYouTube = /(?:^|\.)youtube\.com$/i.test(host);

    const toAbs = (href) => {
      try {
        return new URL(href, window.location.origin).href;
      } catch {
        return "";
      }
    };

    let node = el;
    let foundVideoId = "";
    let foundAuthor = "";

    for (let depth = 0; depth < 14 && node && node !== document.body && node !== document.documentElement; depth++) {
      // Check element IDs & data attributes (TikTok uses xgwrapper-0-<19digitId> / data-item-id / data-aweme-id)
      if (isTikTok && !foundVideoId) {
        const idStr = node.id || "";
        const xgMatch = idStr.match(/(?:xgwrapper-\d+-|video[-_])(\d{15,22})/i);
        if (xgMatch) {
          foundVideoId = xgMatch[1];
        } else {
          for (const attr of ["data-item-id", "data-aweme-id", "data-video-id", "data-id"]) {
            const val = node.getAttribute?.(attr) || "";
            if (/^\d{15,22}$/.test(val)) {
              foundVideoId = val;
              break;
            }
          }
        }
      }

      if (typeof node.querySelectorAll === "function") {
        // Extract TikTok author & caption from the active feed card
        if (isTikTok) {
          if (!foundAuthor) {
            const authorEl =
              node.querySelector('[data-e2e="video-author-uniqueid"], [data-e2e="browse-username"], a[href^="/@"]');
            const rawAuthor = authorEl?.getAttribute?.("href")?.match(/\/@([A-Za-z0-9._-]+)/)?.[1] ||
              authorEl?.textContent?.trim()?.replace(/^@/, "");
            if (rawAuthor && /^[A-Za-z0-9._-]+$/.test(rawAuthor)) {
              foundAuthor = rawAuthor;
            }
          }
          if (!cardTitle) {
            const descEl = node.querySelector('[data-e2e="video-desc"], [data-e2e="browse-video-desc"], [data-e2e="new-desc-span"]');
            const txt = descEl?.textContent?.trim();
            if (txt) cardTitle = txt.slice(0, 90);
          }
        }

        // Scan anchor links inside the card for direct video permalinks
        const anchors = node.querySelectorAll("a[href]");
        for (const a of anchors) {
          const href = a.getAttribute("href") || "";
          if (!href || href.startsWith("#") || href.startsWith("javascript:")) continue;
          const abs = toAbs(href);
          if (!abs) continue;

          if (isTikTok && /(?:\/@[^/?#]+\/(?:video|photo)\/\d+|\/video\/\d+)/i.test(abs)) {
            resolvedUrl = abs.split("?")[0];
            break;
          }
          if (isFacebook && /(?:\/reel\/\d+|\/videos\/\d+|[?&]v=\d+|\/share\/[rv]\/)/i.test(abs)) {
            resolvedUrl = abs;
            break;
          }
          if (isInstagram && /\/(?:reel|p|tv)\/[A-Za-z0-9_-]+/i.test(abs)) {
            resolvedUrl = abs.split("?")[0];
            break;
          }
          if (isX && /\/status\/\d+/i.test(abs)) {
            resolvedUrl = abs.split("?")[0];
            break;
          }
          if (isReddit && /\/comments\/[a-z0-9]+/i.test(abs)) {
            resolvedUrl = abs.split("?")[0];
            break;
          }
          if (isYouTube && /(?:\/watch\?v=[A-Za-z0-9_-]{6,}|\/shorts\/[A-Za-z0-9_-]{6,})/i.test(abs)) {
            resolvedUrl = abs;
            break;
          }
        }

        // Also check nested TikTok xgwrapper elements inside the same card
        if (isTikTok && !resolvedUrl && !foundVideoId) {
          const xgEl = node.querySelector('[id*="xgwrapper-"]');
          const m = xgEl?.id?.match(/xgwrapper-\d+-(\d{15,22})/i);
          if (m) foundVideoId = m[1];
        }
      }

      if (resolvedUrl) break;
      node = node.parentElement || (node.getRootNode && node.getRootNode().host) || null;
    }

    if (isTikTok && !resolvedUrl && foundVideoId) {
      const handle = foundAuthor || "_";
      resolvedUrl = `https://www.tiktok.com/@${handle}/video/${foundVideoId}`;
    }

    if (isTikTok && !cardTitle && foundAuthor) {
      cardTitle = `TikTok @${foundAuthor}`;
    }

    return { resolvedUrl, cardTitle };
  }

  function extractMediaPayload(el, sniffedStreams = cachedTabStreams) {
    const pageUrl = window.location.href;
    const host = window.location.hostname;
    const isYouTube = /(?:^|\.)youtube\.com$|^youtu\.be$/i.test(host);
    const ytTitle = document.querySelector(
      "h1.ytd-watch-metadata yt-formatted-string, ytd-watch-metadata h1, h1.video-title, .player-title h1, h1.video_title"
    )?.textContent?.trim();
    const ogTitle = document.querySelector('meta[property="og:title"]')?.getAttribute("content")?.trim();
    let title = (ytTitle || ogTitle || document.title || "")
      .replace(/(?:\s*-\s*YouTube|_哔哩哔哩_bilibili|\s*[-_]\s*(?:爱奇艺|iQIYI|优酷|Youku|腾讯视频|WeTV|芒果TV))$/i, "")
      .trim();

    let directUrl = "";
    if (el) {
      const candidates = [el.currentSrc, el.src];
      try {
        for (const srcEl of el.querySelectorAll("source")) {
          if (srcEl.src) candidates.push(srcEl.src);
        }
      } catch {
        // Ignore.
      }
      for (const cand of candidates) {
        if (typeof cand === "string" && /^https?:\/\//i.test(cand) && !cand.startsWith("blob:") && !isBlankPlaceholderUrl(cand)) {
          directUrl = normalizeDirectStreamUrl(cand);
          break;
        }
      }
    }

    const isFacebookStory = /(?:^|\.)facebook\.com$/i.test(host) && /\/stories\//i.test(pageUrl);
    const isKnownVideoSite = isYouTube || KNOWN_VIDEO_SITE_RE.test(host);
    // Only treat the webpage URL itself as a canonical yt-dlp target on known major video platforms.
    // Generic movie/anime streaming sites (e.g. Motchill / OphimCMS / JWPlayer) must prefer sniffed HLS/DASH/MP4 streams.
    const hasSpecificPageUrl = isKnownVideoSite && !isFacebookStory && isSpecificPlatformVideoUrl(pageUrl, host);

    let canonicalPlatformUrl = hasSpecificPageUrl ? canonicalizePlatformUrl(pageUrl, host) : "";
    if (isKnownVideoSite && !hasSpecificPageUrl && !isFacebookStory) {
      const card = resolveFeedCardContext(el, pageUrl, host);
      if (card.resolvedUrl) {
        canonicalPlatformUrl = card.resolvedUrl;
      }
      if (card.cardTitle) {
        title = card.cardTitle;
      }
    }

    // Query sniffed HLS/DASH/MP4 stream fallback whenever we have no direct video permalink
    let sniffedBest = null;
    if (!canonicalPlatformUrl && !directUrl) {
      sniffedBest = pickBestSniffedStream(sniffedStreams, pageUrl);
    }

    // Also inspect DOM data-link / data-m3u8 attributes (covers OphimCMS/Motchill/KKPhim before/during playback)
    if (!canonicalPlatformUrl && !directUrl && !sniffedBest) {
      const domStream = extractDomEmbeddedStream();
      if (domStream) {
        directUrl = domStream;
      }
    }

    let targetUrl;
    let streamType;
    let isDirectFile = false;

    if (canonicalPlatformUrl) {
      targetUrl = canonicalPlatformUrl;
      streamType = isYouTube ? "youtube" : "media";
    } else if (directUrl) {
      targetUrl = directUrl;
      const isPlaylist = /\.(m3u8|mpd)(\?|$)/i.test(directUrl);
      streamType = isPlaylist ? (directUrl.toLowerCase().includes(".mpd") ? "dash" : "hls") : "video";
      isDirectFile = !isPlaylist;
    } else if (sniffedBest) {
      targetUrl = sniffedBest.url;
      streamType = sniffedBest.type || "media";
      isDirectFile = streamType === "video" && !/\.(m3u8|mpd)(\?|$)/i.test(targetUrl);
    } else {
      targetUrl = pageUrl;
      streamType = "media";
    }

    return {
      url: targetUrl,
      directUrl,
      sniffedBest,
      pageUrl,
      title: title || "Video",
      streamType,
      isDirectFile,
      isKnownVideoSite,
      hasCanonicalUrl: Boolean(canonicalPlatformUrl)
    };
  }

  function queryTabStreams() {
    return new Promise((resolve) => {
      try {
        chrome.runtime.sendMessage({ action: "GET_TAB_STREAMS" }, (res) => {
          if (!chrome.runtime.lastError && res && Array.isArray(res.streams)) {
            cachedTabStreams = res.streams;
            resolve(res.streams);
          } else {
            resolve(cachedTabStreams);
          }
        });
      } catch {
        resolve(cachedTabStreams);
      }
    });
  }

  // Create isolated Shadow DOM floating host
  const hostEl = document.createElement("jdi-video-overlay");
  hostEl.style.cssText =
    "position:fixed;z-index:2147483647;top:0;left:0;pointer-events:none;display:none;transition:opacity 180ms ease;";
  const shadow = hostEl.attachShadow({ mode: "closed" });

  shadow.innerHTML = `
    <style>
      :host { all: initial; font-family: "Segoe UI", system-ui, -apple-system, sans-serif; }
      .wrap { position: relative; pointer-events: auto; user-select: none; }
      .pill {
        display: inline-flex; align-items: stretch;
        background: rgba(15, 20, 30, 0.88);
        backdrop-filter: blur(12px); -webkit-backdrop-filter: blur(12px);
        border: 1px solid rgba(255, 255, 255, 0.16);
        border-radius: 999px;
        box-shadow: 0 6px 20px rgba(0, 0, 0, 0.45);
        color: #f3f6fc; font-size: 12px; font-weight: 600;
        overflow: hidden; transition: border-color 140ms ease, background 140ms ease, transform 140ms ease;
      }
      .pill:hover { border-color: rgba(56, 189, 248, 0.65); background: rgba(18, 25, 38, 0.96); }
      .pill.ok { border-color: rgba(74, 222, 128, 0.7); background: rgba(16, 60, 36, 0.94); }
      .pill.err { border-color: rgba(248, 113, 113, 0.7); background: rgba(75, 22, 26, 0.94); }
      .btn-main, .btn-caret {
        appearance: none; border: none; background: transparent; color: inherit;
        font: inherit; cursor: pointer; display: inline-flex; align-items: center; gap: 6px;
        transition: background 120ms ease;
      }
      .btn-main { padding: 6px 10px 6px 11px; }
      .btn-main:hover, .btn-caret:hover { background: rgba(255, 255, 255, 0.1); }
      .btn-caret {
        padding: 6px 9px 6px 7px;
        border-left: 1px solid rgba(255, 255, 255, 0.14);
        font-size: 10px;
      }
      .dot {
        width: 8px; height: 8px; border-radius: 50%;
        background: linear-gradient(135deg, #38bdf8, #2563eb);
        box-shadow: 0 0 8px rgba(56, 189, 248, 0.8);
        flex-shrink: 0;
      }
      .pill.ok .dot { background: #4ade80; box-shadow: 0 0 8px rgba(74, 222, 128, 0.85); }
      .pill.err .dot { background: #f87171; box-shadow: 0 0 8px rgba(248, 113, 113, 0.85); }
      .menu {
        position: absolute; top: calc(100% + 6px); right: 0;
        min-width: 248px; max-width: 320px;
        background: rgba(15, 20, 30, 0.96);
        backdrop-filter: blur(16px); -webkit-backdrop-filter: blur(16px);
        border: 1px solid rgba(148, 163, 184, 0.25);
        border-radius: 11px; padding: 5px;
        box-shadow: 0 12px 32px rgba(0, 0, 0, 0.58);
        display: none; flex-direction: column; gap: 2px;
      }
      .menu.open { display: flex; }
      .menu.align-left { right: auto; left: 0; }
      .menu.open-up { top: auto; bottom: calc(100% + 6px); }
      .menu-head {
        padding: 5px 8px 6px 8px; font-size: 11px; color: #94a3b8;
        border-bottom: 1px solid rgba(148, 163, 184, 0.16);
        margin-bottom: 3px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
      }
      .menu-item {
        appearance: none; border: none; background: transparent; color: #e2e8f0;
        font-family: inherit; font-size: 12px; font-weight: 500;
        text-align: left; padding: 7px 9px; border-radius: 7px;
        cursor: pointer; display: flex; align-items: center; justify-content: space-between; gap: 10px;
        transition: background 110ms ease, color 110ms ease;
      }
      .menu-item:hover { background: rgba(56, 189, 248, 0.18); color: #ffffff; }
      .menu-item.muted { color: #94a3b8; font-size: 11.5px; }
      .menu-item.muted:hover { background: rgba(248, 113, 113, 0.16); color: #fecaca; }
      .badge {
        font-size: 9.5px; font-weight: 700; padding: 1px 6px; border-radius: 999px;
        background: rgba(56, 189, 248, 0.2); color: #7dd3fc; flex-shrink: 0;
      }
      .badge.audio { background: rgba(168, 85, 247, 0.22); color: #d8b4fe; }
      .badge.best { background: rgba(34, 197, 94, 0.22); color: #86efac; }
      .sep { height: 1px; background: rgba(148, 163, 184, 0.16); margin: 3px 4px; }
      .corner-row {
        display: flex; align-items: center; justify-content: space-between;
        padding: 4px 8px; font-size: 10.5px; color: #94a3b8;
      }
      .corner-btns { display: inline-flex; gap: 3px; }
      .corner-btn {
        appearance: none; border: 1px solid rgba(148, 163, 184, 0.25);
        background: rgba(30, 41, 59, 0.7); color: #cbd5e1;
        border-radius: 5px; font-size: 10px; padding: 2px 5px; cursor: pointer;
      }
      .corner-btn.active, .corner-btn:hover { border-color: #38bdf8; color: #fff; background: rgba(37, 99, 235, 0.45); }
    </style>
    <div class="wrap" id="jdi-wrap">
      <div class="pill" id="jdi-pill">
        <button class="btn-main" id="jdi-main-btn" type="button" title="Tải video này bằng JustDownIt">
          <span class="dot"></span>
          <span id="jdi-label">⬇ Tải video</span>
        </button>
        <button class="btn-caret" id="jdi-caret-btn" type="button" title="Chọn định dạng tải">▾</button>
      </div>
      <div class="menu" id="jdi-menu"></div>
    </div>
  `;

  const wrapEl = shadow.getElementById("jdi-wrap");
  const pillEl = shadow.getElementById("jdi-pill");
  const mainBtn = shadow.getElementById("jdi-main-btn");
  const caretBtn = shadow.getElementById("jdi-caret-btn");
  const labelEl = shadow.getElementById("jdi-label");
  const menuEl = shadow.getElementById("jdi-menu");

  // Prevent host video players from intercepting pointerdown/mousedown and swallowing clicks
  for (const evtName of ["pointerdown", "mousedown", "touchstart"]) {
    wrapEl.addEventListener(evtName, (e) => {
      e.stopPropagation();
    });
  }

  function setFeedback(text, kind) {
    clearTimeout(feedbackTimer);
    labelEl.textContent = text;
    pillEl.classList.remove("ok", "err");
    if (kind) pillEl.classList.add(kind);
    feedbackTimer = setTimeout(() => {
      pillEl.classList.remove("ok", "err");
      labelEl.textContent = "⬇ Tải video";
    }, 3000);
  }

  async function triggerDownload(formatPreset, overrideUrl = "", overrideType = "") {
    if (!activeTarget) return;

    closeMenu();
    setFeedback("Đang gửi...", null);

    let streams = cachedTabStreams;
    const initial = extractMediaPayload(activeTarget, streams);
    // Query freshly sniffed HLS/DASH/MP4 streams whenever there is no canonical permalink or direct <video src>
    if (!overrideUrl && !initial.hasCanonicalUrl && !initial.directUrl) {
      streams = await queryTabStreams();
    }

    const payload = extractMediaPayload(activeTarget, streams);
    const finalUrl = overrideUrl || payload.url;
    const finalType = overrideType || (payload.isDirectFile && (!formatPreset || formatPreset === "direct") ? "video" : payload.streamType);
    const finalPreset = formatPreset || (payload.isDirectFile ? "direct" : "picker");

    try {
      chrome.runtime.sendMessage(
        {
          action: "DOWNLOAD_VIDEO_OVERLAY",
          url: finalUrl,
          title: payload.title,
          referer: payload.pageUrl,
          streamType: finalType,
          formatPreset: finalPreset
        },
        (ack) => {
          if (chrome.runtime.lastError || !ack || !ack.ok) {
            const msg = ack?.message ? `! ${String(ack.message).slice(0, 26)}` : "! Chưa kết nối app";
            setFeedback(msg, "err");
          } else {
            setFeedback("✓ Đã gửi JustDownIt", "ok");
          }
        }
      );
    } catch {
      setFeedback("! Tải lại trang", "err");
    }
  }

  function buildMenu(sniffedStreams) {
    if (!activeTarget) return;
    const payload = extractMediaPayload(activeTarget, sniffedStreams);
    menuEl.innerHTML = "";

    const head = document.createElement("div");
    head.className = "menu-head";
    head.textContent = payload.title || "JustDownIt Video";
    head.title = payload.title || "";
    menuEl.appendChild(head);

    const addOption = (label, badgeText, badgeClass, onClick, isMuted = false) => {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = isMuted ? "menu-item muted" : "menu-item";
      const span = document.createElement("span");
      span.textContent = label;
      btn.appendChild(span);
      if (badgeText) {
        const b = document.createElement("span");
        b.className = `badge ${badgeClass || ""}`;
        b.textContent = badgeText;
        btn.appendChild(b);
      }
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        onClick();
      });
      menuEl.appendChild(btn);
    };

    const addSep = () => {
      const sep = document.createElement("div");
      sep.className = "sep";
      menuEl.appendChild(sep);
    };

    const isAudioTarget =
      (activeTarget && activeTarget.tagName === "AUDIO") ||
      payload.streamType === "audio" ||
      /\.(mp3|m4a|flac|aac|ogg|oga|opus|wav|weba)(\?|$)/i.test(payload.url || "");

    if (payload.isDirectFile) {
      const extBadge = (payload.url.match(/\.(mp4|webm|mkv|mp3|m4a|flac|ogg|opus|wav|aac)(\?|$)/i)?.[1] || (isAudioTarget ? "AUDIO" : "MP4")).toUpperCase();
      addOption(isAudioTarget ? "Tải tệp âm thanh trực tiếp" : "Tải tệp video trực tiếp", extBadge, isAudioTarget ? "audio" : "best", () =>
        triggerDownload("direct", payload.url, isAudioTarget ? "audio" : "video")
      );
    } else if (payload.sniffedBest) {
      const tag = (payload.sniffedBest.type || "STREAM").toUpperCase();
      addOption(`Tải luồng phát hiện (${tag})`, tag, payload.sniffedBest.type === "audio" ? "audio" : "best", () =>
        triggerDownload(
          payload.sniffedBest.type === "hls" || payload.sniffedBest.type === "dash" ? "best" : "direct",
          payload.sniffedBest.url,
          payload.sniffedBest.type || "media"
        )
      );
    }

    if (!isAudioTarget) {
      addOption("Chất lượng cao nhất (Auto Best)", "BEST", "best", () => triggerDownload("best"));
      addOption("Tải Video Full HD", "1080p", "", () => triggerDownload("1080p"));
      addOption("Tải Video HD nhẹ", "720p", "", () => triggerDownload("720p"));
    }
    addOption("Chỉ tải âm thanh MP3", "MP3", "audio", () => triggerDownload("mp3"));
    addOption("Chỉ tải âm thanh M4A", "M4A", "audio", () => triggerDownload("m4a"));
    if (isAudioTarget) {
      addOption("Tải âm thanh Lossless FLAC", "FLAC", "audio", () => triggerDownload("flac"));
    }
    addOption("Mở bảng chọn chất lượng & phụ đề...", "yt-dlp", "", () => triggerDownload("picker"));

    if (Array.isArray(sniffedStreams) && sniffedStreams.length > 0) {
      const extras = sniffedStreams.filter((s) => s.url && s.url !== payload.url && !/\.(ts|m4s)(\?|$)/i.test(s.url)).slice(0, 4);
      if (extras.length > 0) {
        addSep();
        for (const s of extras) {
          const shortName = (s.title || s.filename || s.url.split("/").pop() || "Stream").slice(0, 26);
          addOption(`Luồng: ${shortName}`, (s.type || "STREAM").toUpperCase(), "", () =>
            triggerDownload(s.type === "hls" || s.type === "dash" ? "best" : "direct", s.url, s.type || "video")
          );
        }
      }
    }

    addSep();

    // Corner position switcher
    const cornerRow = document.createElement("div");
    cornerRow.className = "corner-row";
    const cLabel = document.createElement("span");
    cLabel.textContent = "Vị trí góc:";
    cornerRow.appendChild(cLabel);
    const cBtns = document.createElement("div");
    cBtns.className = "corner-btns";
    for (const [code, text] of [["tl", "↖"], ["tr", "↗"], ["bl", "↙"], ["br", "↘"]]) {
      const cb = document.createElement("button");
      cb.type = "button";
      cb.className = `corner-btn${cornerPref === code ? " active" : ""}`;
      cb.textContent = text;
      cb.addEventListener("click", (e) => {
        e.stopPropagation();
        cornerPref = code;
        saveCornerPref(code);
        positionOverlay();
        buildMenu(sniffedStreams);
      });
      cBtns.appendChild(cb);
    }
    cornerRow.appendChild(cBtns);
    menuEl.appendChild(cornerRow);

    addSep();
    addOption("Ẩn nút trên video này", "", "", () => {
      if (activeTarget) hiddenElements.add(activeTarget);
      hideOverlay();
    }, true);
    addOption(`Tắt nút nổi trên ${currentHost()}`, "", "", () => {
      const host = currentHost();
      if (host) {
        chrome.runtime.sendMessage({ action: "DISABLE_OVERLAY_SITE", host });
        settings.disabledOverlayDomains = [...(settings.disabledOverlayDomains || []), host];
      }
      hideOverlay();
    }, true);
  }

  function openMenu() {
    menuOpen = true;
    clearTimeout(idleTimer);
    clearTimeout(leaveTimer);
    hostEl.style.opacity = "1";
    buildMenu(cachedTabStreams);
    menuEl.classList.toggle("align-left", cornerPref === "tl" || cornerPref === "bl");
    menuEl.classList.toggle("open-up", cornerPref === "bl" || cornerPref === "br");
    menuEl.classList.add("open");

    queryTabStreams().then((streams) => {
      if (menuOpen) {
        buildMenu(streams);
      }
    });
  }

  function closeMenu() {
    menuOpen = false;
    menuEl.classList.remove("open");
  }

  function positionOverlay() {
    if (!activeTarget || !isEligibleMedia(activeTarget)) {
      hideOverlay();
      return;
    }

    const rect = activeTarget.getBoundingClientRect();
    if (rect.bottom < 0 || rect.top > window.innerHeight || rect.right < 0 || rect.left > window.innerWidth) {
      hideOverlay();
      return;
    }

    // Mount inside fullscreen element if active, else document.documentElement
    const mountParent = document.fullscreenElement || document.documentElement;
    if (mountParent && hostEl.parentNode !== mountParent) {
      mountParent.appendChild(hostEl);
    }

    hostEl.style.display = "block";
    const pillRect = pillEl.getBoundingClientRect();
    const pw = pillRect.width || 118;
    const ph = pillRect.height || 30;

    let x = rect.right - pw - INSET;
    let y = rect.top + INSET;
    if (cornerPref === "tl") {
      x = rect.left + INSET;
      y = rect.top + INSET;
    } else if (cornerPref === "bl") {
      x = rect.left + INSET;
      y = rect.bottom - ph - 48; // keep clear of native player control bar
    } else if (cornerPref === "br") {
      x = rect.right - pw - INSET;
      y = rect.bottom - ph - 48;
    }

    x = Math.max(6, Math.min(window.innerWidth - pw - 6, x));
    y = Math.max(6, Math.min(window.innerHeight - ph - 6, y));

    hostEl.style.left = `${Math.round(x)}px`;
    hostEl.style.top = `${Math.round(y)}px`;
  }

  function showForTarget(target, softIdle = false) {
    if (!isOverlayAllowedHere() || !isEligibleMedia(target)) return;
    if (activeTarget !== target) {
      closeMenu();
      activeTarget = target;
    }
    clearTimeout(leaveTimer);
    clearTimeout(idleTimer);
    positionOverlay();
    hostEl.style.opacity = softIdle ? "0.72" : "1";

    idleTimer = setTimeout(() => {
      if (!pillHovered && !menuOpen) {
        hostEl.style.opacity = "0.52";
      }
    }, IDLE_MS);
  }

  function hideOverlay() {
    closeMenu();
    clearTimeout(idleTimer);
    clearTimeout(leaveTimer);
    hostEl.style.display = "none";
    activeTarget = null;
  }

  function findMediaAtPoint(x, y) {
    const candidates = collectMediaElements();
    let best = null;
    let bestArea = Infinity;
    for (const el of candidates) {
      if (!isEligibleMedia(el)) continue;
      const r = el.getBoundingClientRect();
      if (x >= r.left && x <= r.right && y >= r.top && y <= r.bottom) {
        const area = r.width * r.height;
        if (area < bestArea) {
          bestArea = area;
          best = el;
        }
      }
    }
    return best;
  }

  function findPrimaryVisibleMedia() {
    const candidates = collectMediaElements();
    let best = null;
    let bestScore = -1;
    for (const el of candidates) {
      if (!isEligibleMedia(el)) continue;
      const r = el.getBoundingClientRect();
      const visW = Math.max(0, Math.min(r.right, window.innerWidth) - Math.max(r.left, 0));
      const visH = Math.max(0, Math.min(r.bottom, window.innerHeight) - Math.max(r.top, 0));
      const visArea = visW * visH;
      if (visArea < MIN_AREA) continue;

      const isPlaying = !el.paused && !el.ended && el.readyState >= 2;
      const hasSrc = Boolean(el.currentSrc || el.src || el.querySelector("source"));
      const score = visArea + (isPlaying ? 5_000_000 : 0) + (hasSrc ? 100_000 : 0);
      if (score > bestScore) {
        bestScore = score;
        best = el;
      }
    }
    return best;
  }

  function scanAndAttachPrimary() {
    if (destroyed || !isOverlayAllowedHere() || pillHovered || menuOpen) return;
    if (activeTarget && isEligibleMedia(activeTarget)) {
      positionOverlay();
      return;
    }
    const primary = findPrimaryVisibleMedia();
    if (primary) {
      showForTarget(primary, true);
    } else if (activeTarget) {
      hideOverlay();
    }
  }

  function scheduleRescan(delayMs = 350) {
    if (destroyed) return;
    clearTimeout(rescanTimer);
    rescanTimer = setTimeout(scanAndAttachPrimary, delayMs);
  }

  mainBtn.addEventListener("click", (e) => {
    e.stopPropagation();
    // Pass empty formatPreset so triggerDownload first refreshes sniffed streams (e.g. Facebook Stories fbcdn MP4)
    // and automatically picks "direct" for direct MP4/CDN streams or "picker" for platform pages.
    triggerDownload("");
  });

  caretBtn.addEventListener("click", (e) => {
    e.stopPropagation();
    if (menuOpen) {
      closeMenu();
    } else {
      openMenu();
    }
  });

  hostEl.addEventListener("mouseenter", () => {
    pillHovered = true;
    clearTimeout(idleTimer);
    clearTimeout(leaveTimer);
    hostEl.style.opacity = "1";
  });

  hostEl.addEventListener("mouseleave", () => {
    pillHovered = false;
    if (!menuOpen) {
      leaveTimer = setTimeout(() => {
        if (!pillHovered && !menuOpen) {
          // Keep gently visible if active media is still eligible, so users on any site always spot it
          if (activeTarget && isEligibleMedia(activeTarget)) {
            hostEl.style.opacity = "0.52";
          } else {
            hideOverlay();
          }
        }
      }, LEAVE_MS);
    }
  });

  let lastMoveTick = 0;
  function onPointerMove(e) {
    if (destroyed || !isOverlayAllowedHere()) return;
    const now = performance.now();
    if (now - lastMoveTick < 75) return;
    lastMoveTick = now;

    if (pillHovered || menuOpen) return;
    const hit = findMediaAtPoint(e.clientX, e.clientY);
    if (hit) {
      showForTarget(hit, false);
    } else if (activeTarget && !pillHovered && !menuOpen) {
      clearTimeout(leaveTimer);
      leaveTimer = setTimeout(() => {
        if (!pillHovered && !menuOpen) {
          if (activeTarget && isEligibleMedia(activeTarget)) {
            hostEl.style.opacity = "0.45";
          } else {
            hideOverlay();
          }
        }
      }, LEAVE_MS);
    }
  }

  function onDocumentClick(e) {
    if (menuOpen && e.target !== hostEl) {
      closeMenu();
    }
  }

  function onScrollOrResize() {
    if (activeTarget && hostEl.style.display !== "none") {
      positionOverlay();
    } else {
      scheduleRescan(220);
    }
  }

  function onMediaEventCapture(e) {
    if (destroyed || !isOverlayAllowedHere()) return;
    const target = (typeof e.composedPath === "function" ? e.composedPath()[0] : null) || e.target;
    if (target && isEligibleMedia(target)) {
      showForTarget(target, false);
    } else {
      scheduleRescan(250);
    }
  }

  function saveCornerPref(corner) {
    try {
      const host = currentHost();
      if (!host) return;
      chrome.storage.local.get("jdiOverlayCorners", (res) => {
        const map = (res && res.jdiOverlayCorners) || {};
        map[host] = corner;
        chrome.storage.local.set({ jdiOverlayCorners: map });
      });
    } catch {
      // Ignore storage errors.
    }
  }

  function loadSettings() {
    try {
      chrome.storage.local.get(["jdiConfig", "jdiOverlayCorners"], (res) => {
        if (res && res.jdiConfig) {
          settings = {
            extensionEnabled: res.jdiConfig.extensionEnabled ?? true,
            videoOverlayEnabled: res.jdiConfig.videoOverlayEnabled ?? true,
            disabledScanDomains: res.jdiConfig.disabledScanDomains || [],
            disabledOverlayDomains: res.jdiConfig.disabledOverlayDomains || []
          };
          if (!isOverlayAllowedHere()) {
            hideOverlay();
          } else {
            scheduleRescan(200);
          }
        }
        const host = currentHost();
        if (res && res.jdiOverlayCorners && res.jdiOverlayCorners[host]) {
          cornerPref = res.jdiOverlayCorners[host];
        }
      });
    } catch {
      // Ignore if context invalidated.
    }
  }

  function onStorageChanged(changes, area) {
    if (area === "local" && changes.jdiConfig && changes.jdiConfig.newValue) {
      const s = changes.jdiConfig.newValue;
      settings = {
        extensionEnabled: s.extensionEnabled ?? true,
        videoOverlayEnabled: s.videoOverlayEnabled ?? true,
        disabledScanDomains: s.disabledScanDomains || [],
        disabledOverlayDomains: s.disabledOverlayDomains || []
      };
      if (!isOverlayAllowedHere()) {
        hideOverlay();
      } else {
        scheduleRescan(150);
      }
    }
  }

  const mutationObserver = new MutationObserver(() => {
    scheduleRescan(450);
  });
  try {
    if (document.documentElement) {
      mutationObserver.observe(document.documentElement, { childList: true, subtree: true });
    }
  } catch {
    // Ignore observer errors in restricted frames.
  }

  window.addEventListener("pointermove", onPointerMove, true);
  window.addEventListener("click", onDocumentClick, true);
  window.addEventListener("scroll", onScrollOrResize, true);
  window.addEventListener("resize", onScrollOrResize, true);
  document.addEventListener("fullscreenchange", onScrollOrResize, true);
  document.addEventListener("play", onMediaEventCapture, true);
  document.addEventListener("playing", onMediaEventCapture, true);
  document.addEventListener("loadedmetadata", onMediaEventCapture, true);
  document.addEventListener("canplay", onMediaEventCapture, true);
  try {
    chrome.storage.onChanged.addListener(onStorageChanged);
  } catch {
    // Ignore.
  }

  loadSettings();
  // Detect videos that already started playing before document_idle
  scheduleRescan(250);
  setTimeout(() => scheduleRescan(0), 1400);

  globalThis.__jdiVideoOverlay = {
    teardown() {
      destroyed = true;
      clearTimeout(rescanTimer);
      mutationObserver.disconnect();
      hideOverlay();
      hostEl.remove();
      window.removeEventListener("pointermove", onPointerMove, true);
      window.removeEventListener("click", onDocumentClick, true);
      window.removeEventListener("scroll", onScrollOrResize, true);
      window.removeEventListener("resize", onScrollOrResize, true);
      document.removeEventListener("fullscreenchange", onScrollOrResize, true);
      document.removeEventListener("play", onMediaEventCapture, true);
      document.removeEventListener("playing", onMediaEventCapture, true);
      document.removeEventListener("loadedmetadata", onMediaEventCapture, true);
      document.removeEventListener("canplay", onMediaEventCapture, true);
      try {
        chrome.storage.onChanged.removeListener(onStorageChanged);
      } catch {
        // Ignore.
      }
    }
  };
})();
