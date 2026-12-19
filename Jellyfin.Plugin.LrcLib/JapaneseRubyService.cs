using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Jellyfin.Plugin.HLrcLib.Models;
using Kawazu;

namespace Jellyfin.Plugin.HLrcLib;

/// <summary>
/// Annotates Japanese lyric lines with kana ruby readings using Kawazu/NMeCab.
/// </summary>
public sealed class JapaneseRubyService : IDisposable
{
    private readonly object _syncRoot = new();
    private readonly Lazy<KawazuConverter> _converter = new(CreateConverter);

    private static KawazuConverter CreateConverter()
    {
        var pluginDir = Path.GetDirectoryName(typeof(JapaneseRubyService).Assembly.Location);
        var dicDir = pluginDir is not null ? Path.Combine(pluginDir, "IpaDic") : null;
        if (dicDir is not null && Directory.Exists(dicDir))
        {
            EnsureDecompressedDictionary(dicDir);
            return new KawazuConverter(dicDir);
        }

        return new KawazuConverter();
    }

    private static void EnsureDecompressedDictionary(string dicDir)
    {
        var sysDic = Path.Combine(dicDir, "sys.dic");
        var sysDicGz = Path.Combine(dicDir, "sys.dic.gz");
        if (File.Exists(sysDic) || !File.Exists(sysDicGz))
        {
            return;
        }

        var tempPath = sysDic + ".tmp";
        using (var input = File.OpenRead(sysDicGz))
        using (var gzip = new GZipStream(input, CompressionMode.Decompress))
        using (var output = File.Create(tempPath))
        {
            gzip.CopyTo(output);
        }

        File.Move(tempPath, sysDic, overwrite: true);
    }

    /// <summary>
    /// Annotates a batch of lyric lines.
    /// </summary>
    /// <param name="lines">The input lyric lines.</param>
    /// <param name="mode">The target kana mode ("hiragana", "katakana", or "romaji").</param>
    /// <returns>The annotated spans for each line.</returns>
    public Task<IReadOnlyList<IReadOnlyList<RubySpanDto>>> AnnotateLinesAsync(
        IReadOnlyList<string> lines,
        string? mode)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var target = mode?.ToUpperInvariant() switch
        {
            "KATAKANA" => To.Katakana,
            "ROMAJI" => To.Romaji,
            _ => To.Hiragana
        };

        return Task.Run<IReadOnlyList<IReadOnlyList<RubySpanDto>>>(() =>
        {
            var results = new List<IReadOnlyList<RubySpanDto>>(lines.Count);
            foreach (var line in lines)
            {
                if (string.IsNullOrEmpty(line) || !ContainsKanji(line))
                {
                    results.Add(new[] { new RubySpanDto(line ?? string.Empty, null) });
                    continue;
                }

                results.Add(AnnotateSingleLine(line, target));
            }

            return results;
        });
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_converter.IsValueCreated)
        {
            _converter.Value.Dispose();
        }
    }

    private IReadOnlyList<RubySpanDto> AnnotateSingleLine(string line, To target)
    {
        List<Division> divisions;
        lock (_syncRoot)
        {
            divisions = _converter.Value.GetDivisions(line, target, Mode.Furigana).GetAwaiter().GetResult();
        }

        var spans = new List<RubySpanDto>();
        var position = 0;
        foreach (var division in divisions)
        {
            foreach (var element in division)
            {
                var surface = element.Element ?? string.Empty;
                if (surface.Length == 0)
                {
                    continue;
                }

                var start = line.IndexOf(surface, position, StringComparison.Ordinal);
                if (start > position)
                {
                    spans.Add(new RubySpanDto(line[position..start], null));
                }

                position = start + surface.Length;

                var reading = target switch
                {
                    To.Katakana => element.KataNotation,
                    To.Romaji => Kawazu.Utilities.ToRawRomaji(element.HiraNotation),
                    _ => element.HiraNotation
                };
                var ruby = ContainsKanji(surface) && !string.IsNullOrEmpty(reading) && !string.Equals(surface, reading, StringComparison.Ordinal)
                    ? reading
                    : null;
                spans.Add(new RubySpanDto(surface, ruby));
            }
        }

        if (position < line.Length)
        {
            spans.Add(new RubySpanDto(line[position..], null));
        }

        return spans.Count > 0 ? spans : new[] { new RubySpanDto(line, null) };
    }

    private static bool ContainsKanji(string text)
    {
        foreach (var ch in text)
        {
            if ((ch >= '\u4E00' && ch <= '\u9FFF') || (ch >= '\u3400' && ch <= '\u4DBF') || ch == '\u3005')
            {
                return true;
            }
        }

        return false;
    }
}
