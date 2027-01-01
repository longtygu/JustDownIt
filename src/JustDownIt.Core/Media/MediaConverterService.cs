using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Automation;
using JustDownIt.Core.Models;

namespace JustDownIt.Core.Media;

/// <summary>
/// Dedicated FFmpeg-powered media conversion service with metadata probing,
/// detailed video/audio quality controls, real-time progress parsing (-progress pipe:1),
/// and safe atomic output replacement or copy creation.
/// </summary>
public sealed partial class MediaConverterService : IMediaConverterService
{
    public static readonly HashSet<string> VideoFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "mkv", "webm", "mov", "avi", "gif"
    };

    public static readonly HashSet<string> AudioFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "m4a", "flac", "wav", "opus", "ogg", "aac"
    };

    private readonly Func<string?> _ffmpegPathResolver;

    public MediaConverterService(Func<string?>? ffmpegPathResolver = null)
    {
        _ffmpegPathResolver = ffmpegPathResolver ?? PostProcessor.ResolveFfmpegCliPath;
    }

    public bool IsFfmpegAvailable => !string.IsNullOrWhiteSpace(ResolveFfmpegPath());

    public string? ResolveFfmpegPath() => _ffmpegPathResolver();

    public static bool IsAudioOutputFormat(string? targetFormat) =>
        !string.IsNullOrWhiteSpace(targetFormat) &&
        AudioFormats.Contains(targetFormat.Trim().TrimStart('.'));

    public static bool IsVideoOutputFormat(string? targetFormat) =>
        !string.IsNullOrWhiteSpace(targetFormat) &&
        VideoFormats.Contains(targetFormat.Trim().TrimStart('.'));

    [GeneratedRegex(@"Duration:\s*(?<h>\d{2}):(?<m>\d{2}):(?<s>\d{2}(?:\.\d+)?)", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"Stream\s+#\d+:\d+[^:]*:\s*Video:\s*(?<codec>[a-zA-Z0-9_]+).*?(?<w>\d{2,5})x(?<h>\d{2,5})(?:.*?(?<fps>\d+(?:\.\d+)?)\s*fps)?", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex VideoStreamRegex();

    [GeneratedRegex(@"Stream\s+#\d+:\d+[^:]*:\s*Audio:\s*(?<codec>[a-zA-Z0-9_]+)(?:.*?(?<hz>\d{4,6})\s*Hz)?(?:.*?(?<kbps>\d+)\s*kb/s)?", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex AudioStreamRegex();

    public async Task<MediaProbeSummary> ProbeFileAsync(string inputPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        var fullPath = Path.GetFullPath(inputPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp nguồn.", fullPath);
        }

        var sizeBytes = new FileInfo(fullPath).Length;
        var ffmpegPath = ResolveFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return new MediaProbeSummary(fullPath, sizeBytes, null, null, null, null, null, null, null, false, false);
        }

        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(fullPath);

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        _ = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        return ParseProbeOutput(fullPath, sizeBytes, stderr);
    }

    internal static MediaProbeSummary ParseProbeOutput(string fullPath, long fileSizeBytes, string ffmpegStderr)
    {
        TimeSpan? duration = null;
        var durMatch = DurationRegex().Match(ffmpegStderr);
        if (durMatch.Success &&
            int.TryParse(durMatch.Groups["h"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) &&
            int.TryParse(durMatch.Groups["m"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mins) &&
            double.TryParse(durMatch.Groups["s"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs))
        {
            duration = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(mins) + TimeSpan.FromSeconds(secs);
        }

        string? vCodec = null;
        string? resolution = null;
        int? width = null;
        int? height = null;
        double? fps = null;
        var hasVideo = false;
        var vMatch = VideoStreamRegex().Match(ffmpegStderr);
        if (vMatch.Success)
        {
            vCodec = vMatch.Groups["codec"].Value;
            // Ignore embedded cover art (mjpeg/png) when deciding whether input has real video.
            if (!string.Equals(vCodec, "mjpeg", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(vCodec, "png", StringComparison.OrdinalIgnoreCase))
            {
                hasVideo = true;
                if (int.TryParse(vMatch.Groups["w"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedW))
                {
                    width = parsedW;
                }

                if (int.TryParse(vMatch.Groups["h"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedH))
                {
                    height = parsedH;
                }

                resolution = $"{vMatch.Groups["w"].Value}x{vMatch.Groups["h"].Value}";
                if (vMatch.Groups["fps"].Success &&
                    double.TryParse(vMatch.Groups["fps"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedFps))
                {
                    fps = parsedFps;
                }
            }
            else
            {
                vCodec = null;
            }
        }

        string? aCodec = null;
        int? sampleRate = null;
        int? audioBitrate = null;
        var hasAudio = false;
        var aMatch = AudioStreamRegex().Match(ffmpegStderr);
        if (aMatch.Success)
        {
            hasAudio = true;
            aCodec = aMatch.Groups["codec"].Value;
            if (aMatch.Groups["hz"].Success &&
                int.TryParse(aMatch.Groups["hz"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hz))
            {
                sampleRate = hz;
            }

            if (aMatch.Groups["kbps"].Success &&
                int.TryParse(aMatch.Groups["kbps"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps))
            {
                audioBitrate = kbps;
            }
        }

        return new MediaProbeSummary(
            fullPath,
            fileSizeBytes,
            duration,
            vCodec,
            resolution,
            fps,
            aCodec,
            audioBitrate,
            sampleRate,
            hasVideo,
            hasAudio,
            width,
            height);
    }

    // ---- 2-Pass Shrink-to-Size Planner & Executor (ported from JustDownIt V2) ----

    private const double ShrinkSafetyFactor = 0.92;
    private const int ShrinkMinVideoKbps = 150;
    private const int ShrinkMinAudioKbps = 32;
    private const int ShrinkMaxAudioKbps = 320;
    private static readonly int[] Mp3BitrateLadder = [32, 48, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];

    public ShrinkPlan PlanShrink(MediaProbeSummary probe, double targetMegabytes)
    {
        ArgumentNullException.ThrowIfNull(probe);

        var safeTargetMb = double.IsNaN(targetMegabytes) || double.IsInfinity(targetMegabytes)
            ? 0
            : Math.Round(targetMegabytes, 2);
        var targetBytes = (long)Math.Max(0, safeTargetMb * 1_048_576.0);

        if (safeTargetMb < 0.25 || probe.Duration is null || probe.Duration.Value.TotalSeconds <= 0.1 ||
            (!probe.HasVideo && !probe.HasAudio))
        {
            return new ShrinkPlan(
                ShrinkVerdict.InvalidInput,
                ShrinkGrade.None,
                !probe.HasVideo,
                safeTargetMb,
                targetBytes,
                probe.FileSizeBytes,
                0,
                0,
                null,
                null,
                probe.HasVideo ? "mp4" : "mp3",
                "Không thể tính toán: thiếu thời lượng media hoặc dung lượng mục tiêu không hợp lệ.",
                "Hãy chọn tệp video/âm thanh hợp lệ và đặt dung lượng mục tiêu ≥ 0.25 MB.");
        }

        if (probe.FileSizeBytes > 0 && probe.FileSizeBytes <= targetBytes)
        {
            var curMb = probe.FileSizeBytes / 1_048_576.0;
            return new ShrinkPlan(
                ShrinkVerdict.AlreadySmall,
                ShrinkGrade.Good,
                !probe.HasVideo,
                safeTargetMb,
                targetBytes,
                probe.FileSizeBytes,
                0,
                probe.AudioBitrateKbps ?? 192,
                probe.Height,
                null,
                probe.HasVideo ? "mp4" : "mp3",
                $"Tệp gốc ({curMb:0.00} MB) đã nhỏ hơn mục tiêu {safeTargetMb:0.##} MB — không cần nén thêm.");
        }

        var durationSec = probe.Duration.Value.TotalSeconds;
        var usableBits = targetBytes * 8.0 * ShrinkSafetyFactor;
        var totalKbps = usableBits / (durationSec * 1000.0);

        if (!probe.HasVideo && probe.HasAudio)
        {
            if (totalKbps < ShrinkMinAudioKbps)
            {
                return new ShrinkPlan(
                    ShrinkVerdict.TooLong,
                    ShrinkGrade.None,
                    IsAudioOnly: true,
                    safeTargetMb,
                    targetBytes,
                    targetBytes,
                    0,
                    0,
                    null,
                    null,
                    "mp3",
                    $"Âm thanh quá dài ({FormatSimpleDuration(probe.Duration.Value)}) để nén xuống {safeTargetMb:0.##} MB.",
                    $"Cần ít nhất ~{Math.Ceiling((durationSec * ShrinkMinAudioKbps * 1000.0) / (8.0 * ShrinkSafetyFactor * 1_048_576.0))} MB.");
            }

            var capped = Math.Min(totalKbps, ShrinkMaxAudioKbps);
            var chosenAudio = Mp3BitrateLadder[0];
            foreach (var rung in Mp3BitrateLadder)
            {
                if (rung <= capped)
                {
                    chosenAudio = rung;
                }
            }

            var audioGrade = chosenAudio >= 160
                ? ShrinkGrade.Good
                : (chosenAudio >= 96 ? ShrinkGrade.Ok : ShrinkGrade.Low);
            var estAudioBytes = (long)((chosenAudio * 1000.0 * durationSec) / 8.0 * 1.03);
            var audioWarn = audioGrade == ShrinkGrade.Low
                ? "Bitrate âm thanh thấp (< 96 kbps), chất lượng có thể giảm rõ rệt."
                : null;

            return new ShrinkPlan(
                ShrinkVerdict.Ready,
                audioGrade,
                IsAudioOnly: true,
                safeTargetMb,
                targetBytes,
                Math.Min(estAudioBytes, targetBytes),
                0,
                chosenAudio,
                null,
                null,
                "mp3",
                $"MP3 CBR {chosenAudio} kbps · Dự kiến ~{Math.Min(estAudioBytes, targetBytes) / 1_048_576.0:0.0} MB / {safeTargetMb:0.##} MB",
                audioWarn);
        }

        // Video 2-pass H.264 plan
        var audioKbps = !probe.HasAudio
            ? 0
            : (totalKbps >= 1600 ? 128 : totalKbps >= 800 ? 96 : totalKbps >= 400 ? 64 : 48);

        var videoKbps = (int)Math.Floor(totalKbps - audioKbps);
        if (videoKbps < ShrinkMinVideoKbps)
        {
            var minNeededMb = Math.Ceiling((durationSec * (ShrinkMinVideoKbps + audioKbps) * 1000.0) / (8.0 * ShrinkSafetyFactor * 1_048_576.0));
            return new ShrinkPlan(
                ShrinkVerdict.TooLong,
                ShrinkGrade.None,
                IsAudioOnly: false,
                safeTargetMb,
                targetBytes,
                targetBytes,
                0,
                audioKbps,
                null,
                null,
                "mp4",
                $"Video quá dài ({FormatSimpleDuration(probe.Duration.Value)}) để nén xuống {safeTargetMb:0.##} MB.",
                $"Tăng mục tiêu lên tối thiểu ~{minNeededMb:0} MB hoặc cắt bớt thời lượng.");
        }

        var recommendedCap = videoKbps >= 2500 ? 1080 : videoKbps >= 1200 ? 720 : videoKbps >= 600 ? 480 : 360;
        int? targetHeight = null;
        if (probe.Height is > 0)
        {
            if (probe.Height.Value > recommendedCap)
            {
                targetHeight = recommendedCap;
            }
        }
        else if (recommendedCap < 1080)
        {
            targetHeight = recommendedCap;
        }

        int? targetFps = videoKbps < 1500 && (probe.Fps is null or > 30.5) ? 30 : null;
        var videoGrade = videoKbps >= 1800
            ? ShrinkGrade.Good
            : (videoKbps >= 650 ? ShrinkGrade.Ok : ShrinkGrade.Low);

        var estBytes = (long)(((videoKbps + audioKbps) * 1000.0 * durationSec) / 8.0 * 1.04);
        var parts = new List<string>
        {
            $"H.264 2-Pass · {videoKbps} kbps"
        };
        if (audioKbps > 0) parts.Add($"AAC {audioKbps}k");
        if (targetHeight is not null) parts.Add($"{targetHeight}p");
        if (targetFps is not null) parts.Add($"{targetFps}fps");
        parts.Add($"~{Math.Min(estBytes, targetBytes) / 1_048_576.0:0.0} MB");

        var warning = videoGrade == ShrinkGrade.Low
            ? "Bitrate video thấp (< 650 kbps) — có thể xuất hiện nén khối, nên cân nhắc tăng dung lượng mục tiêu."
            : null;

        return new ShrinkPlan(
            ShrinkVerdict.Ready,
            videoGrade,
            IsAudioOnly: false,
            safeTargetMb,
            targetBytes,
            Math.Min(estBytes, targetBytes),
            videoKbps,
            audioKbps,
            targetHeight,
            targetFps,
            "mp4",
            string.Join(" · ", parts),
            warning);
    }

    public async Task<MediaConvertResult> ShrinkAsync(
        MediaShrinkRequest request,
        IProgress<MediaConvertProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sw = Stopwatch.StartNew();

        var fullInput = Path.GetFullPath(request.InputPath);
        if (!File.Exists(fullInput))
        {
            return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, "Không tìm thấy tệp nguồn trên ổ đĩa.");
        }

        var ffmpegPath = ResolveFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, "Chưa cài đặt FFmpeg.");
        }

        var probe = await ProbeFileAsync(fullInput, ct).ConfigureAwait(false);
        var plan = PlanShrink(probe, request.TargetMegabytes);
        if (plan.Verdict is ShrinkVerdict.InvalidInput or ShrinkVerdict.TooLong)
        {
            return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, plan.Warning ?? plan.Summary);
        }

        var outDir = string.IsNullOrWhiteSpace(request.OutputDirectory)
            ? (Path.GetDirectoryName(fullInput) ?? AppContext.BaseDirectory)
            : Path.GetFullPath(request.OutputDirectory.Trim());
        Directory.CreateDirectory(outDir);

        var stem = Path.GetFileNameWithoutExtension(fullInput);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "shrunk";
        }

        if (plan.Verdict == ShrinkVerdict.AlreadySmall)
        {
            var srcExt = Path.GetExtension(fullInput);
            if (request.OverwriteOriginal)
            {
                return new MediaConvertResult(true, fullInput, fullInput, probe.FileSizeBytes, sw.Elapsed);
            }

            var copyTarget = GetUniqueOutputPath(Path.Combine(outDir, $"{stem}_{plan.TargetMegabytes:0}MB{srcExt}"));
            File.Copy(fullInput, copyTarget, overwrite: false);
            progress?.Report(new MediaConvertProgress(100, probe.Duration ?? TimeSpan.Zero, probe.Duration, null, probe.FileSizeBytes, TimeSpan.Zero, "Tệp gốc đã đủ nhỏ — giữ nguyên chất lượng."));
            return new MediaConvertResult(true, fullInput, copyTarget, probe.FileSizeBytes, sw.Elapsed);
        }

        var targetExt = plan.OutputExtension;
        var tempOutput = Path.Combine(outDir, $"{stem}.jdi_shrink_{Guid.NewGuid():N}.{targetExt}");
        var passLogPrefix = Path.Combine(outDir, $".jdi_2pass_{Guid.NewGuid():N}");

        try
        {
            if (plan.IsAudioOnly)
            {
                var audioArgs = new List<string>
                {
                    "-y", "-hide_banner", "-loglevel", "error",
                    "-progress", "pipe:1", "-nostats",
                    "-i", fullInput,
                    "-vn", "-c:a", "libmp3lame",
                    "-b:a", $"{plan.AudioBitrateKbps}k",
                    tempOutput
                };

                var (ok, err) = await RunFfmpegPassAsync(
                    ffmpegPath, audioArgs, probe.Duration, 0.0, 100.0, "Đang nén âm thanh", progress, ct).ConfigureAwait(false);
                if (!ok)
                {
                    TryDeleteFile(tempOutput);
                    return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, err);
                }
            }
            else
            {
                // Pass 1 (0% -> 45%): analyze bitrate distribution -> NUL
                var pass1Args = BuildShrinkVideoPassArgs(fullInput, plan, passLogPrefix, passNumber: 1, outputPath: "NUL");
                var (ok1, err1) = await RunFfmpegPassAsync(
                    ffmpegPath, pass1Args, probe.Duration, 0.0, 45.0, "2-Pass [1/2] Phân tích", progress, ct).ConfigureAwait(false);
                if (!ok1)
                {
                    return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, err1);
                }

                // Pass 2 (45% -> 100%): encode final MP4 with +faststart
                var pass2Args = BuildShrinkVideoPassArgs(fullInput, plan, passLogPrefix, passNumber: 2, outputPath: tempOutput);
                var (ok2, err2) = await RunFfmpegPassAsync(
                    ffmpegPath, pass2Args, probe.Duration, 45.0, 100.0, "2-Pass [2/2] Nén video", progress, ct).ConfigureAwait(false);
                if (!ok2)
                {
                    TryDeleteFile(tempOutput);
                    return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, err2);
                }
            }

            if (!File.Exists(tempOutput) || new FileInfo(tempOutput).Length == 0)
            {
                TryDeleteFile(tempOutput);
                return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, "FFmpeg không tạo được tệp nén đầu ra.");
            }

            var desiredOutput = request.OverwriteOriginal
                ? Path.Combine(outDir, $"{stem}.{targetExt}")
                : GetUniqueOutputPath(Path.Combine(outDir, $"{stem}_{plan.TargetMegabytes:0.#}MB.{targetExt}"));

            string finalPath;
            if (request.OverwriteOriginal)
            {
                finalPath = desiredOutput;
                File.Move(tempOutput, finalPath, overwrite: true);
                if (!string.Equals(fullInput, finalPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(fullInput);
                }
            }
            else
            {
                finalPath = desiredOutput;
                File.Move(tempOutput, finalPath, overwrite: false);
            }

            var finalSize = new FileInfo(finalPath).Length;
            progress?.Report(new MediaConvertProgress(
                100.0,
                probe.Duration ?? TimeSpan.Zero,
                probe.Duration,
                null,
                finalSize,
                TimeSpan.Zero,
                $"Hoàn tất nén: {Path.GetFileName(finalPath)} ({finalSize / 1_048_576.0:0.00} MB)"));

            return new MediaConvertResult(true, fullInput, finalPath, finalSize, sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempOutput);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempOutput);
            return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, ex.Message);
        }
        finally
        {
            CleanupPassLogFiles(outDir, Path.GetFileName(passLogPrefix));
        }
    }

    private static List<string> BuildShrinkVideoPassArgs(
        string fullInput,
        ShrinkPlan plan,
        string passLogPrefix,
        int passNumber,
        string outputPath)
    {
        var maxRate = Math.Max(plan.VideoBitrateKbps + 64, (int)Math.Round(plan.VideoBitrateKbps * 1.5));
        var bufSize = plan.VideoBitrateKbps * 2;
        var args = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error",
            "-progress", "pipe:1", "-nostats",
            "-i", fullInput,
            "-map", "0:v:0",
            "-c:v", "libx264",
            "-preset", "medium",
            "-b:v", $"{plan.VideoBitrateKbps}k",
            "-maxrate", $"{maxRate}k",
            "-bufsize", $"{bufSize}k",
            "-pix_fmt", "yuv420p",
            "-pass", passNumber.ToString(CultureInfo.InvariantCulture),
            "-passlogfile", passLogPrefix
        };

        if (plan.TargetHeight is > 0)
        {
            args.Add("-vf");
            args.Add($"scale=-2:{plan.TargetHeight.Value}");
        }

        if (plan.TargetFps is > 0)
        {
            args.Add("-r");
            args.Add(plan.TargetFps.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (passNumber == 1)
        {
            args.Add("-an");
            args.Add("-f");
            args.Add("null");
            args.Add(outputPath);
        }
        else
        {
            if (plan.AudioBitrateKbps > 0)
            {
                args.Add("-map");
                args.Add("0:a?");
                args.Add("-c:a");
                args.Add("aac");
                args.Add("-b:a");
                args.Add($"{plan.AudioBitrateKbps}k");
            }
            else
            {
                args.Add("-an");
            }

            args.Add("-movflags");
            args.Add("+faststart");
            args.Add(outputPath);
        }

        return args;
    }

    private static async Task<(bool Success, string? Error)> RunFfmpegPassAsync(
        string ffmpegPath,
        List<string> argList,
        TimeSpan? totalDuration,
        double rangeStartPct,
        double rangeEndPct,
        string phaseLabel,
        IProgress<MediaConvertProgress>? progress,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in argList)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = new Process { StartInfo = psi };
        try
        {
            proc.Start();
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);

            TimeSpan processed = TimeSpan.Zero;
            double? speed = null;
            long outSize = 0;

            while (await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                ct.ThrowIfCancellationRequested();
                var eq = line.IndexOf('=', StringComparison.Ordinal);
                if (eq <= 0)
                {
                    continue;
                }

                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim();
                switch (key)
                {
                    case "out_time_us":
                    case "out_time_ms":
                        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
                        {
                            processed = TimeSpan.FromMicroseconds(us);
                        }
                        break;

                    case "total_size":
                        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) && bytes >= 0)
                        {
                            outSize = bytes;
                        }
                        break;

                    case "speed":
                        var cleanSpeed = val.TrimEnd('x', 'X');
                        if (double.TryParse(cleanSpeed, NumberStyles.Float, CultureInfo.InvariantCulture, out var spd) && spd > 0)
                        {
                            speed = spd;
                        }
                        break;

                    case "progress":
                    {
                        var localFrac = string.Equals(val, "end", StringComparison.OrdinalIgnoreCase)
                            ? 1.0
                            : (totalDuration is { TotalSeconds: > 0.05 }
                                ? Math.Clamp(processed.TotalSeconds / totalDuration.Value.TotalSeconds, 0.0, 0.995)
                                : 0.0);
                        var mappedPct = rangeStartPct + localFrac * (rangeEndPct - rangeStartPct);
                        TimeSpan? eta = null;
                        if (totalDuration is { TotalSeconds: > 0.05 } && speed is > 0.05)
                        {
                            var rem = Math.Max(0, totalDuration.Value.TotalSeconds - processed.TotalSeconds);
                            eta = TimeSpan.FromSeconds(rem / speed.Value);
                        }

                        var spdLabel = speed is > 0 ? $" · {speed.Value:0.0}x" : string.Empty;
                        progress?.Report(new MediaConvertProgress(
                            mappedPct,
                            processed,
                            totalDuration,
                            speed,
                            outSize,
                            eta,
                            $"{phaseLabel}: {mappedPct:0.0}%{spdLabel}"));
                        break;
                    }
                }
            }

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            if (proc.ExitCode != 0)
            {
                var errMsg = string.IsNullOrWhiteSpace(stderr)
                    ? $"FFmpeg kết thúc với mã lỗi {proc.ExitCode}."
                    : stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault()
                      ?? $"FFmpeg exit code {proc.ExitCode}";
                return (false, errMsg);
            }

            return (true, null);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(proc);
            throw;
        }
    }

    private static void CleanupPassLogFiles(string directory, string prefixFileName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(directory, $"{prefixFileName}*"))
            {
                TryDeleteFile(file);
            }
        }
        catch
        {
            // Best-effort cleanup of 2-pass log artifacts.
        }
    }

    private static string FormatSimpleDuration(TimeSpan d) =>
        d.TotalHours >= 1
            ? $"{(int)d.TotalHours}:{d.Minutes:D2}:{d.Seconds:D2}"
            : $"{d.Minutes:D2}:{d.Seconds:D2}";

    public string BuildFfmpegArguments(MediaConvertRequest request, string outputPath)
    {
        var list = BuildFfmpegArgumentList(request, outputPath, emitProgressPipe: false);
        return string.Join(' ', list.Select(static a =>
            a.Contains(' ', StringComparison.Ordinal) || a.Contains('\\', StringComparison.Ordinal)
                ? $"\"{a.Replace("\"", string.Empty, StringComparison.Ordinal)}\""
                : a));
    }

    internal static List<string> BuildFfmpegArgumentList(
        MediaConvertRequest request,
        string outputPath,
        bool emitProgressPipe)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.InputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var fmt = request.TargetFormat.Trim().TrimStart('.').ToLowerInvariant();
        var isAudio = AudioFormats.Contains(fmt);
        var isVideo = VideoFormats.Contains(fmt);
        if (!isAudio && !isVideo)
        {
            throw new ArgumentException($"Định dạng đích không được hỗ trợ: '{request.TargetFormat}'.", nameof(request));
        }

        var args = new List<string>
        {
            "-y",
            "-hide_banner",
            "-loglevel",
            "error"
        };

        if (emitProgressPipe)
        {
            args.Add("-progress");
            args.Add("pipe:1");
            args.Add("-nostats");
        }

        args.Add("-i");
        args.Add(Path.GetFullPath(request.InputPath));

        var channels = ParseChannelCount(request.AudioChannels);
        var sampleRate = ParseSampleRate(request.AudioSampleRate);
        var audioBitrate = NormalizeAudioBitrate(request.AudioBitrate);

        if (isAudio)
        {
            args.Add("-vn");
            switch (fmt)
            {
                case "mp3":
                    args.Add("-c:a");
                    args.Add("libmp3lame");
                    if (audioBitrate is not null)
                    {
                        args.Add("-b:a");
                        args.Add(audioBitrate);
                    }
                    else
                    {
                        args.Add("-q:a");
                        args.Add("0");
                    }
                    break;

                case "m4a":
                case "aac":
                    args.Add("-c:a");
                    args.Add("aac");
                    args.Add("-b:a");
                    args.Add(audioBitrate ?? "192k");
                    break;

                case "flac":
                    args.Add("-c:a");
                    args.Add("flac");
                    args.Add("-compression_level");
                    args.Add("5");
                    break;

                case "wav":
                    args.Add("-c:a");
                    args.Add("pcm_s16le");
                    break;

                case "opus":
                    args.Add("-c:a");
                    args.Add("libopus");
                    args.Add("-b:a");
                    args.Add(audioBitrate ?? "160k");
                    break;

                case "ogg":
                    args.Add("-c:a");
                    args.Add("libvorbis");
                    if (audioBitrate is not null)
                    {
                        args.Add("-b:a");
                        args.Add(audioBitrate);
                    }
                    else
                    {
                        args.Add("-q:a");
                        args.Add("6");
                    }
                    break;
            }

            if (sampleRate is not null)
            {
                args.Add("-ar");
                args.Add(sampleRate.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (channels is not null)
            {
                args.Add("-ac");
                args.Add(channels.Value.ToString(CultureInfo.InvariantCulture));
            }
        }
        else if (fmt == "gif")
        {
            var scaleHeight = ParseResolutionHeight(request.VideoResolution) ?? 480;
            var fpsVal = ParseFps(request.VideoFps) ?? 15;
            args.Add("-an");
            args.Add("-vf");
            args.Add($"fps={fpsVal},scale=-2:{scaleHeight}:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse");
        }
        else
        {
            var vCodec = NormalizeVideoCodec(request.VideoCodec, fmt);
            var isStreamCopy = string.Equals(vCodec, "copy", StringComparison.OrdinalIgnoreCase);
            var scaleHeight = ParseResolutionHeight(request.VideoResolution);
            var fpsVal = ParseFps(request.VideoFps);

            // Stream copy cannot apply video scaling/fps filters; auto-fall back to encoder if user asked to resize/change fps.
            if (isStreamCopy && (scaleHeight is not null || fpsVal is not null))
            {
                vCodec = fmt == "webm" ? "libvpx-vp9" : "libx264";
                isStreamCopy = false;
            }

            args.Add("-map");
            args.Add("0:v:0?");
            args.Add("-map");
            args.Add("0:a?");

            args.Add("-c:v");
            args.Add(vCodec);

            if (!isStreamCopy)
            {
                var crf = Math.Clamp(request.VideoCrf, 14, 36);
                var preset = NormalizeEncodingPreset(request.EncodingPreset);
                switch (vCodec)
                {
                    case "libx264":
                    case "libx265":
                        args.Add("-preset");
                        args.Add(preset);
                        args.Add("-crf");
                        args.Add(crf.ToString(CultureInfo.InvariantCulture));
                        args.Add("-pix_fmt");
                        args.Add("yuv420p");
                        break;

                    case "libvpx-vp9":
                        args.Add("-crf");
                        args.Add(Math.Clamp(crf + 6, 18, 42).ToString(CultureInfo.InvariantCulture));
                        args.Add("-b:v");
                        args.Add("0");
                        args.Add("-row-mt");
                        args.Add("1");
                        break;

                    case "mpeg4":
                        args.Add("-q:v");
                        args.Add(Math.Clamp((crf - 12) / 3, 2, 10).ToString(CultureInfo.InvariantCulture));
                        break;
                }

                if (scaleHeight is not null)
                {
                    args.Add("-vf");
                    args.Add($"scale=-2:{scaleHeight.Value}");
                }

                if (fpsVal is not null)
                {
                    args.Add("-r");
                    args.Add(fpsVal.Value.ToString(CultureInfo.InvariantCulture));
                }
            }

            if (isStreamCopy && fmt == "mkv")
            {
                args.Add("-c:a");
                args.Add("copy");
            }
            else if (fmt == "webm")
            {
                args.Add("-c:a");
                args.Add("libopus");
                args.Add("-b:a");
                args.Add(audioBitrate ?? "128k");
            }
            else if (fmt == "avi")
            {
                args.Add("-c:a");
                args.Add("libmp3lame");
                args.Add("-b:a");
                args.Add(audioBitrate ?? "192k");
            }
            else
            {
                args.Add("-c:a");
                args.Add("aac");
                args.Add("-b:a");
                args.Add(audioBitrate ?? "192k");
            }

            if (sampleRate is not null && !(isStreamCopy && fmt == "mkv"))
            {
                args.Add("-ar");
                args.Add(sampleRate.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (channels is not null && !(isStreamCopy && fmt == "mkv"))
            {
                args.Add("-ac");
                args.Add(channels.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (fmt is "mp4" or "mov")
            {
                args.Add("-movflags");
                args.Add("+faststart");
            }
        }

        args.Add(Path.GetFullPath(outputPath));
        return args;
    }

    public async Task<MediaConvertResult> ConvertAsync(
        MediaConvertRequest request,
        IProgress<MediaConvertProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sw = Stopwatch.StartNew();

        var fullInput = Path.GetFullPath(request.InputPath);
        if (!File.Exists(fullInput))
        {
            return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, "Không tìm thấy tệp nguồn trên ổ đĩa.");
        }

        var ffmpegPath = ResolveFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return new MediaConvertResult(
                false,
                fullInput,
                null,
                0,
                sw.Elapsed,
                "Chưa cài đặt FFmpeg. Vui lòng cài đặt FFmpeg trong Cài đặt > Engine & Tùy chỉnh hoặc bấm nút Cài FFmpeg.");
        }

        var targetFmt = request.TargetFormat.Trim().TrimStart('.').ToLowerInvariant();
        if (!AudioFormats.Contains(targetFmt) && !VideoFormats.Contains(targetFmt))
        {
            return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, $"Định dạng đích không hợp lệ: {targetFmt}");
        }

        var outDir = string.IsNullOrWhiteSpace(request.OutputDirectory)
            ? (Path.GetDirectoryName(fullInput) ?? AppContext.BaseDirectory)
            : Path.GetFullPath(request.OutputDirectory.Trim());
        Directory.CreateDirectory(outDir);

        var stem = Path.GetFileNameWithoutExtension(fullInput);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "converted";
        }

        var probe = await ProbeFileAsync(fullInput, ct).ConfigureAwait(false);
        var totalDuration = probe.Duration;
        var tempOutput = Path.Combine(outDir, $"{stem}.jdi_conv_{Guid.NewGuid():N}.{targetFmt}");

        progress?.Report(new MediaConvertProgress(
            0,
            TimeSpan.Zero,
            totalDuration,
            null,
            0,
            null,
            $"Đang khởi chạy FFmpeg ({Path.GetFileName(fullInput)} → .{targetFmt})..."));

        var argList = BuildFfmpegArgumentList(request, tempOutput, emitProgressPipe: true);
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in argList)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = new Process { StartInfo = psi };
        try
        {
            proc.Start();
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);

            TimeSpan processed = TimeSpan.Zero;
            double? speed = null;
            long outSize = 0;

            while (await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                ct.ThrowIfCancellationRequested();
                var eq = line.IndexOf('=', StringComparison.Ordinal);
                if (eq <= 0)
                {
                    continue;
                }

                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim();

                switch (key)
                {
                    case "out_time_us":
                    case "out_time_ms":
                        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
                        {
                            // Both out_time_us and out_time_ms in FFmpeg -progress are microseconds.
                            processed = TimeSpan.FromMicroseconds(us);
                        }
                        break;

                    case "total_size":
                        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) && bytes >= 0)
                        {
                            outSize = bytes;
                        }
                        break;

                    case "speed":
                        var cleanSpeed = val.TrimEnd('x', 'X');
                        if (double.TryParse(cleanSpeed, NumberStyles.Float, CultureInfo.InvariantCulture, out var spd) && spd > 0)
                        {
                            speed = spd;
                        }
                        break;

                    case "progress":
                    {
                        double pct = 0;
                        TimeSpan? eta = null;
                        if (string.Equals(val, "end", StringComparison.OrdinalIgnoreCase))
                        {
                            pct = 100.0;
                            eta = TimeSpan.Zero;
                        }
                        else if (totalDuration is { TotalSeconds: > 0.05 })
                        {
                            pct = Math.Clamp((processed.TotalSeconds / totalDuration.Value.TotalSeconds) * 100.0, 0.0, 99.5);
                            if (speed is > 0.05)
                            {
                                var remainingMediaSecs = Math.Max(0, totalDuration.Value.TotalSeconds - processed.TotalSeconds);
                                eta = TimeSpan.FromSeconds(remainingMediaSecs / speed.Value);
                            }
                        }

                        var speedLabel = speed is > 0 ? $" · {speed.Value:0.0}x" : string.Empty;
                        progress?.Report(new MediaConvertProgress(
                            pct,
                            processed,
                            totalDuration,
                            speed,
                            outSize,
                            eta,
                            $"Đang chuyển đổi: {pct:0.0}%{speedLabel}"));
                        break;
                    }
                }
            }

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (proc.ExitCode != 0 || !File.Exists(tempOutput) || new FileInfo(tempOutput).Length == 0)
            {
                TryDeleteFile(tempOutput);
                var errMsg = string.IsNullOrWhiteSpace(stderr)
                    ? $"FFmpeg kết thúc với mã lỗi {proc.ExitCode}."
                    : stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault()
                      ?? $"FFmpeg exit code {proc.ExitCode}";
                return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, errMsg);
            }

            var desiredOutput = Path.Combine(outDir, $"{stem}.{targetFmt}");
            string finalPath;
            if (request.OverwriteOriginal)
            {
                finalPath = desiredOutput;
                File.Move(tempOutput, finalPath, overwrite: true);
                if (!string.Equals(fullInput, finalPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(fullInput);
                }
            }
            else
            {
                finalPath = GetUniqueOutputPath(desiredOutput);
                File.Move(tempOutput, finalPath, overwrite: false);
            }

            var finalSize = File.Exists(finalPath) ? new FileInfo(finalPath).Length : outSize;
            progress?.Report(new MediaConvertProgress(
                100.0,
                totalDuration ?? processed,
                totalDuration,
                speed,
                finalSize,
                TimeSpan.Zero,
                $"Hoàn tất: {Path.GetFileName(finalPath)}"));

            return new MediaConvertResult(true, fullInput, finalPath, finalSize, sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(proc);
            TryDeleteFile(tempOutput);
            throw;
        }
        catch (Exception ex)
        {
            TryKillProcessTree(proc);
            TryDeleteFile(tempOutput);
            return new MediaConvertResult(false, fullInput, null, 0, sw.Elapsed, ex.Message);
        }
    }

    private static string NormalizeVideoCodec(string? codec, string targetFmt)
    {
        var raw = (codec ?? "auto").Trim().ToLowerInvariant();
        if (raw is "copy" or "streamcopy")
        {
            return "copy";
        }

        if (raw is "libx264" or "h264" or "x264") return "libx264";
        if (raw is "libx265" or "h265" or "hevc" or "x265") return "libx265";
        if (raw is "libvpx-vp9" or "vp9") return "libvpx-vp9";
        if (raw is "mpeg4") return "mpeg4";

        return targetFmt switch
        {
            "webm" => "libvpx-vp9",
            "avi" => "mpeg4",
            _ => "libx264"
        };
    }

    private static string NormalizeEncodingPreset(string? preset)
    {
        var raw = (preset ?? "veryfast").Trim().ToLowerInvariant();
        return raw is "ultrafast" or "superfast" or "veryfast" or "faster" or "fast" or "medium" or "slow"
            ? raw
            : "veryfast";
    }

    private static string? NormalizeAudioBitrate(string? bitrate)
    {
        if (string.IsNullOrWhiteSpace(bitrate))
        {
            return null;
        }

        var raw = bitrate.Trim().ToLowerInvariant();
        if (raw is "lossless" or "auto" or "original" or "vbr")
        {
            return null;
        }

        var digits = new string(raw.Where(char.IsAsciiDigit).ToArray());
        if (int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps) && kbps is >= 32 and <= 640)
        {
            return $"{kbps}k";
        }

        return "192k";
    }

    private static int? ParseResolutionHeight(string? resolution)
    {
        if (string.IsNullOrWhiteSpace(resolution) ||
            string.Equals(resolution.Trim(), "original", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var digits = new string(resolution.Where(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) && h is >= 240 and <= 4320
            ? h
            : null;
    }

    private static int? ParseFps(string? fps)
    {
        if (string.IsNullOrWhiteSpace(fps) ||
            string.Equals(fps.Trim(), "original", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var digits = new string(fps.Where(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) && val is >= 10 and <= 120
            ? val
            : null;
    }

    private static int? ParseSampleRate(string? sampleRate)
    {
        if (string.IsNullOrWhiteSpace(sampleRate) ||
            string.Equals(sampleRate.Trim(), "original", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var digits = new string(sampleRate.Where(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hz) && hz is >= 8000 and <= 192000
            ? hz
            : null;
    }

    private static int? ParseChannelCount(string? channels)
    {
        if (string.IsNullOrWhiteSpace(channels) ||
            string.Equals(channels.Trim(), "original", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var raw = channels.Trim().ToLowerInvariant();
        if (raw.Contains("mono", StringComparison.Ordinal) || raw == "1") return 1;
        if (raw.Contains("stereo", StringComparison.Ordinal) || raw == "2") return 2;
        return null;
    }

    private static string GetUniqueOutputPath(string candidate)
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
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Process already terminated.
        }
    }
}
