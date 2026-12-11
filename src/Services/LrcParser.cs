using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using YtmLyrics.Models;

namespace YtmLyrics.Services
{
    public static class LrcParser
    {
        private static readonly Regex LineTagRegex = new Regex(@"\[(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled);
        private static readonly Regex OffsetTagRegex = new Regex(@"\[offset:([+-]?\d+)\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex MetaTagRegex = new Regex(@"^\[[a-zA-Z]+:.*\]$", RegexOptions.Compiled);
        private static readonly Regex WordTagRegex = new Regex(@"<(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?>", RegexOptions.Compiled);

        private static readonly Regex BracketNoiseRegex = new Regex(
            @"[\(\[\{]\s*(?:official\s*(?:music\s*)?video|official\s*audio|official\s*lyric\s*video|lyric\s*video|lyrics?|audio|hd|4k|uhd|hq|mv|m/v|visualizer|remastered(?:\s*\d{4})?|live(?:\s*at\s*[^\)\]]+)?|explicit|clean|slowed\s*\+?\s*reverb|sped\s*up|karaoke|instrumental|feat\.?[^\)\]]*|ft\.?[^\)\]]*)\s*[\)\]\}]",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex FeatInlineRegex = new Regex(
            @"\s+(?:feat\.?|ft\.?|featuring)\s+.+$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex MultiSpaceRegex = new Regex(@"\s{2,}", RegexOptions.Compiled);

        public static List<LyricLine> Parse(string rawLrc, double fallbackDurationSec, out bool hasWordTiming)
        {
            hasWordTiming = false;
            List<LyricLine> lines = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(rawLrc)) return lines;

            int embeddedOffsetMs = 0;
            string[] rawLines = rawLrc.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

            foreach (string rawLine in rawLines)
            {
                string trimmed = rawLine.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                Match offsetMatch = OffsetTagRegex.Match(trimmed);
                if (offsetMatch.Success)
                {
                    int.TryParse(offsetMatch.Groups[1].Value, out embeddedOffsetMs);
                    continue;
                }

                MatchCollection matches = LineTagRegex.Matches(trimmed);
                if (matches.Count == 0)
                {
                    if (MetaTagRegex.IsMatch(trimmed)) continue;
                    continue;
                }

                string content = LineTagRegex.Replace(trimmed, string.Empty).Trim();

                // Check for enhanced LRC word tags <mm:ss.xx>
                List<LyricWord> words = new List<LyricWord>();
                if (WordTagRegex.IsMatch(content))
                {
                    hasWordTiming = true;
                    words = ParseWords(content);
                    content = MultiSpaceRegex.Replace(WordTagRegex.Replace(content, string.Empty), " ").Trim();
                }

                foreach (Match m in matches)
                {
                    int ms = ParseTimestampMs(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                    // Standard LRC [offset:+ms] shifts lyrics earlier (subtract offset)
                    LyricLine line = new LyricLine
                    {
                        TimeMs = Math.Max(0, ms - embeddedOffsetMs),
                        Text = content,
                        Words = CloneWordsWithOffset(words, -embeddedOffsetMs)
                    };
                    lines.Add(line);
                }
            }

            lines.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));

            // Remove trailing empty lines if any, or mark instrumental breaks cleanly
            for (int i = 0; i < lines.Count; i++)
            {
                if (i < lines.Count - 1)
                {
                    lines[i].EndTimeMs = Math.Max(lines[i].TimeMs + 500, lines[i + 1].TimeMs);
                }
                else
                {
                    int durMs = fallbackDurationSec > 0 ? (int)(fallbackDurationSec * 1000) : lines[i].TimeMs + 6000;
                    lines[i].EndTimeMs = Math.Max(lines[i].TimeMs + 1500, durMs);
                }
            }

            return lines;
        }

        private static List<LyricWord> ParseWords(string content)
        {
            List<LyricWord> result = new List<LyricWord>();
            MatchCollection matches = WordTagRegex.Matches(content);
            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                int timeMs = ParseTimestampMs(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                int startIdx = m.Index + m.Length;
                int endIdx = (i + 1 < matches.Count) ? matches[i + 1].Index : content.Length;
                string seg = content.Substring(startIdx, endIdx - startIdx);
                if (!string.IsNullOrEmpty(seg))
                {
                    result.Add(new LyricWord { TimeMs = timeMs, Text = seg });
                }
            }
            return result;
        }

        private static List<LyricWord> CloneWordsWithOffset(List<LyricWord> src, int offsetMs)
        {
            List<LyricWord> list = new List<LyricWord>(src.Count);
            foreach (LyricWord w in src)
            {
                list.Add(new LyricWord { TimeMs = Math.Max(0, w.TimeMs + offsetMs), Text = w.Text });
            }
            return list;
        }

        private static int ParseTimestampMs(string minStr, string secStr, string fracStr)
        {
            int min = int.Parse(minStr, CultureInfo.InvariantCulture);
            int sec = int.Parse(secStr, CultureInfo.InvariantCulture);
            int ms = 0;
            if (!string.IsNullOrEmpty(fracStr))
            {
                if (fracStr.Length == 1) ms = int.Parse(fracStr, CultureInfo.InvariantCulture) * 100;
                else if (fracStr.Length == 2) ms = int.Parse(fracStr, CultureInfo.InvariantCulture) * 10;
                else ms = int.Parse(fracStr.Substring(0, 3), CultureInfo.InvariantCulture);
            }
            return (min * 60 + sec) * 1000 + ms;
        }

        public static string CleanTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;
            string s = BracketNoiseRegex.Replace(title, " ");
            s = FeatInlineRegex.Replace(s, string.Empty);
            s = s.Replace("–", "-").Replace("—", "-");
            s = MultiSpaceRegex.Replace(s, " ").Trim(' ', '-', '|');
            return s;
        }

        public static string CleanArtist(string artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return string.Empty;
            string s = artist.Trim();
            if (s.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - " - Topic".Length);
            s = Regex.Replace(s, @"VEVO$", string.Empty, RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s*(?:&|,|•|/|feat\.?|ft\.?)\s*.+$", string.Empty, RegexOptions.IgnoreCase);
            s = MultiSpaceRegex.Replace(s, " ").Trim();
            return s;
        }

        public static bool TrySplitArtistTitle(string rawTitle, out string artist, out string title)
        {
            artist = string.Empty;
            title = string.Empty;
            if (string.IsNullOrWhiteSpace(rawTitle)) return false;

            string norm = rawTitle.Replace("–", "-").Replace("—", "-");
            int idx = norm.IndexOf(" - ", StringComparison.Ordinal);
            if (idx > 0 && idx < norm.Length - 3)
            {
                artist = CleanArtist(norm.Substring(0, idx));
                title = CleanTitle(norm.Substring(idx + 3));
                return !string.IsNullOrWhiteSpace(artist) && !string.IsNullOrWhiteSpace(title);
            }
            return false;
        }

        public static int FindActiveLineIndex(List<LyricLine> lines, double positionMs)
        {
            if (lines == null || lines.Count == 0) return -1;
            int lo = 0;
            int hi = lines.Count - 1;
            int best = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (lines[mid].TimeMs <= positionMs)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return best;
        }
    }
}
