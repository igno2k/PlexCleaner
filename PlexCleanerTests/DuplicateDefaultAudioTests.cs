using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class DuplicateDefaultAudioTests : IDisposable
{
    private readonly HashSet<string> _preferredAudioFormats = Program
        .Config
        .ProcessOptions
        .PreferredAudioFormats;
    private readonly bool _removeDuplicateDefaultAudioTracks = Program
        .Config
        .ProcessOptions
        .RemoveDuplicateDefaultAudioTracks;

    public DuplicateDefaultAudioTests()
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = ["e-ac-3", "ac-3"];
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks = true;
    }

    public void Dispose()
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = _preferredAudioFormats;
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks =
            _removeDuplicateDefaultAudioTracks;
    }

    private static MediaProps NewProps() => new(MediaTool.ToolType.MkvMerge, "test.mkv");

    private static AudioProps AddAudio(
        MediaProps props,
        long number,
        string language,
        string format,
        TrackProps.FlagsType flags = TrackProps.FlagsType.None
    )
    {
        AudioProps track = new(props)
        {
            Number = number,
            Language = language == "de" ? "ger" : "eng",
            LanguageIetf = language,
            Format = format,
            Flags = flags,
        };
        props.Audio.Add(track);
        return track;
    }

    [Fact]
    public void DefaultOnlyDuplicate_IsRemoved()
    {
        MediaProps props = NewProps();
        AudioProps dts = AddAudio(
            props,
            1,
            "de",
            "DTS-HD Master Audio",
            TrackProps.FlagsType.Default
        );
        AudioProps ac3 = AddAudio(props, 2, "de", "AC-3");

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(ac3);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(dts);
    }

    [Fact]
    public void OptionOff_DefaultTrackIsKept()
    {
        Program.Config.ProcessOptions.RemoveDuplicateDefaultAudioTracks = false;
        MediaProps props = NewProps();
        AudioProps dts = AddAudio(
            props,
            1,
            "de",
            "DTS-HD Master Audio",
            TrackProps.FlagsType.Default
        );
        AudioProps ac3 = AddAudio(props, 2, "de", "AC-3");

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().BeEquivalentTo([dts, ac3]);
        _ = select.NotSelected.Audio.Should().BeEmpty();
    }

    [Theory]
    [InlineData(TrackProps.FlagsType.Commentary)]
    [InlineData(TrackProps.FlagsType.Forced)]
    [InlineData(TrackProps.FlagsType.Default | TrackProps.FlagsType.Commentary)]
    public void OtherFlags_StayProtected(TrackProps.FlagsType flags)
    {
        MediaProps props = NewProps();
        AudioProps flagged = AddAudio(props, 1, "de", "DTS-HD Master Audio", flags);
        AudioProps ac3 = AddAudio(props, 2, "de", "AC-3");

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().BeEquivalentTo([flagged, ac3]);
    }

    [Fact]
    public void DefaultTransfer_GoesToKeptTrackWithoutDefault()
    {
        MediaProps props = NewProps();
        _ = AddAudio(props, 1, "de", "DTS-HD Master Audio", TrackProps.FlagsType.Default);
        AudioProps ac3 = AddAudio(props, 2, "de", "AC-3");
        _ = AddAudio(props, 3, "en", "AC-3");

        List<AudioProps> transfer = ProcessFile.FindDefaultAudioTransfers(
            ProcessFile.FindDuplicateTracks(props)
        );

        _ = transfer.Should().ContainSingle().Which.Should().BeSameAs(ac3);
    }

    [Fact]
    public void DefaultTransfer_NoneWhenKeptTrackHasDefault()
    {
        MediaProps props = NewProps();
        _ = AddAudio(props, 1, "de", "DTS-HD Master Audio", TrackProps.FlagsType.Default);
        _ = AddAudio(
            props,
            2,
            "de",
            "AC-3",
            TrackProps.FlagsType.Default | TrackProps.FlagsType.Forced
        );

        List<AudioProps> transfer = ProcessFile.FindDefaultAudioTransfers(
            ProcessFile.FindDuplicateTracks(props)
        );

        _ = transfer.Should().BeEmpty();
    }

    [Fact]
    public void OtherLanguage_IsUntouched()
    {
        MediaProps props = NewProps();
        AudioProps ger = AddAudio(props, 1, "de", "AC-3", TrackProps.FlagsType.Default);
        AudioProps eng = AddAudio(props, 2, "en", "AC-3");

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().BeEquivalentTo([ger, eng]);
        _ = ProcessFile.FindDefaultAudioTransfers(select).Should().BeEmpty();
    }
}
