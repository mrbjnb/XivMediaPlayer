#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>One LRCLib record (fields from https://lrclib.net/docs).</summary>
    internal sealed class LrcLibRecord
    {
        public long Id { get; set; }
        public string TrackName { get; set; } = string.Empty;
        public string ArtistName { get; set; } = string.Empty;
        public string AlbumName { get; set; } = string.Empty;
        public double Duration { get; set; }
        public bool Instrumental { get; set; }
        public string? SyncedLyrics { get; set; }
        /// <summary>Untimed lyrics (LRCLib "plainLyrics"); used only when no timed lyrics fit.</summary>
        public string? PlainLyrics { get; set; }
    }

    internal sealed class LyricsMatch
    {
        public LyricsMatch(LrcLibRecord record, double score, double durationDiffSeconds)
        {
            Record = record;
            Score = score;
            DurationDiffSeconds = durationDiffSeconds;
        }

        public LrcLibRecord Record { get; }
        public double Score { get; }
        /// <summary>Lyrics length minus video length, in seconds (NaN when the video length is unknown).</summary>
        public double DurationDiffSeconds { get; }
    }

    /// <summary>
    /// Turns a messy video title ("HOÀNG DŨNG - NÀNG THƠ | OFFICIAL MV") into search text
    /// and picks the LRCLib record that fits the video best.
    /// </summary>
    internal static class LyricsMatcher
    {
        private static readonly Regex Brackets = new(@"\([^)]*\)|\[[^\]]*\]|【[^】]*】|「[^」]*」|『[^』]*』|〔[^〕]*〕", RegexOptions.Compiled);
        private static readonly Regex Hashtags = new(@"#\S+", RegexOptions.Compiled);
        private static readonly Regex NoiseWords = new(
            @"\b(official\s+music\s+video|official\s+lyrics?\s+video|official\s+video|official\s+audio|official\s+mv|music\s+video|lyrics?\s+video|lyric|lyrics|official|m/v|mv|visuali[sz]er|audio|4k|hd|hq|vietsub|engsub)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex DashSplit = new(@"\s+[-–—~]\s+", RegexOptions.Compiled);
        private static readonly Regex Spaces = new(@"\s{2,}", RegexOptions.Compiled);
        private static readonly Regex UploaderNoise = new(
            @"(\s*-\s*topic$)|\b(official|vevo|channel|music|entertainment)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Removes bracketed parts, "| ..." tails, hashtags and words like "Official MV".</summary>
        public static string CleanTitle(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;

            // "ARTIST | SONG | OFFICIAL MV" → "ARTIST - SONG": keep the first two parts that
            // still have text after cleaning ("HOÀNG DŨNG - NÀNG THƠ | OFFICIAL MV" keeps one).
            var parts = title.Split(new[] { '|', '｜' })
                .Select(CleanPart)
                .Where(p => p.Length > 0)
                .Take(2)
                .ToList();
            return string.Join(" - ", parts);
        }

        private static string CleanPart(string t)
        {
            t = Brackets.Replace(t, " ");
            t = Hashtags.Replace(t, " ");
            t = NoiseWords.Replace(t, " ");
            t = t.Replace('"', ' ').Replace('“', ' ').Replace('”', ' ');
            t = Spaces.Replace(t, " ").Trim();
            return t.Trim(' ', '-', '–', '—', '~', ':', '/', ',');
        }

        /// <summary>"Artist - Song" → ("Artist", "Song"); null when there is no dash.</summary>
        public static (string Left, string Right)? SplitArtistTrack(string cleanedTitle)
        {
            string[] parts = DashSplit.Split(cleanedTitle, 2);
            if (parts.Length != 2) return null;
            string left = parts[0].Trim();
            string right = parts[1].Trim();
            if (left.Length == 0 || right.Length == 0) return null;
            return (left, right);
        }

        public static string CleanUploader(string? uploader)
        {
            if (string.IsNullOrWhiteSpace(uploader)) return string.Empty;
            return Spaces.Replace(UploaderNoise.Replace(uploader, " "), " ").Trim();
        }

        /// <summary>Lower case, no tone marks (đ → d), only letters and digits, single spaces.</summary>
        public static string Normalize(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string decomposed = text.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.NonSpacingMark) continue;
                sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
            }
            return Spaces.Replace(sb.ToString(), " ").Trim();
        }

        private static HashSet<string> Tokens(string? text) =>
            new(Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries));

        /// <summary>Share of <paramref name="needle"/>'s words that appear in <paramref name="haystack"/> (0..1).</summary>
        public static double TokenCoverage(string? needle, HashSet<string> haystack)
        {
            var words = Tokens(needle);
            if (words.Count == 0) return 0;
            int hit = words.Count(w => haystack.Contains(w));
            return (double)hit / words.Count;
        }

        /// <summary>
        /// Picks the best synced record (or, with <paramref name="plainOnly"/>, the best record that has
        /// only untimed lyrics), or null when nothing fits well enough.
        /// Rules: most of the song name must be in the video title, and the artist must be in the
        /// title or channel name unless the song name is long (3+ words). Length decides between versions.
        /// </summary>
        public static LyricsMatch? PickBest(IEnumerable<LrcLibRecord> records, string? videoTitle, string? uploader, double? videoDurationSeconds,
            bool plainOnly = false)
        {
            var titleWords = Tokens(videoTitle);
            var titleAndUploaderWords = Tokens((videoTitle ?? string.Empty) + " " + (uploader ?? string.Empty));

            LyricsMatch? best = null;
            foreach (var r in records)
            {
                if (r.Instrumental) continue;
                bool hasSynced = !string.IsNullOrWhiteSpace(r.SyncedLyrics);
                if (plainOnly ? hasSynced || string.IsNullOrWhiteSpace(r.PlainLyrics) : !hasSynced) continue;

                int trackWordCount = Tokens(r.TrackName).Count;
                double trackCover = TokenCoverage(r.TrackName, titleWords);
                double artistCover = TokenCoverage(r.ArtistName, titleAndUploaderWords);
                if (trackWordCount == 0 || trackCover < 0.75) continue;
                if (artistCover < 0.5 && trackWordCount < 3) continue;

                double diff = double.NaN;
                double durationScore = 5;
                if (videoDurationSeconds is double vd && vd > 0 && r.Duration > 0)
                {
                    diff = r.Duration - vd;
                    double abs = Math.Abs(diff);
                    durationScore = abs <= 2 ? 15 : abs <= 5 ? 10 : abs <= 15 ? 5 : 0;
                }

                double score = (60 * trackCover) + (25 * artistCover) + durationScore;
                // Same score: the closer length wins.
                if (best == null
                    || score > best.Score
                    || (score == best.Score && AbsOrMax(diff) < AbsOrMax(best.DurationDiffSeconds)))
                {
                    best = new LyricsMatch(r, score, diff);
                }
            }
            return best;
        }

        private static double AbsOrMax(double d) => double.IsNaN(d) ? double.MaxValue : Math.Abs(d);
    }
}
