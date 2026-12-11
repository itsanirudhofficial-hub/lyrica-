using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using YtmLyrics.Models;

namespace YtmLyrics.Services
{
    public class SettingsService
    {
        private readonly string _dataDir;
        private readonly string _settingsPath;
        private readonly string _overridesPath;
        private readonly object _lock = new object();
        private readonly JavaScriptSerializer _json;

        public AppSettings Settings { get; private set; }
        private Dictionary<string, TrackOverride> _overrides;

        public SettingsService(string rootDir)
        {
            _dataDir = Path.Combine(rootDir, "data");
            Directory.CreateDirectory(_dataDir);
            _settingsPath = Path.Combine(_dataDir, "settings.json");
            _overridesPath = Path.Combine(_dataDir, "overrides.json");
            _json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
            Settings = LoadSettings();
            _overrides = LoadOverrides();
        }

        public string DataDir { get { return _dataDir; } }

        private AppSettings LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    string raw = File.ReadAllText(_settingsPath);
                    AppSettings loaded = _json.Deserialize<AppSettings>(raw);
                    if (loaded != null)
                    {
                        if (loaded.Overlay == null) loaded.Overlay = new OverlaySettings();
                        if (loaded.Modules == null) loaded.Modules = new ModuleSettings();
                        if (loaded.AutoMix == null) loaded.AutoMix = new AutoMixSettings();
                        if (string.IsNullOrWhiteSpace(loaded.AutoMix.Style)) loaded.AutoMix.Style = "dj_bend";
                        if (loaded.AutoMix.FadeSeconds < 1.5) loaded.AutoMix.FadeSeconds = 5.0;
                        if (loaded.Port <= 0) loaded.Port = 41937;
                        if (loaded.Overlay.Width < 320) loaded.Overlay.Width = 640;
                        if (loaded.Overlay.FontSize < 12) loaded.Overlay.FontSize = 20;
                        if (loaded.Overlay.Opacity < 0.2) loaded.Overlay.Opacity = 0.88;
                        return loaded;
                    }
                }
            }
            catch { }
            return new AppSettings();
        }

        public void SaveSettings()
        {
            lock (_lock)
            {
                try
                {
                    File.WriteAllText(_settingsPath, _json.Serialize(Settings));
                }
                catch { }
            }
        }

        private Dictionary<string, TrackOverride> LoadOverrides()
        {
            try
            {
                if (File.Exists(_overridesPath))
                {
                    string raw = File.ReadAllText(_overridesPath);
                    Dictionary<string, TrackOverride> dict = _json.Deserialize<Dictionary<string, TrackOverride>>(raw);
                    if (dict != null) return dict;
                }
            }
            catch { }
            return new Dictionary<string, TrackOverride>(StringComparer.OrdinalIgnoreCase);
        }

        public TrackOverride GetOverride(string trackKey)
        {
            if (string.IsNullOrEmpty(trackKey)) return null;
            lock (_lock)
            {
                TrackOverride ov;
                if (_overrides.TryGetValue(trackKey, out ov)) return ov;
                return null;
            }
        }

        public void SaveOverride(TrackOverride ov)
        {
            if (ov == null || string.IsNullOrEmpty(ov.TrackKey)) return;
            lock (_lock)
            {
                _overrides[ov.TrackKey] = ov;
                try
                {
                    File.WriteAllText(_overridesPath, _json.Serialize(_overrides));
                }
                catch { }
            }
        }
    }
}
