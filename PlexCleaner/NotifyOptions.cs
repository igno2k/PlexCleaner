using System.Text.Json.Serialization;

namespace PlexCleaner;

// v5 : Added
// Map a path prefix as PlexCleaner sees it to the path prefix as the service sees it
public record PathMapping
{
    [JsonRequired]
    public string From { get; set; } = string.Empty;

    [JsonRequired]
    public string To { get; set; } = string.Empty;
}

// v5 : Added
public record NotifyServiceOptions
{
    // Base URL, the service is not called when empty
    public string Url { get; set; } = string.Empty;

    // Empty means the service sees the same paths as PlexCleaner
    public List<PathMapping> PathMappings { get; set; } = [];

    [JsonIgnore]
    public bool IsEnabled => !string.IsNullOrWhiteSpace(Url);

    protected bool VerifyService(string name, string secretName, string secret)
    {
        if (!IsEnabled)
        {
            return true;
        }
        if (
            !Uri.TryCreate(Url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        )
        {
            Log.Error("NotifyOptions:{Name}:Url must be an absolute http or https URL", name);
            return false;
        }
        if (string.IsNullOrEmpty(secret))
        {
            Log.Error("NotifyOptions:{Name}:{Secret} must be set with a Url", name, secretName);
            return false;
        }
        if (
            PathMappings.Any(item =>
                string.IsNullOrWhiteSpace(item.From) || string.IsNullOrWhiteSpace(item.To)
            )
        )
        {
            Log.Error("NotifyOptions:{Name}:PathMappings From and To values must be set", name);
            return false;
        }
        return true;
    }
}

// v5 : Added
public record ArrNotifyOptions : NotifyServiceOptions
{
    public string ApiKey { get; set; } = string.Empty;

    public bool VerifyValues(string name) => VerifyService(name, nameof(ApiKey), ApiKey);
}

// v5 : Added
public record PlexNotifyOptions : NotifyServiceOptions
{
    public string Token { get; set; } = string.Empty;

    public bool VerifyValues() => VerifyService("Plex", nameof(Token), Token);
}

// v5 : Added
// Optional, not required by older schema versions
public record NotifyOptions
{
    public ArrNotifyOptions Radarr { get; set; } = new();
    public ArrNotifyOptions Sonarr { get; set; } = new();
    public PlexNotifyOptions Plex { get; set; } = new();

    [JsonIgnore]
    public bool IsEnabled => Radarr.IsEnabled || Sonarr.IsEnabled || Plex.IsEnabled;

    public bool VerifyValues() =>
        Radarr.VerifyValues(nameof(Radarr))
        && Sonarr.VerifyValues(nameof(Sonarr))
        && Plex.VerifyValues();
}
