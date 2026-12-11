using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using YtmLyrics.Models;

namespace YtmLyrics.Services
{
    public class SnapshotPayload
    {
        public TrackState track { get; set; }
        public LyricsDocument lyrics { get; set; }
        public OverlaySettings overlay { get; set; }
        public ModuleSettings modules { get; set; }
        public AutoMixSettings autoMix { get; set; }
        public AutoMixStatus autoMixStatus { get; set; }
        public int activeLineIndex { get; set; }
    }

    public class SyncCoordinator : IDisposable
    {
        private readonly SettingsService _settings;
        private readonly GsmtcService _gsmtc;
        private readonly LyricsService _lyricsService;

        private readonly object _stateLock = new object();
        private TrackState _currentTrack = new TrackState();
        private LyricsDocument _currentLyrics = new LyricsDocument();
        private ExtensionStatePayload _extPayload;
        private DateTime _extReceivedUtc = DateTime.MinValue;
        private readonly List<PlaybackCommand> _extCommandQueue = new List<PlaybackCommand>();

        private ExtensionStatePayload _builtinPayload;
        private DateTime _builtinReceivedUtc = DateTime.MinValue;
        private AutoMixStatus _autoMixStatus = new AutoMixStatus();

        private TrackState _latestGsmtc = new TrackState();
        private string _activeFetchTrackKey = string.Empty;
        private double _activeFetchDurationSec = 0;
        private CancellationTokenSource _fetchCts;
        private CancellationTokenSource _loopCts;

        private DateTime _lastPosAnchorUtc = DateTime.UtcNow;
        private double _lastPosAnchorSec = 0;
        private double _lastKnownVolume = 1.0;
        private bool _lastKnownMuted = false;

        public event Action<SnapshotPayload> StateChanged;
        public event Action OverlaySettingsChanged;
        public event Action OpenFullAppRequested;
        public event Action OpenKineticRequested;
        public event Action<string, double> BuiltinCommandRequested;
        public event Action<bool?> FullscreenRequested;
        public event Action AutoMixSettingsChanged;
        public event Action AutoMixMixNowRequested;

        public bool IsFullscreen { get; set; }

        public SyncCoordinator(SettingsService settings, GsmtcService gsmtc, LyricsService lyricsService)
        {
            _settings = settings;
            _gsmtc = gsmtc;
            _lyricsService = lyricsService;
        }

        public SettingsService Settings { get { return _settings; } }

        public void Start()
        {
            if (_loopCts != null) return;
            _loopCts = new CancellationTokenSource();
            Task.Run(() => PollLoopAsync(_loopCts.Token));
        }

        private async Task PollLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    TrackState gsmtcState = await _gsmtc.GetCurrentTrackAsync();
                    lock (_stateLock)
                    {
                        _latestGsmtc = gsmtcState;
                    }
                    RecomputeState(false);
                }
                catch { }

