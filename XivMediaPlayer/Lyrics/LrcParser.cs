#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>One timed lyric line. Empty text = an instrumental gap (the box shows nothing).</summary>
    internal sealed class LyricLine
    {
        public LyricLine(long startMs, string text)
        {
            StartMs = startMs;
            Text = text;
        }

        public long StartMs { get; }
        public string Text { get; }
    }

    /// <summary>
    /// Parser for LRC synced lyrics ("[mm:ss.xx] text"), the format LRCLib returns in syncedLyrics.
    /// Handles several time tags on one line, the [offset:] tag and enhanced word tags (&lt;mm:ss.xx&gt;).
    /// </summary>
    internal static class LrcParser
    {
        private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);
        private static readonly Regex WordTag = new(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>", RegexOptions.Compiled);
        private static readonly Regex OffsetTag = new(@"^\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex Spaces = new(@"\s{2,}", RegexOptions.Compiled);
        // Background vocals at the end of a line, "[bg: …]" (as in @braccato/parsers): kept as plain text.
        private static readonly Regex BackgroundTag = new(@"\[bg:(.*)\]\s*$", RegexOptions.Compiled);
        // A line that is only music notes is an instrumental gap (@braccato/parsers).
        private static readonly Regex OnlyNotes = new(@"^[\s♪♫♬♩]*$", RegexOptions.Compiled);

        /// <summary>Untimed lyrics: one line per row, StartMs = -1. Blank rows are kept (verse breaks).</summary>
        public static List<LyricLine> ParsePlain(string? text)
        {
            var result = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(text)) return result;
            foreach (string raw in text.Replace("\r", string.Empty).Split('\n'))
            {
                string line = Spaces.Replace(raw.Trim(), " ");
                if (line.Length == 0 && (result.Count == 0 || result[^1].Text.Length == 0)) continue; // no double gaps
                result.Add(new LyricLine(-1, line));
            }
            while (result.Count > 0 && result[^1].Text.Length == 0) result.RemoveAt(result.Count - 1);
            return result;
        }

        public static List<LyricLine> Parse(string? lrc)
        {
            var result = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(lrc)) return result;

            long offsetMs = 0;
            foreach (string raw in lrc.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;

                Match offset = OffsetTag.Match(line);
                if (offset.Success)
                {
                    long.TryParse(offset.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out offsetMs);
                    continue;
                }

                // Leading time tags: "[00:12.30][01:40.00]same line"
                var times = new List<long>();
                int pos = 0;
                while (pos < line.Length)
                {
                    Match m = TimeTag.Match(line, pos);
                    if (!m.Success || m.Index != pos) break;
                    times.Add(ToMs(m));
                    pos += m.Length;
                }
                if (times.Count == 0) continue; // metadata such as [ar:...] or plain text

                string text = WordTag.Replace(line.Substring(pos), string.Empty);
                text = BackgroundTag.Replace(text, m => " " + m.Groups[1].Value);
                text = Spaces.Replace(text, " ").Trim();
                if (OnlyNotes.IsMatch(text.Replace("🎵", string.Empty).Replace("🎶", string.Empty))) text = string.Empty;

                foreach (long t in times)
                {
                    // LRC spec: a positive offset makes the lyrics appear sooner.
                    result.Add(new LyricLine(Math.Max(0, t - offsetMs), text));
                }
            }

            // Stable sort keeps the file's order for equal times.
            return result.OrderBy(l => l.StartMs).ToList();
        }

        /// <summary>Index of the line that is active at <paramref name="timeMs"/>, or -1 before the first line.</summary>
        public static int FindIndex(IReadOnlyList<LyricLine> lines, long timeMs)
        {
            int lo = 0, hi = lines.Count - 1, found = -1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) / 2);
                if (lines[mid].StartMs <= timeMs)
                {
                    found = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return found;
        }

        private static long ToMs(Match m)
        {
            long min = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            long sec = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            long frac = 0;
            string f = m.Groups[3].Value;
            if (f.Length == 1) frac = long.Parse(f, CultureInfo.InvariantCulture) * 100;
            else if (f.Length == 2) frac = long.Parse(f, CultureInfo.InvariantCulture) * 10;
            else if (f.Length == 3) frac = long.Parse(f, CultureInfo.InvariantCulture);
            return (min * 60_000) + (sec * 1000) + frac;
        }
    }
}
