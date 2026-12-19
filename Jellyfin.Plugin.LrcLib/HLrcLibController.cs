using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Security.Claims;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.HLrcLib.Models;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HLrcLib;

/// <summary>
/// Exposes capability discovery, Japanese ruby annotation, and lyric-filtered audio endpoints.
/// </summary>
[ApiController]
[Route("HLrcLib")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class HLrcLibController : ControllerBase
{
    private readonly JapaneseRubyService _rubyService;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IDtoService _dtoService;

    /// <summary>
    /// Initializes a new instance of the <see cref="HLrcLibController"/> class.
    /// </summary>
    /// <param name="rubyService">The Japanese ruby annotation service.</param>
    /// <param name="libraryManager">The Jellyfin library manager.</param>
    /// <param name="userManager">The Jellyfin user manager.</param>
    /// <param name="dtoService">The Jellyfin DTO service.</param>
    public HLrcLibController(
        JapaneseRubyService rubyService,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IDtoService dtoService)
    {
        _rubyService = rubyService;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _dtoService = dtoService;
    }

    /// <summary>
    /// Returns plugin capability metadata for client discovery.
    /// </summary>
    /// <returns>The capability metadata.</returns>
    [HttpGet("Capabilities")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<HLrcLibCapabilitiesResponse> GetCapabilities()
    {
        var version = typeof(LrcLibPlugin).Assembly.GetName().Version?.ToString() ?? "5.0.0.0";
        return Ok(new HLrcLibCapabilitiesResponse(
            Plugin: "HLrcLib",
            Version: version,
            RubySupported: true,
            DefaultMode: "hiragana",
            LyricItemsSupported: true));
    }

    /// <summary>
    /// Returns audio items that have lyrics attached, optionally scoped to a library parent or search term.
    /// </summary>
    /// <param name="userId">Optional user identifier; defaults to the authenticated user claim.</param>
    /// <param name="parentId">Optional music library parent identifier.</param>
    /// <param name="favoritesOnly">Limit results to the user's favorite items.</param>
    /// <param name="searchTerm">Optional title search term.</param>
    /// <param name="sortBy">Optional sort key (SortName, DateCreated, PremiereDate, CommunityRating, Random).</param>
    /// <param name="sortOrder">Optional sort direction (Ascending or Descending).</param>
    /// <param name="startIndex">Zero-based offset into the filtered result set.</param>
    /// <param name="limit">Maximum number of items to return (1-500).</param>
    /// <returns>A Jellyfin query result of lyric-bearing audio items.</returns>
    [HttpGet("LyricItems")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<QueryResult<BaseItemDto>> GetLyricItems(
        [FromQuery] Guid? userId = null,
        [FromQuery] Guid? parentId = null,
        [FromQuery] bool favoritesOnly = false,
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortOrder = null,
        [FromQuery] int startIndex = 0,
        [FromQuery] int limit = 60)
    {
        var resolvedUserId = userId ?? GetAuthenticatedUserId();
        var user = resolvedUserId.HasValue ? _userManager.GetUserById(resolvedUserId.Value) : null;

        var query = new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Audio],
            Recursive = true,
            IsVirtualItem = false,
            ParentId = parentId ?? Guid.Empty,
            SearchTerm = string.IsNullOrWhiteSpace(searchTerm) ? null : searchTerm.Trim(),
            IsFavorite = favoritesOnly ? true : null,
        };

        var matched = _libraryManager
            .GetItemList(query)
            .OfType<Audio>()
            .Where(static audio => audio.HasLyrics == true)
            .ToList();

        var ordered = ApplySort(matched, sortBy, sortOrder);
        var safeStart = Math.Max(0, startIndex);
        var safeLimit = Math.Clamp(limit, 1, 500);
        var pageItems = ordered.Skip(safeStart).Take(safeLimit).Cast<BaseItem>().ToList();

        var dtoOptions = new DtoOptions(true)
        {
            Fields =
            [
                ItemFields.Overview,
                ItemFields.PrimaryImageAspectRatio,
                ItemFields.MediaSources,
                ItemFields.Path,
                ItemFields.ChildCount,
            ],
            EnableImages = true,
            EnableUserData = true,
        };

        var dtos = pageItems.Select(item => _dtoService.GetBaseItemDto(item, dtoOptions, user)).ToArray();
        return Ok(new QueryResult<BaseItemDto>(safeStart, ordered.Count, dtos));
    }

    /// <summary>
    /// Finds the matching vocal or instrumental version in an album.
    /// </summary>
    /// <param name="itemId">Current audio item.</param>
    /// <param name="albumId">Album containing both versions.</param>
    /// <param name="userId">Authenticated user identifier.</param>
    /// <returns>The matching audio item and current version type.</returns>
    [HttpGet("AudioVariant")]
    [Authorize]
    public IActionResult GetAudioVariant([FromQuery] Guid itemId, [FromQuery] Guid albumId, [FromQuery] Guid userId)
    {
        var user = _userManager.GetUserById(userId);
        var query = new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Audio],
            Recursive = true,
            IsVirtualItem = false,
            ParentId = albumId,
        };
        var tracks = _libraryManager.GetItemList(query).OfType<Audio>().ToList();
        var current = tracks.FirstOrDefault(item => item.Id == itemId);
        if (current is null)
        {
            return NotFound();
        }

        var instrumental = LrcLibProvider.ContainsInstrumentalMarker(current.Name);
        var candidates = tracks.Where(item =>
                item.Id != current.Id
                && LrcLibProvider.ContainsInstrumentalMarker(item.Name) != instrumental
                && LrcLibProvider.IsSameTrackName(current.Name, item.Name)
                && current.RunTimeTicks.HasValue
                && item.RunTimeTicks.HasValue
                && Math.Abs(item.RunTimeTicks.Value - current.RunTimeTicks.Value) <= TimeSpan.FromSeconds(LrcLibProvider.InstrumentalDurationToleranceSeconds).Ticks)
            .Take(2)
            .ToList();
        var options = new DtoOptions(true) { EnableImages = true, EnableUserData = true };
        var variant = candidates.Count == 1 ? _dtoService.GetBaseItemDto(candidates[0], options, user) : null;
        return Ok(new { instrumental, item = variant });
    }

    /// <summary>
    /// Annotates Japanese lyric lines with kana ruby spans.
    /// </summary>
    /// <param name="request">The lyric lines and optional kana mode.</param>
    /// <returns>The ruby-annotated spans per line.</returns>
    [HttpPost("Ruby")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<HLrcLibRubyResponse>> AnnotateRuby([FromBody] HLrcLibRubyRequest request)
    {
        if (request is null || request.Lines is null)
        {
            return BadRequest();
        }

        if (request.Lines.Count > 500)
        {
            return BadRequest("Too many lyric lines in a single request.");
        }

        var annotated = await _rubyService.AnnotateLinesAsync(request.Lines, request.Mode).ConfigureAwait(false);
        return Ok(new HLrcLibRubyResponse(annotated));
    }

    private static IReadOnlyList<Audio> ApplySort(
        List<Audio> items,
        string? sortBy,
        string? sortOrder)
    {
        var descending = string.Equals(sortOrder, "Descending", StringComparison.OrdinalIgnoreCase);
        var key = sortBy?.Trim() ?? "SortName";

        if (string.Equals(key, "Random", StringComparison.OrdinalIgnoreCase))
        {
            return items.OrderBy(static _ => Guid.NewGuid()).ToList();
        }

        return key.ToUpperInvariant() switch
        {
            "DATECREATED" => descending
                ? items.OrderByDescending(static a => a.DateCreated).ToList()
                : items.OrderBy(static a => a.DateCreated).ToList(),
            "PREMIEREDATE" => descending
                ? items.OrderByDescending(static a => a.PremiereDate ?? DateTime.MinValue).ToList()
                : items.OrderBy(static a => a.PremiereDate ?? DateTime.MinValue).ToList(),
            "COMMUNITYRATING" => descending
                ? items.OrderByDescending(static a => a.CommunityRating ?? 0f).ToList()
                : items.OrderBy(static a => a.CommunityRating ?? 0f).ToList(),
            _ => descending
                ? items.OrderByDescending(static a => a.SortName, StringComparer.OrdinalIgnoreCase).ToList()
                : items.OrderBy(static a => a.SortName, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    private Guid? GetAuthenticatedUserId()
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value
            ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var parsed) ? parsed : null;
    }
}
