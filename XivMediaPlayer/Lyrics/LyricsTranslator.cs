#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>Translation services the user can pick in Settings → Lyrics (stored as an int in the config).</summary>
    internal enum TranslationService
    {
        /// <summary>Unison first for YouTube Music songs, then Google.</summary>
        Automatic = 0,
        DeepL = 1,
        Microsoft = 2,
        GoogleOnly = 3,
    }

    /// <summary>The service and the user's own key/region (empty for Automatic and Google only).</summary>
    internal sealed record TranslationSettings(TranslationService Service, string ApiKey, string Region)
    {
        public static readonly TranslationSettings Automatic = new(TranslationService.Automatic, string.Empty, string.Empty);
        public static readonly TranslationSettings GoogleOnly = new(TranslationService.GoogleOnly, string.Empty, string.Empty);

        /// <summary>Changes whenever something that affects the result changes (used to re-translate).</summary>
        public string Fingerprint => $"{(int)Service}|{ApiKey.Trim()}|{Region.Trim()}";
    }

    /// <summary>
    /// What one translation request gave. <see cref="Lines"/> has the same length as the input; an entry is null when
    /// the line is empty, already in the target language, or not translated.
    /// </summary>
    /// <param name="UsedUnison">At least one of the translated lines came from Unison.</param>
    /// <param name="GoogleRefused">Google answered 429, or is left alone after one: lines may be missing.</param>
    /// <param name="Error">Why Google's part failed (the other lines are kept), or null.</param>
    internal sealed record TranslationResult(string?[] Lines, bool UsedUnison, bool GoogleRefused, Exception? Error);

    /// <summary>
    /// Line-by-line lyric translation.
    /// - Google (Automatic, the default, and Google only): Google Translate's free web endpoint (the same one Better Lyrics uses:
    ///   translate_a/single?client=gtx). Lines are joined with a separator so one request carries many
    ///   lines, like Better Lyrics does. Unofficial: it can be slowed down or changed by Google at any time.
    ///   After a 429 nothing is sent to it for 10 minutes or longer.
    /// - Unison (Automatic, YouTube Music songs only): asked first (POST /translate, no key, no video id);
    ///   Google gets the lines Unison did not answer.
    /// - DeepL: official API with the user's own key (POST /v2/translate; Free keys end in ":fx").
    /// - Microsoft Translator: official v3.0 API with the user's own key (+ region for regional keys).
    /// </summary>
    internal static class LyricsTranslator
    {
        // Same separator and split fallbacks as Better Lyrics (src/modules/lyrics/translation.ts).
        private const string Separator = "\n\n;\n\n";
        private const int MaxEncodedChunkLength = 6000;

        // Unison's limits for one request (its src/config.ts).
        private const string UnisonTranslateUrl = "https://unison.betterlyrics.org/translate";
        private const int UnisonMaxLines = 200;
        private const int UnisonMaxLineLength = 500;

        private static readonly TimeSpan MinGooglePause = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan MaxGooglePause = TimeSpan.FromHours(1);
        // Environment.TickCount64 until which Google is left alone (shared by all requests; Interlocked).
        private static long _googlePausedUntil;

        private static readonly HttpClient Http = new(SubtitlesDebug.CreateHandler()) { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly ConcurrentDictionary<string, CachedLine> Cache = new();

        /// <summary>A saved answer for one line; Text null = no translation needed or possible.</summary>
        private readonly record struct CachedLine(string? Text, bool FromUnison);

        /// <summary>How long Google is still left alone; zero when it can be asked.</summary>
        public static TimeSpan GooglePauseLeft =>
            TimeSpan.FromMilliseconds(Math.Max(0L, Interlocked.Read(ref _googlePausedUntil) - Environment.TickCount64));

        /// <summary>The Retry button: ask Google again now. A new 429 starts a new pause.</summary>
        public static void EndGooglePause() => Interlocked.Exchange(ref _googlePausedUntil, 0);

        /// <summary>
        /// Translates every line. DeepL and Microsoft errors are thrown; a Google failure is returned in the result,
        /// together with the lines that did get translated.
        /// </summary>
        /// <param name="useUnison">YouTube Music songs: ask Unison before Google.</param>
        public static async Task<TranslationResult> TranslateAsync(IReadOnlyList<string> lines, string targetLanguage,
            TranslationSettings settings, bool useUnison, CancellationToken ct)
        {
            string cachePrefix = CachePrefix(settings, targetLanguage);
            List<string> unique = Unknown(lines, cachePrefix);
            bool refused = false;
            Exception? error = null;

            if (unique.Count > 0)
            {
                switch (settings.Service)
                {
                    case TranslationService.DeepL:
                        await TranslateDeepLAsync(unique, targetLanguage, settings, cachePrefix, ct).ConfigureAwait(false);
                        break;
                    case TranslationService.Microsoft:
                        await TranslateMicrosoftAsync(unique, targetLanguage, settings, cachePrefix, ct).ConfigureAwait(false);
                        break;
                    default:
                        if (useUnison)
                        {
                            await TranslateUnisonAsync(lines, targetLanguage, cachePrefix, ct).ConfigureAwait(false);
                            unique = Unknown(lines, cachePrefix); // only what Unison did not answer
                        }
                        try
                        {
                            refused = !await TranslateGoogleAsync(unique, targetLanguage, cachePrefix, ct).ConfigureAwait(false);
                        }
                        // An HttpClient timeout is an OperationCanceledException too: only a real cancel stops.
                        catch (Exception ex) when (!ct.IsCancellationRequested)
                        {
                            error = ex;
                            refused = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests };
                        }
                        break;
                }
            }

            var result = new string?[lines.Count];
            bool usedUnison = false;
            for (int i = 0; i < lines.Count; i++)
            {
                string key = lines[i].Trim();
                if (key.Length == 0) continue;
                if (!Cache.TryGetValue(cachePrefix + key, out CachedLine saved)) continue;
                result[i] = saved.Text;
                usedUnison |= saved.FromUnison && saved.Text != null;
            }
            return new TranslationResult(result, usedUnison, refused, error);
        }

        private static List<string> Unknown(IReadOnlyList<string> lines, string cachePrefix) =>
            lines
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Where(l => !Cache.ContainsKey(cachePrefix + l))
                .ToList();

        // ---- Unison (POST /translate: {"lines":[...],"to":"en"}) ----

        /// <summary>
        /// Sends the whole song in order, repeats included (Unison finds saved songs by all their lines). Lines it
        /// answered are saved; after any failure they stay unknown and go to Google.
        /// </summary>
        private static async Task TranslateUnisonAsync(IReadOnlyList<string> lines, string targetLanguage,
            string cachePrefix, CancellationToken ct)
        {
            var song = lines.Select(l => l.Trim()).Where(l => l.Length > 0 && l.Length <= UnisonMaxLineLength).ToList();
            foreach (string[] part in song.Chunk(UnisonMaxLines))
            {
                ct.ThrowIfCancellationRequested();
                if (part.All(l => Cache.ContainsKey(cachePrefix + l))) continue;
                try
                {
                    string body = JsonSerializer.Serialize(new { lines = part, to = targetLanguage });
                    using var content = new StringContent(body, Encoding.UTF8, "application/json");
                    using HttpResponseMessage response = await LyricsSources.Http
                        .PostAsync(UnisonTranslateUrl, content, ct).ConfigureAwait(false);
                    if (response.StatusCode != HttpStatusCode.OK)
                    {
                        SubtitlesDebug.Log($"Translation: Unison answered {(int)response.StatusCode}.");
                        continue;
                    }
                    string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    List<string?> answers = ParseUnisonResponse(json);
                    if (answers.Count != part.Length)
                    {
                        SubtitlesDebug.Log($"Translation: Unison answered {answers.Count} lines for {part.Length}, not used.");
                        continue;
                    }
                    for (int i = 0; i < part.Length; i++)
                        Store(cachePrefix, part[i], answers[i], fromUnison: true);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    SubtitlesDebug.Error("Translation: Unison failed.", ex);
                }
            }
        }

        /// <summary>
        /// Reads {"lines":[{"translation":"...","needsTranslation":true}, ...]}; an entry is null when the line
        /// needs no translation.
        /// </summary>
        public static List<string?> ParseUnisonResponse(string json)
        {
            var list = new List<string?>();
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("lines", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            foreach (JsonElement line in arr.EnumerateArray())
            {
                bool needed = !(line.TryGetProperty("needsTranslation", out var n) && n.ValueKind == JsonValueKind.False);
                list.Add(needed && line.TryGetProperty("translation", out var t) && t.ValueKind == JsonValueKind.String
                    ? t.GetString()
                    : null);
            }
            return list;
        }

        // ---- Google ----

        /// <summary>False = Google is paused after a 429 (nothing more was sent). A 429 itself is thrown.</summary>
        private static async Task<bool> TranslateGoogleAsync(List<string> unique, string targetLanguage, string cachePrefix, CancellationToken ct)
        {
            foreach (List<string> chunk in Chunk(unique))
            {
                ct.ThrowIfCancellationRequested();
                if (GooglePauseLeft > TimeSpan.Zero) return false;
                string combined = string.Join(Separator, chunk);
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto"
                    + $"&tl={Uri.EscapeDataString(targetLanguage)}&dt=t&q={Uri.EscapeDataString(combined)}";

                using HttpResponseMessage response = await Http.GetAsync(url, ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.TooManyRequests) PauseGoogle(response.Headers.RetryAfter);
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                (string text, string detected) = ParseResponse(json);

                bool alreadyTarget = detected.Length > 0
                    && string.Equals(LanguageBase(detected), LanguageBase(targetLanguage), StringComparison.OrdinalIgnoreCase);
                List<string>? split = alreadyTarget ? null : SplitBatch(text, chunk.Count);

                for (int i = 0; i < chunk.Count; i++)
                    Store(cachePrefix, chunk[i], split?[i]);
            }
            return true;
        }

        /// <summary>10 minutes, or Google's Retry-After if that is longer, at most 1 hour.</summary>
        private static void PauseGoogle(RetryConditionHeaderValue? retryAfter)
        {
            TimeSpan pause = retryAfter?.Delta ?? (retryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.Zero;
            if (pause < MinGooglePause) pause = MinGooglePause;
            if (pause > MaxGooglePause) pause = MaxGooglePause;
            Interlocked.Exchange(ref _googlePausedUntil, Environment.TickCount64 + (long)pause.TotalMilliseconds);
        }

        // ---- DeepL (https://developers.deepl.com/docs/api-reference/translate) ----

        private static async Task TranslateDeepLAsync(List<string> unique, string targetLanguage, TranslationSettings settings,
            string cachePrefix, CancellationToken ct)
        {
            string key = settings.ApiKey.Trim();
            if (key.Length == 0) throw new InvalidOperationException("No DeepL API key (Settings → Subtitles).");

            // Free keys end with ":fx" and use the api-free host.
            string baseUrl = key.EndsWith(":fx", StringComparison.OrdinalIgnoreCase) ? "https://api-free.deepl.com" : "https://api.deepl.com";
            string target = DeepLTargetCode(targetLanguage);

            foreach (List<string> chunk in ChunkByCount(unique, 50, 60_000))
            {
                ct.ThrowIfCancellationRequested();
                string body = JsonSerializer.Serialize(new { text = chunk, target_lang = target });
                using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v2/translate")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                request.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + key);

                string json = await SendAsync(request, "DeepL", ct).ConfigureAwait(false);
                List<(string Text, string Detected)> parsed = ParseDeepLResponse(json);
                for (int i = 0; i < chunk.Count; i++)
                {
                    string? translated = i < parsed.Count && !SameLanguage(parsed[i].Detected, targetLanguage) ? parsed[i].Text : null;
                    Store(cachePrefix, chunk[i], translated);
                }
            }
        }

        /// <summary>Reads {"translations":[{"detected_source_language":"VI","text":"..."}, ...]}.</summary>
        public static List<(string Text, string Detected)> ParseDeepLResponse(string json)
        {
            var list = new List<(string, string)>();
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("translations", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            foreach (JsonElement t in arr.EnumerateArray())
            {
                string text = t.TryGetProperty("text", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
                string detected = t.TryGetProperty("detected_source_language", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? string.Empty : string.Empty;
                list.Add((text, detected));
            }
            return list;
        }

        /// <summary>DeepL wants upper-case codes and an English/Portuguese variant.</summary>
        public static string DeepLTargetCode(string code) => LanguageBase(code).ToLowerInvariant() switch
        {
            "en" => "EN-US",
            "pt" => "PT-BR",
            "zh" => code.Trim().Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ? "ZH-HANT" : "ZH-HANS",
            "no" => "NB",
            var other => other.ToUpperInvariant(),
        };

        /// <summary>Microsoft's codes differ for Chinese and Norwegian (zh-Hans / zh-Hant, nb).</summary>
        public static string MicrosoftTargetCode(string code)
        {
            string c = (code ?? string.Empty).Trim();
            if (c.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)) return "zh-Hans";
            if (c.Equals("zh-TW", StringComparison.OrdinalIgnoreCase)) return "zh-Hant";
            string b = LanguageBase(c).ToLowerInvariant();
            return b == "no" ? "nb" : b;
        }

        // ---- Microsoft Translator v3.0 (https://learn.microsoft.com/azure/ai-services/translator/) ----

        private static async Task TranslateMicrosoftAsync(List<string> unique, string targetLanguage, TranslationSettings settings,
            string cachePrefix, CancellationToken ct)
        {
            string key = settings.ApiKey.Trim();
            if (key.Length == 0) throw new InvalidOperationException("No Microsoft Translator key (Settings → Subtitles).");
            string region = settings.Region.Trim();
            string url = "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to="
                + Uri.EscapeDataString(MicrosoftTargetCode(targetLanguage));

            // Limits: 1,000 items and 50,000 characters per request.
            foreach (List<string> chunk in ChunkByCount(unique, 900, 40_000))
            {
                ct.ThrowIfCancellationRequested();
                string body = JsonSerializer.Serialize(chunk.Select(t => new { Text = t }));
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", key);
                if (region.Length > 0) request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Region", region);

                string json = await SendAsync(request, "Microsoft Translator", ct).ConfigureAwait(false);
                List<(string Text, string Detected)> parsed = ParseMicrosoftResponse(json);
                for (int i = 0; i < chunk.Count; i++)
                {
                    string? translated = i < parsed.Count && !SameLanguage(parsed[i].Detected, targetLanguage) ? parsed[i].Text : null;
                    Store(cachePrefix, chunk[i], translated);
                }
            }
        }

        /// <summary>Reads [{"detectedLanguage":{"language":"vi"},"translations":[{"text":"...","to":"en"}]}, ...].</summary>
        public static List<(string Text, string Detected)> ParseMicrosoftResponse(string json)
        {
            var list = new List<(string, string)>();
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                string detected = item.TryGetProperty("detectedLanguage", out var dl) && dl.ValueKind == JsonValueKind.Object
                    && dl.TryGetProperty("language", out var lang) && lang.ValueKind == JsonValueKind.String
                    ? lang.GetString() ?? string.Empty : string.Empty;
                string text = string.Empty;
                if (item.TryGetProperty("translations", out var tr) && tr.ValueKind == JsonValueKind.Array && tr.GetArrayLength() > 0
                    && tr[0].TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                {
                    text = tx.GetString() ?? string.Empty;
                }
                list.Add((text, detected));
            }
            return list;
        }

        // ---- shared ----

        private static async Task<string> SendAsync(HttpRequestMessage request, string serviceName, CancellationToken ct)
        {
            using HttpResponseMessage response = await Http.SendAsync(request, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{serviceName} answered {(int)response.StatusCode} {response.ReasonPhrase}");
            return body;
        }

        private static void Store(string cachePrefix, string original, string? translated, bool fromUnison = false)
        {
            translated = translated?.Trim();
            if (string.IsNullOrEmpty(translated) || string.Equals(translated, original, StringComparison.OrdinalIgnoreCase))
                translated = null;
            var line = new CachedLine(translated, fromUnison);
            // A saved translation is never replaced with "no translation".
            Cache.AddOrUpdate(cachePrefix + original, line,
                (_, old) => line.Text == null && old.Text != null ? old : line);
        }

        private static bool SameLanguage(string detected, string target) =>
            detected.Length > 0 && string.Equals(LanguageBase(detected), LanguageBase(target), StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<List<string>> ChunkByCount(List<string> items, int maxCount, int maxChars)
        {
            var chunk = new List<string>();
            int chars = 0;
            foreach (string item in items)
            {
                if (chunk.Count > 0 && (chunk.Count >= maxCount || chars + item.Length > maxChars))
                {
                    yield return chunk;
                    chunk = new List<string>();
                    chars = 0;
                }
                chunk.Add(item);
                chars += item.Length;
            }
            if (chunk.Count > 0) yield return chunk;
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

        /// <summary>Cache per service (+ key) and language, so switching service translates again.</summary>
        private static string CachePrefix(TranslationSettings settings, string lang) =>
            settings.Fingerprint + "\u0001" + lang + "\u0001";
    }
}
