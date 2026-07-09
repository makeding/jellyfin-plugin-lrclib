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
    private const string BaseUrl = "https://lrclib.net";
    private const string SyncedSuffix = "synced";
    private const string PlainSuffix = "plain";
    private const string SyncedFormat = "lrc";
    private const string PlainFormat = "txt";
    private const double InstrumentalDurationToleranceSeconds = 3;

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

            var response = await _httpClientFactory.CreateClient(NamedClient.Default)
                .GetFromJsonAsync<LrcLibSearchResponse>(requestUri.Uri, cancellationToken: cancellationToken)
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

        LrcLibSearchResponse? response;
        try
        {
            var httpClient = _httpClientFactory.CreateClient(NamedClient.Default);

            response = await httpClient
                .GetFromJsonAsync<LrcLibSearchResponse>(requestUri.Uri, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            response = null;
        }

        if (response is null)
        {
            return await GetInstrumentalFallbackMatch(request, cancellationToken).ConfigureAwait(false);
        }

        return GetRemoteLyrics(response);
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
                artist = request.ArtistNames[0];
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

        var httpClient = _httpClientFactory.CreateClient(NamedClient.Default);

        var response = await httpClient
            .GetFromJsonAsync<IReadOnlyList<LrcLibSearchResponse>>(requestUri.Uri, cancellationToken: cancellationToken)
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

        var sortedResults = results.OrderByDescending(x => x.Metadata.IsSynced);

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

    private static bool ContainsInstrumentalMarker(string? value)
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

    private static bool IsSameTrackName(string expected, string? actual)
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

    private List<RemoteLyricInfo> GetRemoteLyrics(LrcLibSearchResponse response)
    {
        var results = new List<RemoteLyricInfo>();

        if (!string.IsNullOrEmpty(response.SyncedLyrics))
        {
            var stream = new MemoryStream(Encoding.UTF8.GetBytes(response.SyncedLyrics));
            results.Add(new RemoteLyricInfo
            {
                Id = $"{response.Id}_{SyncedSuffix}",
                ProviderName = Name,
                Metadata = new LyricMetadata
                {
                    Album = response.AlbumName,
                    Artist = response.ArtistName,
                    Title = response.TrackName,
                    Length = TimeSpan.FromSeconds(response.Duration ?? 0).Ticks,
                    IsSynced = true
                },
                Lyrics = new LyricResponse
                {
                    Format = SyncedFormat,
                    Stream = stream
                }
            });
        }

        if (!string.IsNullOrEmpty(response.PlainLyrics))
        {
            var stream = new MemoryStream(Encoding.UTF8.GetBytes(response.PlainLyrics));
            results.Add(new RemoteLyricInfo
            {
                Id = $"{response.Id}_{PlainSuffix}",
                ProviderName = Name,
                Metadata = new LyricMetadata
                {
                    Album = response.AlbumName,
                    Artist = response.ArtistName,
                    Title = response.TrackName,
                    Length = TimeSpan.FromSeconds(response.Duration ?? 0).Ticks,
                    IsSynced = false
                },
                Lyrics = new LyricResponse
                {
                    Format = PlainFormat,
                    Stream = stream
                }
            });
        }

        return results;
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
