using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.HLrcLib.Models;

/// <summary>
/// A single ruby-annotated span within a lyric line.
/// </summary>
/// <param name="Text">The surface text.</param>
/// <param name="Ruby">The optional kana reading for kanji text.</param>
public sealed record RubySpanDto(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("ruby")] string? Ruby);
