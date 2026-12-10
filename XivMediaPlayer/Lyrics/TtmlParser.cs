#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// TTML lyrics (the format Unison mostly serves) → one line per &lt;p begin=… end=…&gt;.
    /// Ported from @braccato/parsers 0.4.3 (MIT, the parser Better Lyrics uses): parseTTMLContent,
    /// its time parser and its unbound-namespace fix. Word timings and background-vocal styling are
    /// not kept: the box shows whole lines. Background vocals (ttm:role="x-bg") stay in the line text.
    /// </summary>
    internal static class TtmlParser
    {
        private static readonly Regex PrefixedTags = new(@"</?([A-Za-z][\w.-]*):", RegexOptions.Compiled);
        private static readonly Regex PrefixedAttrs = new(@"\s([A-Za-z][\w.-]*):[\w.-]+\s*=", RegexOptions.Compiled);
        private static readonly Regex DeclaredPrefixes = new(@"xmlns:([A-Za-z][\w.-]*)\s*=", RegexOptions.Compiled);
        private static readonly Regex TtTag = new(@"<tt\b[^>]*>", RegexOptions.Compiled);
        private static readonly Regex UnitTime = new(@"^([\d.]+)(h|m|s|ms)$", RegexOptions.Compiled);
        private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

        /// <summary>Timed lines (with 5 s instrumental gaps added). Empty when the TTML has no timed lines.</summary>
        public static List<LyricLine> Parse(string? ttml)
        {
            var lines = new List<LyricLine>();
            var ends = new List<long>();
            if (string.IsNullOrWhiteSpace(ttml)) return lines;

            XmlDocument doc;
            try
            {
                doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
                using var reader = XmlReader.Create(new System.IO.StringReader(BindUnboundPrefixes(ttml.Replace("\\\"", "\""))), settings);
                doc.Load(reader);
            }
            catch (XmlException)
            {
                return lines;
            }

            XmlElement? tt = doc.DocumentElement;
            if (tt == null || tt.LocalName != "tt") return lines;
            XmlElement? body = Children(tt, "body").FirstOrDefault();
            if (body == null) return lines;

            foreach (XmlElement div in Children(body, "div"))
            {
                foreach (XmlElement p in Children(div, "p"))
                {
                    string begin = Attr(p, "begin");
                    if (begin.Length == 0) continue;
                    long start = ParseTime(begin);
                    long end = ParseTime(Attr(p, "end"));
                    string text = Spaces.Replace(LineText(p), " ").Trim();
                    lines.Add(new LyricLine(start, text));
                    ends.Add(end);
                }
            }

            // Keep file order for equal times (stable sort), like LrcParser.
            var order = Enumerable.Range(0, lines.Count).OrderBy(i => lines[i].StartMs).ToList();
            var sortedLines = order.Select(i => lines[i]).ToList();
            var sortedEnds = order.Select(i => ends[i]).ToList();
            return LyricsSources.AddGaps(sortedLines, sortedEnds);
        }

        /// <summary>Text of a &lt;p&gt;: its own text plus the text of every span, background vocals included.</summary>
        private static string LineText(XmlElement p)
        {
            var sb = new StringBuilder();
            foreach (XmlNode child in p.ChildNodes)
            {
                if (child is XmlText or XmlWhitespace or XmlSignificantWhitespace or XmlCDataSection)
                {
                    sb.Append(child.Value);
                }
                else if (child is XmlElement span && span.LocalName == "span")
                {
                    string text = SpanText(span);
                    if (text.Length == 0) continue;
                    bool background = Attr(span, "role") == "x-bg";
                    if (background && sb.Length > 0 && !char.IsWhiteSpace(sb[^1])) sb.Append(' ');
                    sb.Append(text);
                }
            }
            return sb.ToString();
        }

        /// <summary>braccato's z(): text nodes and nested spans only.</summary>
        private static string SpanText(XmlElement span)
        {
            var sb = new StringBuilder();
            foreach (XmlNode child in span.ChildNodes)
            {
                if (child is XmlText or XmlWhitespace or XmlSignificantWhitespace or XmlCDataSection) sb.Append(child.Value);
                else if (child is XmlElement e && e.LocalName == "span") sb.Append(SpanText(e));
            }
            return sb.ToString();
        }

        private static IEnumerable<XmlElement> Children(XmlElement parent, string localName) =>
            parent.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == localName);

        /// <summary>Attribute by local name, any namespace (braccato parses with removeNSPrefix).</summary>
        private static string Attr(XmlElement e, string localName)
        {
            foreach (XmlAttribute a in e.Attributes)
                if (a.LocalName == localName && a.Prefix != "xmlns") return a.Value;
            return string.Empty;
        }

        /// <summary>braccato's W(): "12.5s", "1.2m", "500ms", "h", or "[[hh:]mm:]ss.fff". Returns ms.</summary>
        public static long ParseTime(string? t)
        {
            if (string.IsNullOrWhiteSpace(t)) return 0;
            t = t.Trim();
            Match m = UnitTime.Match(t);
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                return m.Groups[2].Value switch
                {
                    "h" => (long)Math.Round(v * 3_600_000),
                    "m" => (long)Math.Round(v * 60_000),
                    "s" => (long)Math.Round(v * 1000),
                    _ => (long)Math.Round(v),
                };
            }
            string[] parts = t.Split(':').Select(p => Regex.Replace(p, "[^0-9.]", string.Empty)).ToArray();
            try
            {
                double ms = parts.Length switch
                {
                    1 => double.Parse(parts[0], CultureInfo.InvariantCulture) * 1000,
                    2 => (int.Parse(parts[0], CultureInfo.InvariantCulture) * 60_000) + (double.Parse(parts[1], CultureInfo.InvariantCulture) * 1000),
                    3 => (int.Parse(parts[0], CultureInfo.InvariantCulture) * 3_600_000) + (int.Parse(parts[1], CultureInfo.InvariantCulture) * 60_000)
                         + (double.Parse(parts[2], CultureInfo.InvariantCulture) * 1000),
                    _ => 0,
                };
                return (long)Math.Round(ms);
            }
            catch (FormatException)
            {
                return 0;
            }
            catch (OverflowException)
            {
                return 0;
            }
        }

        /// <summary>
        /// braccato's Ct(): declares any namespace prefix used in the file but not declared on &lt;tt&gt;,
        /// so a strict XML parser doesn't reject the file.
        /// </summary>
        private static string BindUnboundPrefixes(string xml)
        {
            Match tag = TtTag.Match(xml);
            if (!tag.Success) return xml;
            var declared = new HashSet<string>(StringComparer.Ordinal) { "xml", "xmlns" };
            foreach (Match d in DeclaredPrefixes.Matches(tag.Value)) declared.Add(d.Groups[1].Value);
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match u in PrefixedTags.Matches(xml)) used.Add(u.Groups[1].Value);
            foreach (Match u in PrefixedAttrs.Matches(xml)) used.Add(u.Groups[1].Value);
            var missing = used.Where(p => !declared.Contains(p)).ToList();
            if (missing.Count == 0) return xml;
            string extra = string.Concat(missing.Select(p => $" xmlns:{p}=\"urn:braccato:unbound:{p}\""));
            string newTag = tag.Value.Substring(0, tag.Value.Length - 1) + extra + ">";
            return xml.Substring(0, tag.Index) + newTag + xml.Substring(tag.Index + tag.Length);
        }
    }
}
