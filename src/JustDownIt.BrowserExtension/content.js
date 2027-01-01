// JustDownIt content script:
// 1. Tracks Alt/Ctrl modifier clicks so holding Alt or Ctrl bypasses JustDownIt and uses browser native downloads.
// 2. Extracts rich video title, thumbnail, duration, and HTML5 video sources for visual preview cards in the popup.
(function () {
  function reportBypass(event) {
    if (event.altKey || event.ctrlKey || event.metaKey) {
      try {
        chrome.runtime.sendMessage({ action: "MARK_BYPASS", durationMs: 2500 });
      } catch {
        // Ignore if service worker is waking up.
      }
    }
  }

  window.addEventListener("mousedown", reportBypass, true);
  window.addEventListener("click", reportBypass, true);

  function extractYouTubeVideoId(urlStr) {
    try {
      const u = new URL(urlStr);
      const host = u.hostname.toLowerCase();
      if (host.includes("youtube.com")) {
        const v = u.searchParams.get("v");
        if (v) return v;
        const m = u.pathname.match(/\/(?:shorts|embed|live)\/([A-Za-z0-9_-]{6,})/);
        if (m) return m[1];
      } else if (host === "youtu.be") {
        const seg = u.pathname.replace(/^\/+/, "").split("/")[0];
        if (seg) return seg;
      }
    } catch {
      // Ignore invalid URL.
    }
    return "";
  }

  function formatDuration(seconds) {
    if (typeof seconds !== "number" || !Number.isFinite(seconds) || seconds <= 0) {
      return "";
    }
    const total = Math.floor(seconds);
    const hrs = Math.floor(total / 3600);
    const mins = Math.floor((total % 3600) / 60);
    const secs = total % 60;
    const pad = (n) => String(n).padStart(2, "0");
    return hrs > 0 ? `${hrs}:${pad(mins)}:${pad(secs)}` : `${mins}:${pad(secs)}`;
  }

  function getMetaContent(selector) {
    try {
      const el = document.querySelector(selector);
      return el?.getAttribute("content")?.trim() || "";
    } catch {
      return "";
    }
  }

  function collectMediaDeep(root = document, out = [], depth = 0) {
    if (!root || depth > 8) return out;
    try {
      for (const m of root.querySelectorAll("video, bwp-video, audio")) {
        out.push(m);
      }
      for (const el of root.querySelectorAll("*")) {
        if (el.shadowRoot && el.tagName !== "JDI-VIDEO-OVERLAY") {
          collectMediaDeep(el.shadowRoot, out, depth + 1);
        }
      }
    } catch {
      // Ignore inaccessible shadow roots.
    }
    return out;
  }

  function classifyMediaUrl(candidate, tagName = "") {
    const lower = (candidate || "").toLowerCase();
    if (/\.m3u8(\?|$)/i.test(lower)) return { type: "hls", mime: "application/vnd.apple.mpegurl" };
    if (/\.mpd(\?|$)/i.test(lower)) return { type: "dash", mime: "application/dash+xml" };
    if (/\.(mp3|m4a|flac|aac|ogg|oga|opus|wav|weba|wma|aiff|alac)(\?|$)/i.test(lower) || tagName === "AUDIO") {
      return { type: "audio", mime: "audio/mpeg" };
    }
    return { type: "video", mime: "video/mp4" };
  }

  function collectJsonLdMediaUrls() {
    const urls = [];
    try {
      const scripts = document.querySelectorAll('script[type="application/ld+json"]');
      for (const s of scripts) {
        const text = s.textContent || "";
        if (!text || text.length > 200_000) continue;
        const matches = text.matchAll(/"(?:contentUrl|embedUrl)"\s*:\s*"(https?:\\\/\\\/[^"]+|https?:\/\/[^"]+)"/gi);
        for (const m of matches) {
          const raw = (m[1] || "").replace(/\\\//g, "/");
          if (/\.(m3u8|mpd|mp4|webm|mp3|m4a|flac|ogg|opus|wav|aac|wma|aiff|alac)(\?|$)/i.test(raw)) {
            urls.push(raw);
          }
        }
      }
    } catch {
      // Ignore malformed JSON-LD.
    }
    return urls;
  }

  function collectPerformanceMediaUrls() {
    const urls = [];
    try {
      const entries = performance.getEntriesByType?.("resource") || [];
      for (const entry of entries) {
        const u = entry?.name || "";
        if (!/^https?:\/\//i.test(u)) continue;
        if (/(?:1s_blank|blank|empty|spacer)\.mp4(\?|$)/i.test(u)) continue;
        if (/\.(m3u8|mpd|mp4|m4v|webm|mp3|m4a|flac|ogg|oga|opus|wav|aac|wma|aiff|alac)(\?|$)/i.test(u)) {
          if (!/(?:seg[-_]?\d+|chunk[-_]?\d+|frag[-_]?\d+)\.(?:aac|m4s|ts)(\?|$)/i.test(u)) {
            urls.push(u);
          }
        }
      }
    } catch {
      // Ignore restricted performance API.
    }
    return urls.slice(-12);
  }

  function collectPageMediaMetadata() {
    const pageUrl = window.location.href;
    const host = window.location.hostname.toLowerCase();
    const ytId = extractYouTubeVideoId(pageUrl);

    const ytTitleEl = document.querySelector(
      "h1.ytd-watch-metadata yt-formatted-string, ytd-watch-metadata h1, h1.video-title, h1.video_title, h1.soundTitle__title span, .zm-song-info .song-title"
    );
    const rawTitle =
      (ytTitleEl && ytTitleEl.textContent && ytTitleEl.textContent.trim()) ||
      getMetaContent('meta[property="og:title"]') ||
      getMetaContent('meta[name="twitter:title"]') ||
      document.title ||
      "";
    const title = rawTitle
      .replace(/(?:\s*-\s*YouTube|_哔哩哔哩_bilibili|\s*[-_|]\s*(?:爱奇艺|iQIYI|优酷|Youku|腾讯视频|WeTV|芒果TV|SoundCloud|Zing MP3|NhacCuaTui))$/i, "")
      .trim();

    const mediaEls = collectMediaDeep();
    const videos = mediaEls.filter((m) => m.tagName !== "AUDIO");
    const audios = mediaEls.filter((m) => m.tagName === "AUDIO");
    let poster = "";
    let duration = "";
    const directSources = [];

    const pushDirectSource = (candidate, quality = "", tagName = "") => {
      if (
        !/^https?:\/\//i.test(candidate) ||
        /(?:1s_blank|blank|empty|spacer)\.mp4(\?|$)/i.test(candidate) ||
        directSources.some((d) => d.url === candidate)
      ) {
        return;
      }
      const kind = classifyMediaUrl(candidate, tagName);
      directSources.push({
        url: candidate,
        type: kind.type,
        quality,
        mime: kind.mime
      });
    };

    for (const m of mediaEls) {
      if (!poster && m.poster && /^https?:\/\//i.test(m.poster)) {
        poster = m.poster;
      }
      if (!duration && m.duration && Number.isFinite(m.duration) && m.duration > 1) {
        duration = formatDuration(m.duration);
      }

      const candidates = [];
      if (m.currentSrc) candidates.push(m.currentSrc);
      if (m.src) candidates.push(m.src);
      for (const srcEl of m.querySelectorAll("source")) {
        if (srcEl.src) candidates.push(srcEl.src);
      }

      const quality = m.videoHeight ? `${m.videoHeight}p` : (m.tagName === "AUDIO" ? "Audio" : "");
      for (const candidate of candidates) {
        pushDirectSource(candidate, quality, m.tagName);
      }
    }

    // Detect embedded HLS/DASH/Audio/Video attributes, podcast <enclosure>, and direct audio download links
    try {
      const serverEls = document.querySelectorAll(
        '.streaming-server[data-link], [data-type="m3u8"][data-link], [data-type="mpd"][data-link], [data-link*=".m3u8"], [data-m3u8], [data-src*=".m3u8"], [data-audio], [data-mp3], [data-wav], [data-flac], [data-m4a], [data-ogg], [data-src*=".mp3"], [data-src*=".m4a"], [data-src*=".flac"], [data-src*=".wav"], [data-file*=".mp3"], [data-file*=".mp4"], [data-file*=".m3u8"], enclosure[url], a[href*=".mp3"], a[href*=".m4a"], a[href*=".flac"], a[href*=".wav"], a[href*=".ogg"], a[href*=".opus"]'
      );
      let linkBudget = 0;
      for (const el of serverEls) {
        if (linkBudget >= 40) break;
        const raw =
          el.getAttribute("data-link") ||
          el.getAttribute("data-m3u8") ||
          el.getAttribute("data-audio") ||
          el.getAttribute("data-mp3") ||
          el.getAttribute("data-wav") ||
          el.getAttribute("data-flac") ||
          el.getAttribute("data-m4a") ||
          el.getAttribute("data-ogg") ||
          el.getAttribute("data-file") ||
          el.getAttribute("data-src") ||
          el.getAttribute("url") ||
          (el.tagName === "A" ? el.getAttribute("href") : "") ||
          "";
        if (!raw) continue;
        let abs = "";
        try {
          abs = new URL(raw.trim(), window.location.href).href;
        } catch {
          continue;
        }
        const dt = (el.getAttribute("data-type") || el.getAttribute("type") || "").toLowerCase();
        const isMediaAttr =
          dt === "m3u8" ||
          dt === "mpd" ||
          dt.startsWith("audio/") ||
          /\.(m3u8|mpd|mp4|webm|mp3|m4a|flac|ogg|oga|opus|wav|aac|wma|aiff|alac)(\?|$)/i.test(abs);
        if (isMediaAttr) {
          const label = el.textContent?.trim()?.slice(0, 28) || "";
          pushDirectSource(abs, label, dt.startsWith("audio/") ? "AUDIO" : "");
          linkBudget++;
        }
      }
    } catch {
      // Ignore DOM query errors.
    }

    // Also inspect Schema.org JSON-LD (VideoObject / AudioObject) & PerformanceResourceTiming for JS-loaded streams
    for (const u of collectJsonLdMediaUrls()) {
      pushDirectSource(u, "Schema");
    }
    for (const u of collectPerformanceMediaUrls()) {
      pushDirectSource(u);
    }

    let thumbnail =
      (ytId ? `https://i.ytimg.com/vi/${ytId}/hqdefault.jpg` : "") ||
      poster ||
      getMetaContent('meta[property="og:image"]') ||
      getMetaContent('meta[name="twitter:image"]') ||
      "";

    if (thumbnail && thumbnail.startsWith("//")) {
      thumbnail = `${window.location.protocol}${thumbnail}`;
    }

    const isSpecificTikTokPage = /(?:tiktok\.com\/@[^/?#]+\/(?:video|photo)\/\d+|tiktok\.com\/video\/\d+|tiktok\.com\/t\/[A-Za-z0-9]+)/i.test(pageUrl);
    const isTikTokFeedPage = /tiktok\.com/i.test(host) && !isSpecificTikTokPage;

    // On TikTok feed pages, never report bare https://www.tiktok.com/ as a yt-dlp video URL;
    // extract active card permalink or rely on directSources / sniffed network video streams.
    let resolvedPageUrl = pageUrl;
    if (isTikTokFeedPage) {
      const playingVideo = videos.find((v) => !v.paused && !v.ended) || videos[0];
      if (playingVideo) {
        let cur = playingVideo;
        let foundId = "";
        let foundAuthor = "";
        for (let d = 0; d < 12 && cur && cur !== document.body; d++) {
          const xg = (cur.id || "").match(/xgwrapper-\d+-(\d{15,22})/i);
          if (xg) foundId = xg[1];
          if (typeof cur.querySelector === "function") {
            const link = cur.querySelector('a[href*="/video/"]');
            if (link && link.href && /\/video\/\d+/.test(link.href)) {
              resolvedPageUrl = link.href.split("?")[0];
              break;
            }
            if (!foundAuthor) {
              const authorLink = cur.querySelector('a[href^="/@"]');
              const m = authorLink?.getAttribute("href")?.match(/\/@([A-Za-z0-9._-]+)/);
              if (m) foundAuthor = m[1];
            }
          }
          cur = cur.parentElement;
        }
        if (resolvedPageUrl === pageUrl && foundId) {
          resolvedPageUrl = `https://www.tiktok.com/@${foundAuthor || "_"}/video/${foundId}`;
        }
      }
    }

    // Canonicalize Bilibili (?p=N preserved, tracking params stripped) and Douyin modal_id URLs
    try {
      const parsedCur = new URL(resolvedPageUrl);
      if (/(?:^|\.)bilibili\.com$/i.test(host) && /\/video\/(?:BV[0-9A-Za-z]+|av\d+)/i.test(parsedCur.pathname)) {
        const part = parsedCur.searchParams.get("p");
        parsedCur.search = part && /^\d+$/.test(part) ? `?p=${part}` : "";
        parsedCur.hash = "";
        resolvedPageUrl = parsedCur.toString();
      } else if (/(?:^|\.)douyin\.com$/i.test(host)) {
        const modalId = parsedCur.searchParams.get("modal_id");
        if (modalId && /^\d{15,22}$/.test(modalId)) {
          resolvedPageUrl = `https://www.douyin.com/video/${modalId}`;
        }
      }
    } catch {
      // Keep original URL.
    }

    const isAudioPlatform =
      /(?:^|\.)(?:soundcloud\.com|zingmp3\.vn|nhaccuatui\.com|bandcamp\.com|mixcloud\.com|audiomack\.com|chiasenhac\.vn|music\.163\.com|y\.qq\.com|podcasts\.apple\.com)$/i.test(host) &&
      !/\/video-clip\//i.test(resolvedPageUrl);

    const isDedicatedPlatformPage =
      Boolean(ytId) ||
      /(vimeo\.com\/\d+|tiktok\.com\/.*\/video\/\d+|facebook\.com\/.*\/(videos|reel|watch)|fb\.watch|instagram\.com\/(reel|p|tv)\/|x\.com\/.*\/status\/|twitter\.com\/.*\/status\/|reddit\.com\/r\/.*\/comments\/|bilibili\.com\/(?:video|bangumi\/play|cheese\/play|list)\/|bilibili\.tv\/.*\/(?:video|play)\/|b23\.tv\/|iqiyi\.com\/(?:v|w|a)_|iq\.com\/(?:play|album)\/|youku\.com\/(?:v_show\/id_|mid_video\/id_|video\?vid=)|v\.qq\.com\/x\/(?:cover|page)\/|wetv\.vip\/.*\/play\/|mgtv\.com\/b\/|acfun\.cn\/(?:v\/ac|bangumi\/aa)|sohu\.com\/v\/|viki\.com\/videos\/|nicovideo\.jp\/watch\/|dailymotion\.com\/video|twitch\.tv\/videos|kick\.com\/|rumble\.com\/|streamable\.com\/|douyin\.com\/video\/|xiaohongshu\.com\/(?:explore|discovery\/item)\/|soundcloud\.com\/[^/?#]+\/[^/?#]+|zingmp3\.vn\/(?:bai-hat|album|playlist|video-clip)\/|nhaccuatui\.com\/(?:bai-hat|playlist|video)\/|bandcamp\.com\/(?:track|album)\/|mixcloud\.com\/[^/?#]+\/[^/?#]+|audiomack\.com\/[^/?#]+\/(?:song|album)\/|music\.163\.com\/.*(?:song|mv)|y\.qq\.com\/n\/ryqq\/(?:songDetail|mv)|podcasts\.apple\.com\/.*\/podcast\/)/i.test(resolvedPageUrl);

    const isKnownVideoPage =
      isDedicatedPlatformPage ||
      (!isTikTokFeedPage && (videos.length > 0 || audios.length > 0 || directSources.length > 0));

    return {
      pageUrl: resolvedPageUrl,
      host,
      title,
      thumbnail,
      duration,
      isKnownVideoPage,
      isDedicatedPlatformPage,
      isAudioPlatform,
      isYouTube: Boolean(ytId),
      directSources
    };
  }

  let lastReportedSignature = "";
  function pushMetadataIfChanged() {
    if (document.readyState === "loading") {
      return;
    }

    try {
      const meta = collectPageMediaMetadata();
      const sig = `${meta.pageUrl}|${meta.title}|${meta.thumbnail}|${meta.directSources.length}|${meta.isKnownVideoPage}`;
      if (sig === lastReportedSignature) {
        return;
      }
      lastReportedSignature = sig;
      chrome.runtime.sendMessage({ action: "PAGE_MEDIA_METADATA", metadata: meta });
    } catch {
      // Ignore if extension context was invalidated on reload.
    }
  }

  document.addEventListener("DOMContentLoaded", () => {
    setTimeout(pushMetadataIfChanged, 450);
    setTimeout(pushMetadataIfChanged, 1800);
  });

  document.addEventListener("play", () => {
    setTimeout(pushMetadataIfChanged, 200);
  }, true);

  window.addEventListener("popstate", () => {
    lastReportedSignature = "";
    setTimeout(pushMetadataIfChanged, 500);
  });

  window.addEventListener("hashchange", () => {
    lastReportedSignature = "";
    setTimeout(pushMetadataIfChanged, 500);
  });

  window.addEventListener("yt-navigate-finish", () => {
    lastReportedSignature = "";
    setTimeout(pushMetadataIfChanged, 600);
  });

  chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
    if (msg && msg.action === "COLLECT_PAGE_MEDIA") {
      sendResponse({ metadata: collectPageMediaMetadata() });
      return false;
    }
    return false;
  });
})();
