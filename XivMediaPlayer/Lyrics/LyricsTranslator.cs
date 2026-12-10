#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// Line-by-line lyric translation through Google Translate's free web endpoint
    /// (the same one Better Lyrics uses: translate_a/single?client=gtx).
    /// Lines are joined with a separator so one request carries many lines, like Better Lyrics does.
    /// This endpoint is unofficial: it can be slowed down or changed by Google at any time.
    /// </summary>
    internal static class LyricsTranslator
    {
        // Same separator and split fallbacks as Better Lyrics (src/modules/lyrics/translation.ts).
        private const string Separator = "\n\n;\n\n";
        private const int MaxEncodedChunkLength = 6000;

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly ConcurrentDictionary<string, string?> Cache = new();

        /// <summary>
        /// Translates every line. Result has the same length as <paramref name="lines"/>;
        /// an entry is null when the line is empty, already in the target language, or failed.
        /// </summary>
        public static async Task<string?[]> TranslateAsync(IReadOnlyList<string> lines, string targetLanguage, CancellationToken ct)
        {
            var result = new string?[lines.Count];
            var unique = lines
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Where(l => !Cache.ContainsKey(CacheKey(targetLanguage, l)))
                .ToList();

            foreach (List<string> chunk in Chunk(unique))
            {
                ct.ThrowIfCancellationRequested();
                string combined = string.Join(Separator, chunk);
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto"
                    + $"&tl={Uri.EscapeDataString(targetLanguage)}&dt=t&q={Uri.EscapeDataString(combined)}";

                string json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
                (string text, string detected) = ParseResponse(json);

                bool alreadyTarget = detected.Length > 0
                    && string.Equals(LanguageBase(detected), LanguageBase(targetLanguage), StringComparison.OrdinalIgnoreCase);
                List<string>? split = alreadyTarget ? null : SplitBatch(text, chunk.Count);

                for (int i = 0; i < chunk.Count; i++)
                {
                    string? translated = split?[i].Trim();
                    if (string.IsNullOrEmpty(translated)
                        || string.Equals(translated, chunk[i], StringComparison.OrdinalIgnoreCase))
                    {
                        translated = null;
                    }
                    Cache[CacheKey(targetLanguage, chunk[i])] = translated;
                }
            }

            for (int i = 0; i < lines.Count; i++)
            {
                string key = lines[i].Trim();
                if (key.Length == 0) continue;
                result[i] = Cache.TryGetValue(CacheKey(targetLanguage, key), out var t) ? t : null;
            }
            return result;
        }

        /// <summary>Reads the gtx answer: [[["translated","original",...],...],null,"vi",...].</summary>
        public static (string Text, string DetectedLanguage) ParseResponse(string json)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            var sb = new StringBuilder();
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement part in root[0].EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.Array && part.GetArrayLength() > 0 && part[0].ValueKind == JsonValueKind.String)
                        sb.Append(part[0].GetString());
                }
            }
            string detected = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String
                ? root[2].GetString() ?? string.Empty
                : string.Empty;
            return (sb.ToString(), detected);
        }

        /// <summary>
        /// Splits a batch answer back into lines. Google sometimes changes the separator's
        /// whitespace, so like Better Lyrics: try the separator, then ";", then single new lines.
        /// Returns null when the count can't be matched (that chunk gets no translation).
        /// </summary>
        public static List<string>? SplitBatch(string text, int expected)
        {
            if (expected == 1) return new List<string> { text };

            var bySeparator = text.Split(Separator).ToList();
            if (bySeparator.Count == expected) return bySeparator;

            var bySemicolon = text.Split(';').Where(s => s.Trim().Length > 0).ToList();
            if (bySemicolon.Count == expected) return bySemicolon;

            var byNewline = text.Split('\n').Select(s => s.TrimEnd('\r')).Where(s => s.Trim().Length > 0).ToList();
            if (byNewline.Count == expected) return byNewline;

            return null;
        }

        private static IEnumerable<List<string>> Chunk(List<string> items)
        {
            var chunk = new List<string>();
            int length = 0;
            int sepLength = Uri.EscapeDataString(Separator).Length;
            foreach (string item in items)
            {
                int add = Uri.EscapeDataString(item).Length + (chunk.Count > 0 ? sepLength : 0);
                if (chunk.Count > 0 && length + add > MaxEncodedChunkLength)
                {
                    yield return chunk;
                    chunk = new List<string>();
                    length = 0;
                    add = Uri.EscapeDataString(item).Length;
                }
                chunk.Add(item);
                length += add;
            }
            if (chunk.Count > 0) yield return chunk;
        }

        private static string LanguageBase(string code)
        {
            int dash = code.IndexOf('-');
            return dash > 0 ? code.Substring(0, dash) : code;
        }

        private static string CacheKey(string lang, string text) => lang + "\u0001" + text;
    }
}
