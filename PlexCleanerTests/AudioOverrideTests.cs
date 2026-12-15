using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class AudioOverrideTests : IDisposable
{
    private readonly FfMpegOptions _ffMpegOptions = Program.Config.ConvertOptions.FfMpegOptions;

    public AudioOverrideTests() =>
        Program.Config.ConvertOptions.FfMpegOptions = new FfMpegOptions
        {
            Video = "libx264",
            Audio = "eac3",
            AudioOverrides =
            [
                new AudioOverride
                {
                    Languages = ["de"],
                    MinChannels = 3,
                    Audio = "eac3 -b:a 640k",
                },
                new AudioOverride { MinChannels = 3, Audio = "eac3 -b:a 384k" },
                new AudioOverride { MaxChannels = 2, Audio = "aac -b:a 256k" },
            ],
        };

    public void Dispose() => Program.Config.ConvertOptions.FfMpegOptions = _ffMpegOptions;

    [Theory]
    [InlineData("de", 6, "eac3 -b:a 640k")]
    [InlineData("de-AT", 6, "eac3 -b:a 640k")]
    [InlineData("en", 6, "eac3 -b:a 384k")]
    [InlineData("de", 2, "aac -b:a 256k")]
    [InlineData("fr", 1, "aac -b:a 256k")]
    [InlineData("en", 0, "eac3")]
    public void SelectAudio_UsesFirstMatchingOverride(
        string language,
        int channels,
        string expected
    ) =>
        _ = Program
            .Config.ConvertOptions.FfMpegOptions.SelectAudio(language, channels)
            .Should()
            .Be(expected);

    [Theory]
    [InlineData(3, "eac3 -b:a 640k")]
    [InlineData(2, "aac -b:a 256k")]
    [InlineData(1, "aac -b:a 256k")]
    public void SelectAudio_ChannelBoundaries_AreInclusive(int channels, string expected)
    {
        Program.Config.ConvertOptions.FfMpegOptions.AudioOverrides =
        [
            new AudioOverride { MinChannels = 3, Audio = "eac3 -b:a 640k" },
            new AudioOverride { MaxChannels = 2, Audio = "aac -b:a 256k" },
        ];

        _ = Program
            .Config.ConvertOptions.FfMpegOptions.SelectAudio("en", channels)
            .Should()
            .Be(expected);
    }

    [Fact]
    public void SelectAudio_NoOverrides_UsesAudio()
    {
        Program.Config.ConvertOptions.FfMpegOptions.AudioOverrides = [];

        _ = Program.Config.ConvertOptions.FfMpegOptions.SelectAudio("de", 6).Should().Be("eac3");
    }

    [Fact]
    public void CreateTrackArgs_AppliesOverridePerReEncodedTrack()
    {
        MediaProps props = new(MediaTool.ToolType.FfProbe, "test.mkv");
        props.Video.Add(new VideoProps(props) { Id = 0 });
        props.Audio.Add(
            new AudioProps(props)
            {
                Id = 1,
                Language = "ger",
                Channels = 6,
            }
        );
        props.Audio.Add(
            new AudioProps(props)
            {
                Id = 2,
                Language = "eng",
                Channels = 6,
            }
        );
        props.Audio.Add(
            new AudioProps(props)
            {
                Id = 3,
                Language = "fra",
                Channels = 2,
            }
        );
        props.Audio.Add(
            new AudioProps(props)
            {
                Id = 4,
                Language = "eng",
                Channels = 6,
            }
        );

        SelectMediaProps selectMediaProps = new(props, item => item.Id != 4);
        selectMediaProps.SetState(TrackProps.StateType.Keep, TrackProps.StateType.Keep);
        selectMediaProps.SetActions(TrackProps.ActionsType.ReEncode);

        FfMpeg.Tool.CreateTrackArgs(selectMediaProps, out _, out string outputMap);

        _ = outputMap
            .Should()
            .Be(
                "-c:v:0 libx264 -c:a:0 eac3 -b:a:0 640k -c:a:1 eac3 -b:a:1 384k -c:a:2 aac -b:a:2 256k -c:a:3 copy"
            );
    }

    [Fact]
    public void CreateTrackArgs_ScopesBareChannelOptions()
    {
        Program.Config.ConvertOptions.FfMpegOptions.AudioOverrides =
        [
            new AudioOverride { MaxChannels = 2, Audio = "aac -ac 2 -b:a 128k" },
        ];
        MediaProps props = new(MediaTool.ToolType.FfProbe, "test.mkv");
        props.Audio.Add(
            new AudioProps(props)
            {
                Id = 1,
                Language = "eng",
                Channels = 6,
            }
        );
        props.Audio.Add(
            new AudioProps(props)
            {
                Id = 2,
                Language = "eng",
                Channels = 2,
            }
        );

        SelectMediaProps selectMediaProps = new(props, item => true);
        selectMediaProps.SetState(TrackProps.StateType.Keep, TrackProps.StateType.Keep);
        selectMediaProps.SetActions(TrackProps.ActionsType.ReEncode);

        FfMpeg.Tool.CreateTrackArgs(selectMediaProps, out _, out string outputMap);

        _ = outputMap.Should().Be("-c:a:0 eac3 -c:a:1 aac -ac:a:1 2 -b:a:1 128k");
    }

    [Fact]
    public void CreateTrackArgs_ScopesAliasOptions()
    {
        Program.Config.ConvertOptions.FfMpegOptions.AudioOverrides =
        [
            new AudioOverride { MaxChannels = 2, Audio = "aac -ab 128k -af volume=2" },
        ];
        MediaProps props = new(MediaTool.ToolType.FfProbe, "test.mkv");
        props.Audio.Add(
            new AudioProps(props)
            {
                Id = 1,
                Language = "eng",
                Channels = 2,
            }
        );
        props.Audio.Add(
            new AudioProps(props)
            {
                Id = 2,
                Language = "eng",
                Channels = 2,
            }
        );

        SelectMediaProps selectMediaProps = new(props, item => true);
        selectMediaProps.SetState(TrackProps.StateType.Keep, TrackProps.StateType.Keep);
        selectMediaProps.SetActions(TrackProps.ActionsType.ReEncode);

        FfMpeg.Tool.CreateTrackArgs(selectMediaProps, out _, out string outputMap);

        _ = outputMap
            .Should()
            .Be(
                "-c:a:0 aac -b:a:0 128k -filter:a:0 volume=2 -c:a:1 aac -b:a:1 128k -filter:a:1 volume=2"
            );
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void VerifyValues_RejectsEmptyAudio(string audio)
    {
        Program.Config.ConvertOptions.FfMpegOptions.AudioOverrides =
        [
            new AudioOverride { Audio = audio },
        ];

        _ = Program.Config.ConvertOptions.VerifyValues().Should().BeFalse();
    }

    [Fact]
    public void VerifyValues_RejectsNullLanguages()
    {
        Program.Config.ConvertOptions.FfMpegOptions.AudioOverrides =
        [
            new AudioOverride { Languages = null!, Audio = "eac3" },
        ];

        _ = Program.Config.ConvertOptions.VerifyValues().Should().BeFalse();
    }

    [Theory]
    [InlineData(6, 2, false)]
    [InlineData(2, 2, true)]
    [InlineData(2, 6, true)]
    public void VerifyValues_ChecksChannelRange(int min, int max, bool valid)
    {
        Program.Config.ConvertOptions.FfMpegOptions.AudioOverrides =
        [
            new AudioOverride
            {
                MinChannels = min,
                MaxChannels = max,
                Audio = "eac3",
            },
        ];

        _ = Program.Config.ConvertOptions.VerifyValues().Should().Be(valid);
    }

    [Fact]
    public void FfProbeTrack_ReadsChannels()
    {
        MediaProps props = new(MediaTool.ToolType.FfProbe, "test.mkv");
        AudioProps audio = new(props);
        FfMpegToolJsonSchema.Track track = new()
        {
            CodecName = "ac3",
            CodecLongName = "ATSC A/52A (AC-3)",
            Channels = 6,
        };

        _ = audio.Create(track).Should().BeTrue();

        _ = audio.Channels.Should().Be(6);
    }
}
