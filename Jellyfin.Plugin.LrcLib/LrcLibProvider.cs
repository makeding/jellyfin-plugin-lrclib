using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Jellyfin.Plugin.HLrcLib.Configuration;
using Jellyfin.Plugin.HLrcLib.Models;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Model.Lyrics;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HLrcLib;

/// <summary>
/// Lyric provider for LrcLib.
/// </summary>
public partial class LrcLibProvider : ILyricProvider
{
    private const string SyncedSuffix = "synced";
    private const string PlainSuffix = "plain";
    private const string SyncedFormat = "lrc";
    private const string PlainFormat = "txt";
    internal const double InstrumentalDurationToleranceSeconds = 3;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<LrcLibProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LrcLibProvider"/> class.
    /// </summary>
    /// <param name="httpClientFactory">Instance of the <see cref="IHttpClientFactory"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{LrcLibProvider}"/>.</param>
    public LrcLibProvider(IHttpClientFactory httpClientFactory, ILogger<LrcLibProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static bool PreferSyncedLyrics => LrcLibPlugin.Instance?.Configuration.PreferSyncedLyrics ?? true;

    private static string BaseUrl => LrcLibPlugin.Instance?.Configuration.BaseUrl ?? PluginConfiguration.DefaultBaseUrl;

    private static bool UseStrictSearch => LrcLibPlugin.Instance?.Configuration.UseStrictSearch ?? true;

    private static bool UseInstrumentalFallback => LrcLibPlugin.Instance?.Configuration.UseInstrumentalFallback ?? true;

    private static bool ExcludeArtistName => LrcLibPlugin.Instance?.Configuration.ExcludeArtistName ?? false;

    private static bool ExcludeAlbumName => LrcLibPlugin.Instance?.Configuration.ExcludeAlbumName ?? false;

    /// <inheritdoc />
    public string Name => LrcLibPlugin.Instance!.Name;

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteLyricInfo>> SearchAsync(
        LyricSearchRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            return UseStrictSearch
                ? await GetExactMatch(request, cancellationToken).ConfigureAwait(false)
                : await GetFuzzyMatch(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(
                ex,
                "Unable to get results for {Artist} - {Album} - {Song}",
                request.ArtistNames?[0],
                request.AlbumName,
                request.SongName);
            return Enumerable.Empty<RemoteLyricInfo>();
        }
    }

    /// <inheritdoc />
    public async Task<LyricResponse?> GetLyricsAsync(string id, CancellationToken cancellationToken)
    {
        var splitId = id.Split('_', 2);

        try
        {
            var requestUri = new UriBuilder(BaseUrl)
            {
                Path = $"/api/get/{splitId[0]}"
            };

            var response = await GetFromApiAsync<LrcLibSearchResponse>(requestUri.Uri, cancellationToken)
                .ConfigureAwait(false);
            if (response is null)
            {
                throw new ResourceNotFoundException("Unable to get results for id {Id}");
            }

            if (string.Equals(splitId[1], SyncedSuffix, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(response.SyncedLyrics))
            {
                var stream = new MemoryStream(Encoding.UTF8.GetBytes(response.SyncedLyrics));
                return new LyricResponse
                {
                    Format = SyncedFormat,
                    Stream = stream
                };
            }

            if (string.Equals(splitId[1], PlainSuffix, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(response.PlainLyrics))
            {
                var stream = new MemoryStream(Encoding.UTF8.GetBytes(response.PlainLyrics));
                return new LyricResponse
                {
                    Format = PlainFormat,
                    Stream = stream
                };
            }

            throw new ResourceNotFoundException("Unable to get results for id {Id}");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(
                ex,
                "Unable to get results for id {Id}",
                id);
            throw new ResourceNotFoundException("Unable to get results for id {Id}");
        }
    }

    private async Task<IEnumerable<RemoteLyricInfo>> GetExactMatch(
        LyricSearchRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.SongName))
        {
            _logger.LogInformation("Song name is required");
            return Enumerable.Empty<RemoteLyricInfo>();
        }

        string artist;
        if (request.ArtistNames is not null
            && request.ArtistNames.Count > 0)
        {
            artist = request.ArtistNames[0];
        }
        else if (request.AlbumArtistsNames is not null
            && request.AlbumArtistsNames.Count > 0)
        {
            artist = request.AlbumArtistsNames[0];
        }
        else
        {
            _logger.LogInformation("Artist name is required");
            return await GetInstrumentalFallbackMatch(request, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(request.AlbumName))
        {
            _logger.LogInformation("Album name is required");
            return await GetInstrumentalFallbackMatch(request, cancellationToken).ConfigureAwait(false);
        }

        if (request.Duration is null)
        {
            _logger.LogInformation("Duration is required");
            return Enumerable.Empty<RemoteLyricInfo>();
        }

        var queryStringBuilder = new StringBuilder()
            .Append("track_name=")
            .Append(HttpUtility.UrlEncode(request.SongName))
            .Append("&artist_name=")
            .Append(HttpUtility.UrlEncode(artist))
            .Append("&album_name=")
            .Append(HttpUtility.UrlEncode(request.AlbumName))
            .Append("&duration=")
            .Append(TimeSpan.FromTicks(request.Duration.Value).TotalSeconds.ToString(CultureInfo.InvariantCulture));
        var requestUri = new UriBuilder(BaseUrl)
        {
            Path = "/api/get",
            Query = queryStringBuilder.ToString()
        };

        var response = await GetFromApiAsync<LrcLibSearchResponse>(requestUri.Uri, cancellationToken)
            .ConfigureAwait(false);
        if (response is null)
        {
            return await GetInstrumentalFallbackMatch(request, cancellationToken).ConfigureAwait(false);
        }

        var results = GetRemoteLyrics(response);
        if (results.Count > 0)
        {
            return results;
        }

        return await GetInstrumentalFallbackMatch(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IEnumerable<RemoteLyricInfo>> GetFuzzyMatch(
        LyricSearchRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.SongName))
        {
            _logger.LogInformation("Song name is required");
            return Enumerable.Empty<RemoteLyricInfo>();
        }

        var queryStringBuilder = new StringBuilder()
            .Append("track_name=")
            .Append(HttpUtility.UrlEncode(request.SongName));

        if (!ExcludeArtistName)
        {
            string artist;
            if (request.ArtistNames is not null
                && request.ArtistNames.Count > 0)
            {
                artist = string.Join(", ", request.ArtistNames);
            }
            else if (request.AlbumArtistsNames is not null
                && request.AlbumArtistsNames.Count > 0)
            {
                artist = string.Join(", ", request.AlbumArtistsNames);
            }
            else
            {
                _logger.LogInformation("Artist name is required");
                return await GetInstrumentalFallbackMatch(request, cancellationToken).ConfigureAwait(false);
            }

            queryStringBuilder
                .Append("&artist_name=")
                .Append(HttpUtility.UrlEncode(artist));
        }

        if (!ExcludeAlbumName)
        {
            if (string.IsNullOrEmpty(request.AlbumName))
            {
                _logger.LogInformation("Album name is required");
                return await GetInstrumentalFallbackMatch(request, cancellationToken).ConfigureAwait(false);
            }

            queryStringBuilder
                .Append("&album_name=")
                .Append(HttpUtility.UrlEncode(request.AlbumName));
        }

        var requestUri = new UriBuilder(BaseUrl)
        {
            Path = "/api/search",
            Query = queryStringBuilder.ToString()
        };

        var response = await GetFromApiAsync<IReadOnlyList<LrcLibSearchResponse>>(requestUri.Uri, cancellationToken)
            .ConfigureAwait(false);
        if (response is null)
        {
            return Enumerable.Empty<RemoteLyricInfo>();
        }

        var results = new List<RemoteLyricInfo>();
        foreach (var item in response)
        {
            results.AddRange(GetRemoteLyrics(item));
        }

        if (results.Count == 0)
        {
            return await GetInstrumentalFallbackMatch(request, cancellationToken).ConfigureAwait(false);
        }

        // Order across records the same way GetRemoteLyrics orders within one.
        var sortedResults = PreferSyncedLyrics
            ? results.OrderByDescending(x => x.Metadata.IsSynced)
            : results.OrderBy(x => x.Metadata.IsSynced);

        return sortedResults;
    }

    private async Task<IEnumerable<RemoteLyricInfo>> GetInstrumentalFallbackMatch(
        LyricSearchRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInstrumentalFallbackTrackName(request, out var trackName)
            || !UseInstrumentalFallback
            || request.Duration is null)
        {
            return Enumerable.Empty<RemoteLyricInfo>();
        }

        var requestDuration = TimeSpan.FromTicks(request.Duration.Value).TotalSeconds;
        var artistName = GetPrimaryArtistName(request);
        var results = new List<RemoteLyricInfo>();

        if (!string.IsNullOrEmpty(artistName)
            && !IsGenericInstrumentalName(artistName))
        {
            var artistCandidates = await SearchLrcLib(trackName, artistName, cancellationToken).ConfigureAwait(false);
            results.AddRange(GetInstrumentalFallbackResults(artistCandidates, request, trackName, requestDuration));
        }

        if (results.Count == 0)
        {
            var candidates = await SearchLrcLib(trackName, null, cancellationToken).ConfigureAwait(false);
            results.AddRange(GetInstrumentalFallbackResults(candidates, request, trackName, requestDuration));
        }

        if (results.Count > 0)
        {
            _logger.LogDebug(
                "Found instrumental fallback lyrics for {Song} using {FallbackSong}",
                request.SongName,
                trackName);
        }

        return results;
    }

    private IEnumerable<RemoteLyricInfo> GetInstrumentalFallbackResults(
        IEnumerable<LrcLibSearchResponse> candidates,
        LyricSearchRequest request,
        string trackName,
        double requestDuration)
    {
        var artistName = GetPrimaryArtistName(request);

        return candidates
            .Where(x => HasLyrics(x))
            .Where(x => IsDurationMatch(x, requestDuration))
            .Where(x => IsSameTrackName(trackName, x.TrackName))
            .OrderBy(x => Math.Abs((x.Duration ?? 0) - requestDuration))
            .ThenByDescending(x => !string.IsNullOrEmpty(x.SyncedLyrics))
            .ThenByDescending(x => IsSameValue(artistName, x.ArtistName))
            .ThenByDescending(x => IsSameValue(request.AlbumName, x.AlbumName))
            .SelectMany(GetRemoteLyrics);
    }

    private async Task<IReadOnlyList<LrcLibSearchResponse>> SearchLrcLib(
        string trackName,
        string? artistName,
        CancellationToken cancellationToken)
    {
        var queryStringBuilder = new StringBuilder()
            .Append("track_name=")
            .Append(HttpUtility.UrlEncode(trackName));

        if (!string.IsNullOrEmpty(artistName))
        {
            queryStringBuilder
                .Append("&artist_name=")
                .Append(HttpUtility.UrlEncode(artistName));
        }

        var requestUri = new UriBuilder(BaseUrl)
        {
            Path = "/api/search",
            Query = queryStringBuilder.ToString()
        };

        var response = await _httpClientFactory.CreateClient(NamedClient.Default)
            .GetFromJsonAsync<IReadOnlyList<LrcLibSearchResponse>>(
                requestUri.Uri,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return response ?? Array.Empty<LrcLibSearchResponse>();
    }

    private static bool TryGetInstrumentalFallbackTrackName(
        LyricSearchRequest request,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? trackName)
    {
        trackName = null;
        if (string.IsNullOrWhiteSpace(request.SongName)
            || !IsInstrumentalVersion(request))
        {
            return false;
        }

        var cleanedTrackName = RemoveInstrumentalMarkers(request.SongName);
        if (string.IsNullOrWhiteSpace(cleanedTrackName))
        {
            return false;
        }

        trackName = cleanedTrackName;
        return true;
    }

    private static bool IsInstrumentalVersion(LyricSearchRequest request)
    {
        if (ContainsInstrumentalMarker(request.SongName)
            || ContainsInstrumentalMarker(request.AlbumName))
        {
            return true;
        }

        return request.ArtistNames?.Any(IsGenericInstrumentalName) == true;
    }

    internal static bool ContainsInstrumentalMarker(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return InstrumentalMarkerRegex().IsMatch(value);
    }

    private static string RemoveInstrumentalMarkers(string value)
    {
        var cleaned = InstrumentalBracketMarkerRegex().Replace(value, " ");
        cleaned = InstrumentalTrailingMarkerRegex().Replace(cleaned, " ");
        cleaned = DuplicateWhitespaceRegex().Replace(cleaned, " ");

        return cleaned.Trim(' ', '-', '‐', '‑', '–', '—', '~', '〜', '～');
    }

    private static bool IsDurationMatch(LrcLibSearchResponse response, double requestDuration)
    {
        if (response.Duration is null)
        {
            return false;
        }

        return Math.Abs(response.Duration.Value - requestDuration) <= InstrumentalDurationToleranceSeconds;
    }

    private static bool HasLyrics(LrcLibSearchResponse response)
    {
        return !string.IsNullOrEmpty(response.SyncedLyrics)
            || !string.IsNullOrEmpty(response.PlainLyrics);
    }

    internal static bool IsSameTrackName(string expected, string? actual)
    {
        return string.Equals(
            NormalizeForComparison(expected),
            NormalizeForComparison(actual),
            StringComparison.Ordinal);
    }

    private static bool IsSameValue(string? expected, string? actual)
    {
        if (string.IsNullOrWhiteSpace(expected)
            || string.IsNullOrWhiteSpace(actual))
        {
            return false;
        }

        return string.Equals(
            NormalizeForComparison(expected),
            NormalizeForComparison(actual),
            StringComparison.Ordinal);
    }

    private static bool IsGenericInstrumentalName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = NormalizeForComparison(value);
        return string.Equals(normalized, "INSTRUMENTAL", StringComparison.Ordinal)
            || string.Equals(normalized, "KARAOKE", StringComparison.Ordinal);
    }

    private static string? GetPrimaryArtistName(LyricSearchRequest request)
    {
        return request.ArtistNames is not null && request.ArtistNames.Count > 0
            ? request.ArtistNames[0]
            : null;
    }

    private static string NormalizeForComparison(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = RemoveInstrumentalMarkers(value)
            .Normalize(NormalizationForm.FormKC)
            .Replace('〜', '~')
            .Replace('～', '~')
            .Replace('’', '\'')
            .Replace('`', '\'')
            .ToUpperInvariant();

        return ComparisonSeparatorRegex().Replace(normalized, string.Empty);
    }

    private async Task<T?> GetFromApiAsync<T>(Uri requestUri, CancellationToken cancellationToken)
    {
        using var response = await LrcLibRateLimiter.SendAsync(
                _httpClientFactory,
                () => new HttpRequestMessage(HttpMethod.Get, requestUri),
                _logger,
                cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return default;
        }

        response.EnsureSuccessStatusCode();

        return await response.Content
            .ReadFromJsonAsync<T>(cancellationToken)
            .ConfigureAwait(false);
    }

    private List<RemoteLyricInfo> GetRemoteLyrics(LrcLibSearchResponse response)
    {
        var synced = GetRemoteLyric(response, response.SyncedLyrics, true);
        var plain = GetRemoteLyric(response, response.PlainLyrics, false);

        // The order matters beyond presentation: Jellyfin's scheduled lyric download saves the
        // first result, so the preferred format has to be listed first.
        var first = PreferSyncedLyrics ? synced : plain;
        var second = PreferSyncedLyrics ? plain : synced;

        var results = new List<RemoteLyricInfo>(2);
        if (first is not null)
        {
            results.Add(first);
        }

        if (second is not null)
        {
            results.Add(second);
        }

        return results;
    }

    private RemoteLyricInfo? GetRemoteLyric(LrcLibSearchResponse response, string? lyrics, bool isSynced)
    {
        if (string.IsNullOrEmpty(lyrics))
        {
            return null;
        }

        return new RemoteLyricInfo
        {
            Id = $"{response.Id}_{(isSynced ? SyncedSuffix : PlainSuffix)}",
            ProviderName = Name,
            Metadata = new LyricMetadata
            {
                Album = response.AlbumName,
                Artist = response.ArtistName,
                Title = response.TrackName,
                Length = TimeSpan.FromSeconds(response.Duration ?? 0).Ticks,
                IsSynced = isSynced
            },
            Lyrics = new LyricResponse
            {
                Format = isSynced ? SyncedFormat : PlainFormat,
                Stream = new MemoryStream(Encoding.UTF8.GetBytes(lyrics))
            }
        };
    }

    [GeneratedRegex(@"off[-\s]*vocal|instrumental|karaoke|original\s+karaoke|minus\s+one|no\s+vocal|without\s+vocal|カラオケ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentalMarkerRegex();

    [GeneratedRegex(@"\s*[\(\[\{（【<＜][^()\[\]{}（）【】<>＜＞]*(?:off[-\s]*vocal|instrumental|karaoke|original\s+karaoke|minus\s+one|no\s+vocal|without\s+vocal|カラオケ)[^()\[\]{}（）【】<>＜＞]*[\)\]\}）】>＞]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentalBracketMarkerRegex();

    [GeneratedRegex(@"(?:\s*[-‐‑–—~〜～]*\s*(?:off[-\s]*vocal(?:\s*(?:ver\.?|version))?|instrumental(?:\s*(?:ver\.?|version))?|karaoke(?:\s*(?:mix|ver\.?|version))?|original\s+karaoke|minus\s+one|no\s+vocal|without\s+vocal|カラオケ)\s*[-‐‑–—~〜～]*)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentalTrailingMarkerRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex DuplicateWhitespaceRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex ComparisonSeparatorRegex();
}
