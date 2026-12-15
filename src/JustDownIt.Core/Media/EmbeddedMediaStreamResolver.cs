using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace JustDownIt.Core.Media;

public sealed record EmbeddedStreamCandidate(
    string StreamUrl,
    string Referer,
    string StreamKind,
    int Priority);

public sealed record EmbeddedMediaResolution(
    string PageUrl,
    string? Title,
    string? ThumbnailUrl,
    IReadOnlyList<EmbeddedStreamCandidate> Candidates);

/// <summary>
/// Extracts embedded HLS (.m3u8), DASH (.mpd), and direct MP4/WebM streams from generic
/// web streaming pages (e.g., OphimCMS / Motchill / KKPhim / JWPlayer / ArtPlayer / DPlayer / iframe embeds)
/// when yt-dlp's built-in generic extractor cannot discover custom data-* attributes or player configs.
/// </summary>
public static partial class EmbeddedMediaStreamResolver
{
    private const int MaxHtmlBytes = 2 * 1024 * 1024; // 2 MB cap
    private const int MaxIframeHopsToFetch = 2;
    private static readonly TimeSpan PageFetchTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan IframeFetchTimeout = TimeSpan.FromSeconds(8);
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(8)
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    // Major platforms that have dedicated yt-dlp extractors; skip HTML scraping fallback for them.
    private static readonly string[] DedicatedYtDlpPlatformDomains =
    [
        "youtube.com",
        "youtu.be",
        "tiktok.com",
        "facebook.com",
        "fb.watch",
        "instagram.com",
        "x.com",
        "twitter.com",
        "reddit.com",
        "twitch.tv",
        "vimeo.com",
        "bilibili.com",
        "bilibili.tv",
        "b23.tv",
        "iqiyi.com",
        "iq.com",
        "youku.com",
        "v.qq.com",
        "wetv.vip",
        "mgtv.com",
        "acfun.cn",
        "sohu.com",
        "viki.com",
        "nicovideo.jp",
        "dailymotion.com",
        "soundcloud.com",
        "douyin.com",
        "xiaohongshu.com"
    ];

    private static readonly string[] IgnoredPlaceholderFragments =
    [
        "1s_blank.mp4",
        "blank.mp4",
        "empty.mp4",
        "spacer.mp4",
        "doubleclick.net",
        "googlesyndication.com",
        "googletagmanager.com",
        "google-analytics.com",
        "facebook.com/plugins",
        "connect.facebook.net",
        "disqus.com",
        "recaptcha",
        "challenges.cloudflare.com",
        "/vast",
        "vast.xml"
    ];

