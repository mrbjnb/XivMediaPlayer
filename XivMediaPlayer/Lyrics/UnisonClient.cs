#nullable enable
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Numerics;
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
        /// <remarks>
        /// The key is made with plain math (<see cref="P256"/>), not ECDsa.Create(): on Windows that goes through
        /// CNG/NCrypt key storage, which Wine doesn't support (CryptographicException 0x80090029, 2026-12-10).
        /// </remarks>
        public static string NewKeyId()
        {
            byte[] secret = new byte[32];
            BigInteger d;
            do
            {
                RandomNumberGenerator.Fill(secret);
                d = new BigInteger(secret, isUnsigned: true, isBigEndian: true);
            }
            while (d.IsZero || d >= P256.N);
            (byte[] x, byte[] y) = P256.PublicKey(d);
            return KeyIdFromPublicKey(x, y);
        }

        public static string KeyIdFromPublicKey(byte[] x, byte[] y)
        {
            string canonical = "{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"" + Base64Url(x) + "\",\"y\":\"" + Base64Url(y) + "\"}";
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>
        /// NIST P-256 public key from a private number: Q = d·G (affine double-and-add with BigInteger).
        /// Only used once to make the key id, so speed and constant time don't matter here.
        /// </summary>
        internal static class P256
        {
            private static readonly BigInteger P = BigInteger.Parse("0FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF", System.Globalization.NumberStyles.HexNumber);
            public static readonly BigInteger N = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);
            private static readonly BigInteger A = P - 3;
            private static readonly BigInteger Gx = BigInteger.Parse("06B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296", System.Globalization.NumberStyles.HexNumber);
            private static readonly BigInteger Gy = BigInteger.Parse("04FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5", System.Globalization.NumberStyles.HexNumber);

            public static (byte[] X, byte[] Y) PublicKey(BigInteger d)
            {
                (BigInteger X, BigInteger Y)? result = null;
                (BigInteger X, BigInteger Y) addend = (Gx, Gy);
                while (d > 0)
                {
                    if (!d.IsEven) result = Add(result, addend);
                    addend = Add(addend, addend)!.Value;
                    d >>= 1;
                }
                var q = result!.Value;
                return (To32Bytes(q.X), To32Bytes(q.Y));
            }

            private static (BigInteger X, BigInteger Y)? Add((BigInteger X, BigInteger Y)? a, (BigInteger X, BigInteger Y)? b)
            {
                if (a == null) return b;
                if (b == null) return a;
                var (x1, y1) = a.Value;
                var (x2, y2) = b.Value;
                BigInteger lambda;
                if (x1 == x2)
                {
                    if (Mod(y1 + y2) == 0) return null; // P + (-P)
                    lambda = Mod(((3 * x1 * x1) + A) * Inverse(2 * y1));
                }
                else
                {
                    lambda = Mod((y2 - y1) * Inverse(x2 - x1));
                }
                BigInteger x3 = Mod((lambda * lambda) - x1 - x2);
                BigInteger y3 = Mod((lambda * (x1 - x3)) - y1);
                return (x3, y3);
            }

            private static BigInteger Mod(BigInteger v)
            {
                BigInteger r = v % P;
                return r.Sign < 0 ? r + P : r;
            }

            private static BigInteger Inverse(BigInteger v) => BigInteger.ModPow(Mod(v), P - 2, P);

            private static byte[] To32Bytes(BigInteger v)
            {
                byte[] raw = v.ToByteArray(isUnsigned: true, isBigEndian: true);
                if (raw.Length == 32) return raw;
                byte[] padded = new byte[32];
                Buffer.BlockCopy(raw, 0, padded, 32 - raw.Length, raw.Length);
                return padded;
            }
        }

        private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static string GetString(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
    }
}
