using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.HLrcLib.Models;

/// <summary>
/// Request payload for annotating Japanese lyric lines with kana ruby.
/// </summary>
/// <param name="Lines">The lyric lines to annotate.</param>
/// <param name="Mode">Optional kana mode ("hiragana" or "katakana").</param>
public sealed record HLrcLibRubyRequest(
    [property: JsonPropertyName("lines")] IReadOnlyList<string> Lines,
    [property: JsonPropertyName("mode")] string? Mode = null);
