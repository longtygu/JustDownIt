using System.Diagnostics;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Models;
using Microsoft.Extensions.Logging;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace JustDownIt.Core.Automation;

/// <summary>
/// Executes post-download pipeline: Windows Defender CLI scan, safe archive extraction
/// (.zip, .rar, .7z via SharpCompress), and auto-move.
/// </summary>
public sealed class PostProcessor : IPostProcessor
{
    private static readonly HashSet<string> SupportedArchives = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z"
    };

    private static readonly HashSet<string> SupportedVideoInputExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".webm", ".mp4", ".mov", ".avi", ".flv", ".ts", ".m4v", ".wmv", ".3gp", ".ogv"
    };

    private static readonly HashSet<string> SupportedAudioInputExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".m4a", ".mp3", ".opus", ".ogg", ".oga", ".wav", ".flac", ".aac", ".wma", ".aiff", ".weba"
    };

    private static readonly HashSet<string> AllowedVideoTargetFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "mkv", "webm", "mov", "avi"
    };

    private static readonly HashSet<string> AllowedAudioTargetFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "m4a", "flac", "wav", "opus", "ogg"
    };

    private readonly ILogger<PostProcessor> _logger;
    private readonly Func<string, string, CancellationToken, Task<int>> _processRunner;
    private readonly Func<string?> _defenderPathResolver;
    private readonly Func<string?> _ffmpegPathResolver;

    public PostProcessor(
        ILogger<PostProcessor> logger,
        Func<string, string, CancellationToken, Task<int>>? processRunner = null,
        Func<string?>? defenderPathResolver = null,
        Func<string?>? ffmpegPathResolver = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _processRunner = processRunner ?? RunProcessAsync;
        _defenderPathResolver = defenderPathResolver ?? ResolveDefenderCliPath;
        _ffmpegPathResolver = ffmpegPathResolver ?? ResolveFfmpegCliPath;
    }

    public async Task<PostProcessResult> ExecuteAsync(
        DownloadItem item,
        PostProcessOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(options);

        var currentPath = item.FinalPath;
        if (string.IsNullOrWhiteSpace(currentPath) || !File.Exists(currentPath))
        {
            return new PostProcessResult(false, null, false, null, currentPath, "Target file not found.");
        }

        var virusScanExecuted = false;
        bool? virusScanClean = null;

        if (options.ScanWithWindowsDefender)
        {
            var mpCmdRun = _defenderPathResolver();
            if (!string.IsNullOrWhiteSpace(mpCmdRun))
            {
                virusScanExecuted = true;
                var safePath = Path.GetFullPath(currentPath).Replace("\"", string.Empty, StringComparison.Ordinal);
                var args = $"-Scan -ScanType 3 -File \"{safePath}\"";
                var exitCode = await _processRunner(mpCmdRun, args, ct).ConfigureAwait(false);
                virusScanClean = exitCode == 0;

                if (exitCode != 0)
                {
                    return new PostProcessResult(
                        Extracted: false,
                        ExtractedDirectory: null,
                        VirusScanExecuted: true,
                        VirusScanClean: false,
                        FinalPathAfterMove: currentPath,
                        DiagnosticMessage: $"Windows Defender flagged file (exit code {exitCode}); post-processing halted.");
                }
            }
            else if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("MpCmdRun.exe not located; skipping Windows Defender CLI scan.");
            }
        }

        if (!string.IsNullOrWhiteSpace(options.AutoMoveDirectory))
        {
            var destDir = Path.GetFullPath(options.AutoMoveDirectory);
            Directory.CreateDirectory(destDir);
            var destPath = GetUniquePath(Path.Combine(destDir, Path.GetFileName(currentPath)));
            await MoveFileAsync(currentPath, destPath, ct).ConfigureAwait(false);
            currentPath = destPath;
        }

        var extracted = false;
        string? extractedDir = null;

        if (options.AutoExtractArchives && SupportedArchives.Contains(Path.GetExtension(currentPath)))
        {
            var parentDir = Path.GetDirectoryName(currentPath) ?? AppContext.BaseDirectory;
            var folderName = Path.GetFileNameWithoutExtension(currentPath);
            extractedDir = Path.Combine(parentDir, string.IsNullOrWhiteSpace(folderName) ? "Extracted" : folderName);
            Directory.CreateDirectory(extractedDir);

            await ExtractSafelyAsync(currentPath, extractedDir, ct).ConfigureAwait(false);
            extracted = true;
        }

        var converted = false;
        string? convertedFilePath = null;
        var diagnostics = new List<string>();
        var customRulesExecuted = 0;

        if (options.AutoConvertMedia)
        {
            var convertOutcome = await TryAutoConvertMediaAsync(currentPath, options, ct).ConfigureAwait(false);
            converted = convertOutcome.Converted;
            convertedFilePath = convertOutcome.OutputPath;
            if (!string.IsNullOrWhiteSpace(convertOutcome.Diagnostic))
            {
                diagnostics.Add(convertOutcome.Diagnostic);
            }

            if (converted && options.AutoConvertOverwriteOriginal && !string.IsNullOrWhiteSpace(convertedFilePath))
            {
                currentPath = convertedFilePath;
            }
        }

        if (options.CustomRules is { Count: > 0 })
        {
            foreach (var rule in options.CustomRules)
            {
                ct.ThrowIfCancellationRequested();
                if (rule is null || !rule.IsEnabled)
                {
                    continue;
                }

                var currentExt = Path.GetExtension(currentPath);
                if (!MatchesDomainPattern(item.OriginalUrl, rule.DomainPattern) &&
                    !MatchesDomainPattern(item.Url, rule.DomainPattern))
                {
                    continue;
                }

                if (!MatchesSourceExtensions(currentExt, rule.SourceExtensions))
                {
                    continue;
                }

                switch (rule.ActionType)
                {
                    case PostProcessActionType.ConvertMedia:
                    {
                        var targetFmt = (rule.TargetFormat ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
                        var isVideoTarget = AllowedVideoTargetFormats.Contains(targetFmt);
                        var isAudioTarget = AllowedAudioTargetFormats.Contains(targetFmt);
                        if (!isVideoTarget && !isAudioTarget)
                        {
                            diagnostics.Add($"Rule '{rule.Name}': unsupported target format '{targetFmt}'.");
                            break;
                        }

                        var outcome = await ConvertMediaFileAsync(
                            currentPath,
                            targetFmt,
                            isVideo: isVideoTarget,
                            overwriteOriginal: rule.OverwriteOriginal,
                            ct).ConfigureAwait(false);

                        if (outcome.Converted)
                        {
                            customRulesExecuted++;
                            converted = true;
                            convertedFilePath = outcome.OutputPath;
                            if (rule.OverwriteOriginal && !string.IsNullOrWhiteSpace(outcome.OutputPath))
                            {
                                currentPath = outcome.OutputPath;
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(outcome.Diagnostic))
                        {
                            diagnostics.Add($"Rule '{rule.Name}': {outcome.Diagnostic}");
                        }

                        break;
                    }

                    case PostProcessActionType.MoveToDirectory:
                    {
                        if (!string.IsNullOrWhiteSpace(rule.TargetDirectory) && File.Exists(currentPath))
                        {
                            var destDir = Path.GetFullPath(rule.TargetDirectory.Trim());
                            Directory.CreateDirectory(destDir);
                            var destPath = GetUniquePath(Path.Combine(destDir, Path.GetFileName(currentPath)));
                            await MoveFileAsync(currentPath, destPath, ct).ConfigureAwait(false);
                            currentPath = destPath;
                            customRulesExecuted++;
                            diagnostics.Add($"Rule '{rule.Name}': moved to {destPath}");
                        }

                        break;
                    }

                    case PostProcessActionType.ExtractArchive:
                    {
                        if (SupportedArchives.Contains(currentExt) && File.Exists(currentPath))
                        {
                            var baseTarget = string.IsNullOrWhiteSpace(rule.TargetDirectory)
                                ? (Path.GetDirectoryName(currentPath) ?? AppContext.BaseDirectory)
                                : Path.GetFullPath(rule.TargetDirectory.Trim());
                            var folderName = Path.GetFileNameWithoutExtension(currentPath);
                            var ruleExtractDir = Path.Combine(baseTarget, string.IsNullOrWhiteSpace(folderName) ? "Extracted" : folderName);
                            Directory.CreateDirectory(ruleExtractDir);
                            await ExtractSafelyAsync(currentPath, ruleExtractDir, ct).ConfigureAwait(false);
                            extracted = true;
                            extractedDir = ruleExtractDir;
                            customRulesExecuted++;
                            diagnostics.Add($"Rule '{rule.Name}': extracted to {ruleExtractDir}");
                        }

                        break;
                    }

                    case PostProcessActionType.RunCommand:
                    {
                        if (!string.IsNullOrWhiteSpace(rule.CommandTemplate) && File.Exists(currentPath))
                        {
                            var fullFile = Path.GetFullPath(currentPath);
                            var dir = Path.GetDirectoryName(fullFile) ?? string.Empty;
                            var nameNoExt = Path.GetFileNameWithoutExtension(fullFile);
                            var cmdExpanded = BuildSafePostProcessCommand(rule.CommandTemplate, fullFile, dir, nameNoExt, currentExt);
                            if (string.IsNullOrWhiteSpace(cmdExpanded))
                            {
                                diagnostics.Add($"Rule '{rule.Name}': skipped unsafe or empty command template.");
                                break;
                            }

                            var exitCode = await _processRunner("cmd.exe", $"/c {cmdExpanded}", ct).ConfigureAwait(false);
                            customRulesExecuted++;
                            diagnostics.Add($"Rule '{rule.Name}': command exited with code {exitCode}");
                        }

                        break;
                    }
                }
            }
        }

        return new PostProcessResult(
            Extracted: extracted,
            ExtractedDirectory: extractedDir,
            VirusScanExecuted: virusScanExecuted,
            VirusScanClean: virusScanClean,
            FinalPathAfterMove: currentPath,
            DiagnosticMessage: diagnostics.Count > 0 ? string.Join(" | ", diagnostics) : null,
            Converted: converted,
            ConvertedFilePath: convertedFilePath,
            CustomRulesExecuted: customRulesExecuted);
    }

    internal static string BuildSafePostProcessCommand(
        string template,
        string fullFile,
        string dir,
        string nameNoExt,
        string currentExt)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return string.Empty;
        }

        // Prevent multi-line command injection via CR/LF in template.
        var cleanTemplate = template.Replace("\r", string.Empty, StringComparison.Ordinal)
                                    .Replace("\n", string.Empty, StringComparison.Ordinal)
                                    .Trim();
        if (string.IsNullOrWhiteSpace(cleanTemplate))
        {
            return string.Empty;
        }

        // Neutralize cmd.exe shell metacharacters in untrusted downloaded file names/paths
        // so filenames like "video & calc.exe" or "%COMSPEC%" cannot execute arbitrary commands.
        var safeFile = SanitizeCmdPathPlaceholder(fullFile);
        var safeDir = SanitizeCmdPathPlaceholder(dir);
        var safeName = SanitizeCmdTokenPlaceholder(nameNoExt);
        var safeExt = SanitizeCmdTokenPlaceholder(currentExt);

        return cleanTemplate
            .Replace("{file}", $"\"{safeFile}\"", StringComparison.OrdinalIgnoreCase)
            .Replace("{dir}", $"\"{safeDir}\"", StringComparison.OrdinalIgnoreCase)
            .Replace("{name}", safeName, StringComparison.OrdinalIgnoreCase)
            .Replace("{ext}", safeExt, StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeCmdPathPlaceholder(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is '"' or '%' or '!' or '&' or '|' or '<' or '>' or '^' or '\r' or '\n' or '\0')
            {
                continue;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static string SanitizeCmdTokenPlaceholder(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is '"' or '\'' or '`' or '%' or '!' or '&' or '|' or '<' or '>' or '^' or ';' or '(' or ')' or '\r' or '\n' or '\0')
            {
                continue;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    internal static bool MatchesDomainPattern(string? sourceUrl, string? domainPattern)
    {
        if (string.IsNullOrWhiteSpace(domainPattern))
        {
            return true;
        }

        var trimmed = domainPattern.Trim();
        if (trimmed is "*" or "*.*" or "all")
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(sourceUrl) || !Uri.TryCreate(sourceUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host.Trim().ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal) && host.Length > 4)
        {
            host = host[4..];
        }

        var tokens = trimmed.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var rawToken in tokens)
        {
            if (rawToken is "*" or "*.*")
            {
                return true;
            }

            var token = rawToken.Trim().ToLowerInvariant();
            if (Uri.TryCreate(token, UriKind.Absolute, out var tokenUri) && !string.IsNullOrWhiteSpace(tokenUri.Host))
            {
                token = tokenUri.Host.ToLowerInvariant();
            }

            var isWildcard = token.StartsWith("*.", StringComparison.Ordinal);
            if (isWildcard)
            {
                token = token[2..];
            }

            token = token.TrimStart('.').TrimEnd('/');
            if (token.StartsWith("www.", StringComparison.Ordinal) && token.Length > 4)
            {
                token = token[4..];
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                continue;
            }

            if (string.Equals(host, token, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool MatchesSourceExtensions(string fileExtension, string? sourceExtensions)
    {
        if (string.IsNullOrWhiteSpace(sourceExtensions))
        {
            return true;
        }

        var trimmed = sourceExtensions.Trim();
        if (trimmed is "*" or "*.*" or "all")
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(fileExtension))
        {
            return false;
        }

        var tokens = trimmed.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (token is "*" or "*.*")
            {
                return true;
            }

            var cleaned = token.TrimStart('*').Trim();
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                continue;
            }

            var normalized = cleaned.StartsWith('.') ? cleaned : "." + cleaned;
            if (string.Equals(fileExtension, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private Task<(bool Converted, string? OutputPath, string? Diagnostic)> TryAutoConvertMediaAsync(
        string sourcePath,
        PostProcessOptions options,
        CancellationToken ct)
    {
        var sourceExt = Path.GetExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(sourceExt))
        {
            return Task.FromResult<(bool, string?, string?)>((false, null, null));
        }

        bool isVideo;
        string? rawTarget;
        if (SupportedVideoInputExtensions.Contains(sourceExt))
        {
            isVideo = true;
            rawTarget = options.AutoConvertVideoFormat;
        }
        else if (SupportedAudioInputExtensions.Contains(sourceExt))
        {
            isVideo = false;
            rawTarget = options.AutoConvertAudioFormat;
        }
        else
        {
            return Task.FromResult<(bool, string?, string?)>((false, null, null));
        }

        var targetExt = (rawTarget ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(targetExt) ||
            string.Equals(targetExt, "none", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<(bool, string?, string?)>((false, null, null));
        }

        var allowedSet = isVideo ? AllowedVideoTargetFormats : AllowedAudioTargetFormats;
        if (!allowedSet.Contains(targetExt))
        {
            return Task.FromResult<(bool, string?, string?)>((false, null, $"Unsupported Auto Convert target format '{targetExt}'."));
        }

        return ConvertMediaFileAsync(sourcePath, targetExt, isVideo, options.AutoConvertOverwriteOriginal, ct);
    }

    private async Task<(bool Converted, string? OutputPath, string? Diagnostic)> ConvertMediaFileAsync(
        string sourcePath,
        string targetExt,
        bool isVideo,
        bool overwriteOriginal,
        CancellationToken ct)
    {
        var sourceExt = Path.GetExtension(sourcePath);
        if (string.Equals(sourceExt, "." + targetExt, StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, null);
        }

        var ffmpegPath = _ffmpegPathResolver();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            if (_logger.IsEnabled(LogLevel.Warning))
            {
                _logger.LogWarning("Auto Convert skipped for {File}: ffmpeg.exe not installed.", sourcePath);
            }

            return (false, null, "Auto Convert skipped: FFmpeg is not installed.");
        }

        var fullSource = Path.GetFullPath(sourcePath);
        var dir = Path.GetDirectoryName(fullSource) ?? AppContext.BaseDirectory;
        var baseName = Path.GetFileNameWithoutExtension(fullSource);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "converted";
        }

        var tempOutput = Path.Combine(dir, $"{baseName}.jdi_conv_{Guid.NewGuid():N}.{targetExt}");
        try
        {
            var canTryStreamCopy = isVideo && targetExt is "mp4" or "mkv" or "mov";
            var exitCode = -1;

            if (canTryStreamCopy)
            {
                var copyArgs = BuildFfmpegConvertArguments(fullSource, tempOutput, targetExt, isVideo, tryStreamCopy: true);
                exitCode = await _processRunner(ffmpegPath, copyArgs, ct).ConfigureAwait(false);
                if (exitCode != 0 || !File.Exists(tempOutput) || new FileInfo(tempOutput).Length == 0)
                {
                    TryDeleteFile(tempOutput);
                    exitCode = -1;
                }
            }

            if (exitCode != 0)
            {
                var encodeArgs = BuildFfmpegConvertArguments(fullSource, tempOutput, targetExt, isVideo, tryStreamCopy: false);
                exitCode = await _processRunner(ffmpegPath, encodeArgs, ct).ConfigureAwait(false);
            }

            if (exitCode != 0 || !File.Exists(tempOutput) || new FileInfo(tempOutput).Length == 0)
            {
                TryDeleteFile(tempOutput);
                return (false, null, $"FFmpeg auto-convert failed (exit code {exitCode}).");
            }

            var desiredPath = Path.Combine(dir, $"{baseName}.{targetExt}");
            string finalOutputPath;
            if (overwriteOriginal)
            {
                finalOutputPath = desiredPath;
                File.Move(tempOutput, finalOutputPath, overwrite: true);
                if (!string.Equals(fullSource, finalOutputPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(fullSource);
                }
            }
            else
            {
                finalOutputPath = GetUniquePath(desiredPath);
                File.Move(tempOutput, finalOutputPath, overwrite: false);
            }

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation(
                    "Auto-converted {Source} -> {Output} (overwrite={Overwrite}).",
                    fullSource,
                    finalOutputPath,
                    overwriteOriginal);
            }

            return (true, finalOutputPath, $"Converted to .{targetExt}");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempOutput);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            TryDeleteFile(tempOutput);
            if (_logger.IsEnabled(LogLevel.Warning))
            {
                _logger.LogWarning(ex, "Auto Convert failed for {Source}.", fullSource);
            }

            return (false, null, $"Auto Convert error: {ex.Message}");
        }
    }

    internal static string BuildFfmpegConvertArguments(
        string inputPath,
        string outputPath,
        string targetFormat,
        bool isVideo,
        bool tryStreamCopy)
    {
        var safeInput = Path.GetFullPath(inputPath).Replace("\"", string.Empty, StringComparison.Ordinal);
        var safeOutput = Path.GetFullPath(outputPath).Replace("\"", string.Empty, StringComparison.Ordinal);
        var fmt = targetFormat.Trim().TrimStart('.').ToLowerInvariant();

        string codecArgs;
        if (isVideo)
        {
            codecArgs = fmt switch
            {
                "mp4" or "mov" when tryStreamCopy => "-map 0:v:0? -map 0:a? -c:v copy -c:a aac -b:a 192k -movflags +faststart",
                "mp4" or "mov" => "-map 0:v:0? -map 0:a? -c:v libx264 -preset veryfast -crf 21 -c:a aac -b:a 192k -movflags +faststart",
                "mkv" when tryStreamCopy => "-map 0 -c copy",
                "mkv" => "-map 0:v:0? -map 0:a? -c:v libx264 -preset veryfast -crf 21 -c:a aac -b:a 192k",
                "webm" => "-map 0:v:0? -map 0:a? -c:v libvpx-vp9 -crf 30 -b:v 0 -c:a libopus -b:a 128k",
                "avi" => "-map 0:v:0? -map 0:a? -c:v mpeg4 -q:v 4 -c:a libmp3lame -q:a 2",
                _ => "-c copy"
            };
        }
        else
        {
            codecArgs = fmt switch
            {
                "mp3" => "-vn -c:a libmp3lame -q:a 2",
                "m4a" => "-vn -c:a aac -b:a 192k",
                "flac" => "-vn -c:a flac",
                "wav" => "-vn -c:a pcm_s16le",
                "opus" => "-vn -c:a libopus -b:a 160k",
                "ogg" => "-vn -c:a libvorbis -q:a 5",
                _ => "-vn"
            };
        }

        return $"-y -hide_banner -loglevel error -i \"{safeInput}\" {codecArgs} \"{safeOutput}\"";
    }

    public static string? ResolveFfmpegCliPath()
    {
        var defaultPath = AppPaths.GetFfmpegPath();
        if (File.Exists(defaultPath))
        {
            return defaultPath;
        }

        var installDir = AppPaths.GetInstallDirectory();
        var installBin = Path.Combine(installDir, "bin", "ffmpeg.exe");
        if (File.Exists(installBin))
        {
            return installBin;
        }

        var installRoot = Path.Combine(installDir, "ffmpeg.exe");
        if (File.Exists(installRoot))
        {
            return installRoot;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // Skip malformed PATH entries.
                }
            }
        }

        return null;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }

    private static async Task MoveFileAsync(string sourcePath, string destPath, CancellationToken ct)
    {
        var sourceRoot = Path.GetPathRoot(Path.GetFullPath(sourcePath));
        var destRoot = Path.GetPathRoot(Path.GetFullPath(destPath));
        if (string.Equals(sourceRoot, destRoot, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(sourcePath, destPath);
            return;
        }

        // Cross-volume move: stream copy asynchronously with CancellationToken, then remove source.
        var tempDest = destPath + ".jdi.moving";
        try
        {
            await using (var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 262_144, useAsync: true))
            await using (var dst = new FileStream(tempDest, FileMode.Create, FileAccess.Write, FileShare.None, 262_144, useAsync: true))
            {
                await src.CopyToAsync(dst, 262_144, ct).ConfigureAwait(false);
                await dst.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempDest, destPath, overwrite: true);
            File.Delete(sourcePath);
        }
        catch
        {
            if (File.Exists(tempDest))
            {
                try
                {
                    File.Delete(tempDest);
                }
                catch (IOException)
                {
                    // Best-effort temp cleanup.
                }
            }

            throw;
        }
    }

    private const long MaxSafeExtractBytes = 50L * 1024 * 1024 * 1024; // 50 GB zip-bomb ceiling

    private static async Task ExtractSafelyAsync(string archivePath, string destinationDir, CancellationToken ct)
    {
        var fullDestDir = Path.GetFullPath(destinationDir);
        var fullDestPrefix = fullDestDir.EndsWith(Path.DirectorySeparatorChar)
            ? fullDestDir
            : fullDestDir + Path.DirectorySeparatorChar;

        using var archive = ArchiveFactory.Open(archivePath);

        long totalUncompressedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key))
            {
                continue;
            }

            var targetPath = Path.GetFullPath(Path.Combine(fullDestDir, entry.Key));
            if (!targetPath.StartsWith(fullDestPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Archive entry '{entry.Key}' escapes destination directory.");
            }

            if (entry.Size > 0)
            {
                totalUncompressedBytes += entry.Size;
                if (totalUncompressedBytes > MaxSafeExtractBytes)
                {
                    throw new InvalidOperationException("Archive uncompressed size exceeds safety ceiling (possible zip bomb).");
                }
            }
        }

        // Verify available disk space before extraction (keep 100 MB safety headroom)
        var root = Path.GetPathRoot(fullDestDir);
        if (!string.IsNullOrWhiteSpace(root) && totalUncompressedBytes > 0)
        {
            try
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.AvailableFreeSpace < totalUncompressedBytes + (100L * 1024 * 1024))
                {
                    throw new IOException($"Insufficient free disk space to extract archive ({totalUncompressedBytes / (1024 * 1024)} MB required).");
                }
            }
            catch (ArgumentException)
            {
                // Ignore UNC paths where DriveInfo is not applicable.
            }
        }

        await archive.WriteToDirectoryAsync(
            fullDestDir,
            new ExtractionOptions
            {
                ExtractFullPath = true,
                Overwrite = true
            },
            progress: null,
            cancellationToken: ct).ConfigureAwait(false);
    }

    public static string? ResolveDefenderCliPath()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var classic = Path.Combine(programFiles, "Windows Defender", "MpCmdRun.exe");
        if (File.Exists(classic))
        {
            return classic;
        }

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var platformRoot = Path.Combine(programData, "Microsoft", "Windows Defender", "Platform");
        if (!Directory.Exists(platformRoot))
        {
            return null;
        }

        return Directory.GetDirectories(platformRoot)
            .OrderByDescending(static d => d, StringComparer.OrdinalIgnoreCase)
            .Select(static d => Path.Combine(d, "MpCmdRun.exe"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// On-demand single-file Windows Defender scan invoked from TaskDetailsWindow.
    /// Completely isolated from the post-download pipeline.
    /// </summary>
    public static async Task<DefenderScanResult> ScanFileOnDemandAsync(
        string filePath,
        Func<string?>? defenderPathResolver = null,
        Func<string, string, CancellationToken, Task<int>>? processRunner = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new DefenderScanResult(
                DefenderScanOutcome.Skipped,
                null,
                "Không tìm thấy tệp trên ổ đĩa để quét.",
                sw.Elapsed);
        }

        var mpCmdRun = (defenderPathResolver ?? ResolveDefenderCliPath)();
        if (string.IsNullOrWhiteSpace(mpCmdRun))
        {
            return new DefenderScanResult(
                DefenderScanOutcome.Skipped,
                null,
                "Không tìm thấy Windows Defender CLI (MpCmdRun.exe) trên hệ thống.",
                sw.Elapsed);
        }

        try
        {
            var fullPath = Path.GetFullPath(filePath);
            int exitCode;
            if (processRunner is not null)
            {
                var safePath = fullPath.Replace("\"", string.Empty, StringComparison.Ordinal);
                exitCode = await processRunner(mpCmdRun, $"-Scan -ScanType 3 -File \"{safePath}\"", ct).ConfigureAwait(false);
            }
            else
            {
                using var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = mpCmdRun,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                proc.StartInfo.ArgumentList.Add("-Scan");
                proc.StartInfo.ArgumentList.Add("-ScanType");
                proc.StartInfo.ArgumentList.Add("3");
                proc.StartInfo.ArgumentList.Add("-File");
                proc.StartInfo.ArgumentList.Add(fullPath);

                proc.Start();
                var outTask = proc.StandardOutput.ReadToEndAsync(ct);
                var errTask = proc.StandardError.ReadToEndAsync(ct);
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                _ = await outTask.ConfigureAwait(false);
                _ = await errTask.ConfigureAwait(false);
                exitCode = proc.ExitCode;
            }

            return exitCode switch
            {
                0 => new DefenderScanResult(
                    DefenderScanOutcome.Clean,
                    0,
                    $"An toàn — Windows Defender không phát hiện mối đe dọa ({sw.Elapsed.TotalSeconds:0.0}s).",
                    sw.Elapsed),
                2 => new DefenderScanResult(
                    DefenderScanOutcome.ThreatDetected,
                    2,
                    "Cảnh báo — Windows Defender phát hiện mối đe dọa tiềm ẩn trong tệp này!",
                    sw.Elapsed),
                _ => new DefenderScanResult(
                    DefenderScanOutcome.Error,
                    exitCode,
                    $"Windows Defender trả về mã thoát {exitCode}.",
                    sw.Elapsed)
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DefenderScanResult(
                DefenderScanOutcome.Error,
                null,
                $"Lỗi khi quét Defender: {ex.Message}",
                sw.Elapsed);
        }
    }

    private static async Task<int> RunProcessAsync(string fileName, string arguments, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        _ = await stdoutTask.ConfigureAwait(false);
        _ = await stderrTask.ConfigureAwait(false);
        return process.ExitCode;
    }

    private static string GetUniquePath(string candidate)
    {
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        var dir = Path.GetDirectoryName(candidate) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(candidate);
        var ext = Path.GetExtension(candidate);

        for (var i = 1; i < 10_000; i++)
        {
            var next = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(next))
            {
                return next;
            }
        }

        return candidate;
    }
}

public enum DefenderScanOutcome
{
    Clean,
    ThreatDetected,
    Skipped,
    Error
}

public sealed record DefenderScanResult(
    DefenderScanOutcome Outcome,
    int? ExitCode,
    string Message,
    TimeSpan Elapsed);
