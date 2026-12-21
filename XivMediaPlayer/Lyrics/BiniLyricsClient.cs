#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// BiniLyrics (lrc.red), one of Better Lyrics' lyric sources. Public address (answers 307 to https://lrc.red/api/v1,
    /// which the shared HttpClient follows): GET https://lyrics-api.binimum.org/?track=&amp;artist=&amp;album=
    /// → {"results":[{track_name, artist_name, album_name, duration, isrc, timing_type, lyricsUrl}], …}; lyricsUrl is a
    /// TTML document. No match = status 200 with an empty list. The song comes from YouTube Music's reply for the video,
    /// as for Better Lyrics. Usage terms of lrc.red: not found (UNVERIFIED).
    /// </summary>
    internal static class BiniLyricsClient
    {
        private const string BaseUrl = "https://lyrics-api.binimum.org/";
        private const string LyricsUrlStart = "https://lrc.red/";
        public const string Site = "https://lrc.red";
        public const string Credit = "Lyrics from BiniLyrics (lrc.red)";
        /// <summary>A hit may be this much longer or shorter than the video (the song is often shorter than its music video).</summary>
        private const double MaxLengthDifferenceSeconds = 10;

        internal sealed record Hit(string Track, string Artist, double DurationSeconds, string TimingType, string LyricsUrl);

        /// <summary>Null when BiniLyrics has no suitable lyrics for this video's song.</summary>
        public static async Task<SourceLyrics?> GetAsync(string videoId, CancellationToken ct)
        {
            string name = LyricsSources.Name(LyricsSourceKind.BiniLyrics);
            var next = await YouTubeMusicLyricsClient.GetNextAsync(videoId, ct).ConfigureAwait(false);
            YouTubeMusicLyricsClient.SongInfo? info = YouTubeMusicLyricsClient.ParseSongInfo(next, videoId);
            if (info == null)
            {
                SubtitlesDebug.Log($"{name}: YouTube Music {(next == null ? "gave no reply" : "gave no song name / artist / length")} for this video, not asked.");
                return null;
            }
            SubtitlesDebug.Log($"{name}: asking for song \"{info.Song}\", artist \"{info.Artist}\", album \"{info.Album}\", {info.DurationSeconds} s.");

            string url = $"{BaseUrl}?track={Uri.EscapeDataString(info.Song)}&artist={Uri.EscapeDataString(info.Artist)}"
                         + (info.Album.Length > 0 ? $"&album={Uri.EscapeDataString(info.Album)}" : string.Empty);
            using HttpResponseMessage response = await LyricsSources.Http.GetAsync(url, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                SubtitlesDebug.Log($"{name}: 404 = no lyrics for this song.");
                return null;
            }
            if ((int)response.StatusCode == 429) throw new HttpRequestException($"{name}: too many requests, try again in a minute.");
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            Hit? pick = Pick(body, info.Song, info.Artist, info.DurationSeconds, out int total);
            if (pick == null)
            {
                SubtitlesDebug.Log($"{name}: {total} result(s), none fits (needs timing, the artist, a similar name and a length within {MaxLengthDifferenceSeconds:0} s).");
                return null;
            }
            SubtitlesDebug.Log($"{name}: {total} result(s), picked \"{pick.Track}\" by \"{pick.Artist}\", {pick.DurationSeconds:0.#} s, timing {pick.TimingType}.");
            if (!pick.LyricsUrl.StartsWith(LyricsUrlStart, StringComparison.Ordinal))
            {
                SubtitlesDebug.Log($"{name}: the lyrics address is not on lrc.red, skipped.");
                return null;
            }

            using HttpResponseMessage lyricsResponse = await LyricsSources.Http.GetAsync(pick.LyricsUrl, ct).ConfigureAwait(false);
            if (lyricsResponse.StatusCode == HttpStatusCode.NotFound)
            {
                SubtitlesDebug.Log($"{name}: the lyrics file is gone (404).");
                return null;
            }
            if ((int)lyricsResponse.StatusCode == 429) throw new HttpRequestException($"{name}: too many requests, try again in a minute.");
            lyricsResponse.EnsureSuccessStatusCode();
            string ttml = await lyricsResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var lines = TtmlParser.Parse(ttml);
            if (lines.Count == 0)
            {
                SubtitlesDebug.Log($"{name}: the lyrics file has no timed lines.");
                return null;
            }
            return new SourceLyrics(LyricsSourceKind.BiniLyrics, lines, true)
            {
                Title = $"{info.Artist} – {info.Song}",
                Credits = new[] { new CreditPart(Credit, Site) },
            };
        }

        /// <summary>
        /// The best hit: it has timing and a lyrics address, one of our artists is in its artist name, its length is at most
        /// 10 s from the video's, and its name equals ours or contains / is contained in it. An equal name comes before a
        /// contained one (remixes), then the closest length. Null = none fits.
        /// </summary>
        public static Hit? Pick(string json, string song, string artists, int videoSeconds, out int total)
        {
            total = 0;
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out JsonElement results) || results.ValueKind != JsonValueKind.Array) return null;

            string wantSong = LyricsMatcher.Normalize(song);
            var wantArtists = artists.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(LyricsMatcher.Normalize).Where(a => a.Length > 0).ToList();

            Hit? best = null;
            int bestTier = int.MaxValue;
            double bestDiff = double.MaxValue;
            foreach (JsonElement item in results.EnumerateArray())
            {
                total++;
                if (item.ValueKind != JsonValueKind.Object) continue;
                string timing = Str(item, "timing_type");
                string lyricsUrl = Str(item, "lyricsUrl");
                if (lyricsUrl.Length == 0 || timing.Length == 0 || timing.Equals("none", StringComparison.OrdinalIgnoreCase)) continue;
                if (!item.TryGetProperty("duration", out JsonElement d) || !d.TryGetDouble(out double duration)) continue;
                double diff = Math.Abs(duration - videoSeconds);
                if (diff > MaxLengthDifferenceSeconds) continue;

                string artist = Str(item, "artist_name");
                string haveArtist = LyricsMatcher.Normalize(artist);
                if (!wantArtists.Any(a => haveArtist.Contains(a, StringComparison.Ordinal))) continue;

                string track = Str(item, "track_name");
                string haveSong = LyricsMatcher.Normalize(track);
                int tier;
                if (haveSong.Length > 0 && haveSong == wantSong) tier = 0;
                else if (haveSong.Length > 0 && wantSong.Length > 0
                         && (haveSong.Contains(wantSong, StringComparison.Ordinal) || wantSong.Contains(haveSong, StringComparison.Ordinal))) tier = 1;
                else continue;

                if (tier < bestTier || (tier == bestTier && diff < bestDiff))
                {
                    best = new Hit(track, artist, duration, timing, lyricsUrl);
                    bestTier = tier;
                    bestDiff = diff;
                }
            }
            return best;
        }

        private static string Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
    }
}
