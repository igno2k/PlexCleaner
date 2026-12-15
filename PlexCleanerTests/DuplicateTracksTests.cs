using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class DuplicateTracksTests : IDisposable
{
    private readonly HashSet<string> _preferredAudioFormats = Program
        .Config
        .ProcessOptions
        .PreferredAudioFormats;

    public DuplicateTracksTests() =>
        Program.Config.ProcessOptions.PreferredAudioFormats = ["e-ac-3", "ac-3", "flac"];

    public void Dispose() =>
        Program.Config.ProcessOptions.PreferredAudioFormats = _preferredAudioFormats;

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
            Language = language,
            LanguageIetf = language == "ger" ? "de" : "en",
            Format = format,
            Flags = flags,
        };
        props.Audio.Add(track);
        return track;
    }

    [Fact]
    public void PreferredUnflaggedSecond_IsKept()
    {
        MediaProps props = NewProps();
        AudioProps flac = AddAudio(props, 1, "eng", "FLAC");
        AudioProps eac3 = AddAudio(props, 2, "eng", "E-AC-3");

        // The preferred format wins even when it is not the first unflagged track
        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(eac3);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(flac);
    }

    [Fact]
    public void PreferredUnflaggedFirst_IsKept()
    {
        MediaProps props = NewProps();
        AudioProps eac3 = AddAudio(props, 1, "eng", "E-AC-3");
        AudioProps flac = AddAudio(props, 2, "eng", "FLAC");

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(eac3);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(flac);
    }

    [Theory]
    [InlineData(TrackProps.FlagsType.Default)]
    [InlineData(TrackProps.FlagsType.Commentary)]
    public void FlaggedTrack_IsKeptWithPreferredUnflagged(TrackProps.FlagsType flags)
    {
        MediaProps props = NewProps();
        AudioProps flac = AddAudio(props, 1, "eng", "FLAC");
        AudioProps eac3 = AddAudio(props, 2, "eng", "E-AC-3");
        AudioProps flagged = AddAudio(props, 3, "eng", "AC-3", flags);

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().BeEquivalentTo([eac3, flagged]);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(flac);
    }

    [Fact]
    public void OtherLanguageDefault_IsUntouched()
    {
        MediaProps props = NewProps();
        AudioProps ger = AddAudio(props, 1, "ger", "AC-3", TrackProps.FlagsType.Default);
        AudioProps flac = AddAudio(props, 2, "eng", "FLAC");
        AudioProps eac3 = AddAudio(props, 3, "eng", "E-AC-3");

        SelectMediaProps select = ProcessFile.FindDuplicateTracks(props);

        _ = select.Selected.Audio.Should().BeEquivalentTo([ger, eac3]);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(flac);
    }
}
