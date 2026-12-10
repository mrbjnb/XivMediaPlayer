#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>One caption file yt-dlp lists for a language ("subtitles" / "automatic_captions" in --dump-json).</summary>
    internal sealed record CaptionFormat(string Ext, string Url, string Name);

    /// <summary>The caption track picked for the playing video.</summary>
    internal sealed record CaptionTrack(string Language, string Url);

    /// <summary>
    /// YouTube captions as lyrics, timed to the video itself. Port of Better Lyrics' providers/ytCaptions.ts:
    /// only a caption track someone uploaded (not auto-generated) in the song's own language is used.
    /// The track list comes from yt-dlp's normal metadata (not looked up in SABR mode, decided 2026-12-10 14:42).
    /// </summary>
    internal static class YouTubeCaptions
    {
        // Better Lyrics core/constants.ts MUSIC_NOTES.
        private static readonly string[] MusicNotes = { "♪", "\U0001D160", "\U0001D161", "\U0001D162", "\U0001D163", "\U0001D164" };

        /// <summary>
        /// Picks the uploaded track in the song's language, or null. Song language (as Better Lyrics):
        /// the only track's language when there is just one track, otherwise the language of the
        /// auto-generated track (yt-dlp names it "&lt;lang&gt;-orig").
        /// </summary>
        public static CaptionTrack? PickTrack(
            IReadOnlyDictionary<string, IReadOnlyList<CaptionFormat>>? manual,
            IReadOnlyDictionary<string, IReadOnlyList<CaptionFormat>>? automatic)
        {
            var manualLangs = (manual ?? new Dictionary<string, IReadOnlyList<CaptionFormat>>())
                .Where(kv => kv.Key != "live_chat" && kv.Value != null && kv.Value.Count > 0)
                .Select(kv => kv.Key)
                .ToList();
            string? asrLang = automatic?.Keys.FirstOrDefault(k => k.EndsWith("-orig", StringComparison.Ordinal));
            if (asrLang != null) asrLang = asrLang.Substring(0, asrLang.Length - "-orig".Length);

            string? songLang;
            int trackCount = manualLangs.Count + (asrLang != null ? 1 : 0);
            if (trackCount == 1) songLang = manualLangs.Count == 1 ? manualLangs[0] : asrLang;
            else songLang = asrLang;
            if (songLang == null || manualLangs.Count == 0) return null;

            string? match = manualLangs.FirstOrDefault(l => string.Equals(l, songLang, StringComparison.OrdinalIgnoreCase))
                            ?? manualLangs.FirstOrDefault(l => SameBaseLanguage(l, songLang));
            if (match == null) return null;

            IReadOnlyList<CaptionFormat> formats = manual![match];
            CaptionFormat? json3 = formats.FirstOrDefault(f => f.Ext == "json3" && f.Url.Length > 0);
            if (json3 != null) return new CaptionTrack(match, json3.Url);
            CaptionFormat? any = formats.FirstOrDefault(f => f.Url.Length > 0);
            return any == null ? null : new CaptionTrack(match, WithJson3(any.Url));
        }

        private static bool SameBaseLanguage(string a, string b)
        {
            static string Base(string s) => s.Split('-', '_')[0].ToLowerInvariant();
            return Base(a) == Base(b);
        }

        private static string WithJson3(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return url;
            var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !p.StartsWith("fmt=", StringComparison.Ordinal)).ToList();
            parts.Add("fmt=json3");
            return new UriBuilder(uri) { Query = string.Join("&", parts) }.Uri.ToString();
        }

        public static async Task<SourceLyrics?> GetAsync(CaptionTrack track, CancellationToken ct)
        {
            using HttpResponseMessage response = await LyricsSources.Http.GetAsync(track.Url, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            List<LyricLine> lines = ParseJson3(body);
            return lines.Any(l => l.Text.Length > 0) ? new SourceLyrics(LyricsSourceKind.YouTubeCaptions, lines, true) : null;
        }

        /// <summary>json3 events → lines (start tStartMs, text = joined segs, newlines → spaces, music notes trimmed).</summary>
        public static List<LyricLine> ParseJson3(string json)
        {
            var lines = new List<LyricLine>();
            var ends = new List<long>();
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("events", out JsonElement events) || events.ValueKind != JsonValueKind.Array) return lines;

            foreach (JsonElement ev in events.EnumerateArray())
            {
                if (!ev.TryGetProperty("segs", out JsonElement segs) || segs.ValueKind != JsonValueKind.Array) continue; // window/style events
                var sb = new StringBuilder();
                foreach (JsonElement seg in segs.EnumerateArray())
                    if (seg.TryGetProperty("utf8", out JsonElement u) && u.ValueKind == JsonValueKind.String) sb.Append(u.GetString());
                string words = sb.ToString().Replace("\n", " ");
                foreach (string note in MusicNotes)
                {
                    words = words.Trim();
                    if (words.StartsWith(note, StringComparison.Ordinal)) words = words.Substring(note.Length);
                    if (words.EndsWith(note, StringComparison.Ordinal)) words = words.Substring(0, words.Length - note.Length);
                }
                words = string.Join(" ", words.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                long start = GetLong(ev, "tStartMs");
                long duration = GetLong(ev, "dDurationMs");
                lines.Add(new LyricLine(start, words));
                ends.Add(duration > 0 ? start + duration : -1);
            }

            // Every line in capitals → sentence case (Better Lyrics does the same).
            if (lines.Count > 0 && lines.All(l => l.Text.ToUpper(CultureInfo.InvariantCulture) == l.Text))
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    string t = lines[i].Text;
                    string fixedText = t.Length == 0 ? t : t.Substring(0, 1).ToUpper(CultureInfo.InvariantCulture) + t.Substring(1).ToLower(CultureInfo.InvariantCulture);
                    lines[i] = new LyricLine(lines[i].StartMs, fixedText);
                }
            }

            var order = Enumerable.Range(0, lines.Count).OrderBy(i => lines[i].StartMs).ToList();
            return LyricsSources.AddGaps(order.Select(i => lines[i]).ToList(), order.Select(i => ends[i]).ToList());
        }

        private static long GetLong(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : 0;
    }
}
