using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace JustDownIt.Core.Updates;

public sealed record AppUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    bool IsUpdateAvailable,
    string ReleaseTitle,
    string ReleaseNotes,
    string ReleasePageUrl,
    string? DownloadUrl,
    string? AssetName,
    long AssetSizeBytes,
    string? ExpectedSha256,
    string StatusMessage);

public sealed record AppUpdateDownloadProgress(
    long DownloadedBytes,
    long TotalBytes,
    double ProgressPercent,
    string StatusMessage);

public sealed record AppUpdateInstallResult(
    bool Succeeded,
    bool RestartScheduled,
    string Message);

public interface IAppUpdater
{
    string CurrentVersion { get; }
    string RepositoryUrl { get; }

    Task<AppUpdateInfo> CheckForUpdateAsync(CancellationToken ct = default);

    Task<AppUpdateInstallResult> DownloadAndInstallAsync(
        AppUpdateInfo update,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        Action? requestAppShutdown = null,
        CancellationToken ct = default);
}

/// <summary>
/// Checks GitHub Releases for https://github.com/longtygu/JustDownIt, downloads the newest
/// Windows portable ZIP or executable asset with progress + optional SHA-256 verification,
/// and stages an atomic handoff script that replaces binaries while preserving portable user data
/// and relaunches JustDownIt immediately.
/// </summary>
public sealed class GitHubAppUpdater : IAppUpdater, IDisposable
{
    public const string DefaultOwner = "longtygu";
    public const string DefaultRepo = "JustDownIt";
    public const string DefaultRepositoryUrl = "https://github.com/longtygu/JustDownIt";

    private static readonly Uri LatestReleaseApiUri =
        new($"https://api.github.com/repos/{DefaultOwner}/{DefaultRepo}/releases/latest");

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<GitHubAppUpdater> _logger;
    private readonly string _installDirectory;
    private readonly Func<string, ProcessStartInfo, bool> _processLauncher;

    public GitHubAppUpdater(
        ILogger<GitHubAppUpdater> logger,
        HttpClient? httpClient = null,
        string? currentVersionOverride = null,
        string? installDirectory = null,
        Func<string, ProcessStartInfo, bool>? processLauncher = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? CreateDefaultHttpClient();
        CurrentVersion = string.IsNullOrWhiteSpace(currentVersionOverride)
            ? DetectCurrentVersion()
            : NormalizeVersionString(currentVersionOverride);
        _installDirectory = string.IsNullOrWhiteSpace(installDirectory)
            ? AppContext.BaseDirectory
            : installDirectory;
        _processLauncher = processLauncher ?? DefaultLaunchProcess;
    }

    public string CurrentVersion { get; }
    public string RepositoryUrl => DefaultRepositoryUrl;

