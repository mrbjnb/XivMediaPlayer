#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// Minimal client for LRCLib's search endpoint (https://lrclib.net/docs).
    /// LRCLib asks clients to name themselves in the User-Agent (app, version, homepage).
    /// </summary>
    internal static class LrcLibClient
    {
        private const string BaseUrl = "https://lrclib.net/api/search";

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient(SubtitlesDebug.CreateHandler()) { Timeout = TimeSpan.FromSeconds(15) };
            string version = typeof(LrcLibClient).Assembly.GetName().Version?.ToString() ?? "0";
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                $"XivMediaPlayer-NhaUwU/{version} (https://github.com/mrbjnb/XivMediaPlayer)");
            return client;
        }

        /// <summary>Free-text search (title, artist or album). Up to 20 results.</summary>
        public static Task<List<LrcLibRecord>> SearchAsync(string query, CancellationToken ct) =>
            GetAsync($"{BaseUrl}?q={Uri.EscapeDataString(query)}", ct);

        /// <summary>Structured search: words in the track name (+ optional artist).</summary>
        public static Task<List<LrcLibRecord>> SearchAsync(string trackName, string? artistName, CancellationToken ct)
        {
            string url = $"{BaseUrl}?track_name={Uri.EscapeDataString(trackName)}";
            if (!string.IsNullOrWhiteSpace(artistName)) url += $"&artist_name={Uri.EscapeDataString(artistName)}";
            return GetAsync(url, ct);
        }

        private static async Task<List<LrcLibRecord>> GetAsync(string url, CancellationToken ct)
        {
            using HttpResponseMessage response = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if ((int)response.StatusCode == 429)
                throw new HttpRequestException("LRCLib: too many requests, try again in a minute.");
            response.EnsureSuccessStatusCode();

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (mediaType == null || !mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
                throw new HttpRequestException("LRCLib: unexpected answer (not JSON).");
            return ParseSearchResponse(body);
        }

        /// <summary>Parses the JSON array that /api/search returns.</summary>
        public static List<LrcLibRecord> ParseSearchResponse(string json)
        {
            var list = new List<LrcLibRecord>();
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            foreach (JsonElement e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                list.Add(new LrcLibRecord
                {
                    Id = GetLong(e, "id"),
                    TrackName = GetString(e, "trackName") ?? string.Empty,
                    ArtistName = GetString(e, "artistName") ?? string.Empty,
                    AlbumName = GetString(e, "albumName") ?? string.Empty,
                    Duration = GetDouble(e, "duration"),
                    Instrumental = e.TryGetProperty("instrumental", out var ins) && ins.ValueKind == JsonValueKind.True,
                    SyncedLyrics = GetString(e, "syncedLyrics"),
                    PlainLyrics = GetString(e, "plainLyrics"),
                });
            }
            return list;
        }

        private static string? GetString(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static double GetDouble(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        private static long GetLong(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : 0;
    }
}
