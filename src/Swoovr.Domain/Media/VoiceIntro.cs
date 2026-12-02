namespace Swoovr.Domain;

/// <summary>
/// Q208 (D525, #449): a member's voice introduction. One clip per member, stored as a <see cref="MediaItem"/> with purpose
/// <see cref="VoiceIntroPolicy.Purpose"/>; it never goes on a profile photo placement, an album or a chat. Staff decide every
/// clip in the photo review queue before anyone else can hear it, and it is shown only in the modes the member picks.
/// </summary>
public static class VoiceIntroPolicy
{
    /// <summary>The media purpose. Profile photos keep a null purpose (many queries rely on that).</summary>
    public const string Purpose = "voice";
    /// <summary>CONFIRMED (Q208 208.1 A): at most 30 seconds.</summary>
    public const int MaxSeconds = 30;
    /// <summary>CONFIRMED (Q208 208.1 A): at most 2 MB uploaded.</summary>
    public const int MaxUploadBytes = 2 * 1024 * 1024;
    /// <summary>DEFAULT (D525): a little slack over 30 s for the container's own rounding (encoder priming, frame sizes).</summary>
    public const double DurationGraceSeconds = 0.3;
    /// <summary>DEFAULT (D525): what Swoovr keeps: AAC-LC, mono, 44.1 kHz, 64 kb/s, in an MP4 audio (m4a) container.</summary>
    public const string StoredContentType = "audio/mp4";
    /// <summary>DEFAULT (D525): uploads per hour (a re-recording is a new upload).</summary>
    public const int UploadsPerHour = 10;
    /// <summary>The written alternative shown with the clip (#449 asks for one); the photo caption's rules apply.</summary>
    public const int TextMax = PhotoCaptionPolicy.Max;
    /// <summary>The signal recorded for every clip: it always waits for a person (208.2 A).</summary>
    public const string ReviewSignal = "voice-review";
    /// <summary>Recorded as the clip's screener: there is no automatic screening for audio, only malware scanning and a person.</summary>
    public const string Screener = "manual-review";

    /// <summary>
    /// The container recognised from the bytes (never the file name or the client's claim): m4a/MP4 audio, MP3, WebM or
    /// Ogg. The value is the one ffmpeg demuxer allowed for it, so nothing else ever parses the upload.
    /// </summary>
    public static string? Sniff(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 12 && data[4..8].SequenceEqual("ftyp"u8)) return "mov";
        if (data.Length >= 4 && data[..4].SequenceEqual("OggS"u8)) return "ogg";
        if (data.Length >= 4 && data[0] == 0x1A && data[1] == 0x45 && data[2] == 0xDF && data[3] == 0xA3) return "matroska";
        if (data.Length >= 3 && data[..3].SequenceEqual("ID3"u8)) return "mp3";
        // An MPEG audio frame sync (11 bits set) with layer III.
        if (data.Length >= 2 && data[0] == 0xFF && (data[1] & 0xE0) == 0xE0 && (data[1] & 0x06) == 0x02) return "mp3";
        return null;
    }

    /// <summary>Whether a decoded duration is within the limit (with <see cref="DurationGraceSeconds"/>).</summary>
    public static bool WithinDuration(double seconds) => seconds > 0 && seconds <= MaxSeconds + DurationGraceSeconds;

    /// <summary>
    /// CONFIRMED (Q208 208.1 A): the modes the clip shows in, for a viewer the profile is already shown to in
    /// <paramref name="shown"/>: only those the member picked, never another mode's.
    /// </summary>
    public static IReadOnlyList<string> ShownIn(IReadOnlyCollection<string> chosen, IReadOnlyList<string> shown) => shown.Where(chosen.Contains).ToList();

    /// <summary>What the member reads about their clip, the same words as for photos (a blocked one reads as not approved).</summary>
    public static string MemberState(MediaStatus status) => MediaPolicy.MemberState(status);
}

/// <summary>D525: a mode the member's voice introduction shows in (Q208 208.1 A). None means it shows nowhere.</summary>
public sealed class VoiceIntroMode
{
    public Guid AccountId { get; set; }
    public string ModeId { get; set; } = "";
}

/// <summary>Why a voice clip was refused. <see cref="Unavailable"/>: no audio processor on this server (never a fake success).</summary>
public enum AudioUploadError { None, Empty, TooBig, UnsupportedType, Undecodable, TooLong, Unavailable }

/// <summary>The stored copy of a voice clip: re-encoded, metadata stripped, loudness normalised.</summary>
public sealed record ProcessedAudio(AudioUploadError Error, byte[] Data, double Seconds, string? SourceFormat);

/// <summary>D525: re-encodes an uploaded voice clip (pinned ffmpeg inside the API image, owner 1 December 2026).</summary>
public interface IAudioProcessor
{
    /// <summary>False when this server has no audio processor (for example local development without ffmpeg).</summary>
    bool Available { get; }
    Task<ProcessedAudio> ProcessAsync(byte[] upload, CancellationToken cancellationToken);
}
