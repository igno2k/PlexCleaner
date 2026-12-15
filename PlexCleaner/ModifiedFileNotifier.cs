using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Nodes;

namespace PlexCleaner;

// Tell Radarr, Sonarr, and Plex about files that were modified in place
// One list call per service, one command per movie, series, or folder, sent without waiting for the result
// A failing service is a warning only, and no key or token is logged
public sealed class ModifiedFileNotifier(
    NotifyOptions options,
    HttpMessageHandler? handler = null,
    TimeSpan? deadline = null,
    CancellationToken cancellationToken = default
) : IDisposable
{
    // The whole notification step is capped, so slow services cannot hold the run
    private static readonly TimeSpan s_defaultDeadline = TimeSpan.FromSeconds(60);

    private static readonly char[] s_separators = ['/', '\\'];

    // Redirects are never followed, a redirect would turn a command into a GET and forward the key
    private readonly HttpClient _httpClient = new(
        handler ?? new HttpClientHandler { AllowAutoRedirect = false }
    )
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private CancellationToken _token;
    private int _planned;
    private int _attempted;

    public void Dispose() => _httpClient.Dispose();

    // The modified files of a processing run, by their new file name
    internal static List<string> SelectModified(
        IEnumerable<ProcessResultJsonSchema.ProcessResult> results
    ) => [.. results.Where(item => item.Modified).Select(item => item.NewFileName)];

    // Called after a processing run, does nothing and creates nothing when not configured or cancelled
    public static void NotifyModified(IReadOnlyCollection<string> files) =>
        NotifyModified(
            files,
            Program.Config.NotifyOptions,
            s_defaultDeadline,
            null,
            Program.CancelToken()
        );

    internal static void NotifyModified(
        IReadOnlyCollection<string> files,
        NotifyOptions options,
        TimeSpan deadline,
        HttpMessageHandler? handler,
        CancellationToken cancellationToken
    )
    {
        if (!options.IsEnabled || files.Count == 0 || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        using ModifiedFileNotifier notifier = new(options, handler, deadline, cancellationToken);
        notifier.Notify(files);
    }

    public void Notify(IEnumerable<string> files)
    {
        List<string> fileList = [.. files.Distinct(StringComparer.Ordinal)];
        if (!options.IsEnabled || fileList.Count == 0)
        {
            return;
        }

        // One overall deadline, and the program cancel token
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken
        );
        source.CancelAfter(deadline ?? s_defaultDeadline);
        _token = source.Token;
        try
        {
            NotifyAsync(fileList).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                Log.Information("Notification cancelled");
            }
            else
            {
                Log.Warning(
                    "Notification deadline of {Seconds} s reached, {Commands} planned commands were not sent",
                    (deadline ?? s_defaultDeadline).TotalSeconds,
                    _planned - _attempted
                );
            }
        }
    }

    public async Task NotifyAsync(IReadOnlyCollection<string> files)
    {
        if (options.Radarr.IsEnabled)
        {
            await RunServiceAsync("Radarr", options.Radarr.ApiKey, () =>
                NotifyArrAsync("Radarr", options.Radarr, "movie", "RescanMovie", "movieId", files)
            );
        }
        if (options.Sonarr.IsEnabled)
        {
            await RunServiceAsync("Sonarr", options.Sonarr.ApiKey, () =>
                NotifyArrAsync(
                    "Sonarr",
                    options.Sonarr,
                    "series",
                    "RescanSeries",
                    "seriesId",
                    files
                )
            );
        }
        if (options.Plex.IsEnabled)
        {
            await RunServiceAsync("Plex", options.Plex.Token, () => NotifyPlexAsync(files));
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A notification must never fail the run, every failure is logged as a warning."
    )]
    private async Task RunServiceAsync(string service, string secret, Func<Task> notify)
    {
        // Never fail the run, and never log the key or token
        try
        {
            await notify();
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested)
        {
            // Deadline or program cancel, handled by the caller
            throw;
        }
        catch (Exception e)
        {
            Log.Warning(
                "Failed to notify {Service} : {Type} : {Message}",
                service,
                e.GetType().Name,
                Redact(e.Message, secret)
            );
        }
    }

    internal static string Redact(string text, string secret) =>
        string.IsNullOrEmpty(secret) ? text : text.Replace(secret, "***", StringComparison.Ordinal);

    private async Task NotifyArrAsync(
        string service,
        ArrNotifyOptions serviceOptions,
        string listName,
        string commandName,
        string idName,
        IReadOnlyCollection<string> files
    )
    {
        // One list call
        string? listJson = await SendAsync(
            service,
            HttpMethod.Get,
            $"{BaseUrl(serviceOptions)}/api/v3/{listName}",
            "X-Api-Key",
            serviceOptions.ApiKey,
            null
        );
        if (listJson == null)
        {
            return;
        }
        List<(string[] Path, int Id)> items = [];
        int skipped = 0;
        foreach (JsonNode? node in JsonNode.Parse(listJson)?.AsArray() ?? [])
        {
            if (TryGetString(node, "path", out string? path) && TryGetInt(node, "id", out int id))
            {
                items.Add((Segments(path), id));
            }
            else
            {
                skipped++;
            }
        }
        LogSkipped(service, skipped);

        // Find the owner of each file, one command per owner
        SortedSet<int> ids = [];
        foreach (string file in files)
        {
            string? mapped = MapPath(serviceOptions.PathMappings, file);
            if (mapped == null)
            {
                Log.Information("{Service} has no path mapping for : {FileName}", service, file);
                continue;
            }
            if (FindLongestPrefix(items, Segments(mapped), out bool ambiguous) is { } owner)
            {
                _ = ids.Add(owner.Id);
            }
            else if (ambiguous)
            {
                Log.Warning(
                    "{Service} has {List} folders that differ only by case, skipped : {FileName}",
                    service,
                    listName,
                    file
                );
            }
            else
            {
                Log.Information(
                    "{Service} has no {List} for : {FileName}",
                    service,
                    listName,
                    file
                );
            }
        }

        // Send without waiting for the command to complete
        _planned += ids.Count;
        foreach (int id in ids)
        {
            string body = new JsonObject { ["name"] = commandName, [idName] = id }.ToJsonString();
            string? answer = await SendAsync(
                service,
                HttpMethod.Post,
                $"{BaseUrl(serviceOptions)}/api/v3/command",
                "X-Api-Key",
                serviceOptions.ApiKey,
                body
            );
            _attempted++;
            if (answer != null)
            {
                Log.Information("Notified {Service} : {Command} : {Id}", service, commandName, id);
            }
        }
    }

    private async Task NotifyPlexAsync(IReadOnlyCollection<string> files)
    {
        // One list call
        string baseUrl = BaseUrl(options.Plex);
        string? listJson = await SendAsync(
            "Plex",
            HttpMethod.Get,
            $"{baseUrl}/library/sections",
            "X-Plex-Token",
            options.Plex.Token,
            null
        );
        if (listJson == null)
        {
            return;
        }
        List<(string[] Path, string Key)> sections = [];
        int skipped = 0;
        foreach (
            JsonNode? section in JsonNode
                .Parse(listJson)
                ?["MediaContainer"]?["Directory"]?.AsArray()
                ?? []
        )
        {
            if (
                !TryGetString(section, "key", out string? key)
                || section?["Location"] is not JsonArray locations
            )
            {
                skipped++;
                continue;
            }
            foreach (JsonNode? location in locations)
            {
                if (TryGetString(location, "path", out string? path))
                {
                    sections.Add((Segments(path), key));
                }
                else
                {
                    skipped++;
                }
            }
        }
        LogSkipped("Plex", skipped);

        // One scan per section and folder
        SortedSet<(string Key, string Folder)> scans = [];
        foreach (string file in files)
        {
            string? mapped = MapPath(options.Plex.PathMappings, file);
            if (mapped == null)
            {
                Log.Information("Plex has no path mapping for : {FileName}", file);
                continue;
            }
            string folder = GetFolder(mapped);
            if (FindLongestPrefix(sections, Segments(folder), out bool ambiguous) is { } section)
            {
                _ = scans.Add((section.Id, folder));
            }
            else if (ambiguous)
            {
                Log.Warning(
                    "Plex has library folders that differ only by case, skipped : {FileName}",
                    file
                );
            }
            else
            {
                Log.Information("Plex has no library section for : {FileName}", file);
            }
        }

        _planned += scans.Count;
        foreach ((string key, string folder) in scans)
        {
            string? answer = await SendAsync(
                "Plex",
                HttpMethod.Get,
                $"{baseUrl}/library/sections/{Uri.EscapeDataString(key)}/refresh?path={Uri.EscapeDataString(folder)}",
                "X-Plex-Token",
                options.Plex.Token,
                null
            );
            _attempted++;
            if (answer != null)
            {
                Log.Information("Notified Plex : section {Key} : {Folder}", key, folder);
            }
        }
    }

    // Returns the response body, or null after logging a non-success status
    private async Task<string?> SendAsync(
        string service,
        HttpMethod method,
        string url,
        string secretHeader,
        string secret,
        string? jsonBody
    )
    {
        _token.ThrowIfCancellationRequested();
        using HttpRequestMessage request = new(method, url);
        request.Headers.Add(secretHeader, secret);
        request.Headers.Add("Accept", "application/json");
        if (jsonBody != null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await _httpClient.SendAsync(request, _token);
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            // Never follow, the key must not leave the configured host
            Uri? location = response.Headers.Location;
            Log.Warning(
                "{Service} answered with a redirect to host {Host}, check the Url",
                service,
                location is { IsAbsoluteUri: true } ? location.Host : new Uri(url).Host
            );
            return null;
        }
        if (!response.IsSuccessStatusCode)
        {
            Log.Warning(
                "{Service} returned {StatusCode} for {Method} {Path}",
                service,
                (int)response.StatusCode,
                method.Method,
                new Uri(url).AbsolutePath
            );
            return null;
        }
        return await response.Content.ReadAsStringAsync(_token);
    }

    private static string BaseUrl(NotifyServiceOptions serviceOptions) =>
        serviceOptions.Url.Trim().TrimEnd('/');

    internal static string[] Segments(string path) =>
        path.Split(s_separators, StringSplitOptions.RemoveEmptyEntries);

    // Is prefix a path prefix of path, on segment boundaries
    internal static bool IsPathPrefix(string[] prefix, string[] path) =>
        prefix.Length <= path.Length
        && prefix.SequenceEqual(path.Take(prefix.Length), StringComparer.OrdinalIgnoreCase);

    // Type safe reads, an item that does not fit is skipped by the caller
    private static bool TryGetString(
        JsonNode? node,
        string name,
        [NotNullWhen(true)] out string? value
    )
    {
        value = null;
        return node is JsonObject item
            && item.TryGetPropertyValue(name, out JsonNode? child)
            && child is JsonValue json
            && json.TryGetValue(out value)
            && !string.IsNullOrEmpty(value);
    }

    private static bool TryGetInt(JsonNode? node, string name, out int value)
    {
        value = 0;
        return node is JsonObject item
            && item.TryGetPropertyValue(name, out JsonNode? child)
            && child is JsonValue json
            && json.TryGetValue(out value);
    }

    private static void LogSkipped(string service, int skipped)
    {
        if (skipped > 0)
        {
            Log.Information(
                "{Service} list items skipped as incomplete : {Count}",
                service,
                skipped
            );
        }
    }

    internal static (string[] Path, T Id)? FindLongestPrefix<T>(
        IEnumerable<(string[] Path, T Id)> items,
        string[] path
    ) => FindLongestPrefix(items, path, out _);

    // The item with the longest path that is a prefix of the file path
    // At that length an exact match wins, else a case-insensitive match must be unique, else ambiguous
    internal static (string[] Path, T Id)? FindLongestPrefix<T>(
        IEnumerable<(string[] Path, T Id)> items,
        string[] path,
        out bool ambiguous
    )
    {
        ambiguous = false;
        List<(string[] Path, T Id)> matches =
        [
            .. items.Where(item => IsPathPrefix(item.Path, path)),
        ];
        if (matches.Count == 0)
        {
            return null;
        }
        int longest = matches.Max(item => item.Path.Length);
        List<(string[] Path, T Id)> best = [.. matches.Where(item => item.Path.Length == longest)];
        foreach ((string[] Path, T Id) item in best)
        {
            if (item.Path.SequenceEqual(path.Take(longest), StringComparer.Ordinal))
            {
                return item;
            }
        }
        if (
            best.Count > 1
            && best.Select(item => string.Join('/', item.Path))
                .Distinct(StringComparer.Ordinal)
                .Count() > 1
        )
        {
            ambiguous = true;
            return null;
        }
        return best[0];
    }

    // Map a path to the service view with the longest matching From prefix
    // No mappings leaves the path as is, no match returns null
    internal static string? MapPath(IReadOnlyList<PathMapping> mappings, string path)
    {
        if (mappings.Count == 0)
        {
            return path;
        }

        string[] pathSegments = Segments(path);
        PathMapping? best = null;
        int bestLength = -1;
        foreach (PathMapping mapping in mappings)
        {
            string[] from = Segments(mapping.From);
            if (IsPathPrefix(from, pathSegments) && from.Length > bestLength)
            {
                best = mapping;
                bestLength = from.Length;
            }
        }
        if (best == null)
        {
            return null;
        }

        // Join using the separator style of the service path
        char separator =
            best.To.Contains('\\', StringComparison.Ordinal)
            && !best.To.Contains('/', StringComparison.Ordinal)
                ? '\\'
                : '/';
        string mapped =
            best.To.TrimEnd(s_separators)
            + string.Concat(pathSegments.Skip(bestLength).Select(segment => separator + segment));
        return mapped.Length == 0 ? best.To : mapped;
    }

    // The folder of a file path, in the same separator style
    internal static string GetFolder(string path)
    {
        int index = path.LastIndexOfAny(s_separators);
        return index <= 0 ? path : path[..index];
    }
}
