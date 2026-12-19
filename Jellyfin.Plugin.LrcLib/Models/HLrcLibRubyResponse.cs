using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.HLrcLib.Models;

/// <summary>
/// Response payload containing ruby-annotated spans per lyric line.
/// </summary>
/// <param name="Lines">The ruby-annotated spans per line.</param>
public sealed record HLrcLibRubyResponse(
    [property: JsonPropertyName("lines")] IReadOnlyList<IReadOnlyList<RubySpanDto>> Lines);
