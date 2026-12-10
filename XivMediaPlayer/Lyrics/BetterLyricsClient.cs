#nullable enable
using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// The open Better Lyrics API (docs.betterlyrics.org, read 2026-12-10 15:25): GET https://api.betterlyrics.org/getLyrics
    /// with song (s), artist (a), album (al) and length in seconds (d) → {"ttml": "…"}. Without a key it only answers
    /// songs it already has saved (others: 401 "API key required"); keys aren't being issued. The cache key is
    /// "song artist album duration" (lowercased, trimmed) and the length must be within 2 s, so the names come from
    /// YouTube Music for the playing video. Tested 2026-12-10 15:31: song versions found (Nàng Thơ, Blinding Lights,
    /// Treo (2:00 AM)), MVs/live videos not. Lyrics are timed to the song audio.
    /// </summary>
    internal static class BetterLyricsClient
    {
        private const string BaseUrl = "https://api.betterlyrics.org/getLyrics";
        public const string Site = "https://betterlyrics.org";

        /// <summary>Null when the API has no saved lyrics for this video's song.</summary>
        public static async Task<SourceLyrics?> GetAsync(string videoId, CancellationToken ct)
        {
            var next = await YouTubeMusicLyricsClient.GetNextAsync(videoId, ct).ConfigureAwait(false);
            YouTubeMusicLyricsClient.SongInfo? info = YouTubeMusicLyricsClient.ParseSongInfo(next, videoId);
            if (info == null) return null;

            string url = $"{BaseUrl}?s={Uri.EscapeDataString(info.Song)}&a={Uri.EscapeDataString(info.Artist)}"
                         + (info.Album.Length > 0 ? $"&al={Uri.EscapeDataString(info.Album)}" : string.Empty)
                         + $"&d={info.DurationSeconds}";
            using HttpResponseMessage response = await LyricsSources.Http.GetAsync(url, ct).ConfigureAwait(false);
            // 401 = not saved (no key), 404 = no lyrics: both mean "nothing here", not an error.
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound) return null;
            if ((int)response.StatusCode == 429) throw new HttpRequestException("Better Lyrics: too many requests, try again in a minute.");
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseResponse(body, $"{info.Artist} – {info.Song}");
        }

        public static SourceLyrics? ParseResponse(string json, string title)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("ttml", out JsonElement t) || t.ValueKind != JsonValueKind.String) return null;
            var lines = TtmlParser.Parse(t.GetString());
            if (lines.Count == 0) return null;
            return new SourceLyrics(LyricsSourceKind.BetterLyrics, lines, true)
            {
                Title = title,
                Credits = new[] { new CreditPart("Lyrics from Better Lyrics", Site) },
            };
        }
    }
}
