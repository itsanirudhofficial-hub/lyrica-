using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YtmLyrics.Models;

namespace YtmLyrics.Services
{
    public class LyricsService
    {
        private readonly SettingsService _settingsService;
        private readonly HttpClient _http;
        private readonly JavaScriptSerializer _json;
        private readonly string _cachePath;
        private readonly object _cacheLock = new object();
        private Dictionary<string, LyricsSearchCandidate> _diskCache;

        public LyricsService(SettingsService settingsService)
        {
            _settingsService = settingsService;
            _json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
            _cachePath = Path.Combine(settingsService.DataDir, "lyrics-cache.json");
            _diskCache = LoadDiskCache();

            _http = new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(10);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "YtmLyrics/1.0 (https://github.com/local/ytm-lyrics)");
        }

        private Dictionary<string, LyricsSearchCandidate> LoadDiskCache()
        {
            try
            {
                if (File.Exists(_cachePath))
                {
                    string raw = File.ReadAllText(_cachePath);
                    Dictionary<string, LyricsSearchCandidate> data = _json.Deserialize<Dictionary<string, LyricsSearchCandidate>>(raw);
                    if (data != null) return data;
                }
            }
            catch { }
            return new Dictionary<string, LyricsSearchCandidate>(StringComparer.OrdinalIgnoreCase);
        }

        private void SaveToDiskCache(string trackKey, LyricsSearchCandidate candidate)
        {
            if (string.IsNullOrEmpty(trackKey) || candidate == null) return;
            lock (_cacheLock)
            {
                _diskCache[trackKey] = candidate;
                try
                {
                    if (_diskCache.Count > 400)
                    {
                        List<string> keys = _diskCache.Keys.Take(_diskCache.Count - 350).ToList();
                        foreach (string k in keys) _diskCache.Remove(k);
                    }
                    File.WriteAllText(_cachePath, _json.Serialize(_diskCache));
                }
                catch { }
            }
        }

        private LyricsSearchCandidate GetFromDiskCache(string trackKey)
        {
            if (string.IsNullOrEmpty(trackKey)) return null;
            lock (_cacheLock)
            {
                LyricsSearchCandidate c;
                if (_diskCache.TryGetValue(trackKey, out c)) return c;
                return null;
            }
        }

        public async Task<LyricsDocument> GetLyricsForTrackAsync(TrackState track, CancellationToken ct)
        {
            LyricsDocument doc = new LyricsDocument
            {
                TrackKey = track.TrackKey,
                Status = "loading"
            };

            TrackOverride ov = _settingsService.GetOverride(track.TrackKey);
            int offsetMs = ov != null ? ov.OffsetMs : 0;

            if (ov != null && !string.IsNullOrWhiteSpace(ov.CustomSyncedLyrics))
            {
                return BuildFromRawLrc(track.TrackKey, ov.MatchedTitle ?? track.Title, ov.MatchedArtist ?? track.Artist,
                    ov.CustomSyncedLyrics, string.Empty, false, ov.LrcLibId, offsetMs, "override", track.DurationSec);
            }

            if (ov != null && ov.LrcLibId > 0)
            {
                LyricsSearchCandidate byId = await FetchByIdAsync(ov.LrcLibId, ct);
                if (byId != null)
                {
                    return BuildFromCandidate(track.TrackKey, byId, offsetMs, "override", track.DurationSec);
                }
            }

            string cacheKey = BuildDurationCacheKey(track.TrackKey, track.DurationSec);
            LyricsSearchCandidate cached = GetFromDiskCache(cacheKey);
            if (cached != null && !string.IsNullOrWhiteSpace(cached.syncedLyrics))
            {
                if (track.DurationSec <= 10 || cached.duration <= 10 || Math.Abs(track.DurationSec - cached.duration) <= 5.0)
                {
                    return BuildFromCandidate(track.TrackKey, cached, offsetMs, "cache", track.DurationSec);
                }
            }

            string cleanTitle = LrcParser.CleanTitle(track.Title);
            string cleanArtist = LrcParser.CleanArtist(track.Artist);

            // Strategy 1: Exact get with cleaned metadata
            LyricsSearchCandidate best = await TryGetExactAsync(cleanTitle, cleanArtist, track.Album, track.DurationSec, ct);

            // Reject exact hit if duration differs significantly or title variant mismatches
            if (best != null && track.DurationSec > 10 && best.duration > 10 && Math.Abs(track.DurationSec - best.duration) > 5.0)
            {
                best = null;
            }

            // Strategy 2: If title has "Artist - Title" (common on YouTube Music videos), split & query
            string splitArtist, splitTitle;
            if ((best == null || string.IsNullOrWhiteSpace(best.syncedLyrics)) &&
                LrcParser.TrySplitArtistTitle(track.Title, out splitArtist, out splitTitle))
            {
                LyricsSearchCandidate splitHit = await TryGetExactAsync(splitTitle, splitArtist, track.Album, track.DurationSec, ct);
                if (splitHit != null && (!string.IsNullOrWhiteSpace(splitHit.syncedLyrics) || best == null))
                {
                    if (track.DurationSec <= 10 || splitHit.duration <= 10 || Math.Abs(track.DurationSec - splitHit.duration) <= 5.0)
                    {
                        best = splitHit;
                        cleanTitle = splitTitle;
                        cleanArtist = splitArtist;
                    }
                }
            }

            // Strategy 3: Scored LRCLIB search fallback (checks all variants and picks closest duration & title match)
            if (best == null || string.IsNullOrWhiteSpace(best.syncedLyrics))
            {
                string query = (cleanArtist + " " + cleanTitle).Trim();
                List<LyricsSearchCandidate> searchHits = await SearchAsync(query, ct);
                if ((searchHits == null || searchHits.Count == 0) && !string.IsNullOrWhiteSpace(cleanTitle))
                {
                    searchHits = await SearchAsync(cleanTitle, ct);
                }

                LyricsSearchCandidate scoredBest = PickBestCandidate(searchHits, cleanTitle, cleanArtist, track.DurationSec);
                if (scoredBest != null && (!string.IsNullOrWhiteSpace(scoredBest.syncedLyrics) || best == null))
                {
                    best = scoredBest;
                }
            }

            if (best != null)
            {
                SaveToDiskCache(cacheKey, best);
                return BuildFromCandidate(track.TrackKey, best, offsetMs, "lrclib", track.DurationSec);
            }

            if (cached != null)
            {
                return BuildFromCandidate(track.TrackKey, cached, offsetMs, "cache", track.DurationSec);
            }

            doc.Status = "not_found";
            doc.OffsetMs = offsetMs;
            return doc;
        }

