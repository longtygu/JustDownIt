using System.IO;
using JustDownIt.Core;

namespace JustDownIt.Desktop.Services;

/// <summary>
/// Loads bundled Apache-2.0 legal & transparency documents from the install directory
/// (falling back to concise built-in summaries when running from a dev/test directory).
/// </summary>
public sealed record LegalDocumentInfo(string Key, string FileName, string Title, string Content);

public static class LegalDocumentsProvider
{
    public const string DisclaimerKey = "DISCLAIMER";
    public const string PrivacyKey = "PRIVACY";
    public const string LicenseKey = "LICENSE";
    public const string SecurityKey = "SECURITY";
    public const string ThirdPartyKey = "THIRD_PARTY";
    public const string NoticeKey = "NOTICE";

    public static IReadOnlyList<(string Key, string FileName, string Title)> DocumentEntries { get; } =
    [
        (DisclaimerKey, "DISCLAIMER.md", "Disclaimer"),
        (PrivacyKey, "PRIVACY.md", "Privacy"),
        (LicenseKey, "LICENSE", "Apache-2.0"),
        (SecurityKey, "SECURITY.md", "Security"),
        (ThirdPartyKey, "THIRD_PARTY_NOTICES.md", "Third-Party"),
        (NoticeKey, "NOTICE", "Notice")
    ];

    public static LegalDocumentInfo Load(string? documentKey)
    {
        var key = string.IsNullOrWhiteSpace(documentKey) ? DisclaimerKey : documentKey.Trim().ToUpperInvariant();
        var entry = DocumentEntries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(entry.Key))
        {
            entry = DocumentEntries[0];
        }

        return new LegalDocumentInfo(entry.Key, entry.FileName, entry.Title, LoadDocument(entry.Key));
    }

    public static string LoadDocument(string? documentKey)
    {
        var key = string.IsNullOrWhiteSpace(documentKey) ? "DISCLAIMER" : documentKey.Trim().ToUpperInvariant();
        var entry = DocumentEntries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
        var fileName = string.IsNullOrWhiteSpace(entry.FileName) ? "DISCLAIMER.md" : entry.FileName;

        foreach (var candidateDir in EnumerateSearchDirectories())
        {
            try
            {
                var path = Path.Combine(candidateDir, fileName);
                if (File.Exists(path))
                {
                    return File.ReadAllText(path);
                }
            }
            catch (IOException)
            {
                // Fall through to next candidate directory.
            }
        }

        return GetFallbackText(key);
    }

    private static IEnumerable<string> EnumerateSearchDirectories()
    {
        yield return AppPaths.GetInstallDirectory();
        yield return AppContext.BaseDirectory;

        // Dev / test tree walk (up to 6 levels to locate repo root)
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && current is not null; i++)
        {
            yield return current.FullName;
            current = current.Parent;
        }
    }

    private static string GetFallbackText(string key) => key switch
    {
        "PRIVACY" =>
            "Privacy Policy — JustDownIt\n\n" +
            "• Zero telemetry, zero analytics, zero cloud accounts.\n" +
            "• All download history, queues, and settings stay locally on your device (SQLite WAL + JSON).\n" +
            "• Sensitive credentials are protected via Windows DPAPI.\n" +
            "• Browser extension communicates locally via Owner-SID Named Pipe and origin-verified loopback.\n" +
            "• Update checks, Media Tools installer, Debrid, and LAN Web UI are user-initiated / opt-in only.",

        "LICENSE" =>
            "Apache License, Version 2.0 (January 2004)\n" +
            "https://www.apache.org/licenses/LICENSE-2.0\n\n" +
            "Copyright 2026 Longtygu (https://github.com/longtygu/JustDownIt)\n\n" +
            "Licensed under the Apache License, Version 2.0. Unless required by applicable law or agreed to in writing, " +
            "software distributed under the License is distributed on an \"AS IS\" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND.",

        "SECURITY" =>
            "Security Policy — JustDownIt\n\n" +
            "• Report vulnerabilities privately via GitHub Security Advisories: https://github.com/longtygu/JustDownIt/security/advisories/new\n" +
            "• Verify official releases against SHA256SUMS.txt before execution.\n" +
            "• Hardened against Zip-Slip, Zip-Bomb, SSRF, DNS Rebinding, and shell metacharacter injection.",

        "THIRD_PARTY" =>
            "Third-Party Software & Dependency Notices\n\n" +
            "• yt-dlp (Unlicense) & FFmpeg (LGPL/GPL) are NOT bundled in release packages; downloaded on user request.\n" +
            "• NuGet packages: WPF-UI (MIT), CommunityToolkit.Mvvm (MIT), FluentFTP (MIT), MonoTorrent (MIT), SharpCompress (MIT), SSH.NET (MIT), Dapper (Apache-2.0), Microsoft.Data.Sqlite (MIT), Serilog (Apache-2.0).\n" +
            "• 2-pass Shrink-to-Size planning pattern inspired by Prism Download Manager (MIT).",

        "NOTICE" =>
            "JustDownIt (Windows .NET 8 WPF)\n" +
            "Copyright 2026 Longtygu — https://github.com/longtygu/JustDownIt\n" +
            "Licensed under the Apache License, Version 2.0.\n" +
            "2-pass target-size compression planning inspired by Prism Download Manager (MIT).",

        _ =>
            "Legal Disclaimer & Acceptable Use Policy — JustDownIt\n\n" +
            "1. Neutral Software Tool: JustDownIt is a client-side file transfer utility. It does not host, index, or endorse any third-party content and does not circumvent DRM.\n" +
            "2. User Responsibility: You are solely responsible for complying with copyright laws and the Terms of Service of source websites.\n" +
            "3. Security: Always verify files downloaded from untrusted sources.\n" +
            "4. No Warranty: Provided \"AS IS\" under the Apache License, Version 2.0."
    };
}
