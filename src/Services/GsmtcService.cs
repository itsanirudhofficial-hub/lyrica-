using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;
using YtmLyrics.Models;

namespace YtmLyrics.Services
{
    public class GsmtcService
    {
        private GlobalSystemMediaTransportControlsSessionManager _manager;
        private string _lastArtKey = string.Empty;
        private string _cachedArtDataUri = string.Empty;

        private string _lastTrackForClock = string.Empty;
        private double _lastRawPositionSec = 0;
        private DateTime _lastRawObservedUtc = DateTime.UtcNow;

        private static Task<T> AsTask<T>(IAsyncOperation<T> op)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
            if (op.Status == AsyncStatus.Completed)
            {
                tcs.TrySetResult(op.GetResults());
                return tcs.Task;
            }
            op.Completed = (asyncInfo, status) =>
            {
                if (status == AsyncStatus.Completed)
                {
                    try { tcs.TrySetResult(asyncInfo.GetResults()); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                }
                else if (status == AsyncStatus.Canceled)
                {
                    tcs.TrySetCanceled();
                }
                else
                {
                    tcs.TrySetException(asyncInfo.ErrorCode ?? new Exception("WinRT async error"));
                }
            };
            return tcs.Task;
        }

        private static Task<uint> AsLoadTask(DataReaderLoadOperation op)
        {
            TaskCompletionSource<uint> tcs = new TaskCompletionSource<uint>();
            if (op.Status == AsyncStatus.Completed)
            {
                tcs.TrySetResult(op.GetResults());
                return tcs.Task;
            }
            op.Completed = (asyncInfo, status) =>
            {
                if (status == AsyncStatus.Completed)
                {
                    try { tcs.TrySetResult(asyncInfo.GetResults()); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                }
                else if (status == AsyncStatus.Canceled)
                {
                    tcs.TrySetCanceled();
                }
                else
                {
                    tcs.TrySetException(asyncInfo.ErrorCode ?? new Exception("WinRT load error"));
                }
            };
            return tcs.Task;
        }

        private async Task<GlobalSystemMediaTransportControlsSession> PickBestSessionAsync()
        {
            if (_manager == null)
            {
                _manager = await AsTask(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            }
            if (_manager == null) return null;

            GlobalSystemMediaTransportControlsSession current = _manager.GetCurrentSession();
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = _manager.GetSessions();
            if (sessions == null || sessions.Count == 0) return current;

            GlobalSystemMediaTransportControlsSession best = null;
            int bestScore = int.MinValue;

            foreach (GlobalSystemMediaTransportControlsSession s in sessions)
            {
                if (s == null) continue;
                int score = 0;
                string appId = (s.SourceAppUserModelId ?? string.Empty).ToLowerInvariant();
                bool isYtmOrBrowser = appId.Contains("youtube") || appId.Contains("pear") ||
                                      appId.Contains("chrome") || appId.Contains("msedge") ||
                                      appId.Contains("brave") || appId.Contains("opera") ||
                                      appId.Contains("vivaldi") || appId.Contains("firefox");

                if (appId.Contains("youtube") || appId.Contains("pear")) score += 40;
                else if (isYtmOrBrowser) score += 20;

                if (current != null && string.Equals(s.SourceAppUserModelId, current.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase))
                {
                    score += 10;
                }

                try
                {
                    GlobalSystemMediaTransportControlsSessionPlaybackInfo pb = s.GetPlaybackInfo();
                    if (pb != null && pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    {
                        score += 100;
                    }
                    else if (pb != null && pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                    {
                        score += 5;
                    }
                }
                catch { }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = s;
                }
            }

            return best ?? current;
        }

        public async Task<TrackState> GetCurrentTrackAsync()
        {
            TrackState state = new TrackState();
            try
            {
                GlobalSystemMediaTransportControlsSession session = await PickBestSessionAsync();
                if (session == null) return state;

                state.HasTrack = true;
                state.SyncSource = "gsmtc";
                state.SourceApp = FormatSourceApp(session.SourceAppUserModelId);
                state.ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                GlobalSystemMediaTransportControlsSessionPlaybackInfo playback = session.GetPlaybackInfo();
                if (playback != null)
                {
                    state.IsPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                }

                GlobalSystemMediaTransportControlsSessionMediaProperties props = await AsTask(session.TryGetMediaPropertiesAsync());
                if (props != null)
                {
                    state.Title = string.IsNullOrWhiteSpace(props.Title) ? "Unknown Track" : props.Title.Trim();
                    state.Artist = string.IsNullOrWhiteSpace(props.Artist)
                        ? (string.IsNullOrWhiteSpace(props.AlbumTitle) ? state.SourceApp : props.AlbumTitle.Trim())
                        : props.Artist.Trim();
                    state.Album = string.IsNullOrWhiteSpace(props.AlbumTitle) ? string.Empty : props.AlbumTitle.Trim();

                    string trackKey = BuildTrackKey(state.Title, state.Artist);
                    state.TrackKey = trackKey;

                    if (!string.Equals(trackKey, _lastArtKey, StringComparison.Ordinal))
                    {
                        _lastArtKey = trackKey;
                        _cachedArtDataUri = await LoadThumbnailDataUriAsync(props.Thumbnail);
                    }
                    state.ArtworkUrl = _cachedArtDataUri;
                }

                GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();
                if (timeline != null)
                {
                    double rawPos = Math.Max(0, timeline.Position.TotalSeconds);
                    double endSec = Math.Max(0, timeline.EndTime.TotalSeconds);
                    state.DurationSec = endSec;

                    double computedPos = rawPos;
                    if (state.IsPlaying)
                    {
                        if (timeline.LastUpdatedTime != DateTimeOffset.MinValue)
                        {
                            double delta = (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds;
                            if (delta >= 0 && delta < 14400)
                            {
                                computedPos = rawPos + delta;
                            }
                            else
                            {
                                computedPos = FallbackClock(state.TrackKey, rawPos, true);
                            }
                        }
                        else
                        {
                            computedPos = FallbackClock(state.TrackKey, rawPos, true);
                        }
                    }
                    else
                    {
                        FallbackClock(state.TrackKey, rawPos, false);
                    }

                    if (endSec > 0 && computedPos > endSec) computedPos = endSec;
                    state.PositionSec = Math.Max(0, computedPos);
                }
            }
            catch
            {
                _manager = null;
            }
            return state;
        }

        private double FallbackClock(string trackKey, double rawPos, bool isPlaying)
        {
            DateTime now = DateTime.UtcNow;
            if (!string.Equals(trackKey, _lastTrackForClock, StringComparison.Ordinal) ||
                Math.Abs(rawPos - _lastRawPositionSec) > 0.35)
            {
                _lastTrackForClock = trackKey;
                _lastRawPositionSec = rawPos;
                _lastRawObservedUtc = now;
                return rawPos;
            }
            if (!isPlaying)
            {
                _lastRawObservedUtc = now;
                return rawPos;
            }
            return rawPos + (now - _lastRawObservedUtc).TotalSeconds;
        }

        public async Task<bool> ControlAsync(string action, double valueSec)
        {
            try
            {
                GlobalSystemMediaTransportControlsSession session = await PickBestSessionAsync();
                if (session == null) return false;

                switch ((action ?? string.Empty).ToLowerInvariant())
                {
                    case "toggle":
                        return await AsTask(session.TryTogglePlayPauseAsync());
                    case "play":
                        return await AsTask(session.TryPlayAsync());
                    case "pause":
                        return await AsTask(session.TryPauseAsync());
                    case "next":
                        return await AsTask(session.TrySkipNextAsync());
                    case "prev":
                        return await AsTask(session.TrySkipPreviousAsync());
                    case "seek":
                        long ticks = TimeSpan.FromSeconds(Math.Max(0, valueSec)).Ticks;
                        return await AsTask(session.TryChangePlaybackPositionAsync(ticks));
                }
            }
            catch { }
            return false;
        }

        private static async Task<string> LoadThumbnailDataUriAsync(IRandomAccessStreamReference thumbRef)
        {
            if (thumbRef == null) return string.Empty;
            try
            {
                using (IRandomAccessStreamWithContentType stream = await AsTask(thumbRef.OpenReadAsync()))
                {
                    if (stream == null || stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
                        return string.Empty;

                    uint len = (uint)stream.Size;
                    byte[] bytes = new byte[len];
                    using (DataReader reader = new DataReader(stream.GetInputStreamAt(0)))
                    {
                        await AsLoadTask(reader.LoadAsync(len));
                        reader.ReadBytes(bytes);
                    }

                    string contentType = string.IsNullOrWhiteSpace(stream.ContentType) ? "image/jpeg" : stream.ContentType;
                    return "data:" + contentType + ";base64," + Convert.ToBase64String(bytes);
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        public static string BuildTrackKey(string title, string artist)
        {
            string t = (title ?? string.Empty).Trim().ToLowerInvariant();
            string a = (artist ?? string.Empty).Trim().ToLowerInvariant();
            return a + " :: " + t;
        }

        private static string FormatSourceApp(string aumid)
        {
            if (string.IsNullOrWhiteSpace(aumid)) return "Media";
            string lower = aumid.ToLowerInvariant();
            if (lower.Contains("youtube")) return "YouTube Music";
            if (lower.Contains("pear")) return "YouTube Music Desktop";
            if (lower.Contains("chrome")) return "Google Chrome";
            if (lower.Contains("msedge")) return "Microsoft Edge";
            if (lower.Contains("brave")) return "Brave";
            if (lower.Contains("spotify")) return "Spotify";
            if (lower.Contains("vlc")) return "VLC";
            int bang = aumid.IndexOf('!');
            string name = bang > 0 ? aumid.Substring(0, bang) : aumid;
            int dot = name.LastIndexOf('.');
            if (dot >= 0 && dot < name.Length - 1) name = name.Substring(dot + 1);
            return name;
        }
    }
}
