using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class RemoveAudioTrackFlagsTests : IDisposable
{
    private readonly HashSet<string> _removeAudioTrackFlags = Program
        .Config
        .ProcessOptions
        .RemoveAudioTrackFlags;
    private readonly bool _removeUnwantedLanguageTracks = Program
        .Config
        .ProcessOptions
        .RemoveUnwantedLanguageTracks;
    private readonly HashSet<string> _keepLanguages = Program.Config.ProcessOptions.KeepLanguages;
    private readonly bool _setTrackFlags = Program.Config.ProcessOptions.SetTrackFlags;
    private readonly HashSet<string> _preferredAudioFormats = Program
        .Config
        .ProcessOptions
        .PreferredAudioFormats;

    public RemoveAudioTrackFlagsTests()
    {
        Program.Config.ProcessOptions.RemoveAudioTrackFlags = ["Commentary"];
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = false;
        Program.Config.ProcessOptions.PreferredAudioFormats = ["ac-3", "dts"];
    }

    public void Dispose()
    {
        Program.Config.ProcessOptions.RemoveAudioTrackFlags = _removeAudioTrackFlags;
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = _removeUnwantedLanguageTracks;
        Program.Config.ProcessOptions.SetTrackFlags = _setTrackFlags;
        Program.Config.ProcessOptions.KeepLanguages = _keepLanguages;
        Program.Config.ProcessOptions.PreferredAudioFormats = _preferredAudioFormats;
    }

    private static AudioProps AddAudio(
        MediaProps props,
        long number,
        string format,
        TrackProps.FlagsType flags = TrackProps.FlagsType.None,
        string language = "en"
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

    private static MediaProps NewProps() => new(MediaTool.ToolType.MkvMerge, "test.mkv");

    [Fact]
    public void CommentaryTrack_IsRemoved()
    {
        MediaProps props = NewProps();
        AudioProps main = AddAudio(props, 1, "AC-3");
        AudioProps commentary = AddAudio(props, 2, "AC-3", TrackProps.FlagsType.Commentary);

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(main);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(commentary);
    }

    [Fact]
    public void OptionEmpty_NothingIsRemoved()
    {
        Program.Config.ProcessOptions.RemoveAudioTrackFlags = [];
        MediaProps props = NewProps();
        _ = AddAudio(props, 1, "AC-3");
        _ = AddAudio(props, 2, "AC-3", TrackProps.FlagsType.Commentary);

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.NotSelected.Count.Should().Be(0);
    }

    [Fact]
    public void OnlyListedFlags_AreRemoved()
    {
        MediaProps props = NewProps();
        _ = AddAudio(props, 1, "AC-3");
        AudioProps forced = AddAudio(props, 2, "AC-3", TrackProps.FlagsType.Forced);
        AudioProps hearing = AddAudio(props, 3, "AC-3", TrackProps.FlagsType.HearingImpaired);

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().Contain([forced, hearing]);
        _ = select.NotSelected.Audio.Should().BeEmpty();
    }

    [Fact]
    public void LastAudioTrack_IsNeverRemoved_PreferredIsKept()
    {
        MediaProps props = NewProps();
        _ = AddAudio(props, 1, "DTS", TrackProps.FlagsType.Commentary);
        AudioProps ac3 = AddAudio(props, 2, "AC-3", TrackProps.FlagsType.Commentary);

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(ac3);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Format.Should().Be("DTS");
        _ = select.Selected.Count.Should().Be(1);
    }

    [Fact]
    public void LanguageRemovalOff_KeepsOtherLanguages()
    {
        MediaProps props = NewProps();
        AudioProps german = AddAudio(props, 1, "AC-3", language: "de");
        _ = AddAudio(props, 2, "AC-3");

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().Contain(german);
        _ = select.NotSelected.Count.Should().Be(0);
    }

    [Theory]
    [InlineData("Commentary", "Commentary")]
    [InlineData("Director Kommentar", "Commentary")]
    [InlineData("Audiokommentar", "Commentary")]
    [InlineData("Deutsch Audio Description", "VisualImpaired")]
    [InlineData("Audiodeskription", "VisualImpaired")]
    [InlineData("Deutsch (Hörfilm)", "VisualImpaired")]
    [InlineData("English descriptive", "VisualImpaired")]
    [InlineData("English (CC)", "HearingImpaired")]
    [InlineData("CC1", "HearingImpaired")]
    [InlineData("SDH2", "HearingImpaired")]
    [InlineData("English_SDH", "HearingImpaired")]
    [InlineData("English.CC", "HearingImpaired")]
    [InlineData("SDH/CC", "HearingImpaired")]
    [InlineData("[SDH]", "HearingImpaired")]
    [InlineData("Accurate Stereo", "None")]
    [InlineData("Dolby Surround", "None")]
    public void TitleFlags_AreSetForMkvMergeTracks(string title, string expected)
    {
        // The title flags are set in memory regardless of the SetTrackFlags option
        foreach (bool setTrackFlags in new[] { false, true })
        {
            Program.Config.ProcessOptions.SetTrackFlags = setTrackFlags;
            MediaProps props = NewProps();
            AudioProps audio = new(props);
            MkvToolJsonSchema.Track track = new() { Codec = "AC-3", Id = 1 };
            track.Properties.CodecId = "A_AC3";
            track.Properties.TrackName = title;

            _ = audio.Create(track).Should().BeTrue();

            TrackProps.FlagsType flags = Enum.Parse<TrackProps.FlagsType>(expected);
            _ = audio.Flags.Should().Be(flags);
            _ = audio
                .Actions.HasFlag(TrackProps.ActionsType.SetFlags)
                .Should()
                .Be(flags != TrackProps.FlagsType.None);
            _ = audio.HasTags.Should().Be(flags == TrackProps.FlagsType.None);
        }
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public void StepRuns_WhenLanguageOrFlagOptionIsSet(bool language, bool flags, bool expected)
    {
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = language;
        Program.Config.ProcessOptions.RemoveAudioTrackFlags = flags ? ["Commentary"] : [];

        _ = ProcessFile.IsRemoveUnwantedTracksEnabled().Should().Be(expected);
    }

    [Fact]
    public void UnflaggedTrackInOtherLanguage_BeatsFlaggedTrack()
    {
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        Program.Config.ProcessOptions.KeepLanguages = ["en"];
        MediaProps props = NewProps();
        AudioProps commentary = AddAudio(props, 1, "AC-3", TrackProps.FlagsType.Commentary);
        AudioProps main = AddAudio(props, 2, "AC-3", language: "de");

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(main);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(commentary);
    }

    [Fact]
    public void AllFlagged_KeepsExactlyOneBest()
    {
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        Program.Config.ProcessOptions.KeepLanguages = ["en"];
        MediaProps props = NewProps();
        _ = AddAudio(props, 1, "DTS", TrackProps.FlagsType.Commentary);
        AudioProps ac3 = AddAudio(props, 2, "AC-3", TrackProps.FlagsType.Commentary);

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(ac3);
        _ = select.NotSelected.Audio.Should().HaveCount(1);
    }

    [Fact]
    public void MainAndCommentarySameLanguage_KeepsMain()
    {
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        Program.Config.ProcessOptions.KeepLanguages = ["en"];
        MediaProps props = NewProps();
        AudioProps commentary = AddAudio(props, 1, "AC-3", TrackProps.FlagsType.Commentary);
        AudioProps main = AddAudio(props, 2, "AC-3");

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(main);
        _ = select.NotSelected.Audio.Should().ContainSingle().Which.Should().BeSameAs(commentary);
    }

    [Fact]
    public void LanguageFallback_PrefersUnflaggedTrack()
    {
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        Program.Config.ProcessOptions.KeepLanguages = ["en"];
        MediaProps props = NewProps();
        _ = AddAudio(props, 1, "AC-3", TrackProps.FlagsType.Commentary, "de");
        AudioProps main = AddAudio(props, 2, "AC-3", language: "de");

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(main);
    }

    [Fact]
    public void TitleFlag_TrackIsRemoved()
    {
        MediaProps props = NewProps();
        AudioProps main = AddAudio(props, 1, "AC-3");
        AudioProps commentary = new(props)
        {
            Number = 2,
            Language = "eng",
            LanguageIetf = "en",
            Format = "AC-3",
            Title = "Kommentar",
        };
        commentary.SetFlagsFromTitle();
        props.Audio.Add(commentary);

        SelectMediaProps select = ProcessFile.FindUnwantedLanguageTracks(props);

        _ = select.Selected.Audio.Should().ContainSingle().Which.Should().BeSameAs(main);
    }

    [Theory]
    [InlineData("Commentary", true)]
    [InlineData("hearingimpaired", true)]
    [InlineData("Forced", false)]
    [InlineData("Bogus", false)]
    public void VerifyValues_ValidatesFlagNames(string name, bool valid)
    {
        Program.Config.ProcessOptions.RemoveAudioTrackFlags = [name];

        _ = Program.Config.ProcessOptions.VerifyValues().Should().Be(valid);
    }
}
