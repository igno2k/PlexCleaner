using System.Text;
using System.Text.Json.Nodes;

namespace PlexCleaner;

// Tell Radarr, Sonarr, and Plex about files that were modified in place
// One list call per service, one command per movie, series, or folder, sent without waiting for the result
// A failing service is a warning only, and no key or token is logged
public sealed class ModifiedFileNotifier(NotifyOptions options, HttpMessageHandler? handler = null)
    : IDisposable
{
    private static readonly char[] s_separators = ['/', '\\'];
    private readonly HttpClient _httpClient = new(handler ?? new HttpClientHandler())
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    public void Dispose() => _httpClient.Dispose();

    // Called after a processing run, does nothing and creates nothing when not configured
    public static void NotifyModified(IReadOnlyCollection<string> files)
    {
        NotifyOptions options = Program.Config.NotifyOptions;
        if (!options.IsEnabled || files.Count == 0)
        {
            return;
        }

        using ModifiedFileNotifier notifier = new(options);
        notifier.Notify(files);
    }

    public void Notify(IEnumerable<string> files)
    {
        List<string> fileList = [.. files.Distinct(StringComparer.Ordinal)];
        if (!options.IsEnabled || fileList.Count == 0)
        {
            return;
        }
        NotifyAsync(fileList).GetAwaiter().GetResult();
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A notification must never fail the run, every failure is logged as a warning."
    )]
    private static async Task RunServiceAsync(string service, string secret, Func<Task> notify)
    {
        // Never fail the run, and never log the key or token
        try
        {
            await notify();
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
        foreach (JsonNode? node in JsonNode.Parse(listJson)?.AsArray() ?? [])
        {
            if ((string?)node?["path"] is { Length: > 0 } path && (int?)node["id"] is { } id)
            {
                items.Add((Segments(path), id));
            }
        }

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
            if (FindLongestPrefix(items, Segments(mapped)) is { } owner)
            {
                _ = ids.Add(owner.Id);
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
        foreach (int id in ids)
        {
            string body = new JsonObject { ["name"] = commandName, [idName] = id }.ToJsonString();
            if (
                await SendAsync(
                    service,
                    HttpMethod.Post,
                    $"{BaseUrl(serviceOptions)}/api/v3/command",
                    "X-Api-Key",
                    serviceOptions.ApiKey,
                    body
                ) != null
            )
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
        foreach (
            JsonNode? section in JsonNode
                .Parse(listJson)
                ?["MediaContainer"]?["Directory"]?.AsArray()
                ?? []
        )
        {
            if ((string?)section?["key"] is not { Length: > 0 } key)
            {
                continue;
            }
            foreach (JsonNode? location in section["Location"]?.AsArray() ?? [])
            {
                if ((string?)location?["path"] is { Length: > 0 } path)
                {
                    sections.Add((Segments(path), key));
                }
            }
        }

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
            if (FindLongestPrefix(sections, Segments(folder)) is { } section)
            {
                _ = scans.Add((section.Id, folder));
            }
            else
            {
                Log.Information("Plex has no library section for : {FileName}", file);
            }
        }

        foreach ((string key, string folder) in scans)
        {
            if (
                await SendAsync(
                    "Plex",
                    HttpMethod.Get,
                    $"{baseUrl}/library/sections/{Uri.EscapeDataString(key)}/refresh?path={Uri.EscapeDataString(folder)}",
                    "X-Plex-Token",
                    options.Plex.Token,
                    null
                ) != null
            )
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
        using HttpRequestMessage request = new(method, url);
        request.Headers.Add(secretHeader, secret);
        request.Headers.Add("Accept", "application/json");
        if (jsonBody != null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await _httpClient.SendAsync(request);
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
        return await response.Content.ReadAsStringAsync();
    }

    private static string BaseUrl(NotifyServiceOptions serviceOptions) =>
        serviceOptions.Url.Trim().TrimEnd('/');

    internal static string[] Segments(string path) =>
        path.Split(s_separators, StringSplitOptions.RemoveEmptyEntries);

    // Is prefix a path prefix of path, on segment boundaries
    internal static bool IsPathPrefix(string[] prefix, string[] path) =>
        prefix.Length <= path.Length
        && prefix.SequenceEqual(path.Take(prefix.Length), StringComparer.OrdinalIgnoreCase);

    // The item with the longest path that is a prefix of the file path
    internal static (string[] Path, T Id)? FindLongestPrefix<T>(
        IEnumerable<(string[] Path, T Id)> items,
        string[] path
    )
    {
        (string[] Path, T Id)? best = null;
        foreach ((string[] Path, T Id) item in items)
        {
            if (
                IsPathPrefix(item.Path, path)
                && (best == null || item.Path.Length > best.Value.Path.Length)
            )
            {
                best = item;
            }
        }
        return best;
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
