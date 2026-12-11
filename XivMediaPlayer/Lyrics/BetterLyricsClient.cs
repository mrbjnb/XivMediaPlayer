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
        // QQ Music provider (docs.betterlyrics.org/docs/providers, read 2026-12-11): same s/a/al/d query,
        // reply {"lyrics": "<QrcInfos …>", "provider": "qq"}, word-timed QRC. Tested 2026-12-10 15:31: found the
        // same 3 songs as /getLyrics; an uncached live video → 401. The extension's "Portato" is QQ Music too, but
        // goes through Better Lyrics' own server; not proven to be the same lyrics.
        private const string QqUrl = "https://api.betterlyrics.org/qq/getLyrics";
        public const string Site = "https://betterlyrics.org";

        /// <summary>Null when the API has no saved lyrics for this video's song.</summary>
        public static Task<SourceLyrics?> GetAsync(string videoId, CancellationToken ct) =>
            GetAsync(videoId, LyricsSourceKind.BetterLyrics, ct);

        /// <summary>QQ Music lyrics through Better Lyrics' /qq/getLyrics. Null when there are none.</summary>
        public static Task<SourceLyrics?> GetQqAsync(string videoId, CancellationToken ct) =>
            GetAsync(videoId, LyricsSourceKind.BetterLyricsQq, ct);

        private static async Task<SourceLyrics?> GetAsync(string videoId, LyricsSourceKind kind, CancellationToken ct)
        {
            string name = LyricsSources.Name(kind);
            var next = await YouTubeMusicLyricsClient.GetNextAsync(videoId, ct).ConfigureAwait(false);
            YouTubeMusicLyricsClient.SongInfo? info = YouTubeMusicLyricsClient.ParseSongInfo(next, videoId);
            if (info == null)
            {
                SubtitlesDebug.Log($"{name}: YouTube Music {(next == null ? "gave no reply" : "gave no song name / artist / length")} for this video, not asked.");
                return null;
            }
            SubtitlesDebug.Log($"{name}: asking for song \"{info.Song}\", artist \"{info.Artist}\", album \"{info.Album}\", {info.DurationSeconds} s.");

            string url = $"{(kind == LyricsSourceKind.BetterLyricsQq ? QqUrl : BaseUrl)}?s={Uri.EscapeDataString(info.Song)}&a={Uri.EscapeDataString(info.Artist)}"
                         + (info.Album.Length > 0 ? $"&al={Uri.EscapeDataString(info.Album)}" : string.Empty)
                         + $"&d={info.DurationSeconds}";
            using HttpResponseMessage response = await LyricsSources.Http.GetAsync(url, ct).ConfigureAwait(false);
            // 401 = not saved (no key), 404 = no lyrics: both mean "nothing here", not an error.
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound)
            {
                SubtitlesDebug.Log(response.StatusCode == HttpStatusCode.Unauthorized
                    ? $"{name}: 401 = this song isn't saved on their server yet."
                    : $"{name}: 404 = no lyrics (or the length is more than 2 s off).");
                return null;
            }
            if ((int)response.StatusCode == 429) throw new HttpRequestException($"{name}: too many requests, try again in a minute.");
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string title = $"{info.Artist} – {info.Song}";
            return kind == LyricsSourceKind.BetterLyricsQq ? ParseQqResponse(body, title, info.Song, info.Artist) : ParseResponse(body, title);
        }

        /// <summary>{"lyrics": "&lt;QrcInfos …&gt;", "provider": "qq"} → timed lines.</summary>
        public static SourceLyrics? ParseQqResponse(string json, string title, string? song, string? artist)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("lyrics", out JsonElement l) || l.ValueKind != JsonValueKind.String) return null;
            var lines = QrcParser.Parse(l.GetString(), song, artist);
            if (!lines.Exists(x => x.Text.Length > 0)) return null;
            return new SourceLyrics(LyricsSourceKind.BetterLyricsQq, lines, true)
            {
                Title = title,
                Credits = new[] { new CreditPart(QqCredit, Site) },
            };
        }

        /// <summary>Credit on the hover row for the QQ source (linked to the Better Lyrics site).</summary>
        public const string QqCredit = "Lyrics from Better Lyrics (QQ Music)";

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
