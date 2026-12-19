using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.HLrcLib.Models;

/// <summary>
/// Capabilities reported by the HLrcLib plugin.
/// </summary>
/// <param name="Plugin">The plugin identifier.</param>
/// <param name="Version">The plugin version.</param>
/// <param name="RubySupported">Whether Japanese ruby annotation is supported.</param>
/// <param name="DefaultMode">The default kana mode.</param>
/// <param name="LyricItemsSupported">Whether lyric-filtered item listing is supported.</param>
public sealed record HLrcLibCapabilitiesResponse(
    [property: JsonPropertyName("plugin")] string Plugin,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("rubySupported")] bool RubySupported,
    [property: JsonPropertyName("defaultMode")] string DefaultMode,
    [property: JsonPropertyName("lyricItemsSupported")] bool LyricItemsSupported = true);
