using System.Text.Json.Serialization;

namespace PlexCleaner;

// v2 : Added
public record HandBrakeOptions
{
    [JsonRequired]
    public string Video { get; set; } = string.Empty;

    [JsonRequired]
    public string Audio { get; set; } = string.Empty;
}

// v5 : Added
public record AudioOverride
{
    // Optional filters, an empty or unset filter matches any track
    public List<string> Languages { get; set; } = [];
    public int? MinChannels { get; set; }
    public int? MaxChannels { get; set; }

    // Audio encoding option following -c:a
    [JsonRequired]
    public string Audio { get; set; } = string.Empty;

    public bool IsMatch(string languageIetf, int channels) =>
        (Languages.Count == 0 || Language.IsMatch(languageIetf, Languages))
        && ((MinChannels == null && MaxChannels == null) || channels > 0)
        && (MinChannels == null || channels >= MinChannels)
        && (MaxChannels == null || channels <= MaxChannels);
}

// v2 : Added
public record FfMpegOptions
{
    [JsonRequired]
    public string Video { get; set; } = string.Empty;

    [JsonRequired]
    public string Audio { get; set; } = string.Empty;

    // v3 : Value no longer needs defaults
    [JsonRequired]
    public string Global { get; set; } = string.Empty;

    // v3 : Removed
    [Obsolete("Removed in v3")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string Output { get; set; } = string.Empty;

    // v5 : Added
    // Optional, not required by older schema versions
    public List<AudioOverride> AudioOverrides { get; set; } = [];

    // Use the first matching override, else the default audio options
    public string SelectAudio(string languageIetf, int channels) =>
        AudioOverrides.Find(item => item.IsMatch(languageIetf, channels))?.Audio ?? Audio;
}

// v1
public record ConvertOptions1
{
    protected const int Version = 1;

    // v2 : Replaced with FfMpegOptions and HandBrakeOptions
    [Obsolete("Replaced in v2 with FfMpegOptions and HandBrakeOptions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public bool EnableH265Encoder { get; set; }

    [Obsolete("Replaced in v2 with FfMpegOptions and HandBrakeOptions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public int VideoEncodeQuality { get; set; }

    [Obsolete("Replaced in v2 with FfMpegOptions and HandBrakeOptions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string AudioEncodeCodec { get; set; } = string.Empty;
}

// v2
public record ConvertOptions2 : ConvertOptions1
{
    protected new const int Version = 2;

    public ConvertOptions2() { }

    public ConvertOptions2(ConvertOptions1 convertOptions1)
        : base(convertOptions1) { }

    // v2 : Added
    [JsonRequired]
    public FfMpegOptions FfMpegOptions { get; set; } = new();

    // v2 : Added
    [JsonRequired]
    public HandBrakeOptions HandBrakeOptions { get; set; } = new();
}

// v3
public record ConvertOptions3 : ConvertOptions2
{
    protected new const int Version = 3;

    public ConvertOptions3() { }

    public ConvertOptions3(ConvertOptions1 convertOptions1)
        : base(convertOptions1) => Upgrade(ConvertOptions1.Version);

    public ConvertOptions3(ConvertOptions2 convertOptions2)
        : base(convertOptions2) => Upgrade(ConvertOptions2.Version);

    // v3 : Removed FfMpegOptions.Output
    // v3 : Removed defaults from FfMpegOptions.Global

    private void Upgrade(int version)
    {
        // v1
        if (version == ConvertOptions1.Version)
        {
            // Get v1 schema
            ConvertOptions1 convertOptions1 = this;

            // v1 -> v2 : Replaced with FfMpegOptions and HandBrakeOptions

            // Convert discrete options to encode string options
#pragma warning disable CS0618 // Type or member is obsolete
            FfMpegOptions.Audio = convertOptions1.AudioEncodeCodec;
            FfMpegOptions.Video =
                $"{(convertOptions1.EnableH265Encoder ? "libx265" : "libx264")} -crf {convertOptions1.VideoEncodeQuality} -preset medium";

            HandBrakeOptions.Audio = $"copy --audio-fallback {convertOptions1.AudioEncodeCodec}";
            HandBrakeOptions.Video =
                $"{(convertOptions1.EnableH265Encoder ? "x265" : "x264")} --quality {convertOptions1.VideoEncodeQuality} --encoder-preset medium";
#pragma warning restore CS0618 // Type or member is obsolete
        }

        // v2
        if (version == ConvertOptions2.Version)
        {
            // Get v2 schema
            ConvertOptions2 convertOptions2 = this;

            // v2 -> v3 :
            // Removed FfMpegOptions.Output
            // Removed defaults from FfMpegOptions.Global

            // Obsolete
#pragma warning disable CS0618 // Type or member is obsolete
            convertOptions2.FfMpegOptions.Output = string.Empty;
#pragma warning restore CS0618 // Type or member is obsolete

            // Remove old default global options
            FfMpegOptions.Global = FfMpegOptions
                .Global.Replace("-analyzeduration 2147483647 -probesize 2147483647", null)
                .Trim();
        }

        // v3
    }

    public void SetDefaults()
    {
        FfMpegOptions.Video = FfMpeg.DefaultVideoOptions;
        FfMpegOptions.Audio = FfMpeg.DefaultAudioOptions;
        FfMpegOptions.Global = string.Empty;

        HandBrakeOptions.Video = HandBrake.DefaultVideoOptions;
        HandBrakeOptions.Audio = HandBrake.DefaultAudioOptions;
    }

    public bool VerifyValues()
    {
        // Values must be set
        if (string.IsNullOrEmpty(FfMpegOptions.Video) || string.IsNullOrEmpty(FfMpegOptions.Audio))
        {
            Log.Error("ConvertOptions:FfMpegOptions Video and Audio values must be set");
            return false;
        }
        foreach (AudioOverride item in FfMpegOptions.AudioOverrides)
        {
            if (string.IsNullOrWhiteSpace(item.Audio))
            {
                Log.Error("ConvertOptions:FfMpegOptions AudioOverrides Audio values must be set");
                return false;
            }
            if (item.Languages == null)
            {
                Log.Error(
                    "ConvertOptions:FfMpegOptions AudioOverrides Languages must be a list : {Audio}",
                    item.Audio
                );
                return false;
            }
            if (item.MinChannels > item.MaxChannels)
            {
                Log.Error(
                    "ConvertOptions:FfMpegOptions AudioOverrides MinChannels is greater than MaxChannels : {Audio}",
                    item.Audio
                );
                return false;
            }
        }
        if (
            string.IsNullOrEmpty(HandBrakeOptions.Video)
            || string.IsNullOrEmpty(HandBrakeOptions.Audio)
        )
        {
            Log.Error("ConvertOptions:HandBrakeOptions Video and Audio values must be set");
            return false;
        }

        return true;
    }
}
