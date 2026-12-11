#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// YouTube Music's own lyrics tab (text only, no timing), the same two steps YouTube Music's page does
    /// (Better Lyrics reads them from the page: providers/yt.ts + requestSniffer). Logged out, no cookies.
    /// Tested from the user's PC 2026-12-10 14:38 (tools/ytm_lyrics_test.py): works for MV and song ids.
    /// 1. POST youtubei/v1/next → the tab whose browseEndpoint.browseId starts with "MPLY".
    /// 2. POST youtubei/v1/browse → musicDescriptionShelfRenderer: description (lyrics) + footer ("Source: …").
    /// </summary>
    internal static class YouTubeMusicLyricsClient
    {
        private const string Origin = "https://music.youtube.com";
        // WEB_REMIX version seen on music.youtube.com 2026-12-08; YouTube accepts older versions for a long time.
        private const string ClientVersion = "1.20261208.11.00";

        public static async Task<SourceLyrics?> GetAsync(string videoId, CancellationToken ct)
        {
            JsonNode? next = await GetNextAsync(videoId, ct).ConfigureAwait(false);
            string? browseId = FindLyricsBrowseId(next);
            if (browseId == null)
            {
                SubtitlesDebug.Log($"YouTube Music lyrics: {(next == null ? "no reply" : "this video has no Lyrics tab")}.");
                return null;
            }
            JsonNode? browse = await PostAsync("browse", new JsonObject { ["browseId"] = browseId }, ct).ConfigureAwait(false);
            SourceLyrics? result = ParseBrowse(browse);
            if (result == null) SubtitlesDebug.Log("YouTube Music lyrics: the Lyrics tab had no text.");
            return result;
        }

        // The "next" reply of the last video, shared by Better Lyrics (song info) and the lyrics tab lookup.
        private static readonly object NextLock = new();
        private static string _nextVideoId = string.Empty;
        private static Task<JsonNode?>? _nextTask;

        /// <summary>YouTube Music's "next" reply for this video (asked once per video, failures are not kept).</summary>
        public static Task<JsonNode?> GetNextAsync(string videoId, CancellationToken ct)
        {
            lock (NextLock)
            {
                if (_nextTask != null && _nextVideoId == videoId && !_nextTask.IsFaulted && !_nextTask.IsCanceled) return _nextTask;
                _nextVideoId = videoId;
                _nextTask = PostAsync("next", new JsonObject { ["videoId"] = videoId, ["isAudioOnly"] = true }, ct);
                return _nextTask;
            }
        }

        /// <summary>Song name, artist(s), album and length (s) YouTube Music shows for a video.</summary>
        internal sealed record SongInfo(string Song, string Artist, string Album, int DurationSeconds);

        /// <summary>
        /// From the "next" reply: the queue entry of this video (playlistPanelVideoRenderer). Artists = byline runs
        /// that link to an artist page, album = the run that links to an album page (as ytmusicapi reads them);
        /// no artist link (some MVs) → the first byline run. Tested 2026-12-10 15:31 (tools/betterlyrics_api_test.py).
        /// </summary>
        public static SongInfo? ParseSongInfo(JsonNode? next, string videoId)
        {
            foreach (JsonNode r in Find(next, "playlistPanelVideoRenderer"))
            {
                if (r["videoId"]?.GetValue<string>() != videoId) continue;
                string title = Runs(r["title"]);
                var artists = new List<string>();
                string album = string.Empty;
                JsonArray? byline = r["longBylineText"]?["runs"] as JsonArray;
                if (byline != null)
                {
                    foreach (JsonNode? run in byline)
                    {
                        string? page = run?["navigationEndpoint"]?["browseEndpoint"]?["browseEndpointContextSupportedConfigs"]
                            ?["browseEndpointContextMusicConfig"]?["pageType"]?.GetValue<string>();
                        string text = run?["text"]?.GetValue<string>() ?? string.Empty;
                        if (page == "MUSIC_PAGE_TYPE_ARTIST") artists.Add(text);
                        else if (page == "MUSIC_PAGE_TYPE_ALBUM") album = text;
                    }
                    if (artists.Count == 0 && byline.Count > 0) artists.Add(byline[0]?["text"]?.GetValue<string>() ?? string.Empty);
                }
                string length = Runs(r["lengthText"]);
                int seconds = 0;
                foreach (string part in length.Split(':', StringSplitOptions.RemoveEmptyEntries))
                    seconds = (seconds * 60) + (int.TryParse(part, out int v) ? v : 0);
                string artist = string.Join(", ", artists).Trim();
                if (title.Trim().Length == 0 || artist.Length == 0 || seconds <= 0) return null;
                return new SongInfo(title.Trim(), artist, album.Trim(), seconds);
            }
            return null;
        }

        private static async Task<JsonNode?> PostAsync(string endpoint, JsonObject body, CancellationToken ct)
        {
            body["context"] = new JsonObject
            {
                ["client"] = new JsonObject { ["clientName"] = "WEB_REMIX", ["clientVersion"] = ClientVersion, ["hl"] = "en" },
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Origin}/youtubei/v1/{endpoint}?prettyPrint=false")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("Origin", Origin);
            using HttpResponseMessage response = await LyricsSources.Http.SendAsync(request, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonNode.Parse(text);
        }

        /// <summary>From the "next" reply: browseId of the lyrics tab (starts with "MPLY"), or null (no lyrics tab).</summary>
        public static string? FindLyricsBrowseId(JsonNode? next)
        {
            JsonNode? tabs = Find(next, "watchNextTabbedResultsRenderer").FirstOrDefault()?["tabs"];
            if (tabs is not JsonArray arr) return null;
            foreach (JsonNode? tab in arr)
            {
                string? id = tab?["tabRenderer"]?["endpoint"]?["browseEndpoint"]?["browseId"]?.GetValue<string>();
                if (id != null && id.StartsWith("MPLY", StringComparison.Ordinal)) return id;
            }
            return null;
        }

        /// <summary>From the "browse" reply: the lyrics text + credit, or null when there are none.</summary>
        public static SourceLyrics? ParseBrowse(JsonNode? browse)
        {
            JsonNode? shelf = Find(browse, "musicDescriptionShelfRenderer").FirstOrDefault();
            if (shelf == null) return null;
            string text = Runs(shelf["description"]);
            string footer = Runs(shelf["footer"]).Trim();
            List<LyricLine> lines = LrcParser.ParsePlain(text);
            if (lines.Count == 0) return null;
            return new SourceLyrics(LyricsSourceKind.YouTubeMusic, lines, false)
            {
                Credits = footer.Length > 0 ? new[] { new CreditPart(footer) } : Array.Empty<CreditPart>(),
            };
        }

        private static string Runs(JsonNode? node)
        {
            if (node?["runs"] is not JsonArray runs) return string.Empty;
            var sb = new StringBuilder();
            foreach (JsonNode? r in runs)
            {
                if (r?["text"] is JsonValue v && v.TryGetValue(out string? s)) sb.Append(s);
            }
            return sb.ToString();
        }

        /// <summary>Every value stored under <paramref name="key"/> anywhere in the tree (depth first).</summary>
        private static IEnumerable<JsonNode> Find(JsonNode? node, string key)
        {
            if (node is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    if (kv.Key == key && kv.Value != null) yield return kv.Value;
                    foreach (JsonNode found in Find(kv.Value, key)) yield return found;
                }
            }
            else if (node is JsonArray arr)
            {
                foreach (JsonNode? item in arr)
                    foreach (JsonNode found in Find(item, key)) yield return found;
            }
        }
    }
}
