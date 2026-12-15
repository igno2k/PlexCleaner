using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class ModifiedFileNotifierTests : IDisposable
{
    private const string RadarrKey = "radarr-secret-key-1234";
    private const string SonarrKey = "sonarr-secret-key-5678";
    private const string PlexToken = "plex-secret-token-9012";

    private readonly NotifyOptions _config = Program.Config.NotifyOptions;

    public void Dispose() => Program.Config.NotifyOptions = _config;

    private sealed record Recorded(
        HttpMethod Method,
        Uri Uri,
        IReadOnlyDictionary<string, string> Headers,
        string Body
    );

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public List<Recorded> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests.Add(
                new Recorded(
                    request.Method,
                    request.RequestUri!,
                    request.Headers.ToDictionary(
                        item => item.Key,
                        item => string.Join(",", item.Value)
                    ),
                    request.Content == null
                        ? string.Empty
                        : await request.Content.ReadAsStringAsync(cancellationToken)
                )
            );
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    // language=json
    private const string MovieList = """
        [
          { "id": 1, "path": "/movies/Foo (2000)" },
          { "id": 2, "path": "/movies/Foo (2000) Extended" },
          { "id": 3, "path": "/movies" }
        ]
        """;

    // language=json
    private const string SeriesList = """
        [
          { "id": 10, "path": "/tv/Bar" },
          { "id": 11, "path": "/tv/Bar Baz" }
        ]
        """;

    // language=json
    private const string SectionList = """
        { "MediaContainer": { "Directory": [
          { "key": "1", "Location": [ { "path": "/library/movies" } ] },
          { "key": "2", "Location": [ { "path": "/library/tv" }, { "path": "/library/tv/kids" } ] }
        ] } }
        """;

    private static HttpResponseMessage Respond(HttpRequestMessage request)
    {
        string path = request.RequestUri!.AbsolutePath;
        return request.Method == HttpMethod.Get
            ? path switch
            {
                "/api/v3/movie" => Json(MovieList),
                "/api/v3/series" => Json(SeriesList),
                "/library/sections" => Json(SectionList),
                _ => new HttpResponseMessage(HttpStatusCode.OK),
            }
            : new HttpResponseMessage(HttpStatusCode.OK);
    }

    private static NotifyOptions AllServices(
        List<PathMapping>? radarrMappings = null,
        List<PathMapping>? sonarrMappings = null,
        List<PathMapping>? plexMappings = null
    ) =>
        new()
        {
            Radarr = new ArrNotifyOptions
            {
                Url = "http://radarr:7878/",
                ApiKey = RadarrKey,
                PathMappings = radarrMappings
                    ?? [new PathMapping { From = "/media/movies", To = "/movies" }],
            },
            Sonarr = new ArrNotifyOptions
            {
                Url = "http://sonarr:8989",
                ApiKey = SonarrKey,
                PathMappings = sonarrMappings
                    ?? [new PathMapping { From = "/media/tv", To = "/tv" }],
            },
            Plex = new PlexNotifyOptions
            {
                Url = "http://plex:32400",
                Token = PlexToken,
                PathMappings = plexMappings
                    ?? [new PathMapping { From = "/media", To = "/library" }],
            },
        };

    private static string Command(string name, string idName, int id) =>
        new JsonObject { ["name"] = name, [idName] = id }.ToJsonString();

    private static void Notify(NotifyOptions options, FakeHandler handler, params string[] files)
    {
        using ModifiedFileNotifier notifier = new(options, handler);
        notifier.Notify(files);
    }

    [Theory]
    [InlineData("/media/movies/Foo (2000)/Foo.mkv", "/movies/Foo (2000)/Foo.mkv")]
    [InlineData("/media/movies", "/movies")]
    [InlineData("/media/movies/", "/movies")]
    [InlineData("/media/moviesX/Foo.mkv", null)]
    [InlineData("/other/Foo.mkv", null)]
    public void MapPath_UsesSegmentBoundaries(string path, string? expected) =>
        _ = ModifiedFileNotifier
            .MapPath([new PathMapping { From = "/media/movies", To = "/movies" }], path)
            .Should()
            .Be(expected);

    [Fact]
    public void MapPath_UsesLongestFromPrefix()
    {
        List<PathMapping> mappings =
        [
            new() { From = "/media", To = "/a" },
            new() { From = "/media/movies/4k", To = "/b" },
            new() { From = "/media/movies", To = "/c" },
        ];

        _ = ModifiedFileNotifier
            .MapPath(mappings, "/media/movies/4k/x.mkv")
            .Should()
            .Be("/b/x.mkv");
        _ = ModifiedFileNotifier.MapPath(mappings, "/media/movies/x.mkv").Should().Be("/c/x.mkv");
        _ = ModifiedFileNotifier.MapPath(mappings, "/media/tv/x.mkv").Should().Be("/a/tv/x.mkv");
    }

    [Fact]
    public void MapPath_NoMappingsKeepsPath() =>
        _ = ModifiedFileNotifier.MapPath([], "/media/x.mkv").Should().Be("/media/x.mkv");

    [Fact]
    public void MapPath_WindowsServicePathUsesBackslashes() =>
        _ = ModifiedFileNotifier
            .MapPath(
                [new PathMapping { From = "/media/movies", To = @"D:\Movies" }],
                "/media/movies/Foo/x.mkv"
            )
            .Should()
            .Be(@"D:\Movies\Foo\x.mkv");

    [Fact]
    public void FindLongestPrefix_PrefersTheDeepestFolderOnSegmentBoundaries()
    {
        List<(string[] Path, int Id)> items =
        [
            (ModifiedFileNotifier.Segments("/movies"), 3),
            (ModifiedFileNotifier.Segments("/movies/Foo (2000)"), 1),
            (ModifiedFileNotifier.Segments("/movies/Foo (2000) Extended"), 2),
        ];

        _ = ModifiedFileNotifier
            .FindLongestPrefix(items, ModifiedFileNotifier.Segments("/movies/Foo (2000)/Foo.mkv"))!
            .Value.Id.Should()
            .Be(1);
        _ = ModifiedFileNotifier
            .FindLongestPrefix(
                items,
                ModifiedFileNotifier.Segments("/movies/Foo (2000) Extended/a.mkv")
            )!
            .Value.Id.Should()
            .Be(2);
        _ = ModifiedFileNotifier
            .FindLongestPrefix(items, ModifiedFileNotifier.Segments("/movies/Foo (20)/a.mkv"))!
            .Value.Id.Should()
            .Be(3);
        _ = ModifiedFileNotifier
            .FindLongestPrefix(items, ModifiedFileNotifier.Segments("/moviesX/a.mkv"))
            .Should()
            .BeNull();
    }

    [Fact]
    public void Notify_SendsOneCommandPerMovieSeriesAndFolder()
    {
        using FakeHandler handler = new(Respond);

        Notify(
            AllServices(),
            handler,
            "/media/movies/Foo (2000)/Foo (2000).mkv",
            "/media/movies/Foo (2000)/Foo (2000).en.mkv",
            "/media/movies/Foo (2000) Extended/Foo.mkv",
            "/media/tv/Bar/Season 1/Bar - S01E01.mkv",
            "/media/tv/Bar/Season 1/Bar - S01E02.mkv",
            "/media/tv/Bar/Season 2/Bar - S02E01.mkv",
            "/media/tv/Bar Baz/Season 1/Baz - S01E01.mkv"
        );

        // One list call per service
        _ = handler.Requests.Count(item => item.Uri.AbsolutePath == "/api/v3/movie").Should().Be(1);
        _ = handler
            .Requests.Count(item => item.Uri.AbsolutePath == "/api/v3/series")
            .Should()
            .Be(1);
        _ = handler
            .Requests.Count(item => item.Uri.AbsolutePath == "/library/sections")
            .Should()
            .Be(1);

        // One command per movie and series
        List<string> commands =
        [
            .. handler
                .Requests.Where(item => item.Method == HttpMethod.Post)
                .Select(item => item.Body),
        ];
        _ = commands
            .Should()
            .BeEquivalentTo([
                Command("RescanMovie", "movieId", 1),
                Command("RescanMovie", "movieId", 2),
                Command("RescanSeries", "seriesId", 10),
                Command("RescanSeries", "seriesId", 11),
            ]);

        // One scan per section and folder
        List<string> scans =
        [
            .. handler
                .Requests.Where(item =>
                    item.Uri.AbsolutePath.EndsWith("/refresh", StringComparison.Ordinal)
                )
                .Select(item =>
                    item.Uri.AbsolutePath + "?" + Uri.UnescapeDataString(item.Uri.Query[1..])
                ),
        ];
        _ = scans
            .Should()
            .BeEquivalentTo([
                "/library/sections/1/refresh?path=/library/movies/Foo (2000)",
                "/library/sections/1/refresh?path=/library/movies/Foo (2000) Extended",
                "/library/sections/2/refresh?path=/library/tv/Bar/Season 1",
                "/library/sections/2/refresh?path=/library/tv/Bar/Season 2",
                "/library/sections/2/refresh?path=/library/tv/Bar Baz/Season 1",
            ]);
    }

    [Fact]
    public void Notify_SendsKeysAndTokensAsHeadersOnly()
    {
        using FakeHandler handler = new(Respond);

        Notify(
            AllServices(),
            handler,
            "/media/movies/Foo (2000)/Foo.mkv",
            "/media/tv/Bar/S1/a.mkv"
        );

        _ = handler.Requests.Should().NotBeEmpty();
        foreach (Recorded request in handler.Requests)
        {
            _ = request.Uri.OriginalString.Should().NotContain("secret");
            _ = request
                .Headers[request.Uri.Host == "plex" ? "X-Plex-Token" : "X-Api-Key"]
                .Should()
                .Be(
                    request.Uri.Host switch
                    {
                        "plex" => PlexToken,
                        "radarr" => RadarrKey,
                        _ => SonarrKey,
                    }
                );
        }
    }

    [Fact]
    public void Notify_NoPathMappingSkipsTheFile()
    {
        using FakeHandler handler = new(Respond);

        Notify(AllServices(), handler, "/elsewhere/Foo.mkv");

        // Lists are read, nothing is sent
        _ = handler.Requests.Should().OnlyContain(item => item.Method == HttpMethod.Get);
        _ = handler
            .Requests.Should()
            .NotContain(item =>
                item.Uri.AbsolutePath.EndsWith("/refresh", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void Notify_OnlyConfiguredServicesAreCalled()
    {
        using FakeHandler handler = new(Respond);
        NotifyOptions options = new() { Sonarr = AllServices().Sonarr };

        Notify(options, handler, "/media/tv/Bar/S1/a.mkv", "/media/movies/Foo (2000)/Foo.mkv");

        _ = handler.Requests.Should().OnlyContain(item => item.Uri.Host == "sonarr");
    }

    [Fact]
    public void Notify_Disabled_SendsNothing()
    {
        using FakeHandler handler = new(Respond);
        Program.Config.NotifyOptions = new NotifyOptions();

        Notify(new NotifyOptions(), handler, "/media/movies/Foo.mkv");
        ModifiedFileNotifier.NotifyModified(["/media/movies/Foo.mkv"]);

        _ = handler.Requests.Should().BeEmpty();
        _ = new NotifyOptions().IsEnabled.Should().BeFalse();
    }

    [Fact]
    public void Notify_UnreachableService_WarnsAndContinues()
    {
        using FakeHandler handler = new(request =>
            request.RequestUri!.Host == "radarr"
                ? throw new HttpRequestException($"Connection refused ({RadarrKey})")
                : Respond(request)
        );

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            Notify(
                AllServices(),
                handler,
                "/media/movies/Foo (2000)/Foo.mkv",
                "/media/tv/Bar/S1/a.mkv"
            )
        );

        List<string> warnings = LogCapture.Messages(events, LogEventLevel.Warning);
        _ = warnings.Should().ContainSingle().Which.Should().Contain("Radarr");

        // The other services were still notified
        _ = handler
            .Requests.Should()
            .Contain(item => item.Method == HttpMethod.Post && item.Uri.Host == "sonarr");
        _ = handler
            .Requests.Should()
            .Contain(item => item.Uri.AbsolutePath.EndsWith("/refresh", StringComparison.Ordinal));
    }

    [Fact]
    public void Notify_NonSuccessStatus_WarnsWithoutThrowing()
    {
        using FakeHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            Notify(AllServices(), handler, "/media/movies/Foo (2000)/Foo.mkv")
        );

        List<string> warnings = LogCapture.Messages(events, LogEventLevel.Warning);
        _ = warnings.Should().HaveCount(3);
        _ = warnings.Should().OnlyContain(item => item.Contains("401"));
    }

    [Fact]
    public void Notify_MalformedAnswer_WarnsWithoutThrowing()
    {
        using FakeHandler handler = new(_ => Json("not json"));

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            Notify(AllServices(), handler, "/media/movies/Foo (2000)/Foo.mkv")
        );

        _ = LogCapture.Messages(events, LogEventLevel.Warning).Should().HaveCount(3);
    }

    [Fact]
    public void Notify_KeyAndTokenNeverReachTheLog()
    {
        // Every failure shape: an exception naming the secret, a status, and an unusable header value
        NotifyOptions options = AllServices();
        options.Sonarr.ApiKey = "bad\nsonarr-secret-key-5678";
        using FakeHandler handler = new(request =>
            request.RequestUri!.Host == "radarr"
                ? throw new HttpRequestException($"Failed {request.RequestUri} {RadarrKey}")
                : new HttpResponseMessage(HttpStatusCode.Forbidden)
        );

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            Notify(options, handler, "/media/movies/Foo (2000)/Foo.mkv", "/media/tv/Bar/S1/a.mkv")
        );

        List<string> texts =
        [
            .. events.Select(item =>
                item.RenderMessage(System.Globalization.CultureInfo.InvariantCulture)
                + item.Exception
                + string.Join(",", item.Properties.Select(property => property.Value.ToString()))
            ),
        ];
        _ = texts.Should().NotBeEmpty();
        foreach (string text in texts)
        {
            _ = text.Should().NotContain("secret");
        }
        _ = LogCapture.Messages(events, LogEventLevel.Warning).Should().HaveCount(3);
    }

    [Fact]
    public void Redact_ReplacesTheSecret()
    {
        _ = ModifiedFileNotifier.Redact("a key abc here", "abc").Should().Be("a key *** here");
        _ = ModifiedFileNotifier.Redact("nothing", string.Empty).Should().Be("nothing");
    }

    [Fact]
    public void VerifyValues_RejectsIncompleteServices()
    {
        _ = new NotifyOptions().VerifyValues().Should().BeTrue();
        _ = AllServices().VerifyValues().Should().BeTrue();

        NotifyOptions noKey = AllServices();
        noKey.Radarr.ApiKey = string.Empty;
        _ = noKey.VerifyValues().Should().BeFalse();

        NotifyOptions badUrl = AllServices();
        badUrl.Plex.Url = "plex:32400";
        _ = badUrl.VerifyValues().Should().BeFalse();

        NotifyOptions badMapping = AllServices();
        badMapping.Sonarr.PathMappings = [new PathMapping { From = "/a" }];
        _ = badMapping.VerifyValues().Should().BeFalse();
    }
}
