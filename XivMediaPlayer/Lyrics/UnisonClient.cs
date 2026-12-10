#nullable enable
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// Unison, Better Lyrics' community lyrics database (unison.betterlyrics.org). Lookup by exact
    /// YouTube video id only (decided 2026-12-10 14:32). Same request as Better Lyrics' providers/unison.ts
    /// fetchDirect(): GET /lyrics?v=&lt;id&gt; with header x-key-id. Unofficial use: it can stop working.
    /// </summary>
    internal static class UnisonClient
    {
        private const string BaseUrl = "https://unison.betterlyrics.org/lyrics";

        /// <summary>Null when Unison has no lyrics for this video.</summary>
        public static async Task<SourceLyrics?> GetAsync(string videoId, string keyId, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "?v=" + Uri.EscapeDataString(videoId));
            request.Headers.TryAddWithoutValidation("x-key-id", keyId);
            using HttpResponseMessage response = await LyricsSources.Http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseResponse(body);
        }

        /// <summary>Parses {"data": {song, artist, lyrics, format: ttml|lrc|plain, syncType}}.</summary>
        public static SourceLyrics? ParseResponse(string json)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Object) return null;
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
            return new SourceLyrics(LyricsSourceKind.Unison, lines, timed) { Title = title };
        }

        /// <summary>
        /// Makes a new key id the way Better Lyrics does (core/keyIdentity.ts hashPublicKey): a P-256 key pair,
        /// key id = SHA-256 hex of the canonical JSON {"crv","kty","x","y"} of the public key.
        /// Lookups only send the key id, so only the id is kept (the private key is thrown away).
        /// </summary>
        public static string NewKeyId()
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            ECParameters p = ecdsa.ExportParameters(false);
            return KeyIdFromPublicKey(p.Q.X!, p.Q.Y!);
        }

        public static string KeyIdFromPublicKey(byte[] x, byte[] y)
        {
            string canonical = "{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"" + Base64Url(x) + "\",\"y\":\"" + Base64Url(y) + "\"}";
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static string GetString(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
    }
}