    public async Task<AppUpdateInfo> CheckForUpdateAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUri);
        request.Headers.UserAgent.ParseAdd($"JustDownIt-Updater/{CurrentVersion}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new AppUpdateInfo(
                CurrentVersion,
                CurrentVersion,
                IsUpdateAvailable: false,
                ReleaseTitle: string.Empty,
                ReleaseNotes: string.Empty,
                ReleasePageUrl: $"{DefaultRepositoryUrl}/releases",
                DownloadUrl: null,
                AssetName: null,
                AssetSizeBytes: 0,
                ExpectedSha256: null,
                StatusMessage: "No GitHub releases published yet.");
        }

        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var preferInstaller = !AppPaths.IsDirectoryWritable(_installDirectory);
        return ParseLatestReleaseJson(json, CurrentVersion, preferInstaller);
    }

    public async Task<AppUpdateInstallResult> DownloadAndInstallAsync(
        AppUpdateInfo update,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        Action? requestAppShutdown = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (string.IsNullOrWhiteSpace(update.DownloadUrl) || string.IsNullOrWhiteSpace(update.AssetName))
        {
            return new AppUpdateInstallResult(false, false, "No downloadable Windows release asset found.");
        }

        if (!Uri.TryCreate(update.DownloadUrl, UriKind.Absolute, out var downloadUri) ||
            !IsTrustedUpdateAssetUri(downloadUri))
        {
            return new AppUpdateInstallResult(false, false, "Untrusted or invalid release asset download URL.");
        }

        var safeTag = SanitizePathSegment(update.LatestVersion);
        var stagingRoot = Path.Combine(Path.GetTempPath(), $"JustDownIt_Update_{safeTag}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingRoot);

        var safeAssetName = Path.GetFileName(update.AssetName);
        var downloadedFilePath = Path.Combine(stagingRoot, safeAssetName);

        try
        {
            progress?.Report(new AppUpdateDownloadProgress(0, update.AssetSizeBytes, 0, $"Downloading {safeAssetName}..."));

            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
            request.Headers.UserAgent.ParseAdd($"JustDownIt-Updater/{CurrentVersion}");

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? update.AssetSizeBytes;
            await using (var networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(
                downloadedFilePath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 131_072,
                useAsync: true))
            {
                var buffer = new byte[131_072];
                long downloaded = 0;
                long lastReportTick = 0;
                int read;
                while ((read = await networkStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;

                    var now = Environment.TickCount64;
                    if (now - lastReportTick >= 100 || (totalBytes > 0 && downloaded >= totalBytes))
                    {
                        lastReportTick = now;
                        var pct = totalBytes > 0 ? Math.Clamp((downloaded * 100.0) / totalBytes, 0.0, 100.0) : 0.0;
                        progress?.Report(new AppUpdateDownloadProgress(downloaded, totalBytes, pct, $"Downloading {safeAssetName}..."));
                    }
                }
            }

            if (!File.Exists(downloadedFilePath) || new FileInfo(downloadedFilePath).Length == 0)
            {
                return new AppUpdateInstallResult(false, false, "Downloaded update file is empty.");
            }

            if (!string.IsNullOrWhiteSpace(update.ExpectedSha256))
            {
                progress?.Report(new AppUpdateDownloadProgress(totalBytes, totalBytes, 100, "Verifying SHA-256 checksum..."));
                var actualHash = await ComputeSha256HexAsync(downloadedFilePath, ct).ConfigureAwait(false);
                var expectedHash = update.ExpectedSha256.Trim().Replace("sha256:", string.Empty, StringComparison.OrdinalIgnoreCase);
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    return new AppUpdateInstallResult(false, false, "SHA-256 checksum verification failed.");
                }
            }

            var extension = Path.GetExtension(safeAssetName).ToLowerInvariant();
            if (extension == ".zip")
            {
                var extractDir = Path.Combine(stagingRoot, "extracted");
                Directory.CreateDirectory(extractDir);
                progress?.Report(new AppUpdateDownloadProgress(totalBytes, totalBytes, 100, "Extracting update package..."));
                ExtractZipSafely(downloadedFilePath, extractDir);

                var payloadDir = ResolveExtractedPayloadRoot(extractDir);
                var scriptPath = Path.Combine(stagingRoot, "apply-update.ps1");
                var exePath = Path.Combine(_installDirectory, "JustDownIt.exe");
                var scriptContent = BuildPortableSwapScript(
                    currentPid: Environment.ProcessId,
                    sourceDir: payloadDir,
                    targetDir: _installDirectory,
                    relaunchExePath: exePath,
                    cleanupRoot: stagingRoot);
                await File.WriteAllTextAsync(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct)
                    .ConfigureAwait(false);

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = stagingRoot
                };

                if (!_processLauncher(scriptPath, psi))
                {
                    return new AppUpdateInstallResult(false, false, "Failed to launch the updater helper process.");
                }

                progress?.Report(new AppUpdateDownloadProgress(totalBytes, totalBytes, 100, "Restarting to finish update..."));
                requestAppShutdown?.Invoke();
                return new AppUpdateInstallResult(true, true, $"Update {update.LatestVersion} ready. Restarting JustDownIt...");
            }

            if (extension is ".exe" or ".msi")
            {
                var isInstaller = safeAssetName.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
                                  safeAssetName.Contains("install", StringComparison.OrdinalIgnoreCase) ||
                                  extension == ".msi";
                if (isInstaller)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = downloadedFilePath,
                        UseShellExecute = true,
                        WorkingDirectory = stagingRoot
                    };
                    if (!_processLauncher(downloadedFilePath, psi))
                    {
                        return new AppUpdateInstallResult(false, false, "Failed to launch the installer.");
                    }

                    requestAppShutdown?.Invoke();
                    return new AppUpdateInstallResult(true, true, $"Installer {safeAssetName} launched.");
                }

                // Standalone portable executable swap
                var exeStageDir = Path.Combine(stagingRoot, "bin");
                Directory.CreateDirectory(exeStageDir);
                File.Copy(downloadedFilePath, Path.Combine(exeStageDir, "JustDownIt.exe"), overwrite: true);

                var scriptPath = Path.Combine(stagingRoot, "apply-update.ps1");
                var targetExePath = Path.Combine(_installDirectory, "JustDownIt.exe");
                var scriptContent = BuildPortableSwapScript(
                    currentPid: Environment.ProcessId,
                    sourceDir: exeStageDir,
                    targetDir: _installDirectory,
                    relaunchExePath: targetExePath,
                    cleanupRoot: stagingRoot);
                await File.WriteAllTextAsync(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct)
                    .ConfigureAwait(false);

                var psiSwap = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = stagingRoot
                };

                if (!_processLauncher(scriptPath, psiSwap))
                {
                    return new AppUpdateInstallResult(false, false, "Failed to launch the updater helper process.");
                }

                requestAppShutdown?.Invoke();
                return new AppUpdateInstallResult(true, true, $"Update {update.LatestVersion} ready. Restarting JustDownIt...");
            }

            return new AppUpdateInstallResult(false, false, $"Unsupported release asset format: {extension}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Update installation failed for version {Version}.", update.LatestVersion);
            return new AppUpdateInstallResult(false, false, ex.Message);
        }
    }

    public static AppUpdateInfo ParseLatestReleaseJson(string json, string currentVersion, bool preferInstaller = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var normalizedCurrent = NormalizeVersionString(currentVersion);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
        var latestVersion = NormalizeVersionString(tagName);
        var releaseTitle = root.TryGetProperty("name", out var nameProp) && !string.IsNullOrWhiteSpace(nameProp.GetString())
            ? nameProp.GetString()!
            : tagName;
        var releaseNotes = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? string.Empty : string.Empty;
        var releasePageUrl = root.TryGetProperty("html_url", out var htmlProp) && !string.IsNullOrWhiteSpace(htmlProp.GetString())
            ? htmlProp.GetString()!
            : $"{DefaultRepositoryUrl}/releases";

        string? bestUrl = null;
        string? bestName = null;
        long bestSize = 0;
        string? bestSha256 = null;
        var bestScore = int.MinValue;

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var parsedSize) ? parsedSize : 0L;
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }

                var score = ScoreReleaseAsset(name, preferInstaller);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestName = name;
                    bestUrl = url;
                    bestSize = size;
                    bestSha256 = digest;
                }
            }
        }

        if (bestScore < 0)
        {
            bestUrl = null;
            bestName = null;
            bestSize = 0;
            bestSha256 = null;
        }

        var isUpdateAvailable = !string.IsNullOrWhiteSpace(latestVersion) &&
                                CompareVersions(latestVersion, normalizedCurrent) > 0;
        var statusMessage = isUpdateAvailable
            ? $"New version v{latestVersion} is available."
            : $"You are on the latest version (v{normalizedCurrent}).";

        return new AppUpdateInfo(
            CurrentVersion: normalizedCurrent,
            LatestVersion: string.IsNullOrWhiteSpace(latestVersion) ? normalizedCurrent : latestVersion,
            IsUpdateAvailable: isUpdateAvailable,
            ReleaseTitle: releaseTitle,
            ReleaseNotes: releaseNotes,
            ReleasePageUrl: releasePageUrl,
            DownloadUrl: bestUrl,
            AssetName: bestName,
            AssetSizeBytes: bestSize,
            ExpectedSha256: bestSha256,
            StatusMessage: statusMessage);
    }

    public static int CompareVersions(string left, string right)
    {
        var (lVer, lPre) = ParseSemVer(left);
        var (rVer, rPre) = ParseSemVer(right);

        var coreCmp = lVer.CompareTo(rVer);
        if (coreCmp != 0)
        {
            return coreCmp;
        }

        if (string.IsNullOrEmpty(lPre) && string.IsNullOrEmpty(rPre))
        {
            return 0;
        }

        if (string.IsNullOrEmpty(lPre))
        {
            return 1;
        }

        if (string.IsNullOrEmpty(rPre))
        {
            return -1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(lPre, rPre);
    }

    public static string NormalizeVersionString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "0.0.1";
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var plusIdx = trimmed.IndexOf('+', StringComparison.Ordinal);
        if (plusIdx > 0)
        {
            trimmed = trimmed[..plusIdx];
        }

        return trimmed;
    }

    internal static int ScoreReleaseAsset(string assetName, bool preferInstaller = false)
    {
        var lower = assetName.ToLowerInvariant();
        if (lower.EndsWith(".sha256", StringComparison.Ordinal) ||
            lower.EndsWith(".txt", StringComparison.Ordinal) ||
            lower.EndsWith(".md", StringComparison.Ordinal) ||
            lower.EndsWith(".pdb", StringComparison.Ordinal) ||
            lower.Contains("extension", StringComparison.Ordinal))
        {
            return -100;
        }

        var score = -1;
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            score = preferInstaller ? 45 : 60;
            if (lower.Contains("portable", StringComparison.Ordinal)) score += 20;
            if (lower.Contains("win-x64", StringComparison.Ordinal) || lower.Contains("win64", StringComparison.Ordinal)) score += 15;
            if (lower.Contains("justdownit", StringComparison.Ordinal)) score += 10;
        }
        else if (lower.EndsWith(".exe", StringComparison.Ordinal))
        {
            score = preferInstaller ? 85 : 50;
            if (lower.Contains("setup", StringComparison.Ordinal) || lower.Contains("installer", StringComparison.Ordinal)) score += 15;
            if (lower.Contains("win-x64", StringComparison.Ordinal) || lower.Contains("win64", StringComparison.Ordinal)) score += 10;
            if (lower.Contains("justdownit", StringComparison.Ordinal)) score += 10;
        }
        else if (lower.EndsWith(".msi", StringComparison.Ordinal))
        {
            score = preferInstaller ? 75 : 45;
        }

        return score;
    }

    internal static string BuildPortableSwapScript(
        int currentPid,
        string sourceDir,
        string targetDir,
        string relaunchExePath,
        string cleanupRoot)
    {
        static string PsEscape(string value) => value.Replace("'", "''", StringComparison.Ordinal);

        return $$"""
            $ErrorActionPreference = 'Stop'
            $targetPid = {{currentPid}}
            $sourceDir = '{{PsEscape(sourceDir)}}'
            $targetDir = '{{PsEscape(targetDir.TrimEnd('\\'))}}'
            $relaunchExe = '{{PsEscape(relaunchExePath)}}'
            $cleanupRoot = '{{PsEscape(cleanupRoot)}}'

            for ($i = 0; $i -lt 60; $i++) {
                if (-not (Get-Process -Id $targetPid -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 500
            }

            # Stop any lingering JustDownIt.NativeHost processes so native host binaries can be replaced cleanly.
            Get-Process -Name 'JustDownIt.NativeHost' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 250

            $preserveNames = @('config.json', 'justdownit.db', 'justdownit.db-wal', 'justdownit.db-shm', 'logs', 'portable', 'tools', 'torrent-cache')

            function Copy-WithRetry([string]$src, [string]$dst, [bool]$isDir) {
                for ($attempt = 1; $attempt -le 10; $attempt++) {
                    try {
                        if ($isDir) {
                            Copy-Item -Path $src -Destination $dst -Recurse -Force -ErrorAction Stop
                        } else {
                            Copy-Item -Path $src -Destination $dst -Force -ErrorAction Stop
                        }
                        return
                    } catch {
                        if ($attempt -eq 10) { return }
                        Start-Sleep -Milliseconds (200 * $attempt)
                    }
                }
            }

            Get-ChildItem -Path $sourceDir -Force | ForEach-Object {
                if ($preserveNames -contains $_.Name.ToLowerInvariant()) {
                    return
                }
                $dest = Join-Path $targetDir $_.Name
                Copy-WithRetry -src $_.FullName -dst $dest -isDir $_.PSIsContainer
            }

            if (Test-Path -LiteralPath $relaunchExe) {
                Start-Process -FilePath $relaunchExe -WorkingDirectory $targetDir
            }

            Start-Sleep -Seconds 2
            Remove-Item -LiteralPath $cleanupRoot -Recurse -Force -ErrorAction SilentlyContinue
            """;
    }

    internal static bool IsTrustedUpdateAssetUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        // Allow loopback only for automated local mock tests.
        if (uri.IsLoopback && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return true;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        return host == "github.com" ||
               host.EndsWith(".github.com", StringComparison.Ordinal) ||
               host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }

    internal static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        const int maxEntries = 5_000;
        const long maxTotalUncompressedBytes = 2L * 1024 * 1024 * 1024; // 2 GiB guard

        var fullDestRoot = Path.GetFullPath(destinationDir);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullDestRoot += Path.DirectorySeparatorChar;
        }

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > maxEntries)
        {
            throw new InvalidDataException($"Update archive contains too many entries ({archive.Entries.Count}).");
        }

        long totalUncompressed = 0;
        foreach (var entry in archive.Entries)
        {
            var normalizedEntryName = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(normalizedEntryName) ||
                normalizedEntryName.StartsWith('/') ||
                normalizedEntryName.Contains("..", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unsafe path detected in update archive entry: '{entry.FullName}'.");
            }

            var destinationPath = Path.GetFullPath(Path.Combine(fullDestRoot, entry.FullName));
            if (!destinationPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Zip Slip traversal blocked for update entry: '{entry.FullName}'.");
            }

            if (normalizedEntryName.EndsWith('/'))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            totalUncompressed += Math.Max(0, entry.Length);
            if (totalUncompressed > maxTotalUncompressedBytes)
            {
                throw new InvalidDataException("Update archive exceeds maximum safe uncompressed size.");
            }

            var parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(destinationPath, overwrite: true);
        }
    }

    private static string ResolveExtractedPayloadRoot(string extractDir)
    {
        if (File.Exists(Path.Combine(extractDir, "JustDownIt.exe")))
        {
            return extractDir;
        }

        var subDirs = Directory.GetDirectories(extractDir);
        if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], "JustDownIt.exe")))
        {
            return subDirs[0];
        }

        return extractDir;
    }

    private static (Version Core, string PreRelease) ParseSemVer(string raw)
    {
        var normalized = NormalizeVersionString(raw);
        var dashIdx = normalized.IndexOf('-', StringComparison.Ordinal);
        var corePart = dashIdx > 0 ? normalized[..dashIdx] : normalized;
        var prePart = dashIdx > 0 ? normalized[(dashIdx + 1)..] : string.Empty;

        var parts = corePart.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var major = parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : 0;
        var rev = parts.Length > 3 && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : 0;
        return (new Version(major, minor, patch, rev), prePart);
    }

    private static string DetectCurrentVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(GitHubAppUpdater).Assembly;
        var infoVer = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            return NormalizeVersionString(infoVer);
        }

        var ver = assembly.GetName().Version;
        return ver is null ? "0.0.1" : $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
    }

    private static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131_072, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static string SanitizePathSegment(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(input.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "latest" : cleaned;
    }

    private static HttpClient CreateDefaultHttpClient() =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(15)
        }, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMinutes(15)
        };

    private static bool DefaultLaunchProcess(string _, ProcessStartInfo psi)
    {
        using var proc = Process.Start(psi);
        return proc is not null;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
