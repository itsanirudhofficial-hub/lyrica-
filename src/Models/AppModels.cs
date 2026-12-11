using System;
using System.Collections.Generic;

namespace YtmLyrics.Models
{
    public class LyricWord
    {
        public int TimeMs { get; set; }
        public string Text { get; set; }
    }

    public class LyricLine
    {
        public int TimeMs { get; set; }
        public int EndTimeMs { get; set; }
        public string Text { get; set; }
        public List<LyricWord> Words { get; set; }

        public LyricLine()
        {
            Text = string.Empty;
            Words = new List<LyricWord>();
        }
    }

    public class LyricsDocument
    {
        public string TrackKey { get; set; }
        public int LrcLibId { get; set; }
        public string MatchedTitle { get; set; }
        public string MatchedArtist { get; set; }
        public string MatchedAlbum { get; set; }
        public double MatchedDuration { get; set; }
        public string Status { get; set; } // "idle", "loading", "synced", "plain", "instrumental", "not_found"
        public string Source { get; set; } // "lrclib", "cache", "override"
        public string PlainLyrics { get; set; }
        public string RawLrc { get; set; }
        public bool IsInstrumental { get; set; }
        public bool HasWordTiming { get; set; }
        public int OffsetMs { get; set; }
        public List<LyricLine> Lines { get; set; }

        public LyricsDocument()
        {
            TrackKey = string.Empty;
            MatchedTitle = string.Empty;
            MatchedArtist = string.Empty;
            MatchedAlbum = string.Empty;
            Status = "idle";
            Source = string.Empty;
            PlainLyrics = string.Empty;
            RawLrc = string.Empty;
            Lines = new List<LyricLine>();
        }
    }

    public class LyricsSearchCandidate
    {
        public int id { get; set; }
        public string trackName { get; set; }
        public string artistName { get; set; }
        public string albumName { get; set; }
        public double duration { get; set; }
        public bool instrumental { get; set; }
        public string plainLyrics { get; set; }
        public string syncedLyrics { get; set; }
        public bool hasSynced { get; set; }
    }

    public class TrackState
    {
        public bool HasTrack { get; set; }
        public bool IsPlaying { get; set; }
        public string TrackKey { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Album { get; set; }
        public string ArtworkUrl { get; set; }
        public string VideoId { get; set; }
        public double PositionSec { get; set; }
        public double DurationSec { get; set; }
        public double PlaybackRate { get; set; }
        public double Volume { get; set; }
        public bool IsMuted { get; set; }
        public string SyncSource { get; set; } // "extension", "gsmtc", "none"
        public string SourceApp { get; set; }
        public long ServerTimestampMs { get; set; }
        public bool ExtensionConnected { get; set; }

        public TrackState()
        {
            TrackKey = string.Empty;
            Title = "Nothing Playing";
            Artist = "Play a song on YouTube Music";
            Album = string.Empty;
            ArtworkUrl = string.Empty;
            VideoId = string.Empty;
            SyncSource = "none";
            SourceApp = string.Empty;
            PlaybackRate = 1.0;
            Volume = 1.0;
            IsMuted = false;
        }
    }

    public class ExtensionStatePayload
    {
        public bool hasTrack { get; set; }
        public bool isPlaying { get; set; }
        public string title { get; set; }
        public string artist { get; set; }
        public string album { get; set; }
        public string artworkUrl { get; set; }
        public string videoId { get; set; }
        public double positionSec { get; set; }
        public double durationSec { get; set; }
        public double playbackRate { get; set; }
        public double? volume { get; set; }
        public bool? isMuted { get; set; }
        public long clientTimestampMs { get; set; }
    }

    public class PlaybackCommand
    {
        public string id { get; set; }
        public string action { get; set; } // "toggle", "play", "pause", "next", "prev", "seek"
        public double value { get; set; }
    }

    public class OverlaySettings
    {
        public bool Visible { get; set; }
        public bool ClickThrough { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double FontSize { get; set; }
        public double Opacity { get; set; }
        public bool ShowNextLine { get; set; }

        public OverlaySettings()
        {
            Visible = true;
            ClickThrough = false;
            Left = -1; // -1 = auto center bottom
            Top = -1;
            Width = 640;
            FontSize = 20;
            Opacity = 0.88;
            ShowNextLine = true;
        }
    }

    public class ModuleSettings
    {
        public bool EdgeLighting { get; set; }
        public bool KineticClock { get; set; }
        public bool AutoMix { get; set; }
        public bool LiteMode { get; set; }

        public ModuleSettings()
        {
            EdgeLighting = true;
            KineticClock = true;
            AutoMix = true;
            LiteMode = false;
        }
    }

    public class AutoMixSettings
    {
        public bool Enabled { get; set; }
        public string Style { get; set; } // "dj_bend", "smooth", "tight"
        public double FadeSeconds { get; set; }
        public bool TrimSilence { get; set; }
        public bool TempoBend { get; set; }

        public AutoMixSettings()
        {
            Enabled = true;
            Style = "dj_bend";
            FadeSeconds = 5.0;
            TrimSilence = true;
            TempoBend = true;
        }
    }

    public class AutoMixStatus
    {
        public string phase { get; set; } // "idle", "armed", "fading_out", "fading_in"
        public string nextTitle { get; set; }
        public string nextArtist { get; set; }
        public string nextArtworkUrl { get; set; }
        public double progress { get; set; }
        public double remainingSec { get; set; }

        public AutoMixStatus()
        {
            phase = "idle";
            nextTitle = string.Empty;
            nextArtist = string.Empty;
            nextArtworkUrl = string.Empty;
        }
    }

    public class AppSettings
    {
        public int Port { get; set; }
        public bool LaunchAppOnStart { get; set; }
        public OverlaySettings Overlay { get; set; }
        public ModuleSettings Modules { get; set; }
        public AutoMixSettings AutoMix { get; set; }

        public AppSettings()
        {
            Port = 41937;
            LaunchAppOnStart = true;
            Overlay = new OverlaySettings();
            Modules = new ModuleSettings();
            AutoMix = new AutoMixSettings();
        }
    }

    public class TrackOverride
    {
        public string TrackKey { get; set; }
        public int LrcLibId { get; set; }
        public int OffsetMs { get; set; }
        public string CustomSyncedLyrics { get; set; }
        public string MatchedTitle { get; set; }
        public string MatchedArtist { get; set; }
    }
}
