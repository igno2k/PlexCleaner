using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class DuplicateAudioChannelsTests : IDisposable
{
    private readonly HashSet<string> _preferredAudioFormats = Program
        .Config
        .ProcessOptions
        .PreferredAudioFormats;
    private readonly bool _removeDuplicateDefaultAudioTracks = Program
        .Config
        .ProcessOptions
        .RemoveDuplicateDefaultAudioTracks;

    public DuplicateAudioChannelsTests() =>
        Program.Config.ProcessOptions.PreferredAudioFormats = ["e-ac-3", "ac-3"];

    public void Dispose()
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = _preferredAudioFormats;
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks =
            _removeDuplicateDefaultAudioTracks;
    }

    private static AudioProps AddAudio(
        MediaProps props,
        long number,
        string format,
        int channels,
        TrackProps.FlagsType flags = TrackProps.FlagsType.None
    )
    {
        AudioProps track = new(props)
        {
            Id = number,
            Number = number,
            Language = "ger",
            LanguageIetf = "de",
            Format = format,
            Channels = channels,
            Flags = flags,
        };
        props.Audio.Add(track);
        return track;
    }

    [Fact]
    public void MoreChannelsWinOverPreferredFormat()
    {
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        AudioProps dts = AddAudio(props, 1, "DTS-HD Master Audio", 6);
        AudioProps ac3 = AddAudio(props, 2, "AC-3", 2);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(dts);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(ac3);
    }

    [Fact]
    public void EqualChannels_PreferredFormatWins()
    {
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        AudioProps dts = AddAudio(props, 1, "DTS-HD Master Audio", 6);
        AudioProps ac3 = AddAudio(props, 2, "AC-3", 6);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(ac3);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(dts);
    }

    [Fact]
    public void UnknownChannels_DoNotWinOverKnown()
    {
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        AudioProps ac3 = AddAudio(props, 1, "AC-3", 0);
        AudioProps dts = AddAudio(props, 2, "DTS", 6);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(dts);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(ac3);
    }

    [Fact]
    public void DefaultOnlyDuplicate_EqualChannels_MovesDefaultToKept()
    {
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks = true;
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        AudioProps dts = AddAudio(props, 1, "DTS-HD Master Audio", 6, TrackProps.FlagsType.Default);
        AudioProps ac3 = AddAudio(props, 2, "AC-3", 6);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(ac3);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(dts);
        _ = ProcessFile
            .FindDefaultAudioTransfers(select)
            .Should()
            .ContainSingle()
            .Which.Should()
            .BeSameAs(ac3);
    }

    [Fact]
    public void DefaultOnlyDuplicate_FewerChannelsKept_MovesDefaultToKept()
    {
        // The 5.1 Default track is kept, the stereo track is removed in its favor
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks = true;
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        AudioProps dts = AddAudio(props, 1, "DTS-HD Master Audio", 6, TrackProps.FlagsType.Default);
        _ = AddAudio(props, 2, "AC-3", 2);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(dts);
        _ = ProcessFile.FindDefaultAudioTransfers(select).Should().BeEmpty();
    }

    [Theory]
    [InlineData("TrueHD Atmos", 8, "E-AC-3", 6, "E-AC-3")]
    [InlineData("DTS-HD Master Audio", 8, "AC-3", 6, "AC-3")]
    [InlineData("DTS-HD Master Audio", 6, "AC-3", 2, "DTS-HD Master Audio")]
    [InlineData("DTS-HD Master Audio", 8, "AC-3", 2, "DTS-HD Master Audio")]
    public void ChannelsAbove51_DoNotCountAsMore(
        string formatA,
        int channelsA,
        string formatB,
        int channelsB,
        string expected
    )
    {
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        _ = AddAudio(props, 1, formatA, channelsA);
        _ = AddAudio(props, 2, formatB, channelsB);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Format.Should().Be(expected);
    }

    [Fact]
    public void DefaultPreferredOrder_Ac3Surround_WinsOverTrueHd71()
    {
        Program.Config.ProcessOptions.PreferredAudioFormats =
        [
            "ac-3",
            "dts-hd master audio",
            "truehd",
        ];
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        _ = AddAudio(props, 1, "TrueHD", 8);
        AudioProps ac3 = AddAudio(props, 2, "AC-3", 6);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(ac3);
    }

    [Fact]
    public void DefaultTransfer_NeverGoesToFlaggedTrack()
    {
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks = true;
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        _ = AddAudio(props, 1, "DTS", 2, TrackProps.FlagsType.Default);
        AudioProps ac3 = AddAudio(props, 2, "AC-3", 2);
        _ = AddAudio(props, 3, "E-AC-3", 2, TrackProps.FlagsType.Commentary);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = ProcessFile
            .FindDefaultAudioTransfers(select)
            .Should()
            .ContainSingle()
            .Which.Should()
            .BeSameAs(ac3);
    }

    [Fact]
    public void DefaultTransfer_OnlyFlaggedKept_TransfersNothing()
    {
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks = true;
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        _ = AddAudio(props, 1, "DTS", 2, TrackProps.FlagsType.Default);
        _ = AddAudio(props, 2, "AC-3", 2, TrackProps.FlagsType.Commentary);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = ProcessFile.FindDefaultAudioTransfers(select).Should().BeEmpty();
    }

    [Fact]
    public void DefaultIndexes_FollowIdOrder_AndSkipLoneTrack()
    {
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks = true;
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        _ = AddAudio(props, 1, "DTS", 6, TrackProps.FlagsType.Default);
        _ = AddAudio(props, 2, "AC-3", 6);
        AudioProps other = AddAudio(props, 3, "AC-3", 2);
        other.Language = "eng";
        other.LanguageIetf = "en";
        // Id order differs from the Number order
        props.Audio[1].Id = 5;
        props.Audio[2].Id = 4;

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        // Kept by Id: DTS removed, other (Id 4) at 0, AC-3 (Id 5) at 1
        _ = ProcessFile.FindDefaultAudioIndexes(select).Should().Equal(1);

        // A lone kept audio track needs no Default flag
        MediaProps lone = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        _ = AddAudio(lone, 1, "DTS", 6, TrackProps.FlagsType.Default);
        _ = AddAudio(lone, 2, "AC-3", 6);
        _ = ProcessFile
            .FindDefaultAudioIndexes(ProcessFile.FindDuplicateTracks(lone))
            .Should()
            .BeEmpty();
    }

    [Fact]
    public void MkvMergeTrack_ReadsAudioChannels()
    {
        MediaProps props = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        AudioProps audio = new(props);
        MkvToolJsonSchema.Track track = new() { Codec = "AC-3", Id = 1 };
        track.Properties.CodecId = "A_AC3";
        track.Properties.AudioChannels = 6;

        _ = audio.Create(track).Should().BeTrue();

        _ = audio.Channels.Should().Be(6);
    }
}
