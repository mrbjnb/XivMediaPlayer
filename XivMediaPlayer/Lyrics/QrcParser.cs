#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// QRC (QQ Music word-timed lyrics, from Better Lyrics' /qq/getLyrics) → lines. Port of parseQRC in
    /// @braccato/parsers 0.4.3 (MIT, github.com/better-lyrics/braccato, read from npm 2026-12-11), kept to what the
    /// box uses: line start + text (word timing is not shown). Same steps: take the body out of the
    /// &lt;QrcInfos&gt; envelope, skip [ti:]-style header tags, read "[startMs,durMs]word(startMs,durMs)…" lines,
    /// drop credit lines ("作词: …", "Composed by: …") and, in the first 5 lines, lines that only echo the song
    /// title/artist or whose words all have the same length; strip "Singer:" prefixes. Lines with length 0 run
    /// until the next line. Gaps over 5 s get an empty line (same as the TTML port).
    /// </summary>
    internal static class QrcParser
    {
        private static readonly Regex Envelope = new(@"LyricContent=""([\s\S]*?)""\s*(?:/?>|[a-zA-Z]+=)", RegexOptions.Compiled);
        private static readonly Regex WordToken = new(@"\((\d+),(\d+)\)", RegexOptions.Compiled);
        private static readonly Regex HeaderTag = new(@"^\[[a-zA-Z]+:", RegexOptions.Compiled);
        private static readonly Regex NotLetters = new("[^a-z0-9　-鿿가-힯]", RegexOptions.Compiled);
        private static readonly Regex CreditSplit = new("[/&、,，・·]", RegexOptions.Compiled);
        private static readonly Regex AsciiLetters = new("[a-z]+", RegexOptions.Compiled);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex PrefixOnly = new(@"^([^:：]+)\s*[:：]\s*$", RegexOptions.Compiled);
        private static readonly Regex PrefixAndText = new(@"^([^:：]+)\s*[:：]\s*([\s\S]*)$", RegexOptions.Compiled);
        private static readonly Regex AfterColon = new(@"[:：]\s*([\s\S]*)$", RegexOptions.Compiled);

        // Credit labels (braccato: k + et, yt, Nt = 4).
        private static readonly string[] WriterLabels =
        {
            "词", "詞", "作词", "作詞", "曲", "作曲", "词曲", "詞曲", "作词作曲", "作詞作曲",
            "writtenby", "lyricsby", "composedby", "lyricist", "composer",
        };
        private static readonly HashSet<string> CreditLabels = new(WriterLabels.Concat(new[]
        {
            "编曲", "編曲", "和声", "和聲", "混音", "吉他", "制作人", "製作人", "演唱", "原唱", "翻唱", "后期", "後期",
            "和音", "录音", "錄音", "策划", "策劃", "伴奏", "美工", "海报", "海報", "旁白",
            "producedby", "arrangedby", "mixing", "mastering", "vocal", "vocals", "guitar", "bass", "drums", "producer", "arranger",
        }));
        private static readonly string[] CreditEndings = { "词", "詞", "曲", "声", "聲", "音" };
        private const int ShortCreditMax = 4;

        private sealed class Word
        {
            public Word(string text, long start, long duration) { Text = text; Start = start; Duration = duration; }
            public string Text;
            public readonly long Start;
            public readonly long Duration;
        }

        private sealed class Line
        {
            public long Start;
            public long Duration;
            public string Text = string.Empty;
            public List<Word> Words = new();
        }

        /// <param name="title">Song title (only used to drop opening lines that repeat it).</param>
        /// <param name="artist">Artist (same).</param>
        public static List<LyricLine> Parse(string? qrc, string? title = null, string? artist = null)
        {
            if (string.IsNullOrEmpty(qrc)) return new List<LyricLine>();
            string body = Unwrap(qrc);
            var lines = new List<Line>();
            string? currentSinger = null;

            foreach (string raw in body.Split('\n'))
            {
                string s = raw.Trim();
                if (s.Length == 0 || HeaderTag.IsMatch(s)) continue;
                if (!TryLineHeader(s, out long start, out long duration, out string rest)) continue;
                List<Word> words = ReadWords(rest);
                var line = new Line { Start = start, Duration = duration, Words = words, Text = string.Concat(words.Select(w => w.Text)) };
                if (Keep(line, ref currentSinger, lines.Count < 5, title, artist)) lines.Add(line);
            }
            if (lines.Count == 0) return new List<LyricLine>();

            var result = new List<LyricLine>(lines.Count);
            var ends = new List<long>(lines.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                long duration = lines[i].Duration;
                if (duration == 0 && i + 1 < lines.Count) duration = Math.Max(lines[i + 1].Start - lines[i].Start, 0);
                result.Add(new LyricLine(lines[i].Start, lines[i].Text.Trim()));
                ends.Add(duration > 0 ? lines[i].Start + duration : -1);
            }
            return LyricsSources.AddGaps(result, ends);
        }

        /// <summary>The QRC body: the LyricContent attribute of the envelope (with &amp;quot; &amp;amp; decoded), or the input itself.</summary>
        internal static string Unwrap(string text)
        {
            Match m = Envelope.Match(text);
            return m.Success ? m.Groups[1].Value.Replace("&quot;", "\"").Replace("&amp;", "&") : text;
        }

        private static bool TryLineHeader(string s, out long start, out long duration, out string rest)
        {
            start = duration = 0;
            rest = string.Empty;
            if (s[0] != '[') return false;
            int close = s.IndexOf(']');
            if (close == -1) return false;
            int comma = s.IndexOf(',', 1);
            if (comma == -1 || comma > close) return false;
            if (!long.TryParse(s.AsSpan(1, comma - 1), out start) || !long.TryParse(s.AsSpan(comma + 1, close - comma - 1), out duration))
                return false;
            rest = s.Substring(close + 1);
            return true;
        }

        private static List<Word> ReadWords(string rest)
        {
            var words = new List<Word>();
            int pos = 0;
            foreach (Match m in WordToken.Matches(rest))
            {
                words.Add(new Word(rest.Substring(pos, m.Index - pos), long.Parse(m.Groups[1].Value), long.Parse(m.Groups[2].Value)));
                pos = m.Index + m.Length;
            }
            return words;
        }

        private static void FromWords(Line line)
        {
            if (line.Words.Count == 0) return;
            Word first = line.Words[0], last = line.Words[^1];
            line.Start = first.Start;
            line.Duration = last.Start + last.Duration - first.Start;
        }

        /// <summary>braccato Qt: false = drop the line. Also strips a "Singer:" prefix from the line.</summary>
        private static bool Keep(Line t, ref string? currentSinger, bool opening, string? title, string? artist)
        {
            if (t.Words.Count == 0) return true;
            if (opening)
            {
                if (!string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(artist))
                {
                    string g = Simplify(t.Text), p = Simplify(title ?? string.Empty), r = Simplify(artist ?? string.Empty);
                    if ((p.Length > 0 && g.Contains(p) && r.Length > 0 && g.Contains(r))
                        || (p.Length > 0 && g.Contains(p) && r.Length == 0 && g.Length < p.Length + 15)
                        || (r.Length > 0 && g == r))
                        return false;
                    if (Similarity(t.Text, $"{title ?? string.Empty} {artist ?? string.Empty}") > 0.5) return false;
                }
                if (t.Words.Count > 2 && t.Words.All(w => Math.Abs(w.Duration - t.Words[0].Duration) < 10)) return false;
            }

            string e = string.Empty;
            int o = 0;
            foreach (Word w in t.Words)
            {
                e += w.Text;
                o++;
                if (e.Contains(':') || e.Contains('：')) break;
                if (e.Length > 40) return true;
            }

            Match a = PrefixOnly.Match(e);
            if (a.Success)
            {
                string label = a.Groups[1].Value.Trim();
                if (IsCreditLabel(label)) return false;
                if (label.Length <= 30)
                {
                    t.Words = t.Words.Skip(o).ToList();
                    t.Text = t.Text.Substring(e.Length);
                    currentSinger = label;
                    FromWords(t);
                }
                return true;
            }

            Match c = PrefixAndText.Match(e);
            if (!c.Success) return true;
            string name = c.Groups[1].Value.Trim();
            if (IsCreditLabel(name)) return false;
            if (name.Length > 20) return true;
            int u = o - 1;
            Word l = t.Words[u];
            Match h = AfterColon.Match(l.Text);
            string d = h.Success ? h.Groups[1].Value : string.Empty;
            if (d.Length > 0)
            {
                l.Text = d;
                t.Words = t.Words.Skip(u).ToList();
            }
            else
            {
                t.Words = t.Words.Skip(o).ToList();
            }
            currentSinger = name;
            // braccato sets the text to what follows the colon in the words read so far (it shows the words, not the
            // text); the box shows text, so it is rebuilt from all the words that are left.
            t.Text = string.Concat(t.Words.Select(w => w.Text));
            FromWords(t);
            return true;
        }

        private static string Simplify(string s) => NotLetters.Replace(s.ToLowerInvariant(), string.Empty);

        private static bool IsCreditLabel(string label)
        {
            string n = Whitespace.Replace(label.ToLowerInvariant(), string.Empty);
            if (CreditLabels.Contains(n)) return true;
            string[] parts = CreditSplit.Split(AsciiLetters.Replace(n, string.Empty)).Where(x => x.Length > 0).ToArray();
            return parts.Length > 0 && parts.All(x => CreditLabels.Contains(x) || (x.Length <= ShortCreditMax && CreditEndings.Any(x.EndsWith)));
        }

        /// <summary>Dice coefficient on 2-letter pieces (string-similarity-js, MIT, as used by braccato).</summary>
        private static double Similarity(string a, string b)
        {
            string e = a.ToLowerInvariant(), o = b.ToLowerInvariant();
            if (e.Length < 2 || o.Length < 2) return 0;
            var counts = new Dictionary<string, int>();
            for (int i = 0; i < e.Length - 1; i++)
            {
                string f = e.Substring(i, 2);
                counts[f] = counts.TryGetValue(f, out int v) ? v + 1 : 1;
            }
            int c = 0;
            for (int i = 0; i < o.Length - 1; i++)
            {
                string f = o.Substring(i, 2);
                if (counts.TryGetValue(f, out int v) && v > 0)
                {
                    counts[f] = v - 1;
                    c++;
                }
            }
            return c * 2.0 / (e.Length + o.Length - 2);
        }
    }
}
