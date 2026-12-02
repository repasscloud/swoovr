using System.Diagnostics;
using System.Text;
using Swoovr.Domain;
using Swoovr.Infrastructure.Media;

/// <summary>
/// Q208 (D525, #449): voice introduction limits and the ffmpeg re-encode. The policy and argument checks always run. The
/// re-encode checks need a real ffmpeg on this machine (`SWOOVR_FFMPEG`, or `ffmpeg` on PATH); without one they print a
/// SKIP line. Inputs are synthetic tones made by ffmpeg itself, never a real voice.
/// </summary>
static class VoiceIntroChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Voice introduction check failed: " + what); checks++; }

        // CONFIRMED (208.1 A): one clip, at most 30 s and 2 MB; m4a, mp3, webm or ogg, recognised from the bytes.
        Expect(VoiceIntroPolicy.MaxSeconds == 30 && VoiceIntroPolicy.MaxUploadBytes == 2 * 1024 * 1024, "30 seconds and 2 MB");
        Expect(VoiceIntroPolicy.Purpose == "voice" && VoiceIntroPolicy.StoredContentType == "audio/mp4", "purpose voice, kept as audio/mp4");
        Expect(VoiceIntroPolicy.Sniff([0, 0, 0, 0x1C, .. "ftypM4A "u8, 0, 0]) == "mov", "m4a by its ftyp box");
        Expect(VoiceIntroPolicy.Sniff([.. "ID3"u8, 4, 0, 0]) == "mp3" && VoiceIntroPolicy.Sniff([0xFF, 0xFB, 0x90, 0x00]) == "mp3", "mp3 by its tag or frame sync");
        Expect(VoiceIntroPolicy.Sniff([0x1A, 0x45, 0xDF, 0xA3, 0x01]) == "matroska", "webm by its EBML header");
        Expect(VoiceIntroPolicy.Sniff([.. "OggS"u8, 0]) == "ogg", "ogg by its capture pattern");
        Expect(VoiceIntroPolicy.Sniff(MediaChecks.SyntheticPng(200, 200)) is null && VoiceIntroPolicy.Sniff(Encoding.ASCII.GetBytes("<html>")) is null
            && VoiceIntroPolicy.Sniff([0xFF, 0xF1, 0x50]) is null, "anything else (an image, text, AAC without a container) is refused");
        Expect(VoiceIntroPolicy.WithinDuration(30) && VoiceIntroPolicy.WithinDuration(30.3) && !VoiceIntroPolicy.WithinDuration(30.31) && !VoiceIntroPolicy.WithinDuration(0),
            "30 seconds plus a little container rounding, and never empty");
        // CONFIRMED (208.1 A): shown only in the modes the member picks, and only where the profile itself is shown.
        Expect(VoiceIntroPolicy.ShownIn(["dating"], ["friends", "dating"]).SequenceEqual(["dating"]), "only chosen modes");
        Expect(VoiceIntroPolicy.ShownIn(["business"], ["friends"]).Count == 0 && VoiceIntroPolicy.ShownIn([], ["friends"]).Count == 0, "never another mode, nowhere when none is chosen");

        // Links: a voice clip has its own variants; the signature still covers them.
        var key = new byte[32]; Random.Shared.NextBytes(key); var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        Expect(MediaPolicy.ReadLink(key, MediaPolicy.Link(key, id, "voice", now.AddMinutes(10)), now) == (id, "voice")
            && MediaPolicy.ReadLink(key, MediaPolicy.Link(key, id, "voice-own", now.AddMinutes(10)), now) == (id, "voice-own"), "voice and voice-own links are read");
        var forged = MediaPolicy.Link(key, id, "member", now.AddMinutes(10)).Replace(".member.", ".voice.");
        Expect(MediaPolicy.ReadLink(key, forged, now) is null, "a photo link can't be turned into a voice link");

        // The ffmpeg arguments hold the limits in place: local files only, one demuxer, audio decoders only, metadata gone.
        var args = FfmpegAudioProcessor.Arguments("ogg", "/tmp/in", "/tmp/out.m4a", 512L * 1024 * 1024);
        string After(string flag) => args[args.ToList().IndexOf(flag) + 1];
        Expect(After("-protocol_whitelist") == "file" && After("-format_whitelist") == "ogg" && After("-f") == "ogg", "only local files and the recognised demuxer");
        Expect(After("-codec_whitelist") == FfmpegAudioProcessor.AllowedDecoders && !FfmpegAudioProcessor.AllowedDecoders.Contains("h264"), "only audio decoders");
        Expect(After("-map_metadata") == "-1" && After("-map_chapters") == "-1" && args.Contains("-vn") && args.Contains("+bitexact"), "tags, chapters, cover art and the encoder tag removed");
        Expect(After("-af").StartsWith("loudnorm=", StringComparison.Ordinal) && After("-c:a") == "aac" && After("-ac") == "1", "loudness normalised, AAC mono");
        Expect(double.Parse(After("-t"), System.Globalization.CultureInfo.InvariantCulture) > VoiceIntroPolicy.MaxSeconds + VoiceIntroPolicy.DurationGraceSeconds, "cut just past the limit, so a longer clip is detected");
        Expect(After("-max_alloc") == (128L * 1024 * 1024).ToString() && !args.Any(a => a.Contains("http", StringComparison.OrdinalIgnoreCase)), "single allocations capped; no network anywhere");
        Expect(FfmpegAudioProcessor.Seconds("out_time_us=1000000\nprogress=continue\nout_time_us=12500000\nprogress=end\n") == 12.5 && FfmpegAudioProcessor.Seconds("") is null, "duration from the progress report");

        // PR 870 review: every Admin place that opens a media item learns its kind and plays a voice clip instead of showing an image.
        Expect(Swoovr.Contracts.MediaReviewLink.KindOf("voice") == "voice" && Swoovr.Contracts.MediaReviewLink.KindOf(null) is null
            && Swoovr.Contracts.MediaReviewLink.KindOf("attachment") is null, "review links carry the voice kind");
        var root = AppContext.BaseDirectory; while (!File.Exists(Path.Combine(root, "Swoovr.Local.sln"))) root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar))!;
        foreach (var (page, marker) in new[] { ("PhotoAppeals.razor", "data-appeal-audio"), ("Hold.razor", "data-preserved-audio"), ("Case.razor", "data-case-photo-audio"), ("Case.razor", "data-case-voice"), ("MediaReview.razor", "data-media-audio") })
            Expect(File.ReadAllText(Path.Combine(root, "src/Swoovr.Admin/Components/Pages", page)).Contains("<audio controls") && File.ReadAllText(Path.Combine(root, "src/Swoovr.Admin/Components/Pages", page)).Contains(marker),
                page + " plays a voice introduction (" + marker + ")");

        // No ffmpeg: a clear "unavailable", never a fake success. Size and type are refused before ffmpeg is needed.
        var none = new FfmpegAudioProcessor(new AudioProcessorOptions(null, TimeSpan.FromSeconds(5), 256L * 1024 * 1024));
        var ogg = Encoding.ASCII.GetBytes("OggS fictional");
        Expect(!none.Available && Process(none, ogg).Error == AudioUploadError.Unavailable, "no ffmpeg: unavailable");
        Expect(Process(none, []).Error == AudioUploadError.Empty && Process(none, new byte[VoiceIntroPolicy.MaxUploadBytes + 1]).Error == AudioUploadError.TooBig
            && Process(none, MediaChecks.SyntheticPng(200, 200)).Error == AudioUploadError.UnsupportedType, "empty, too big and wrong type");
        Expect(AudioProcessorOptions.Find("relative/ffmpeg") is null && AudioProcessorOptions.Find("/nonexistent/ffmpeg") is null, "only an absolute path to a real file");

        var ffmpeg = Environment.GetEnvironmentVariable("SWOOVR_FFMPEG") is { Length: > 0 } configured ? configured
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => Path.Combine(d, "ffmpeg")).FirstOrDefault(File.Exists);
        if (ffmpeg is null) { Console.WriteLine("SKIP: voice re-encode checks (no ffmpeg on this machine; set SWOOVR_FFMPEG)."); Console.WriteLine($"PASS: voice introductions ({checks})."); return; }
        var folder = Directory.CreateTempSubdirectory("swoovr-voice-checks-");
        try
        {
            byte[] Make(string name, double seconds, string codec, string format, params string[] extra)
            {
                var path = Path.Combine(folder.FullName, name);
                var start = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
                foreach (var a in new[] { "-nostdin", "-loglevel", "error", "-y", "-f", "lavfi", "-i", $"sine=frequency=440:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}" }
                             .Concat(extra).Concat(["-c:a", codec, "-f", format, path])) start.ArgumentList.Add(a);
                using var process = System.Diagnostics.Process.Start(start)!; process.WaitForExit();
                if (process.ExitCode != 0) throw new Exception("ffmpeg couldn't make the synthetic " + name + ": " + process.StandardError.ReadToEnd());
                return File.ReadAllBytes(path);
            }
            var real = new FfmpegAudioProcessor(new AudioProcessorOptions(ffmpeg, TimeSpan.FromSeconds(30), 512L * 1024 * 1024));
            Expect(real.Available, "ffmpeg found");
            foreach (var (name, codec, format) in new[] { ("tone.m4a", "aac", "mp4"), ("tone.mp3", "libmp3lame", "mp3"), ("tone.webm", "libopus", "webm"), ("tone.ogg", "libopus", "ogg") })
            {
                var input = Make(name, 5, codec, format);
                var done = Process(real, input);
                Expect(done.Error == AudioUploadError.None && VoiceIntroPolicy.Sniff(done.Data) == "mov" && Math.Abs(done.Seconds - 5) < 0.2 && done.Data.Length < 120_000,
                    $"{name} is re-encoded to AAC in m4a ({done.Error}, {done.Seconds:0.00} s)");
            }
            var tagged = Make("tagged.m4a", 3, "aac", "mp4", "-metadata", "title=FictionalSecretTitle", "-metadata", "comment=FictionalComment");
            Expect(Encoding.ASCII.GetString(tagged).Contains("FictionalSecretTitle"), "the synthetic input carries tags");
            var stripped = Process(real, tagged);
            var text = Encoding.ASCII.GetString(stripped.Data);
            Expect(stripped.Error == AudioUploadError.None && !text.Contains("FictionalSecretTitle") && !text.Contains("FictionalComment") && !text.Contains("Lavf"), "every tag and the encoder name removed");
            Expect(Process(real, Make("long.ogg", 40, "libopus", "ogg")).Error == AudioUploadError.TooLong, "a 40-second clip is too long");
            Expect(Process(real, Make("edge.m4a", 29.5, "aac", "mp4")).Error == AudioUploadError.None, "a 29.5-second clip is fine");
            Expect(Process(real, [.. "OggS"u8, .. Enumerable.Repeat((byte)7, 4000)]).Error == AudioUploadError.Undecodable, "a broken file is refused");
            var video = Make("video.mp4", 2, "aac", "mp4", "-f", "lavfi", "-i", "testsrc=duration=2:size=64x64", "-c:v", "mpeg4");
            var audioOnly = Process(real, video);
            Expect(audioOnly.Error == AudioUploadError.None && !Encoding.ASCII.GetString(audioOnly.Data).Contains("vide"), "a video track is dropped (audio only)");
            var slow = new FfmpegAudioProcessor(new AudioProcessorOptions(ffmpeg, TimeSpan.FromMilliseconds(1), 512L * 1024 * 1024));
            Expect(Process(slow, Make("slow.ogg", 20, "libopus", "ogg")).Error == AudioUploadError.Undecodable, "past the time limit, ffmpeg is stopped and the clip refused");
            var small = new FfmpegAudioProcessor(new AudioProcessorOptions(ffmpeg, TimeSpan.FromSeconds(30), 1024 * 1024));
            Expect(Process(small, Make("tight.ogg", 5, "libopus", "ogg")).Error == AudioUploadError.Undecodable, "past the memory limit, ffmpeg is stopped and the clip refused");
        }
        finally { folder.Delete(true); }
        Console.WriteLine($"PASS: voice introductions with ffmpeg ({checks}).");
    }

    private static ProcessedAudio Process(IAudioProcessor processor, byte[] upload) => processor.ProcessAsync(upload, CancellationToken.None).GetAwaiter().GetResult();
}
