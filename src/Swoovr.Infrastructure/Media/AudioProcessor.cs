using System.Diagnostics;
using System.Globalization;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Media;

/// <summary>
/// D525: limits for one ffmpeg run. <see cref="Path"/> is the absolute path of the pinned ffmpeg (containers/Dockerfile puts it
/// at /usr/local/bin/ffmpeg); null when this machine has none, so voice clips answer "unavailable" instead of pretending.
/// </summary>
public sealed record AudioProcessorOptions(string? Path, TimeSpan TimeLimit, long MemoryLimitBytes)
{
    public static readonly string[] Candidates = ["/usr/local/bin/ffmpeg", "/usr/bin/ffmpeg"];
    public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromSeconds(20);
    public const long DefaultMemoryLimitBytes = 512L * 1024 * 1024;

    /// <summary>The configured path when it is an absolute path to an existing file, else the first candidate that exists.</summary>
    public static string? Find(string? configured) =>
        configured is { Length: > 0 } ? (System.IO.Path.IsPathRooted(configured) && File.Exists(configured) ? configured : null)
        : Candidates.FirstOrDefault(File.Exists);
}

/// <summary>
/// Q208 (D525): re-encodes a voice clip with the pinned ffmpeg. The upload is recognised from its bytes and only that one
/// demuxer may open it; only the four audio decoders are allowed; only local files can be opened (no network protocol);
/// ffmpeg runs without a shell (an argument list, an empty environment, a private temporary folder), under a time limit
/// and a memory limit, and is killed when either is passed. The kept copy is AAC in an m4a container, mono, loudness
/// normalised, with every tag, chapter and cover image removed. The original upload is never stored.
/// </summary>
public sealed class FfmpegAudioProcessor(AudioProcessorOptions options) : IAudioProcessor
{
    /// <summary>The decoders ffmpeg may open (AAC, MP3, Opus, Vorbis); anything else in the file fails to decode.</summary>
    public const string AllowedDecoders = "aac,aac_fixed,mp3,mp3float,opus,libopus,vorbis,libvorbis";
    private const double CutAt = VoiceIntroPolicy.MaxSeconds + 0.5;
    private const int MaxOutputBytes = 1024 * 1024;

    public bool Available => options.Path is not null;

    /// <summary>The ffmpeg arguments for one clip (public so the checks can hold the limits in place).</summary>
    public static IReadOnlyList<string> Arguments(string format, string input, string output, long memoryLimitBytes) =>
    [
        "-nostdin", "-hide_banner", "-nostats", "-loglevel", "error",
        // No single allocation larger than a quarter of the memory limit.
        "-max_alloc", (memoryLimitBytes / 4).ToString(CultureInfo.InvariantCulture),
        // Input: only local files, only the one recognised demuxer, only the audio decoders.
        "-protocol_whitelist", "file", "-format_whitelist", format, "-codec_whitelist", AllowedDecoders, "-threads", "1",
        "-f", format, "-i", input,
        // Output: the first audio stream only (no cover art, subtitles or data), cut just past the limit so a longer clip is
        // detected without decoding all of it.
        "-map", "0:a:0", "-vn", "-sn", "-dn", "-t", CutAt.ToString(CultureInfo.InvariantCulture),
        "-map_metadata", "-1", "-map_chapters", "-1",
        "-af", "loudnorm=I=-16:TP=-1.5:LRA=11,aresample=44100", "-ac", "1", "-c:a", "aac", "-b:a", "64k", "-threads", "1",
        "-fflags", "+bitexact", "-flags:a", "+bitexact", "-movflags", "+faststart", "-f", "mp4",
        "-progress", "pipe:1", output,
    ];

    public async Task<ProcessedAudio> ProcessAsync(byte[] upload, CancellationToken cancellationToken)
    {
        if (upload.Length == 0) return Fail(AudioUploadError.Empty);
        if (upload.Length > VoiceIntroPolicy.MaxUploadBytes) return Fail(AudioUploadError.TooBig);
        var format = VoiceIntroPolicy.Sniff(upload);
        if (format is null) return Fail(AudioUploadError.UnsupportedType);
        if (options.Path is not { } ffmpeg) return Fail(AudioUploadError.Unavailable, format);
        var folder = Directory.CreateTempSubdirectory("swoovr-voice-");
        try
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var input = System.IO.Path.Combine(folder.FullName, "input");
            var output = System.IO.Path.Combine(folder.FullName, "output.m4a");
            await File.WriteAllBytesAsync(input, upload, cancellationToken);
            var start = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = false,
                CreateNoWindow = true, WorkingDirectory = folder.FullName,
            };
            start.Environment.Clear();
            foreach (var argument in Arguments(format, input, output, options.MemoryLimitBytes)) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg didn't start.");
            var progress = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(options.TimeLimit);
            var overMemory = false;
            try
            {
                while (!process.HasExited)
                {
                    process.Refresh();
                    if (process.WorkingSet64 > options.MemoryLimitBytes) { overMemory = true; break; }
                    await Task.WhenAny(process.WaitForExitAsync(limit.Token), Task.Delay(25, limit.Token));
                    limit.Token.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) { }
            if (!process.HasExited || overMemory)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
                return Fail(AudioUploadError.Undecodable, format);
            }
            await process.WaitForExitAsync(cancellationToken);
            var seconds = Seconds(await progress);
            await errors;
            if (process.ExitCode != 0 || !File.Exists(output)) return Fail(AudioUploadError.Undecodable, format);
            if (seconds is null || seconds <= 0) return Fail(AudioUploadError.Undecodable, format);
            if (!VoiceIntroPolicy.WithinDuration(seconds.Value)) return Fail(AudioUploadError.TooLong, format);
            var data = await File.ReadAllBytesAsync(output, cancellationToken);
            if (data.Length == 0 || data.Length > MaxOutputBytes || VoiceIntroPolicy.Sniff(data) != "mov") return Fail(AudioUploadError.Undecodable, format);
            return new ProcessedAudio(AudioUploadError.None, data, seconds.Value, format);
        }
        finally
        {
            try { folder.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The encoded duration from ffmpeg's progress report (the last <c>out_time_us</c>), or null.</summary>
    public static double? Seconds(string progress)
    {
        double? seconds = null;
        foreach (var line in progress.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line["out_time_us=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var micro) && micro >= 0)
                seconds = micro / 1_000_000.0;
        return seconds;
    }

    private static ProcessedAudio Fail(AudioUploadError error, string? format = null) => new(error, [], 0, format);
}
