#nullable enable
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// Unison, Better Lyrics' community lyrics database, by exact YouTube video id only (decided 2026-12-10 14:32).
    /// Public API (docs.betterlyrics.org/unison, read 2026-12-10): GET https://unison.betterlyrics.org/lyrics?v=&lt;id&gt;,
    /// reads need no key, 600 requests/min per IP. Apps showing Unison lyrics must credit Unison and the submitter
    /// with links (deadline 7 Feb 2027) → <see cref="SourceLyrics.Credits"/>.
    /// </summary>
    internal static class UnisonClient
    {
        private const string Site = "https://unison.betterlyrics.org";

        /// <summary>Null when Unison has no lyrics for this video.</summary>
        public static async Task<SourceLyrics?> GetAsync(string videoId, CancellationToken ct)
        {
            using HttpResponseMessage response = await LyricsSources.Http
                .GetAsync(Site + "/lyrics?v=" + Uri.EscapeDataString(videoId), ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseResponse(body, videoId);
        }

        /// <summary>Parses {"success": true, "data": {song, artist, lyrics, format: ttml|lrc|plain, syncType, submitter}}.</summary>
        public static SourceLyrics? ParseResponse(string json, string videoId)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("success", out JsonElement ok) && ok.ValueKind == JsonValueKind.False) return null;
            if (!root.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Object) return null;
            string lyrics = GetString(data, "lyrics");
            string format = GetString(data, "format");
            if (lyrics.Length == 0 || format.Length == 0) return null;

            string song = GetString(data, "song");
            string artist = GetString(data, "artist");
            string title = song.Length == 0 ? string.Empty : artist.Length == 0 ? song : $"{artist} – {song}";

            IReadOnlyList<LyricLine> lines;
            bool timed;
            switch (format)
            {
                case "ttml":
                    lines = TtmlParser.Parse(lyrics);
                    timed = true;
                    break;
                case "lrc":
                    lines = LrcParser.Parse(lyrics);
                    timed = true;
                    break;
                case "plain":
                    lines = LrcParser.ParsePlain(lyrics);
                    timed = false;
                    break;
                default:
                    return null;
            }
            if (lines.Count == 0) return null;

            // Credit required by Unison's docs: "Lyrics from Unison" → the song's page, submitter name → their page.
            var credits = new List<CreditPart> { new("Lyrics from Unison", Site + "/song/" + Uri.EscapeDataString(videoId)) };
            if (data.TryGetProperty("submitter", out JsonElement sub) && sub.ValueKind == JsonValueKind.Object)
            {
                string name = GetString(sub, "displayName");
                string keyId = GetString(sub, "keyId");
                if (name.Length > 0)
                    credits.Add(new CreditPart(name, keyId.Length > 0 ? Site + "/curator/" + Uri.EscapeDataString(keyId) : null));
            }

            return new SourceLyrics(LyricsSourceKind.Unison, lines, timed) { Title = title, Credits = credits };
        }

        private static string GetString(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
    }
}
