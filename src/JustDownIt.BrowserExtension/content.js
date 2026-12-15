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

  function collectVideosDeep(root = document, out = [], depth = 0) {
    if (!root || depth > 8) return out;
    try {
      for (const v of root.querySelectorAll("video, bwp-video")) {
        out.push(v);
      }
      for (const el of root.querySelectorAll("*")) {
        if (el.shadowRoot && el.tagName !== "JDI-VIDEO-OVERLAY") {
          collectVideosDeep(el.shadowRoot, out, depth + 1);
        }
      }
    } catch {
      // Ignore inaccessible shadow roots.
    }
    return out;
  }

  function collectPageMediaMetadata() {
    const pageUrl = window.location.href;
    const host = window.location.hostname.toLowerCase();
    const ytId = extractYouTubeVideoId(pageUrl);

    const ytTitleEl = document.querySelector(
      "h1.ytd-watch-metadata yt-formatted-string, ytd-watch-metadata h1, h1.video-title, h1.video_title"
    );
    const rawTitle =
      (ytTitleEl && ytTitleEl.textContent && ytTitleEl.textContent.trim()) ||
      getMetaContent('meta[property="og:title"]') ||
      getMetaContent('meta[name="twitter:title"]') ||
      document.title ||
      "";
    const title = rawTitle
      .replace(/(?:\s*-\s*YouTube|_哔哩哔哩_bilibili|\s*[-_]\s*(?:爱奇艺|iQIYI|优酷|Youku|腾讯视频|WeTV|芒果TV))$/i, "")
      .trim();

    const videos = collectVideosDeep();
    let poster = "";
    let duration = "";
    const directSources = [];

    for (const v of videos) {
      if (!poster && v.poster && /^https?:\/\//i.test(v.poster)) {
        poster = v.poster;
      }
      if (!duration && v.duration && Number.isFinite(v.duration) && v.duration > 1) {
        duration = formatDuration(v.duration);
      }

      const candidates = [];
      if (v.currentSrc) candidates.push(v.currentSrc);
      if (v.src) candidates.push(v.src);
      for (const srcEl of v.querySelectorAll("source")) {
        if (srcEl.src) candidates.push(srcEl.src);
      }

      for (const candidate of candidates) {
        if (
          /^https?:\/\//i.test(candidate) &&
          !/(?:1s_blank|blank|empty|spacer)\.mp4(\?|$)/i.test(candidate) &&
          !directSources.some((d) => d.url === candidate)
        ) {
          const isHls = /\.m3u8(\?|$)/i.test(candidate);
          const isDash = /\.mpd(\?|$)/i.test(candidate);
          const quality = v.videoHeight ? `${v.videoHeight}p` : "";
          directSources.push({
            url: candidate,
            type: isHls ? "hls" : (isDash ? "dash" : "video"),
            quality,
            mime: isHls ? "application/vnd.apple.mpegurl" : (isDash ? "application/dash+xml" : "video/mp4")
          });
        }
      }
    }

    // Detect embedded HLS/DASH server attributes on movie/anime streaming pages (OphimCMS/Motchill/KKPhim)
    try {
      const serverEls = document.querySelectorAll(
        '.streaming-server[data-link], [data-type="m3u8"][data-link], [data-type="mpd"][data-link], [data-link*=".m3u8"], [data-m3u8], [data-src*=".m3u8"]'
      );
      for (const el of serverEls) {
        const raw =
          el.getAttribute("data-link") ||
          el.getAttribute("data-m3u8") ||
          el.getAttribute("data-src") ||
          "";
        if (!raw) continue;
        let abs = "";
        try {
          abs = new URL(raw.trim(), window.location.href).href;
        } catch {
          continue;
        }
        const dt = (el.getAttribute("data-type") || "").toLowerCase();
        const isHls = dt === "m3u8" || /\.m3u8(\?|$)/i.test(abs);
        const isDash = dt === "mpd" || /\.mpd(\?|$)/i.test(abs);
        if ((isHls || isDash) && /^https?:\/\//i.test(abs) && !directSources.some((d) => d.url === abs)) {
          directSources.push({
            url: abs,
            type: isHls ? "hls" : "dash",
            quality: el.textContent?.trim()?.slice(0, 24) || (isHls ? "HLS" : "DASH"),
            mime: isHls ? "application/vnd.apple.mpegurl" : "application/dash+xml"
          });
        }
      }
    } catch {
      // Ignore DOM query errors.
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

    const isDedicatedPlatformPage =
      Boolean(ytId) ||
      /(vimeo\.com\/\d+|tiktok\.com\/.*\/video\/\d+|facebook\.com\/.*\/(videos|reel|watch)|fb\.watch|instagram\.com\/(reel|p|tv)\/|x\.com\/.*\/status\/|twitter\.com\/.*\/status\/|reddit\.com\/r\/.*\/comments\/|bilibili\.com\/(?:video|bangumi\/play|cheese\/play|list)\/|bilibili\.tv\/.*\/(?:video|play)\/|b23\.tv\/|iqiyi\.com\/(?:v|w|a)_|iq\.com\/(?:play|album)\/|youku\.com\/(?:v_show\/id_|mid_video\/id_|video\?vid=)|v\.qq\.com\/x\/(?:cover|page)\/|wetv\.vip\/.*\/play\/|mgtv\.com\/b\/|acfun\.cn\/(?:v\/ac|bangumi\/aa)|sohu\.com\/v\/|viki\.com\/videos\/|nicovideo\.jp\/watch\/|dailymotion\.com\/video|twitch\.tv\/videos|kick\.com\/|rumble\.com\/|streamable\.com\/|douyin\.com\/video\/|xiaohongshu\.com\/(?:explore|discovery\/item)\/)/i.test(resolvedPageUrl);

    const isKnownVideoPage =
      isDedicatedPlatformPage ||
      (!isTikTokFeedPage && (videos.length > 0 || directSources.length > 0));

    return {
      pageUrl: resolvedPageUrl,
      host,
      title,
      thumbnail,
      duration,
      isKnownVideoPage,
      isDedicatedPlatformPage,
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