        public async Task<List<LyricsSearchCandidate>> SearchAsync(string query, CancellationToken ct)
        {
            List<LyricsSearchCandidate> list = new List<LyricsSearchCandidate>();
            if (string.IsNullOrWhiteSpace(query)) return list;
            try
            {
                string url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query.Trim());
                HttpResponseMessage resp = await _http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) return list;
                string body = await resp.Content.ReadAsStringAsync();
                List<LyricsSearchCandidate> parsed = _json.Deserialize<List<LyricsSearchCandidate>>(body);
                if (parsed != null)
                {
                    foreach (LyricsSearchCandidate c in parsed)
                    {
                        c.hasSynced = !string.IsNullOrWhiteSpace(c.syncedLyrics);
                    }
                    // Synced first
                    return parsed.OrderByDescending(x => x.hasSynced).Take(20).ToList();
                }
            }
            catch { }
            return list;
        }

        public async Task<LyricsSearchCandidate> FetchByIdAsync(int id, CancellationToken ct)
        {
            if (id <= 0) return null;
            try
            {
                string url = "https://lrclib.net/api/get/" + id;
                HttpResponseMessage resp = await _http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) return null;
                string body = await resp.Content.ReadAsStringAsync();
                LyricsSearchCandidate c = _json.Deserialize<LyricsSearchCandidate>(body);
                if (c != null) c.hasSynced = !string.IsNullOrWhiteSpace(c.syncedLyrics);
                return c;
            }
            catch { return null; }
        }

        private async Task<LyricsSearchCandidate> TryGetExactAsync(string title, string artist, string album, double durationSec, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist)) return null;
            try
            {
                string url = "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(title) +
                             "&artist_name=" + Uri.EscapeDataString(artist);
                if (!string.IsNullOrWhiteSpace(album))
                    url += "&album_name=" + Uri.EscapeDataString(album);
                if (durationSec > 10)
                    url += "&duration=" + ((int)Math.Round(durationSec));

                HttpResponseMessage resp = await _http.GetAsync(url, ct);
                if (resp.StatusCode == HttpStatusCode.NotFound && !string.IsNullOrWhiteSpace(album))
                {
                    // Retry without album constraint
                    url = "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(title) +
                          "&artist_name=" + Uri.EscapeDataString(artist);
                    if (durationSec > 10) url += "&duration=" + ((int)Math.Round(durationSec));
                    resp = await _http.GetAsync(url, ct);
                }

                if (!resp.IsSuccessStatusCode) return null;
                string body = await resp.Content.ReadAsStringAsync();
                LyricsSearchCandidate c = _json.Deserialize<LyricsSearchCandidate>(body);
                if (c != null) c.hasSynced = !string.IsNullOrWhiteSpace(c.syncedLyrics);
                return c;
            }
            catch { return null; }
        }

        private static string BuildDurationCacheKey(string trackKey, double durationSec)
        {
            if (durationSec <= 10) return trackKey;
            int bucket = (int)Math.Round(durationSec / 5.0) * 5;
            return trackKey + " :: " + bucket + "s";
        }

        private static readonly string[] VariantTags = new[]
        {
            "live", "remix", "acoustic", "slowed", "reverb", "sped up", "nightcore", "instrumental", "karaoke", "cover", "8d"
        };

        private static LyricsSearchCandidate PickBestCandidate(List<LyricsSearchCandidate> candidates, string title, string artist, double durationSec)
        {
            if (candidates == null || candidates.Count == 0) return null;
            string tLower = (title ?? string.Empty).ToLowerInvariant();
            string aLower = (artist ?? string.Empty).ToLowerInvariant();

            LyricsSearchCandidate best = null;
            double bestScore = double.NegativeInfinity;

            foreach (LyricsSearchCandidate c in candidates)
            {
                double score = 0;
                if (!string.IsNullOrWhiteSpace(c.syncedLyrics)) score += 110;
                else if (!string.IsNullOrWhiteSpace(c.plainLyrics)) score += 20;
                else if (c.instrumental) score += 10;

                string ctLower = (c.trackName ?? string.Empty).ToLowerInvariant();
                string caLower = (c.artistName ?? string.Empty).ToLowerInvariant();

                if (ctLower == tLower) score += 50;
                else if (ctLower.Contains(tLower) || tLower.Contains(ctLower)) score += 26;

                if (!string.IsNullOrWhiteSpace(aLower))
                {
                    if (caLower == aLower) score += 45;
                    else if (caLower.Contains(aLower) || aLower.Contains(caLower)) score += 22;
                }

                // Penalize mismatched edition tags (e.g. Live/Remix/Slowed when playing studio track)
                foreach (string tag in VariantTags)
                {
                    bool inQuery = tLower.Contains(tag);
                    bool inCandidate = ctLower.Contains(tag);
                    if (!inQuery && inCandidate) score -= 55;
                    else if (inQuery && inCandidate) score += 25;
                }

                if (durationSec > 10 && c.duration > 10)
                {
                    double diff = Math.Abs(durationSec - c.duration);
                    if (diff <= 1.5) score += 60;
                    else if (diff <= 3.5) score += 40;
                    else if (diff <= 6.5) score += 18;
                    else if (diff <= 12.0) score -= 10;
                    else score -= 50;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }

            return bestScore > 30 ? best : null;
        }

        public static LyricsDocument BuildFromCandidate(string trackKey, LyricsSearchCandidate c, int offsetMs, string source, double fallbackDurationSec)
        {
            if (c.instrumental)
            {
                return new LyricsDocument
                {
                    TrackKey = trackKey,
                    LrcLibId = c.id,
                    MatchedTitle = c.trackName ?? string.Empty,
                    MatchedArtist = c.artistName ?? string.Empty,
                    MatchedAlbum = c.albumName ?? string.Empty,
                    MatchedDuration = c.duration,
                    Status = "instrumental",
                    IsInstrumental = true,
                    Source = source,
                    OffsetMs = offsetMs
                };
            }

            return BuildFromRawLrc(trackKey, c.trackName, c.artistName, c.syncedLyrics, c.plainLyrics,
                c.instrumental, c.id, offsetMs, source, c.duration > 0 ? c.duration : fallbackDurationSec, c.albumName);
        }

        public static LyricsDocument BuildFromRawLrc(string trackKey, string matchedTitle, string matchedArtist,
            string syncedLrc, string plainLyrics, bool instrumental, int lrcLibId, int offsetMs, string source,
            double durationSec, string matchedAlbum = "")
        {
            LyricsDocument doc = new LyricsDocument
            {
                TrackKey = trackKey,
                LrcLibId = lrcLibId,
                MatchedTitle = matchedTitle ?? string.Empty,
                MatchedArtist = matchedArtist ?? string.Empty,
                MatchedAlbum = matchedAlbum ?? string.Empty,
                MatchedDuration = durationSec,
                RawLrc = syncedLrc ?? string.Empty,
                PlainLyrics = plainLyrics ?? string.Empty,
                IsInstrumental = instrumental,
                Source = source,
                OffsetMs = offsetMs
            };

            if (!string.IsNullOrWhiteSpace(syncedLrc))
            {
                bool hasWordTiming;
                doc.Lines = LrcParser.Parse(syncedLrc, durationSec, out hasWordTiming);
                doc.HasWordTiming = hasWordTiming;
                doc.Status = doc.Lines.Count > 0 ? "synced" : (!string.IsNullOrWhiteSpace(plainLyrics) ? "plain" : "not_found");
            }
            else if (!string.IsNullOrWhiteSpace(plainLyrics))
            {
                doc.Status = "plain";
            }
            else
            {
                doc.Status = instrumental ? "instrumental" : "not_found";
            }

            return doc;
        }
    }
}