                try
                {
                    await Task.Delay(300, ct);
                }
                catch (OperationCanceledException) { break; }
            }
        }

        public List<PlaybackCommand> IngestExtensionState(ExtensionStatePayload payload)
        {
            if (payload == null) return new List<PlaybackCommand>();
            List<PlaybackCommand> cmds;
            lock (_stateLock)
            {
                _extPayload = payload;
                _extReceivedUtc = DateTime.UtcNow;
                cmds = new List<PlaybackCommand>(_extCommandQueue);
                _extCommandQueue.Clear();
            }
            RecomputeState(true);
            return cmds;
        }

        public void IngestBuiltinState(ExtensionStatePayload payload)
        {
            if (payload == null) return;
            lock (_stateLock)
            {
                _builtinPayload = payload;
                _builtinReceivedUtc = DateTime.UtcNow;
            }
            RecomputeState(true);
        }

        public List<PlaybackCommand> PopExtensionCommands()
        {
            lock (_stateLock)
            {
                List<PlaybackCommand> cmds = new List<PlaybackCommand>(_extCommandQueue);
                _extCommandQueue.Clear();
                return cmds;
            }
        }

        private void RecomputeState(bool fromExtension)
        {
            TrackState next = new TrackState();
            bool extFresh;
            TrackState prevTrack;
            bool needLyricsFetch = false;
            TrackState trackToFetch = null;

            lock (_stateLock)
            {
                prevTrack = _currentTrack;
                bool builtinFresh = _builtinPayload != null && (DateTime.UtcNow - _builtinReceivedUtc).TotalSeconds < 3.5;
                extFresh = _extPayload != null && (DateTime.UtcNow - _extReceivedUtc).TotalSeconds < 3.5;

                if (builtinFresh && _builtinPayload.hasTrack)
                {
                    next.HasTrack = true;
                    next.IsPlaying = _builtinPayload.isPlaying;
                    next.Title = string.IsNullOrWhiteSpace(_builtinPayload.title) ? "Unknown Track" : _builtinPayload.title.Trim();
                    next.Artist = string.IsNullOrWhiteSpace(_builtinPayload.artist) ? "YouTube Music" : _builtinPayload.artist.Trim();
                    next.Album = string.IsNullOrWhiteSpace(_builtinPayload.album) ? string.Empty : _builtinPayload.album.Trim();
                    next.VideoId = _builtinPayload.videoId ?? string.Empty;
                    next.ArtworkUrl = !string.IsNullOrWhiteSpace(_builtinPayload.artworkUrl)
                        ? _builtinPayload.artworkUrl
                        : (_latestGsmtc != null && GsmtcService.BuildTrackKey(next.Title, next.Artist) == _latestGsmtc.TrackKey ? _latestGsmtc.ArtworkUrl : string.Empty);
                    next.TrackKey = GsmtcService.BuildTrackKey(next.Title, next.Artist);
                    next.DurationSec = Math.Max(0, _builtinPayload.durationSec);
                    next.PositionSec = Math.Max(0, _builtinPayload.positionSec);
                    next.PlaybackRate = (_builtinPayload.playbackRate > 0.25 && _builtinPayload.playbackRate < 4.0) ? _builtinPayload.playbackRate : 1.0;
                    if (_builtinPayload.volume.HasValue)
                        _lastKnownVolume = Math.Max(0, Math.Min(1, _builtinPayload.volume.Value));
                    if (_builtinPayload.isMuted.HasValue)
                        _lastKnownMuted = _builtinPayload.isMuted.Value;
                    next.Volume = _lastKnownVolume;
                    next.IsMuted = _lastKnownMuted;
                    next.SyncSource = "builtin";
                    next.SourceApp = "YouTube Music (Built-in)";
                    next.ExtensionConnected = true;
                    next.ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }
                else if (extFresh && _extPayload.hasTrack)
                {
                    next.HasTrack = true;
                    next.IsPlaying = _extPayload.isPlaying;
                    next.Title = string.IsNullOrWhiteSpace(_extPayload.title) ? "Unknown Track" : _extPayload.title.Trim();
                    next.Artist = string.IsNullOrWhiteSpace(_extPayload.artist) ? "YouTube Music" : _extPayload.artist.Trim();
                    next.Album = string.IsNullOrWhiteSpace(_extPayload.album) ? string.Empty : _extPayload.album.Trim();
                    next.VideoId = _extPayload.videoId ?? string.Empty;
                    next.ArtworkUrl = !string.IsNullOrWhiteSpace(_extPayload.artworkUrl)
                        ? _extPayload.artworkUrl
                        : (_latestGsmtc != null && GsmtcService.BuildTrackKey(next.Title, next.Artist) == _latestGsmtc.TrackKey ? _latestGsmtc.ArtworkUrl : string.Empty);
                    next.TrackKey = GsmtcService.BuildTrackKey(next.Title, next.Artist);
                    next.DurationSec = Math.Max(0, _extPayload.durationSec);
                    next.PositionSec = Math.Max(0, _extPayload.positionSec);
                    next.PlaybackRate = (_extPayload.playbackRate > 0.25 && _extPayload.playbackRate < 4.0) ? _extPayload.playbackRate : 1.0;
                    next.Volume = _lastKnownVolume;
                    next.IsMuted = _lastKnownMuted;
                    next.SyncSource = "extension";
                    next.SourceApp = "YouTube Music (Extension)";
                    next.ExtensionConnected = true;
                    next.ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }
                else if (_latestGsmtc != null && _latestGsmtc.HasTrack)
                {
                    next = new TrackState
                    {
                        HasTrack = _latestGsmtc.HasTrack,
                        IsPlaying = _latestGsmtc.IsPlaying,
                        TrackKey = _latestGsmtc.TrackKey,
                        Title = _latestGsmtc.Title,
                        Artist = _latestGsmtc.Artist,
                        Album = _latestGsmtc.Album,
                        ArtworkUrl = _latestGsmtc.ArtworkUrl,
                        VideoId = string.Empty,
                        PositionSec = _latestGsmtc.PositionSec,
                        DurationSec = _latestGsmtc.DurationSec,
                        SyncSource = "gsmtc",
                        SourceApp = _latestGsmtc.SourceApp,
                        ExtensionConnected = extFresh,
                        Volume = _lastKnownVolume,
                        IsMuted = _lastKnownMuted,
                        ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    };
                }
                else
                {
                    next.ExtensionConnected = extFresh;
                    next.Volume = _lastKnownVolume;
                    next.IsMuted = _lastKnownMuted;
                    next.ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }

                bool trackChanged = !string.Equals(prevTrack.TrackKey, next.TrackKey, StringComparison.Ordinal) ||
                                    prevTrack.HasTrack != next.HasTrack;

                bool durationSettled = !trackChanged &&
                                       next.HasTrack &&
                                       !string.IsNullOrWhiteSpace(next.TrackKey) &&
                                       next.DurationSec > 10 &&
                                       !string.Equals(_currentLyrics.Source, "override", StringComparison.Ordinal) &&
                                       (_activeFetchDurationSec <= 10 || Math.Abs(_activeFetchDurationSec - next.DurationSec) > 4.5);

                _currentTrack = next;
                _lastPosAnchorSec = next.PositionSec;
                _lastPosAnchorUtc = DateTime.UtcNow;

                if (trackChanged)
                {
                    if (!next.HasTrack || string.IsNullOrWhiteSpace(next.TrackKey))
                    {
                        _activeFetchTrackKey = string.Empty;
                        _activeFetchDurationSec = 0;
                        if (_fetchCts != null) { _fetchCts.Cancel(); _fetchCts = null; }
                        _currentLyrics = new LyricsDocument { Status = "idle" };
                    }
                    else
                    {
                        _activeFetchTrackKey = next.TrackKey;
                        _activeFetchDurationSec = next.DurationSec;
                        if (_fetchCts != null) { _fetchCts.Cancel(); }
                        _fetchCts = new CancellationTokenSource();
                        _currentLyrics = new LyricsDocument
                        {
                            TrackKey = next.TrackKey,
                            Status = "loading"
                        };
                        needLyricsFetch = true;
                        trackToFetch = next;
                    }
                }
                else if (durationSettled)
                {
                    _activeFetchDurationSec = next.DurationSec;
                    if (_fetchCts != null) { _fetchCts.Cancel(); }
                    _fetchCts = new CancellationTokenSource();
                    needLyricsFetch = true;
                    trackToFetch = next;
                }
            }

            if (needLyricsFetch && trackToFetch != null)
            {
                CancellationToken token = _fetchCts.Token;
                Task.Run(() => FetchLyricsAsync(trackToFetch, token));
            }

            // Decide whether to broadcast SSE (track change, play/pause change, seek jump, or extension heartbeat)
            bool significant = fromExtension ||
                               !string.Equals(prevTrack.TrackKey, next.TrackKey, StringComparison.Ordinal) ||
                               prevTrack.HasTrack != next.HasTrack ||
                               prevTrack.IsPlaying != next.IsPlaying ||
                               Math.Abs(prevTrack.PositionSec - next.PositionSec) > 0.65 ||
                               Math.Abs(prevTrack.Volume - next.Volume) > 0.015 ||
                               prevTrack.IsMuted != next.IsMuted ||
                               string.IsNullOrEmpty(prevTrack.ArtworkUrl) != string.IsNullOrEmpty(next.ArtworkUrl);

            if (significant)
            {
                EmitStateChanged();
            }
        }

        private async Task FetchLyricsAsync(TrackState track, CancellationToken ct)
        {
            try
            {
                LyricsDocument doc = await _lyricsService.GetLyricsForTrackAsync(track, ct);
                if (ct.IsCancellationRequested) return;

                lock (_stateLock)
                {
                    if (!string.Equals(_activeFetchTrackKey, track.TrackKey, StringComparison.Ordinal)) return;
                    _currentLyrics = doc;
                }
                EmitStateChanged();
            }
            catch { }
        }

        public SnapshotPayload GetSnapshot()
        {
            lock (_stateLock)
            {
                TrackState t = CloneTrackWithExtrapolation(_currentTrack);
                int activeIdx = ComputeActiveLineIndex(t, _currentLyrics);
                return new SnapshotPayload
                {
                    track = t,
                    lyrics = _currentLyrics,
                    overlay = _settings.Settings.Overlay,
                    modules = _settings.Settings.Modules,
                    autoMix = _settings.Settings.AutoMix,
                    autoMixStatus = _autoMixStatus,
                    activeLineIndex = activeIdx
                };
            }
        }

        private TrackState CloneTrackWithExtrapolation(TrackState src)
        {
            double pos = src.PositionSec;
            double rate = (src.PlaybackRate > 0.25 && src.PlaybackRate < 4.0) ? src.PlaybackRate : 1.0;
            if (src.HasTrack && src.IsPlaying)
            {
                double elapsed = (DateTime.UtcNow - _lastPosAnchorUtc).TotalSeconds;
                if (elapsed > 0 && elapsed < 30)
                {
                    pos = _lastPosAnchorSec + elapsed * rate;
                    if (src.DurationSec > 0 && pos > src.DurationSec) pos = src.DurationSec;
                }
            }

            return new TrackState
            {
                HasTrack = src.HasTrack,
                IsPlaying = src.IsPlaying,
                TrackKey = src.TrackKey,
                Title = src.Title,
                Artist = src.Artist,
                Album = src.Album,
                ArtworkUrl = src.ArtworkUrl,
                VideoId = src.VideoId,
                PositionSec = Math.Max(0, pos),
                DurationSec = src.DurationSec,
                PlaybackRate = rate,
                Volume = src.Volume,
                IsMuted = src.IsMuted,
                SyncSource = src.SyncSource,
                SourceApp = src.SourceApp,
                ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ExtensionConnected = src.ExtensionConnected
            };
        }

        public static int ComputeActiveLineIndex(TrackState track, LyricsDocument doc)
        {
            if (track == null || !track.HasTrack || doc == null || doc.Lines == null || doc.Lines.Count == 0)
                return -1;
            double posMs = track.PositionSec * 1000.0 + doc.OffsetMs + 140.0;
            return LrcParser.FindActiveLineIndex(doc.Lines, posMs);
        }

        public async Task<bool> SendControlAsync(string action, double value)
        {
            bool isVolCmd = string.Equals(action, "volume", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(action, "mute_toggle", StringComparison.OrdinalIgnoreCase);
            bool useBuiltin;
            bool useExtension;
            lock (_stateLock)
            {
                useBuiltin = (_builtinPayload != null && (DateTime.UtcNow - _builtinReceivedUtc).TotalSeconds < 3.5 && _builtinPayload.hasTrack) ||
                             (isVolCmd && BuiltinCommandRequested != null);
                useExtension = !useBuiltin && _extPayload != null && (DateTime.UtcNow - _extReceivedUtc).TotalSeconds < 3.5 && _extPayload.hasTrack;
                if (useExtension)
                {
                    _extCommandQueue.Add(new PlaybackCommand
                    {
                        id = Guid.NewGuid().ToString("N").Substring(0, 8),
                        action = action,
                        value = value
                    });
                }
            }

            if (useBuiltin)
            {
                Action<string, double> handler = BuiltinCommandRequested;
                if (handler != null) handler(action, value);
                if (string.Equals(action, "seek", StringComparison.OrdinalIgnoreCase))
                {
                    lock (_stateLock)
                    {
                        _currentTrack.PositionSec = Math.Max(0, value);
                        _lastPosAnchorSec = _currentTrack.PositionSec;
                        _lastPosAnchorUtc = DateTime.UtcNow;
                    }
                    EmitStateChanged();
                }
                else if (string.Equals(action, "volume", StringComparison.OrdinalIgnoreCase))
                {
                    double clamped = Math.Max(0.0, Math.Min(1.0, value));
                    lock (_stateLock)
                    {
                        _lastKnownVolume = clamped;
                        _lastKnownMuted = clamped <= 0.001;
                        _currentTrack.Volume = _lastKnownVolume;
                        _currentTrack.IsMuted = _lastKnownMuted;
                    }
                    EmitStateChanged();
                }
                else if (string.Equals(action, "mute_toggle", StringComparison.OrdinalIgnoreCase))
                {
                    lock (_stateLock)
                    {
                        _lastKnownMuted = !_lastKnownMuted;
                        _currentTrack.IsMuted = _lastKnownMuted;
                    }
                    EmitStateChanged();
                }
                return true;
            }

            if (useExtension)
            {
                // Optimistically update local clock on seek for snappy UI
                if (string.Equals(action, "seek", StringComparison.OrdinalIgnoreCase))
                {
                    lock (_stateLock)
                    {
                        _currentTrack.PositionSec = Math.Max(0, value);
                        _lastPosAnchorSec = _currentTrack.PositionSec;
                        _lastPosAnchorUtc = DateTime.UtcNow;
                    }
                    EmitStateChanged();
                }
                return true;
            }

            bool ok = await _gsmtc.ControlAsync(action, value);
            if (ok)
            {
                await Task.Delay(80);
                TrackState refreshed = await _gsmtc.GetCurrentTrackAsync();
                lock (_stateLock) { _latestGsmtc = refreshed; }
                RecomputeState(false);
            }
            return ok;
        }

        public async Task<LyricsDocument> SelectLyricsAsync(int lrcLibId, string customLrc, string title, string artist)
        {
            TrackState track;
            lock (_stateLock) { track = _currentTrack; }
            if (track == null || !track.HasTrack) return null;

            TrackOverride existing = _settings.GetOverride(track.TrackKey);
            int offsetMs = existing != null ? existing.OffsetMs : 0;

            TrackOverride ov = new TrackOverride
            {
                TrackKey = track.TrackKey,
                LrcLibId = lrcLibId,
                OffsetMs = offsetMs,
                CustomSyncedLyrics = customLrc,
                MatchedTitle = title,
                MatchedArtist = artist
            };
            _settings.SaveOverride(ov);

            LyricsDocument doc = await _lyricsService.GetLyricsForTrackAsync(track, CancellationToken.None);
            lock (_stateLock)
            {
                if (string.Equals(_currentTrack.TrackKey, track.TrackKey, StringComparison.Ordinal))
                {
                    _currentLyrics = doc;
                }
            }
            EmitStateChanged();
            return doc;
        }

        public LyricsDocument UpdateOffset(int offsetMs, bool relative)
        {
            TrackState track;
            LyricsDocument doc;
            lock (_stateLock)
            {
                track = _currentTrack;
                doc = _currentLyrics;
            }
            if (track == null || !track.HasTrack) return doc;

            int newOffset = relative ? (doc != null ? doc.OffsetMs + offsetMs : offsetMs) : offsetMs;
            newOffset = Math.Max(-45000, Math.Min(45000, newOffset));

            TrackOverride ov = _settings.GetOverride(track.TrackKey) ?? new TrackOverride
            {
                TrackKey = track.TrackKey,
                LrcLibId = doc != null ? doc.LrcLibId : 0,
                MatchedTitle = doc != null ? doc.MatchedTitle : track.Title,
                MatchedArtist = doc != null ? doc.MatchedArtist : track.Artist
            };
            ov.OffsetMs = newOffset;
            _settings.SaveOverride(ov);

            lock (_stateLock)
            {
                if (_currentLyrics != null) _currentLyrics.OffsetMs = newOffset;
                doc = _currentLyrics;
            }
            EmitStateChanged();
            return doc;
        }

        public LyricsDocument SnapFirstLineToNow()
        {
            TrackState liveTrack;
            LyricsDocument doc;
            lock (_stateLock)
            {
                liveTrack = CloneTrackWithExtrapolation(_currentTrack);
                doc = _currentLyrics;
            }
            if (liveTrack == null || !liveTrack.HasTrack || doc == null || doc.Lines == null || doc.Lines.Count == 0)
                return doc;

            int firstLineMs = doc.Lines[0].TimeMs;
            foreach (LyricLine ln in doc.Lines)
            {
                if (!string.IsNullOrWhiteSpace(ln.Text))
                {
                    firstLineMs = ln.TimeMs;
                    break;
                }
            }

            int neededOffsetMs = (int)Math.Round(firstLineMs - (liveTrack.PositionSec * 1000.0));
            return UpdateOffset(neededOffsetMs, false);
        }

        public async Task RefreshLyricsAsync()
        {
            TrackState track;
            lock (_stateLock) { track = _currentTrack; }
            if (track == null || !track.HasTrack) return;

            LyricsDocument doc = await _lyricsService.GetLyricsForTrackAsync(track, CancellationToken.None);
            lock (_stateLock)
            {
                if (string.Equals(_currentTrack.TrackKey, track.TrackKey, StringComparison.Ordinal))
                {
                    _currentLyrics = doc;
                }
            }
            EmitStateChanged();
        }

        public void UpdateOverlaySettings(Action<OverlaySettings> mutator)
        {
            if (mutator == null) return;
            mutator(_settings.Settings.Overlay);
            _settings.SaveSettings();
            if (OverlaySettingsChanged != null) OverlaySettingsChanged();
            EmitStateChanged();
        }

        public void RequestOpenFullApp()
        {
            if (OpenFullAppRequested != null) OpenFullAppRequested();
        }

        public void RequestOpenKinetic()
        {
            if (OpenKineticRequested != null) OpenKineticRequested();
        }

        public void RequestFullscreen(bool? value)
        {
            if (FullscreenRequested != null) FullscreenRequested(value);
        }

        public void IngestAutoMixStatus(AutoMixStatus status)
        {
            if (status == null) return;
            lock (_stateLock)
            {
                _autoMixStatus = status;
            }
            EmitStateChanged();
        }

        public void UpdateModuleSettings(Action<ModuleSettings> mutator)
        {
            if (mutator == null) return;
            mutator(_settings.Settings.Modules);
            _settings.SaveSettings();
            if (AutoMixSettingsChanged != null) AutoMixSettingsChanged();
            EmitStateChanged();
        }

        public void UpdateAutoMixSettings(Action<AutoMixSettings> mutator)
        {
            if (mutator == null) return;
            mutator(_settings.Settings.AutoMix);
            _settings.SaveSettings();
            if (AutoMixSettingsChanged != null) AutoMixSettingsChanged();
            EmitStateChanged();
        }

        public void RequestMixNow()
        {
            if (AutoMixMixNowRequested != null) AutoMixMixNowRequested();
        }

        public void EmitStateChanged()
        {
            Action<SnapshotPayload> handler = StateChanged;
            if (handler != null)
            {
                handler(GetSnapshot());
            }
        }

        public void Dispose()
        {
            if (_loopCts != null) _loopCts.Cancel();
            if (_fetchCts != null) _fetchCts.Cancel();
        }
    }
}