    [GeneratedRegex(
        @"<meta\b[^>]*(?:property|name)\s*=\s*[""'](?<key>og:title|twitter:title|og:image|twitter:image|og:video|og:video:url|og:video:secure_url|og:audio|og:audio:url|og:audio:secure_url)[""'][^>]*content\s*=\s*[""'](?<val>[^""']+)[""'][^>]*>|<meta\b[^>]*content\s*=\s*[""'](?<val2>[^""']+)[""'][^>]*(?:property|name)\s*=\s*[""'](?<key2>og:title|twitter:title|og:image|twitter:image|og:video|og:video:url|og:video:secure_url|og:audio|og:audio:url|og:audio:secure_url)[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex MetaTagRegex();

    [GeneratedRegex(@"<title\b[^>]*>(?<title>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex HtmlTitleRegex();

    [GeneratedRegex(
        @"<(?<tag>a|button|li|div|span|source|video|audio|iframe)\b(?<attrs>[^>]{0,2000})>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex MediaElementTagRegex();

    [GeneratedRegex(
        @"\b(?<name>data-link|data-src|data-url|data-file|data-video|data-audio|data-mp3|data-source|data-m3u8|data-stream|data-embed|data-type|class|src|poster)\s*=\s*(?:""(?<val>[^""]*)""|'(?<val>[^']*)')",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex HtmlAttributeRegex();

    [GeneratedRegex(
        @"(?<url>(?:https?:)?(?:\\/\\/|//)[^\s""'<>\\\]\)]+?\.(?:m3u8|mpd)(?:[^\s""'<>\\\]\)]*)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex InlinePlaylistUrlRegex();

    [GeneratedRegex(
        @"(?:file|source|src|url|video_url|audio_url|audio|mp3|m4a|flac|stream_url|contentUrl|link_m3u8|link_mp4|link_mp3)\s*[:=]\s*[""'](?<url>(?:https?:)?(?:\\/\\/|//)[^""'<>]+?\.(?:m3u8|mpd|mp4|m4v|webm|mp3|m4a|flac|ogg|oga|opus|wav|aac)(?:[^""'<>]*)?)[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex InlineJsPlayerSourceRegex();

    [GeneratedRegex(
        @"""(?:contentUrl|embedUrl)""\s*:\s*""(?<url>(?:https?:)?(?:\\/\\/|//)[^""<>]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex JsonLdMediaUrlRegex();

    public static bool ShouldAttemptFallback(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = uri.AbsolutePath.ToLowerInvariant();
        if (path.EndsWith(".m3u8", StringComparison.Ordinal) ||
            path.EndsWith(".mpd", StringComparison.Ordinal) ||
            path.EndsWith(".mp4", StringComparison.Ordinal) ||
            path.EndsWith(".m4v", StringComparison.Ordinal) ||
            path.EndsWith(".mkv", StringComparison.Ordinal) ||
            path.EndsWith(".webm", StringComparison.Ordinal) ||
            path.EndsWith(".mp3", StringComparison.Ordinal) ||
            path.EndsWith(".m4a", StringComparison.Ordinal) ||
            path.EndsWith(".flac", StringComparison.Ordinal) ||
            path.EndsWith(".ogg", StringComparison.Ordinal) ||
            path.EndsWith(".opus", StringComparison.Ordinal) ||
            path.EndsWith(".wav", StringComparison.Ordinal) ||
            path.EndsWith(".aac", StringComparison.Ordinal) ||
            path.EndsWith(".ts", StringComparison.Ordinal))
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        foreach (var domain in DedicatedYtDlpPlatformDomains)
        {
            if (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static async Task<EmbeddedMediaResolution?> ResolveAsync(
        string pageUrl,
        string? cookies = null,
        string? referer = null,
        string? userAgent = null,
        CancellationToken ct = default)
    {
        if (!ShouldAttemptFallback(pageUrl) || !Uri.TryCreate(pageUrl, UriKind.Absolute, out var baseUri))
        {
            return null;
        }

        var pageHtml = await FetchHtmlBoundedAsync(baseUri, cookies, referer, userAgent, PageFetchTimeout, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(pageHtml))
        {
            return null;
        }

        var parsed = ExtractFromHtml(pageHtml, baseUri);
        var directCandidates = parsed.Candidates
            .Where(static c => !string.Equals(c.StreamKind, "embed", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var embedCandidates = parsed.Candidates
            .Where(static c => string.Equals(c.StreamKind, "embed", StringComparison.OrdinalIgnoreCase))
            .Take(MaxIframeHopsToFetch)
            .ToList();

        // Only chase embed iframes when no direct HLS/DASH playlist was already found on the main page.
        var hasDirectPlaylist = directCandidates.Any(static c =>
            string.Equals(c.StreamKind, "hls", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.StreamKind, "dash", StringComparison.OrdinalIgnoreCase));

        if (!hasDirectPlaylist && embedCandidates.Count > 0)
        {
            var seen = new HashSet<string>(directCandidates.Select(static c => c.StreamUrl), StringComparer.OrdinalIgnoreCase);
            foreach (var embed in embedCandidates)
            {
                if (!Uri.TryCreate(embed.StreamUrl, UriKind.Absolute, out var embedUri))
                {
                    continue;
                }

                var iframeHtml = await FetchHtmlBoundedAsync(embedUri, cookies: null, referer: baseUri.AbsoluteUri, userAgent, IframeFetchTimeout, ct)
                    .ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(iframeHtml))
                {
                    continue;
                }

                var inner = ExtractFromHtml(iframeHtml, embedUri);
                foreach (var innerCand in inner.Candidates)
                {
                    if (string.Equals(innerCand.StreamKind, "embed", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (seen.Add(innerCand.StreamUrl))
                    {
                        // Inner stream fetched from an embed iframe should send the iframe origin as Referer.
                        directCandidates.Add(innerCand with
                        {
                            Referer = embedUri.GetLeftPart(UriPartial.Authority) + "/",
                            Priority = innerCand.Priority - 5
                        });
                    }
                }
            }
        }

        if (directCandidates.Count == 0)
        {
            return null;
        }

        directCandidates.Sort(static (a, b) => b.Priority.CompareTo(a.Priority));
        return new EmbeddedMediaResolution(
            PageUrl: baseUri.AbsoluteUri,
            Title: parsed.Title,
            ThumbnailUrl: parsed.ThumbnailUrl,
            Candidates: directCandidates);
    }

    internal static EmbeddedMediaResolution ExtractFromHtml(string html, Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        if (string.IsNullOrWhiteSpace(html))
        {
            return new EmbeddedMediaResolution(baseUri.AbsoluteUri, null, null, []);
        }

        string? ogTitle = null;
        string? twitterTitle = null;
        string? ogImage = null;
        string? twitterImage = null;
        var ogMediaCandidates = new List<(string Url, string Kind, int Priority)>();

        foreach (Match m in MetaTagRegex().Matches(html))
        {
            var key = (m.Groups["key"].Success ? m.Groups["key"].Value : m.Groups["key2"].Value).Trim().ToLowerInvariant();
            var rawVal = (m.Groups["val"].Success ? m.Groups["val"].Value : m.Groups["val2"].Value).Trim();
            if (string.IsNullOrWhiteSpace(rawVal))
            {
                continue;
            }

            var val = WebUtility.HtmlDecode(rawVal).Trim();
            switch (key)
            {
                case "og:title" when ogTitle is null:
                    ogTitle = val;
                    break;
                case "twitter:title" when twitterTitle is null:
                    twitterTitle = val;
                    break;
                case "og:image" when ogImage is null:
                    ogImage = NormalizeMediaUrl(val, baseUri, upgradeSameHostHttps: true);
                    break;
                case "twitter:image" when twitterImage is null:
                    twitterImage = NormalizeMediaUrl(val, baseUri, upgradeSameHostHttps: true);
                    break;
                case "og:video" or "og:video:url" or "og:video:secure_url":
                    if (LooksLikePlaylistUrl(val, ".m3u8"))
                    {
                        ogMediaCandidates.Add((val, "hls", 102));
                    }
                    else if (LooksLikeDirectVideoUrl(val))
                    {
                        ogMediaCandidates.Add((val, "video", 84));
                    }
                    break;
                case "og:audio" or "og:audio:url" or "og:audio:secure_url":
                    if (LooksLikeDirectAudioUrl(val) || val.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        ogMediaCandidates.Add((val, "audio", 86));
                    }
                    break;
            }
        }

        var htmlTitleMatch = HtmlTitleRegex().Match(html);
        var htmlTitle = htmlTitleMatch.Success
            ? WebUtility.HtmlDecode(htmlTitleMatch.Groups["title"].Value).Trim()
            : null;

        var title = CleanTitle(ogTitle ?? twitterTitle ?? htmlTitle);
        var thumbnail = ogImage ?? twitterImage;

        var pageReferer = baseUri.GetLeftPart(UriPartial.Authority) + "/";
        var candidates = new Dictionary<string, EmbeddedStreamCandidate>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? rawUrl, string kind, int priority)
        {
            var normalized = NormalizeMediaUrl(rawUrl, baseUri, upgradeSameHostHttps: false);
            if (string.IsNullOrWhiteSpace(normalized) || IsIgnoredPlaceholder(normalized))
            {
                return;
            }

            if (candidates.TryGetValue(normalized, out var existing))
            {
                if (priority > existing.Priority)
                {
                    candidates[normalized] = existing with { Priority = priority, StreamKind = kind };
                }
            }
            else
            {
                candidates[normalized] = new EmbeddedStreamCandidate(normalized, pageReferer, kind, priority);
            }
        }

        foreach (var (ogUrl, ogKind, ogPrio) in ogMediaCandidates)
        {
            AddCandidate(ogUrl, ogKind, ogPrio);
        }

        // 1. Inspect structured HTML tags (streaming server buttons, <source>, <video>, <iframe>).
        foreach (Match tagMatch in MediaElementTagRegex().Matches(html))
        {
            var tagName = tagMatch.Groups["tag"].Value.ToLowerInvariant();
            var attrsText = tagMatch.Groups["attrs"].Value;
            if (string.IsNullOrWhiteSpace(attrsText))
            {
                continue;
            }

            string? dataType = null;
            string? className = null;
            var linkAttrs = new List<(string Name, string Value)>();

            foreach (Match attrMatch in HtmlAttributeRegex().Matches(attrsText))
            {
                var name = attrMatch.Groups["name"].Value.ToLowerInvariant();
                var val = WebUtility.HtmlDecode(attrMatch.Groups["val"].Value).Trim();
                if (string.IsNullOrWhiteSpace(val))
                {
                    continue;
                }

                if (name == "data-type")
                {
                    dataType = val.ToLowerInvariant();
                }
                else if (name == "class")
                {
                    className = val.ToLowerInvariant();
                }
                else if (name == "poster")
                {
                    thumbnail ??= NormalizeMediaUrl(val, baseUri, upgradeSameHostHttps: true);
                }
                else
                {
                    linkAttrs.Add((name, val));
                }
            }

            if (linkAttrs.Count == 0)
            {
                continue;
            }

            var isActiveServer = className is not null &&
                (className.Contains("btn-active", StringComparison.Ordinal) ||
                 className.Contains("current", StringComparison.Ordinal) ||
                 className.Contains("streaming-server", StringComparison.Ordinal));

            foreach (var (attrName, attrVal) in linkAttrs)
            {
                if (string.Equals(dataType, "m3u8", StringComparison.Ordinal) ||
                    string.Equals(attrName, "data-m3u8", StringComparison.Ordinal) ||
                    LooksLikePlaylistUrl(attrVal, ".m3u8"))
                {
                    AddCandidate(attrVal, "hls", isActiveServer ? 120 : 105);
                }
                else if (string.Equals(dataType, "mpd", StringComparison.Ordinal) ||
                         LooksLikePlaylistUrl(attrVal, ".mpd"))
                {
                    AddCandidate(attrVal, "dash", isActiveServer ? 115 : 100);
                }
                else if (LooksLikeDirectVideoUrl(attrVal))
                {
                    AddCandidate(attrVal, "video", tagName is "source" or "video" ? 85 : 80);
                }
                else if (LooksLikeDirectAudioUrl(attrVal) ||
                         tagName == "audio" && attrName == "src" ||
                         attrName is "data-audio" or "data-mp3")
                {
                    AddCandidate(attrVal, "audio", tagName is "audio" or "source" ? 88 : 82);
                }
                else if (string.Equals(dataType, "embed", StringComparison.Ordinal) ||
                         string.Equals(attrName, "data-embed", StringComparison.Ordinal) ||
                         (tagName == "iframe" && attrName == "src"))
                {
                    AddCandidate(attrVal, "embed", isActiveServer ? 60 : 50);
                }
            }
        }

        // 2. Scan inline JavaScript player configs (JWPlayer, ArtPlayer, DPlayer, Video.js, Howler, JSON payloads).
        foreach (Match jsMatch in InlineJsPlayerSourceRegex().Matches(html))
        {
            var raw = UnescapeJsonSlashes(jsMatch.Groups["url"].Value);
            if (LooksLikePlaylistUrl(raw, ".m3u8"))
            {
                AddCandidate(raw, "hls", 100);
            }
            else if (LooksLikePlaylistUrl(raw, ".mpd"))
            {
                AddCandidate(raw, "dash", 95);
            }
            else if (LooksLikeDirectVideoUrl(raw))
            {
                AddCandidate(raw, "video", 75);
            }
            else if (LooksLikeDirectAudioUrl(raw))
            {
                AddCandidate(raw, "audio", 78);
            }
        }

        // 2b. Scan Schema.org JSON-LD (VideoObject / AudioObject / MusicRecording / PodcastEpisode).
        foreach (Match ldMatch in JsonLdMediaUrlRegex().Matches(html))
        {
            var raw = UnescapeJsonSlashes(ldMatch.Groups["url"].Value);
            if (LooksLikePlaylistUrl(raw, ".m3u8"))
            {
                AddCandidate(raw, "hls", 98);
            }
            else if (LooksLikePlaylistUrl(raw, ".mpd"))
            {
                AddCandidate(raw, "dash", 94);
            }
            else if (LooksLikeDirectVideoUrl(raw))
            {
                AddCandidate(raw, "video", 82);
            }
            else if (LooksLikeDirectAudioUrl(raw))
            {
                AddCandidate(raw, "audio", 84);
            }
        }

        // 3. Fallback scan for any .m3u8 / .mpd URL embedded anywhere in HTML or JSON scripts.
        foreach (Match plMatch in InlinePlaylistUrlRegex().Matches(html))
        {
            var raw = UnescapeJsonSlashes(plMatch.Groups["url"].Value);
            if (LooksLikePlaylistUrl(raw, ".m3u8"))
            {
                AddCandidate(raw, "hls", 92);
            }
            else if (LooksLikePlaylistUrl(raw, ".mpd"))
            {
                AddCandidate(raw, "dash", 88);
            }
        }

        var ordered = candidates.Values
            .OrderByDescending(static c => c.Priority)
            .ToList();

        return new EmbeddedMediaResolution(baseUri.AbsoluteUri, title, thumbnail, ordered);
    }

    public static bool IsGenericStreamTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return true;
        }

        var t = title.Trim().ToLowerInvariant();
        return t is "index" or "master" or "playlist" or "manifest" or "chunklist" or "video" or "stream" or "media" or "untitled media" or "hls";
    }

    private static string? CleanTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = Regex.Replace(raw, @"\s+", " ").Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private static string UnescapeJsonSlashes(string value) =>
        value.Replace("\\/", "/", StringComparison.Ordinal)
             .Replace("\\u0026", "&", StringComparison.OrdinalIgnoreCase)
             .Replace("\\u003d", "=", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikePlaylistUrl(string url, string extension)
    {
        var lower = url.ToLowerInvariant();
        var idx = lower.IndexOf(extension, StringComparison.Ordinal);
        if (idx < 0)
        {
            return false;
        }

        var afterIdx = idx + extension.Length;
        return afterIdx == lower.Length || lower[afterIdx] is '?' or '#' or '&' or '/';
    }

    private static bool LooksLikeDirectVideoUrl(string url)
    {
        var lower = url.ToLowerInvariant();
        return (lower.Contains(".mp4", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".mp4")) ||
               (lower.Contains(".m4v", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".m4v")) ||
               (lower.Contains(".webm", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".webm"));
    }

    private static bool LooksLikeDirectAudioUrl(string url)
    {
        var lower = url.ToLowerInvariant();
        return (lower.Contains(".mp3", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".mp3")) ||
               (lower.Contains(".m4a", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".m4a")) ||
               (lower.Contains(".flac", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".flac")) ||
               (lower.Contains(".ogg", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".ogg")) ||
               (lower.Contains(".oga", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".oga")) ||
               (lower.Contains(".opus", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".opus")) ||
               (lower.Contains(".wav", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".wav")) ||
               (lower.Contains(".aac", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".aac")) ||
               (lower.Contains(".weba", StringComparison.Ordinal) && LooksLikePlaylistUrl(lower, ".weba"));
    }

    private static bool IsIgnoredPlaceholder(string url)
    {
        var lower = url.ToLowerInvariant();
        foreach (var frag in IgnoredPlaceholderFragments)
        {
            if (lower.Contains(frag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? NormalizeMediaUrl(string? raw, Uri baseUri, bool upgradeSameHostHttps)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = UnescapeJsonSlashes(raw.Trim());
        if (trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith('#'))
        {
            return null;
        }

        if (trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            trimmed = $"{baseUri.Scheme}:{trimmed}";
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var resolved))
        {
            if (!Uri.TryCreate(baseUri, trimmed, out resolved))
            {
                return null;
            }
        }

        if (!string.Equals(resolved.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(resolved.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (upgradeSameHostHttps &&
            string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(resolved.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(resolved.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase))
        {
            var ub = new UriBuilder(resolved) { Scheme = Uri.UriSchemeHttps, Port = -1 };
            resolved = ub.Uri;
        }

        return resolved.AbsoluteUri;
    }

    internal static bool IsSafePublicUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = uri.Host.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host) ||
            host == "localhost" ||
            host.EndsWith(".localhost", StringComparison.Ordinal) ||
            host.EndsWith(".local", StringComparison.Ordinal) ||
            host.EndsWith(".internal", StringComparison.Ordinal))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            return !IsPrivateOrLocalIp(ip);
        }

        return true;
    }

    private static async Task<bool> IsSafePublicHostAsync(Uri uri, CancellationToken ct)
    {
        if (!IsSafePublicUri(uri))
        {
            return false;
        }

        if (IPAddress.TryParse(uri.Host, out var literalIp))
        {
            return !IsPrivateOrLocalIp(literalIp);
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(uri.Host, ct).ConfigureAwait(false);
            if (addresses.Length == 0)
            {
                return false;
            }

            foreach (var addr in addresses)
            {
                if (IsPrivateOrLocalIp(addr))
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPrivateOrLocalIp(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) ||
            address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.Broadcast) ||
            address.IsIPv6LinkLocal ||
            address.IsIPv6SiteLocal ||
            address.IsIPv6Multicast)
        {
            return true;
        }

        var bytes = address.GetAddressBytes();
        if (bytes.Length == 4)
        {
            return bytes[0] == 0 ||
                   bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   (bytes[0] == 169 && bytes[1] == 254) ||
                   (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 100 && bytes[1] is >= 64 and <= 127); // CGNAT 100.64.0.0/10
        }

        if (bytes.Length == 16)
        {
            // Unique Local IPv6 (fc00::/7)
            return (bytes[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    private static async Task<string?> FetchHtmlBoundedAsync(
        Uri uri,
        string? cookies,
        string? referer,
        string? userAgent,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (!await IsSafePublicHostAsync(uri, ct).ConfigureAwait(false))
        {
            return null;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.UserAgent.ParseAdd(string.IsNullOrWhiteSpace(userAgent) ? DefaultUserAgent : userAgent.Trim());
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xhtml+xml"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));

        if (!string.IsNullOrWhiteSpace(referer))
        {
            req.Headers.TryAddWithoutValidation("Referer", referer.Trim());
        }

        if (!string.IsNullOrWhiteSpace(cookies))
        {
            req.Headers.TryAddWithoutValidation("Cookie", cookies.Trim());
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            using var res = await SharedHttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            var mediaType = res.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(mediaType) &&
                !mediaType.Contains("html", StringComparison.Ordinal) &&
                !mediaType.Contains("text/", StringComparison.Ordinal) &&
                !mediaType.Contains("json", StringComparison.Ordinal) &&
                !mediaType.Contains("javascript", StringComparison.Ordinal))
            {
                return null;
            }

            await using var stream = await res.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            using var ms = new MemoryStream(capacity: 65_536);
            var buffer = new byte[16_384];
            var total = 0;
            while (total < MaxHtmlBytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxHtmlBytes - total)), timeoutCts.Token)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                ms.Write(buffer, 0, read);
                total += read;
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }
}
