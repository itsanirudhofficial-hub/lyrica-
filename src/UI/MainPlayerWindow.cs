using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using YtmLyrics.Models;
using YtmLyrics.Services;

namespace YtmLyrics.UI
{
    public enum PlayerLayoutMode
    {
        Split,
        MusicOnly,
        LyricsOnly,
        Kinetic
    }

    public class MainPlayerWindow : Window
    {
        private readonly SyncCoordinator _coordinator;
        private readonly string _rootDir;
        private readonly string _profileDir;
        private readonly int _port;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

        private CoreWebView2Environment _wvEnv;
        private WebView2 _ytmWebView;
        private WebView2 _ytmDeckB;
        private WebView2 _lyricsWebView;

        private string _deckBLoadingVideoId = string.Empty;
        private string _deckBReadyVideoId = string.Empty;
        private string _pendingDeckBVideoId = string.Empty;
        private bool _deckBInitializing = false;
        private bool _deckBPlayingOverlap = false;
        private bool _handoverInProgress = false;
        private bool _deckAParkedForHandover = false;
        private double _deckBLastTime = 0;
        private double _handoverTargetSec = -1;
        private double _handoverOrigVol = 1.0;
        private DateTime _lastDeckBStatePushUtc = DateTime.MinValue;
        private bool _isLowSpec = false;

        private Border _topChrome;
        private Grid _contentGrid;
        private ColumnDefinition _colYtm;
        private ColumnDefinition _colSplit;
        private ColumnDefinition _colLyrics;
        private GridSplitter _splitter;

        private Button _btnSplit;
        private Button _btnMusicOnly;
        private Button _btnLyricsOnly;
        private Button _btnKinetic;
        private Button _btnMiniOverlay;

        private PlayerLayoutMode _mode = PlayerLayoutMode.Split;
        private bool _isFullscreen = false;
        private WindowState _prevWindowState = WindowState.Normal;
        private WindowStyle _prevWindowStyle = WindowStyle.SingleBorderWindow;
        private ResizeMode _prevResizeMode = ResizeMode.CanResize;
        private bool _allowClose = false;
        private bool _ytmReady = false;
        private bool _deckBReady = false;
        private bool _lyricsReady = false;

        public MainPlayerWindow(SyncCoordinator coordinator, string assetRoot, string dataDir, int port)
        {
            _coordinator = coordinator;
            _rootDir = string.IsNullOrEmpty(assetRoot)
                ? (Path.GetDirectoryName(dataDir) ?? AppDomain.CurrentDomain.BaseDirectory)
                : assetRoot;
            _profileDir = Path.Combine(dataDir, "webview2-profile");
            _port = port;

            Title = "Lyrica — YouTube Music Player";
            Width = 1360;
            Height = 840;
            MinWidth = 860;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(10, 11, 16));
            long memMb = YtmLyrics.Interop.Win32Api.GetTotalPhysicalMemoryMb();
            _isLowSpec = (memMb > 0 && memMb <= 6144) || _coordinator.Settings.Settings.Modules.LiteMode;
            TryApplyWindowIcon();

            BuildLayout();

            Loaded += async (s, e) => await InitializeWebViewsAsync();
            Closing += (s, e) =>
            {
                if (!_allowClose)
                {
                    e.Cancel = true;
                    Hide();
                    if (_lyricsReady && _lyricsWebView != null && _lyricsWebView.CoreWebView2 != null)
                        SetWebViewMemory(_lyricsWebView.CoreWebView2, true, true);
                    if (_ytmReady && _ytmWebView != null && _ytmWebView.CoreWebView2 != null)
                        SetWebViewMemory(_ytmWebView.CoreWebView2, true, false);
                }
            };
            PreviewKeyDown += OnWindowKeyDown;

            _coordinator.BuiltinCommandRequested += OnBuiltinCommand;
            _coordinator.AutoMixSettingsChanged += PushAutoMixConfigToWebView;
            _coordinator.AutoMixMixNowRequested += TriggerAutoMixNow;
            _coordinator.FullscreenRequested += (val) => Dispatcher.BeginInvoke(new Action(() =>
            {
                SetFullscreen(val.HasValue ? val.Value : !_isFullscreen);
            }));
            _coordinator.OverlaySettingsChanged += () => Dispatcher.BeginInvoke(new Action(UpdateOverlayButtonState));
            UpdateOverlayButtonState();
        }

        private void TryApplyWindowIcon()
        {
            try
            {
                string icoPath = Path.Combine(_rootDir, "assets", "app-icon.ico");
                string pngPath = Path.Combine(_rootDir, "assets", "app-icon.png");
                string path = File.Exists(icoPath) ? icoPath : (File.Exists(pngPath) ? pngPath : null);
                if (path != null)
                {
                    Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(path, UriKind.Absolute));
                }
            }
            catch { }
        }

        public void ForceClose()
        {
            _allowClose = true;
            try { if (_ytmWebView != null) _ytmWebView.Dispose(); } catch { }
            try { if (_ytmDeckB != null) _ytmDeckB.Dispose(); } catch { }
            try { if (_lyricsWebView != null) _lyricsWebView.Dispose(); } catch { }
            Close();
        }

        public void ShowAndSelectMode(PlayerLayoutMode mode)
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Focus();
            SetLayoutMode(mode);
        }

        private void BuildLayout()
        {
            Grid root = new Grid { Background = new SolidColorBrush(Color.FromRgb(13, 14, 20)) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Top Chrome Bar (3 Apple Glass Pill Clusters)
            _topChrome = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(13, 14, 20)),
                Padding = new Thickness(14, 10, 14, 10)
            };

            Grid bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Left Apple Glass Cluster: Brand + History Nav
            Border leftCluster = MakeGlassCluster();
            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement badge;
            string badgePng = Path.Combine(_rootDir, "assets", "app-icon.png");
            if (File.Exists(badgePng))
            {
                Image iconImg = new Image
                {
                    Width = 26,
                    Height = 26,
                    Margin = new Thickness(2, 0, 8, 0),
                    Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(badgePng, UriKind.Absolute)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
                badge = iconImg;
            }
            else
            {
                badge = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Color.FromRgb(215, 0, 58)),
                    Margin = new Thickness(2, 0, 8, 0),
                    Child = new TextBlock
                    {
                        Text = "♪",
                        Foreground = Brushes.White,
                        FontWeight = FontWeights.Bold,
                        FontSize = 14,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
            }
            TextBlock brandTxt = new TextBlock
            {
                Text = "Lyrica",
                Foreground = new SolidColorBrush(Color.FromRgb(245, 246, 250)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };

            left.Children.Add(badge);
            left.Children.Add(brandTxt);
            left.Children.Add(MakeChromeBtn("‹", "Back", () => { if (_ytmReady && _ytmWebView.CanGoBack) _ytmWebView.GoBack(); }, 28, 16, 4));
            left.Children.Add(MakeChromeBtn("›", "Forward", () => { if (_ytmReady && _ytmWebView.CanGoForward) _ytmWebView.GoForward(); }, 28, 16, 4));
            left.Children.Add(MakeChromeBtn("↻", "Reload YouTube Music", () => { if (_ytmReady) _ytmWebView.Reload(); }, 28, 14, 4));
            left.Children.Add(MakeChromeBtn("Home", "YouTube Music Home", () =>
            {
                if (_ytmReady) _ytmWebView.CoreWebView2.Navigate("https://music.youtube.com/");
            }, 56, 12, 10));
            left.Children.Add(MakeChromeBtn("Sign In", "Sign in to your YouTube Music Premium account", () =>
            {
                if (_ytmReady) _ytmWebView.CoreWebView2.Navigate("https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fmusic.youtube.com%2F");
            }, 64, 12, 10));
            leftCluster.Child = left;

            Grid.SetColumn(leftCluster, 0);
            bar.Children.Add(leftCluster);

            // Center Apple Glass Cluster: Layout Switcher
            Border segWrap = MakeGlassCluster();
            segWrap.HorizontalAlignment = HorizontalAlignment.Center;
            StackPanel seg = new StackPanel { Orientation = Orientation.Horizontal };
            _btnSplit = MakeModeBtn("Split View", () => SetLayoutMode(PlayerLayoutMode.Split));
            _btnMusicOnly = MakeModeBtn("YouTube Music", () => SetLayoutMode(PlayerLayoutMode.MusicOnly));
            _btnLyricsOnly = MakeModeBtn("Full Lyrics", () => SetLayoutMode(PlayerLayoutMode.LyricsOnly));
            _btnKinetic = MakeModeBtn("Kinetic ⚡", () => SetLayoutMode(PlayerLayoutMode.Kinetic));
            seg.Children.Add(_btnSplit);
            seg.Children.Add(_btnMusicOnly);
            seg.Children.Add(_btnLyricsOnly);
            seg.Children.Add(_btnKinetic);
            segWrap.Child = seg;

            Grid.SetColumn(segWrap, 1);
            bar.Children.Add(segWrap);

            // Right Apple Glass Cluster: Overlay + Fullscreen
            Border rightCluster = MakeGlassCluster();
            StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _btnMiniOverlay = MakeChromeBtn("Mini Overlay", "Toggle always-on-top floating lyrics (Ctrl+Alt+Y)", () =>
            {
                _coordinator.UpdateOverlaySettings(o => o.Visible = !o.Visible);
            }, 90, 12, 11);
            _btnMiniOverlay.Margin = new Thickness(0);
            Button btnFs = MakeChromeBtn("Fullscreen", "Toggle Fullscreen (F11)", ToggleFullscreen, 82, 12, 11);
            right.Children.Add(_btnMiniOverlay);
            right.Children.Add(btnFs);
            rightCluster.Child = right;

            Grid.SetColumn(rightCluster, 2);
            bar.Children.Add(rightCluster);

            _topChrome.Child = bar;
            Grid.SetRow(_topChrome, 0);
            root.Children.Add(_topChrome);

            // Content Area (Two WebView2 panes + Splitter)
            _contentGrid = new Grid();
            _colYtm = new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) };
            _colSplit = new ColumnDefinition { Width = new GridLength(5) };
            _colLyrics = new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) };
            _contentGrid.ColumnDefinitions.Add(_colYtm);
            _contentGrid.ColumnDefinitions.Add(_colSplit);
            _contentGrid.ColumnDefinitions.Add(_colLyrics);

            _ytmWebView = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(10, 11, 16) };
            Grid.SetColumn(_ytmWebView, 0);

            _splitter = new GridSplitter
            {
                Width = 5,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = new SolidColorBrush(Color.FromRgb(22, 24, 34)),
                ShowsPreview = false
            };
            Grid.SetColumn(_splitter, 1);

            _lyricsWebView = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(9, 10, 15) };
            Grid.SetColumn(_lyricsWebView, 2);

            _contentGrid.Children.Add(_ytmWebView);
            _contentGrid.Children.Add(_splitter);
            _contentGrid.Children.Add(_lyricsWebView);

            Grid.SetRow(_contentGrid, 1);
            root.Children.Add(_contentGrid);

            // Hidden Deck B for Dual-Deck overlapping AutoMix pre-buffering
            _ytmDeckB = new WebView2
            {
                Width = 1,
                Height = 1,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(10, 11, 16)
            };
            Panel.SetZIndex(_ytmDeckB, -1);
            Grid.SetRow(_ytmDeckB, 1);
            root.Children.Add(_ytmDeckB);

            Content = root;
            ApplyModeColumns();
        }

        private async Task InitializeWebViewsAsync()
        {
            try
            {
                Directory.CreateDirectory(_profileDir);
                string extraArgs = _isLowSpec
                    ? "--disable-blink-features=AutomationControlled --disable-gpu --enable-low-end-device-mode --disable-features=BackForwardCache,Translate,MediaRouter,OptimizationHints,InterestFeedContentSuggestions,LiveCaption,SpellCheck --disable-background-networking --disable-component-update --disable-sync --no-pings --disk-cache-size=16777216 --media-cache-size=8388608 --js-flags=\"--max-old-space-size=64\""
                    : "--disable-blink-features=AutomationControlled --enable-low-end-device-mode --disable-features=BackForwardCache,Translate,MediaRouter,OptimizationHints,InterestFeedContentSuggestions,LiveCaption --disable-background-networking --disk-cache-size=25165824 --media-cache-size=16777216 --js-flags=\"--max-old-space-size=96\"";
                CoreWebView2EnvironmentOptions opts = new CoreWebView2EnvironmentOptions(extraArgs);
                _wvEnv = await CoreWebView2Environment.CreateAsync(null, _profileDir, opts);

                await _ytmWebView.EnsureCoreWebView2Async(_wvEnv);
                ConfigureYtmWebView(_ytmWebView.CoreWebView2);
                _ytmReady = true;
                _ytmWebView.CoreWebView2.Navigate("https://music.youtube.com/");

                await _lyricsWebView.EnsureCoreWebView2Async(_wvEnv);
                ConfigureLyricsWebView(_lyricsWebView.CoreWebView2);
                _lyricsReady = true;
                string lyricsUrl = "http://127.0.0.1:" + _port + "/" + (_isLowSpec ? "?lite=1" : "");
                _lyricsWebView.CoreWebView2.Navigate(lyricsUrl);

                // Apply initial mode memory targets cleanly; Deck B is initialized lazily only when AutoMix preloads
                ApplyModeColumns();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to initialize WebView2: " + ex.Message, "Lyrica", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void SetWebViewMemory(CoreWebView2 core, bool lowMemory, bool suspend)
        {
            if (core == null) return;
            try
            {
                if (!suspend && core.IsSuspended)
                {
                    core.Resume();
                }
                core.MemoryUsageTargetLevel = lowMemory
                    ? CoreWebView2MemoryUsageTargetLevel.Low
                    : CoreWebView2MemoryUsageTargetLevel.Normal;
                if (suspend && !core.IsSuspended && !core.IsDocumentPlayingAudio)
                {
                    await core.TrySuspendAsync();
                }
            }
            catch { }
        }

        private async Task EnsureDeckBInitializedAsync()
        {
            if (_deckBReady || _deckBInitializing || _wvEnv == null || _ytmDeckB == null) return;
            _deckBInitializing = true;
            try
            {
                await _ytmDeckB.EnsureCoreWebView2Async(_wvEnv);
                ConfigureDeckBWebView(_ytmDeckB.CoreWebView2);
                _deckBReady = true;
            }
            catch { }
            finally
            {
                _deckBInitializing = false;
            }

            if (_deckBReady && !string.IsNullOrEmpty(_pendingDeckBVideoId))
            {
                string nextVid = _pendingDeckBVideoId;
                _pendingDeckBVideoId = string.Empty;
                PreloadDeckB(nextVid);
            }
        }

        private void ConfigureYtmWebView(CoreWebView2 core)
        {
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;

            core.WebMessageReceived += (s, e) =>
            {
                try
                {
                    string raw = e.TryGetWebMessageAsString();
                    if (string.IsNullOrWhiteSpace(raw)) return;
                    if (raw == "__key:F11")
                    {
                        Dispatcher.BeginInvoke(new Action(ToggleFullscreen));
                        return;
                    }
                    if (raw == "__key:Escape")
                    {
                        Dispatcher.BeginInvoke(new Action(() => { if (_isFullscreen) SetFullscreen(false); }));
                        return;
                    }
                    if (raw.Contains("\"__type\":\"automix_preload\""))
                    {
                        Dictionary<string, object> d = _json.Deserialize<Dictionary<string, object>>(raw);
                        string vid = d != null && d.ContainsKey("videoId") ? Convert.ToString(d["videoId"]) : "";
                        Dispatcher.BeginInvoke(new Action(() => PreloadDeckB(vid)));
                        return;
                    }
                    if (raw.Contains("\"__type\":\"automix_overlap_start\""))
                    {
                        Dictionary<string, object> d = _json.Deserialize<Dictionary<string, object>>(raw);
                        string vid = d != null && d.ContainsKey("videoId") ? Convert.ToString(d["videoId"]) : "";
                        double vol = d != null && d.ContainsKey("origVol") ? Convert.ToDouble(d["origVol"]) : 1.0;
                        double dur = d != null && d.ContainsKey("fadeSec") ? Convert.ToDouble(d["fadeSec"]) : 5.0;
                        bool bend = d != null && d.ContainsKey("tempoBend") && Convert.ToBoolean(d["tempoBend"]);
                        Dispatcher.BeginInvoke(new Action(() => StartDeckBOverlap(vid, vol, dur, bend)));
                        return;
                    }
                    if (raw.Contains("\"__type\":\"automix_cancel_deckb\""))
                    {
                        Dispatcher.BeginInvoke(new Action(ResetDeckB));
                        return;
                    }
                    if (raw.Contains("\"__type\":\"automix_request_handover\""))
                    {
                        Dictionary<string, object> d = _json.Deserialize<Dictionary<string, object>>(raw);
                        double vol = d != null && d.ContainsKey("origVol") ? Convert.ToDouble(d["origVol"]) : 1.0;
                        Dispatcher.BeginInvoke(new Action(() => PrepareDeckAHandover(vol)));
                        return;
                    }
                    if (raw.Contains("\"__type\":\"automix_decka_parked\""))
                    {
                        Dispatcher.BeginInvoke(new Action(() => { _deckAParkedForHandover = true; }));
                        return;
                    }
                    if (raw.Contains("\"__type\":\"automix\""))
                    {
                        AutoMixStatus amStatus = _json.Deserialize<AutoMixStatus>(raw);
                        _coordinator.IngestAutoMixStatus(amStatus);
                        return;
                    }
                    ExtensionStatePayload payload = _json.Deserialize<ExtensionStatePayload>(raw);
                    _coordinator.IngestBuiltinState(payload);
                }
                catch { }
            };

            // Handle Google OAuth / Sign-In popups sharing the exact same WebView2 environment
            core.NewWindowRequested += (s, e) =>
            {
                string uri = e.Uri ?? string.Empty;
                if (uri.IndexOf("accounts.google.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    uri.IndexOf("youtube.com", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    CoreWebView2Deferral def = e.GetDeferral();
                    Dispatcher.BeginInvoke(new Action(async () =>
                    {
                        try
                        {
                            Window popup = new Window
                            {
                                Title = "Sign in — YouTube Music",
                                Width = 540,
                                Height = 700,
                                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                                Owner = this,
                                Background = new SolidColorBrush(Color.FromRgb(18, 19, 26))
                            };
                            WebView2 pv = new WebView2();
                            popup.Content = pv;
                            popup.Show();
                            await pv.EnsureCoreWebView2Async(_wvEnv);
                            pv.CoreWebView2.WindowCloseRequested += (ps, pe) => popup.Close();
                            e.NewWindow = pv.CoreWebView2;
                            e.Handled = true;
                            popup.Closed += (ps, pe) => { try { pv.Dispose(); } catch { } };
                        }
                        catch { }
                        finally { def.Complete(); }
                    }));
                }
                else
                {
                    e.Handled = true;
                    Uri parsed;
                    if (Uri.TryCreate(uri, UriKind.Absolute, out parsed) &&
                        (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = parsed.AbsoluteUri, UseShellExecute = true }); } catch { }
                    }
                }
            };

            core.NavigationCompleted += (s, e) => PushAutoMixConfigToWebView();
            core.AddScriptToExecuteOnDocumentCreatedAsync(GetYtmSyncScript());
            core.AddScriptToExecuteOnDocumentCreatedAsync(GetAutoMixScript());
        }

        private void ConfigureDeckBWebView(CoreWebView2 core)
        {
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += (s, e) =>
            {
                try
                {
                    string raw = e.TryGetWebMessageAsString();
                    if (string.IsNullOrWhiteSpace(raw)) return;
                    Dictionary<string, object> d = _json.Deserialize<Dictionary<string, object>>(raw);
                    if (d == null || !d.ContainsKey("__type")) return;
                    string tp = Convert.ToString(d["__type"]);
                    if (tp == "deckb_ready")
                    {
                        string vid = d.ContainsKey("videoId") ? Convert.ToString(d["videoId"]) : "";
                        if (!System.Text.RegularExpressions.Regex.IsMatch(vid, "^[A-Za-z0-9_-]{1,32}$")) return;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (vid == _deckBLoadingVideoId)
                            {
                                _deckBReadyVideoId = vid;
                                if (_ytmReady && _ytmWebView != null && _ytmWebView.CoreWebView2 != null)
                                {
                                    _ytmWebView.CoreWebView2.ExecuteScriptAsync("if (window.__ytmSetDeckBReady) window.__ytmSetDeckBReady('" + vid + "');");
                                }
                            }
                        }));
                    }
                    else if (tp == "deckb_tick")
                    {
                        string vid = d.ContainsKey("videoId") ? Convert.ToString(d["videoId"]) : "";
                        double ct = d.ContainsKey("currentTime") ? Convert.ToDouble(d["currentTime"]) : 0;
                        double dur = d.ContainsKey("durationSec") ? Convert.ToDouble(d["durationSec"]) : 0;
                        double rate = d.ContainsKey("playbackRate") ? Convert.ToDouble(d["playbackRate"]) : 1.0;
                        string title = d.ContainsKey("title") ? Convert.ToString(d["title"]) : "";
                        string artist = d.ContainsKey("artist") ? Convert.ToString(d["artist"]) : "";
                        string album = d.ContainsKey("album") ? Convert.ToString(d["album"]) : "";
                        string art = d.ContainsKey("artworkUrl") ? Convert.ToString(d["artworkUrl"]) : "";

                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (string.IsNullOrEmpty(_deckBReadyVideoId) || !string.Equals(vid, _deckBReadyVideoId, StringComparison.Ordinal))
                                return;

                            _deckBLastTime = ct;

                            if (_deckBPlayingOverlap && _handoverInProgress && !string.IsNullOrWhiteSpace(title) && dur > 0)
                            {
                                DateTime nowUtc = DateTime.UtcNow;
                                if ((nowUtc - _lastDeckBStatePushUtc).TotalMilliseconds >= 180)
                                {
                                    _lastDeckBStatePushUtc = nowUtc;
                                    _coordinator.IngestBuiltinState(new ExtensionStatePayload
                                    {
                                        hasTrack = true,
                                        isPlaying = true,
                                        title = title,
                                        artist = artist,
                                        album = album,
                                        artworkUrl = art,
                                        videoId = vid,
                                        positionSec = ct,
                                        durationSec = dur,
                                        playbackRate = rate,
                                        clientTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                                    });
                                }
                            }

                            if (_handoverTargetSec > 0 && _deckAParkedForHandover && ct >= _handoverTargetSec)
                            {
                                double vol = _handoverOrigVol;
                                _handoverTargetSec = -1;
                                _handoverInProgress = false;
                                _deckAParkedForHandover = false;
                                string jsA = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                                    "if (window.__ytmFinishHandover) window.__ytmFinishHandover({0}, {1});", vol, ct);
                                if (_ytmReady && _ytmWebView != null && _ytmWebView.CoreWebView2 != null)
                                    _ytmWebView.CoreWebView2.ExecuteScriptAsync(jsA);
                                if (_deckBReady && _ytmDeckB != null && _ytmDeckB.CoreWebView2 != null)
                                    _ytmDeckB.CoreWebView2.ExecuteScriptAsync("if (window.__deckBHandoverStop) window.__deckBHandoverStop();");
                                _deckBPlayingOverlap = false;
                                Task.Delay(300).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    if (!_deckBPlayingOverlap) ResetDeckB();
                                })));
                            }
                        }));
                    }
                }
                catch { }
            };
            core.AddScriptToExecuteOnDocumentCreatedAsync(GetDeckBScript());
        }

        private void PreloadDeckB(string videoId)
        {
            if (string.IsNullOrWhiteSpace(videoId)) return;
            if (!System.Text.RegularExpressions.Regex.IsMatch(videoId, "^[A-Za-z0-9_-]{1,32}$")) return;
            if (_deckBPlayingOverlap || videoId == _deckBLoadingVideoId) return;

            if (!_deckBReady)
            {
                _pendingDeckBVideoId = videoId;
                Task initTask = EnsureDeckBInitializedAsync();
                return;
            }
            if (_ytmDeckB == null || _ytmDeckB.CoreWebView2 == null) return;

            SetWebViewMemory(_ytmDeckB.CoreWebView2, false, false);
            _deckBLoadingVideoId = videoId;
            _deckBReadyVideoId = string.Empty;
            _deckBLastTime = 0;
            _handoverTargetSec = -1;
            _handoverInProgress = false;
            _deckAParkedForHandover = false;
            _ytmDeckB.CoreWebView2.Navigate("https://music.youtube.com/watch?v=" + Uri.EscapeDataString(videoId));
        }

        private void StartDeckBOverlap(string videoId, double origVol, double fadeSec, bool tempoBend)
        {
            if (!_deckBReady || string.IsNullOrWhiteSpace(videoId) || _deckBReadyVideoId != videoId) return;
            _deckBPlayingOverlap = true;
            _handoverTargetSec = -1;
            _handoverInProgress = false;
            _deckAParkedForHandover = false;
            SetWebViewMemory(_ytmDeckB.CoreWebView2, false, false);
            string js = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "if (window.__deckBStart) window.__deckBStart({0}, {1}, {2});",
                origVol, fadeSec, tempoBend ? "true" : "false");
            _ytmDeckB.CoreWebView2.ExecuteScriptAsync(js);
        }

        private void PrepareDeckAHandover(double origVol)
        {
            if (!_ytmReady) return;
            _handoverOrigVol = origVol;
            _handoverInProgress = true;
            _deckAParkedForHandover = false;
            double target = Math.Max(0.8, _deckBLastTime + 0.65);
            _handoverTargetSec = target;
            string js = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "if (window.__ytmPrepareHandover) window.__ytmPrepareHandover({0});", target);
            _ytmWebView.CoreWebView2.ExecuteScriptAsync(js);
        }

        private void ResetDeckB()
        {
            _deckBPlayingOverlap = false;
            _deckBLoadingVideoId = string.Empty;
            _deckBReadyVideoId = string.Empty;
            _pendingDeckBVideoId = string.Empty;
            _deckBLastTime = 0;
            _handoverTargetSec = -1;
            _handoverInProgress = false;
            _deckAParkedForHandover = false;
            if (_deckBReady && _ytmDeckB != null && _ytmDeckB.CoreWebView2 != null)
            {
                try
                {
                    _ytmDeckB.CoreWebView2.Navigate("about:blank");
                    Task.Delay(350).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_deckBPlayingOverlap && string.IsNullOrEmpty(_deckBLoadingVideoId) && _ytmDeckB != null && _ytmDeckB.CoreWebView2 != null)
                        {
                            SetWebViewMemory(_ytmDeckB.CoreWebView2, true, true);
                        }
                    })));
                }
                catch { }
            }
        }

        private void PushAutoMixConfigToWebView()
        {
            if (!_ytmReady) return;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    AutoMixSettings am = _coordinator.Settings.Settings.AutoMix;
                    ModuleSettings mods = _coordinator.Settings.Settings.Modules;
                    bool effectiveEnabled = am.Enabled && mods.AutoMix;
                    string payload = _json.Serialize(new
                    {
                        enabled = effectiveEnabled,
                        style = am.Style ?? "dj_bend",
                        fadeSeconds = am.FadeSeconds,
                        trimSilence = am.TrimSilence,
                        tempoBend = am.TempoBend
                    });
                    await _ytmWebView.CoreWebView2.ExecuteScriptAsync("if (window.__ytmSetAutoMixConfig) window.__ytmSetAutoMixConfig(" + payload + ");");
                }
                catch { }
            }));
        }

        private void TriggerAutoMixNow()
        {
            if (!_ytmReady) return;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await _ytmWebView.CoreWebView2.ExecuteScriptAsync("if (window.__ytmMixNow) window.__ytmMixNow();");
                }
                catch { }
            }));
        }

        private void ConfigureLyricsWebView(CoreWebView2 core)
        {
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += (s, e) =>
            {
                try
                {
                    string raw = e.TryGetWebMessageAsString();
                    if (raw == "__key:F11")
                    {
                        Dispatcher.BeginInvoke(new Action(ToggleFullscreen));
                    }
                    else if (raw == "__key:Escape")
                    {
                        Dispatcher.BeginInvoke(new Action(() => { if (_isFullscreen) SetFullscreen(false); }));
                    }
                }
                catch { }
            };
            core.ContainsFullScreenElementChanged += (s, e) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    SetFullscreen(core.ContainsFullScreenElement);
                }));
            };
            core.AddScriptToExecuteOnDocumentCreatedAsync(@"
window.addEventListener('keydown', function(e) {
  if (e.key === 'F11') {
    e.preventDefault();
    if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage('__key:F11');
  } else if (e.key === 'Escape') {
    if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage('__key:Escape');
  }
}, true);");
        }

        private void OnBuiltinCommand(string action, double value)
        {
            if (!_ytmReady) return;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    if (action == "next" || action == "prev" || action == "seek" || action == "pause")
                    {
                        ResetDeckB();
                        await _ytmWebView.CoreWebView2.ExecuteScriptAsync("if (window.__ytmCancelAutoMixForUserAction) window.__ytmCancelAutoMixForUserAction();");
                    }
                    if ((action == "volume" || action == "mute_toggle") && _deckBReady && _deckBPlayingOverlap && _ytmDeckB != null && _ytmDeckB.CoreWebView2 != null)
                    {
                        string deckBVolJs = action == "volume"
                            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "if (window.__deckBSetTargetVol) window.__deckBSetTargetVol({0});", value)
                            : "if (window.__deckBToggleMute) window.__deckBToggleMute();";
                        await _ytmDeckB.CoreWebView2.ExecuteScriptAsync(deckBVolJs);
                    }
                    string safeAction = (action ?? string.Empty).Replace("'", "");
                    string js = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "if (window.__ytmExecCommand) window.__ytmExecCommand('{0}', {1});", safeAction, value);
                    await _ytmWebView.CoreWebView2.ExecuteScriptAsync(js);
                }
                catch { }
            }));
        }

        public void SetLayoutMode(PlayerLayoutMode mode)
        {
            _mode = mode;
            ApplyModeColumns();

            if (_lyricsReady && _lyricsWebView.CoreWebView2 != null)
            {
                bool wantKinetic = (mode == PlayerLayoutMode.Kinetic);
                string js = wantKinetic
                    ? "if (typeof setKineticMode === 'function') setKineticMode(true); else if (!location.search.includes('mode=kinetic')) location.href='/?mode=kinetic';"
                    : "if (typeof setKineticMode === 'function') setKineticMode(false);";
                // Ensure the lyrics page responds cleanly even if app.js wrapped in IIFE
                if (wantKinetic)
                {
                    _lyricsWebView.CoreWebView2.ExecuteScriptAsync(
                        "if (document.getElementById('kineticStage') && !document.getElementById('kineticStage').classList.contains('is-open')) { document.getElementById('btnKineticMode').click(); }");
                }
                else
                {
                    _lyricsWebView.CoreWebView2.ExecuteScriptAsync(
                        "if (document.getElementById('kineticStage') && document.getElementById('kineticStage').classList.contains('is-open')) { document.getElementById('kBtnExitKinetic').click(); }");
                }
            }
        }

        private void ApplyModeColumns()
        {
            if (_mode == PlayerLayoutMode.Split)
            {
                _ytmWebView.Visibility = Visibility.Visible;
                _splitter.Visibility = Visibility.Visible;
                _lyricsWebView.Visibility = Visibility.Visible;
                _colYtm.Width = new GridLength(1.15, GridUnitType.Star);
                _colSplit.Width = new GridLength(5);
                _colLyrics.Width = new GridLength(1.0, GridUnitType.Star);
            }
            else if (_mode == PlayerLayoutMode.MusicOnly)
            {
                _ytmWebView.Visibility = Visibility.Visible;
                _splitter.Visibility = Visibility.Collapsed;
                _lyricsWebView.Visibility = Visibility.Collapsed;
                _colYtm.Width = new GridLength(1, GridUnitType.Star);
                _colSplit.Width = new GridLength(0);
                _colLyrics.Width = new GridLength(0);
            }
            else
            {
                _ytmWebView.Visibility = Visibility.Collapsed;
                _splitter.Visibility = Visibility.Collapsed;
                _lyricsWebView.Visibility = Visibility.Visible;
                _colYtm.Width = new GridLength(0);
                _colSplit.Width = new GridLength(0);
                _colLyrics.Width = new GridLength(1, GridUnitType.Star);
            }

            HighlightModeButton(_btnSplit, _mode == PlayerLayoutMode.Split);
            HighlightModeButton(_btnMusicOnly, _mode == PlayerLayoutMode.MusicOnly);
            HighlightModeButton(_btnLyricsOnly, _mode == PlayerLayoutMode.LyricsOnly);
            HighlightModeButton(_btnKinetic, _mode == PlayerLayoutMode.Kinetic);

            if (_ytmReady && _ytmWebView != null && _ytmWebView.CoreWebView2 != null)
            {
                bool ytmHidden = (_mode == PlayerLayoutMode.LyricsOnly || _mode == PlayerLayoutMode.Kinetic);
                SetWebViewMemory(_ytmWebView.CoreWebView2, ytmHidden, false);
            }
            if (_lyricsReady && _lyricsWebView != null && _lyricsWebView.CoreWebView2 != null)
            {
                bool lyricsHidden = (_mode == PlayerLayoutMode.MusicOnly);
                SetWebViewMemory(_lyricsWebView.CoreWebView2, lyricsHidden, lyricsHidden);
            }
        }

        private void ToggleFullscreen()
        {
            SetFullscreen(!_isFullscreen);
        }

        private void SetFullscreen(bool fs)
        {
            if (_isFullscreen == fs) return;
            _isFullscreen = fs;
            _coordinator.IsFullscreen = fs;

            if (fs)
            {
                _prevWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
                _prevWindowStyle = WindowStyle.SingleBorderWindow;
                _prevResizeMode = ResizeMode.CanResize;

                _topChrome.Visibility = Visibility.Collapsed;
                if (WindowState == WindowState.Maximized)
                {
                    // Reset briefly so WindowStyle.None covers taskbar cleanly and restores properly later
                    WindowState = WindowState.Normal;
                }
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
            }
            else
            {
                _topChrome.Visibility = Visibility.Visible;
                WindowState = WindowState.Normal;
                WindowStyle = _prevWindowStyle;
                ResizeMode = _prevResizeMode;
                if (_prevWindowState == WindowState.Maximized)
                {
                    WindowState = WindowState.Maximized;
                }
                if (_lyricsReady && _lyricsWebView.CoreWebView2 != null)
                {
                    _lyricsWebView.CoreWebView2.ExecuteScriptAsync("if (document.fullscreenElement) document.exitFullscreen().catch(function(){});");
                }
            }
            if (_lyricsReady && _lyricsWebView.CoreWebView2 != null)
            {
                _lyricsWebView.CoreWebView2.ExecuteScriptAsync(
                    "if (window.__syncFullscreenUi) window.__syncFullscreenUi(" + (fs ? "true" : "false") + ");");
            }
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _isFullscreen)
            {
                SetFullscreen(false);
                e.Handled = true;
            }
        }

        private static Border MakeGlassCluster()
        {
            return new Border
            {
                Height = 38,
                CornerRadius = new CornerRadius(19),
                Background = new SolidColorBrush(Color.FromArgb(145, 27, 29, 40)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private void UpdateOverlayButtonState()
        {
            bool vis = _coordinator.Settings.Settings.Overlay.Visible;
            _btnMiniOverlay.Background = vis
                ? new SolidColorBrush(Color.FromArgb(190, 215, 0, 58))
                : new SolidColorBrush(Color.FromArgb(155, 37, 40, 55));
        }

        private static void HighlightModeButton(Button btn, bool active)
        {
            btn.Background = active
                ? new SolidColorBrush(Color.FromRgb(215, 0, 58))
                : Brushes.Transparent;
            btn.Foreground = active
                ? Brushes.White
                : new SolidColorBrush(Color.FromRgb(180, 185, 201));
        }

        private Button MakeModeBtn(string text, Action onClick)
        {
            Button b = MakeBaseBtn(text, null, onClick, 13);
            b.Height = 26;
            b.Padding = new Thickness(13, 0, 13, 0);
            b.FontSize = 12.5;
            b.FontWeight = FontWeights.Medium;
            b.Margin = new Thickness(1, 0, 1, 0);
            return b;
        }

        private Button MakeChromeBtn(string text, string tooltip, Action onClick, double minWidth = 28, double fontSize = 12, double hPad = 10)
        {
            Button b = MakeBaseBtn(text, tooltip, onClick, 14);
            b.MinWidth = minWidth;
            b.Height = 28;
            b.Padding = new Thickness(hPad, 0, hPad, 0);
            b.Margin = new Thickness(4, 0, 0, 0);
            b.FontSize = fontSize;
            b.FontWeight = FontWeights.Medium;
            b.Background = new SolidColorBrush(Color.FromArgb(155, 37, 40, 55));
            b.MouseEnter += (s, e) =>
            {
                if (b != _btnMiniOverlay || !_coordinator.Settings.Settings.Overlay.Visible)
                    b.Background = new SolidColorBrush(Color.FromArgb(230, 46, 50, 68));
            };
            b.MouseLeave += (s, e) =>
            {
                if (b == _btnMiniOverlay) UpdateOverlayButtonState();
                else b.Background = new SolidColorBrush(Color.FromArgb(155, 37, 40, 55));
            };
            return b;
        }

        private static Button MakeBaseBtn(string text, string tooltip, Action onClick, double cornerRadius)
        {
            Button btn = new Button
            {
                Content = text,
                ToolTip = tooltip,
                Foreground = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Focusable = false
            };

            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(cornerRadius));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            tpl.VisualTree = border;
            btn.Template = tpl;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private static string GetYtmSyncScript()
        {
            return @"
(function() {
  if (location.hostname !== 'music.youtube.com') return;
  if (window.__ytmLyricsInjected) return;
  window.__ytmLyricsInjected = true;

  let boundVideo = null;
  let lastPush = 0;
  let settledVideoId = '';
  let pendingVideoId = '';
  let pendingSwitchAt = 0;
  let lastPushedDur = 0;

  function getVideo() {
    const v = document.querySelector('video.html5-main-video') || document.querySelector('video');
    if (v && v !== boundVideo) {
      boundVideo = v;
      ['play', 'pause', 'seeked', 'loadedmetadata', 'durationchange', 'timeupdate', 'volumechange'].forEach(ev => {
        v.addEventListener(ev, () => pushState(ev !== 'timeupdate' && ev !== 'volumechange'), { passive: true });
      });
    }
    return v;
  }

  function extractMeta() {
    let title = '', artist = '', album = '', artworkUrl = '';
    const bar = document.querySelector('ytmusic-player-bar');
    if (bar) {
      const tEl = bar.querySelector('.title.ytmusic-player-bar');
      if (tEl && tEl.textContent) title = tEl.textContent.trim();
      const byEl = bar.querySelector('.byline.ytmusic-player-bar');
      if (byEl && byEl.textContent) {
        const parts = byEl.textContent.split(/[\u2022•]/).map(s => s.trim()).filter(Boolean);
        if (parts.length > 0) artist = parts[0];
        if (parts.length > 1 && !/^\d/.test(parts[1]) && !/views|plays/i.test(parts[1])) album = parts[1];
      }
      const img = bar.querySelector('img.image.ytmusic-player-bar');
      if (img && img.src) artworkUrl = img.src;
    }

    if (navigator.mediaSession && navigator.mediaSession.metadata) {
      const m = navigator.mediaSession.metadata;
      if (!title && m.title) title = m.title.trim();
      if (!artist && m.artist) artist = m.artist.trim();
      if (!album && m.album) album = m.album.trim();
      if (m.artwork && m.artwork.length > 0) {
        const sorted = [...m.artwork].sort((a, b) => {
          const aw = parseInt((a.sizes || '0').split('x')[0], 10) || 0;
          const bw = parseInt((b.sizes || '0').split('x')[0], 10) || 0;
          return bw - aw;
        });
        if (sorted[0].src) artworkUrl = sorted[0].src;
      }
    }

    if (artworkUrl && artworkUrl.includes('googleusercontent.com')) {
      artworkUrl = artworkUrl.replace(/=w\d+-h\d+[^&]*/i, '=w544-h544-l90-rj');
    }
    let videoId = '';
    try { videoId = new URL(location.href).searchParams.get('v') || ''; } catch {}
    return { title, artist, album, artworkUrl, videoId };
  }

  function pushState(force) {
    if (window.__ytmHandoverOwnsDeckB) return;
    const now = performance.now();
    const v = getVideo();
    const meta = extractMeta();
    if (v && v.seeking) return;

    // Guard against transient SPA mismatch where videoId/title switched before the <video> stream reset
    if (meta.videoId && settledVideoId && meta.videoId !== settledVideoId) {
      if (pendingVideoId !== meta.videoId) {
        pendingVideoId = meta.videoId;
        pendingSwitchAt = now;
      }
      const dur = v && isFinite(v.duration) ? v.duration : 0;
      const cur = v && isFinite(v.currentTime) ? v.currentTime : 0;
      const looksStaleEnd = dur > 5 && Math.abs(dur - lastPushedDur) < 0.2 && cur > Math.max(4, dur - 8);
      if (looksStaleEnd && (now - pendingSwitchAt) < 1600) {
        return;
      }
      settledVideoId = meta.videoId;
      pendingVideoId = '';
    } else if (meta.videoId && !settledVideoId) {
      settledVideoId = meta.videoId;
    }

    const hasTrack = !!(meta.title && v && v.readyState >= 1 && !isNaN(v.duration) && v.duration > 0);
    const isPlaying = hasTrack ? !v.paused : false;
    const minInt = isPlaying ? 220 : 900;
    if (!force && now - lastPush < minInt) return;
    lastPush = now;
    if (hasTrack && isFinite(v.duration)) lastPushedDur = v.duration;

    if (!window.__ytmIsAutoMixFading && v) {
      if (isFinite(v.volume)) {
        if (!v.muted && v.volume > 0.001) window.__ytmUserVolume = v.volume;
        else if (typeof window.__ytmUserVolume !== 'number') window.__ytmUserVolume = v.volume;
      }
      window.__ytmUserMuted = !!v.muted || (isFinite(v.volume) && v.volume <= 0.001);
    }
    const reportedVol = (typeof window.__ytmUserVolume === 'number') ? window.__ytmUserVolume : (v && isFinite(v.volume) ? v.volume : 1.0);
    const reportedMuted = (typeof window.__ytmUserMuted === 'boolean') ? window.__ytmUserMuted : (v ? !!v.muted : false);

    const payload = {
      hasTrack,
      isPlaying,
      title: meta.title,
      artist: meta.artist,
      album: meta.album,
      artworkUrl: meta.artworkUrl,
      videoId: meta.videoId,
      positionSec: hasTrack && isFinite(v.currentTime) ? v.currentTime : 0,
      durationSec: hasTrack && isFinite(v.duration) ? v.duration : 0,
      playbackRate: hasTrack && isFinite(v.playbackRate) ? v.playbackRate : 1.0,
      volume: Math.max(0, Math.min(1, reportedVol)),
      isMuted: reportedMuted,
      clientTimestampMs: Date.now()
    };
    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage(JSON.stringify(payload));
      }
    } catch {}
  }

  window.__ytmPushNow = function() {
    pushState(true);
  };

  window.__ytmExecCommand = function(action, value) {
    const v = getVideo();
    const bar = document.querySelector('ytmusic-player-bar');
    if (action === 'seek' && v) {
      v.currentTime = Math.max(0, Number(value) || 0);
      pushState(true);
    } else if (action === 'play' && v) {
      v.play().catch(() => {});
    } else if (action === 'pause' && v) {
      v.pause();
    } else if (action === 'toggle') {
      const btn = bar && bar.querySelector('#play-pause-button, .play-pause-button');
      if (btn) btn.click();
      else if (v) { if (v.paused) v.play().catch(() => {}); else v.pause(); }
    } else if (action === 'next') {
      const btn = bar && bar.querySelector('.next-button');
      if (btn) btn.click();
    } else if (action === 'prev') {
      const btn = bar && bar.querySelector('.previous-button');
      if (btn) btn.click();
    } else if (action === 'volume' && v) {
      const vol = Math.max(0, Math.min(1, Number(value) || 0));
      window.__ytmUserVolume = vol;
      window.__ytmUserMuted = (vol <= 0.001);
      if (window.__ytmSetAutoMixOrigVol) window.__ytmSetAutoMixOrigVol(vol);
      if (!window.__ytmIsAutoMixFading) {
        try {
          v.muted = (vol <= 0.001);
          v.volume = vol;
        } catch {}
      }
      try {
        const ytmSlider = bar && bar.querySelector('#volume-slider');
        if (ytmSlider) ytmSlider.value = Math.round(vol * 100);
      } catch {}
      pushState(true);
    } else if (action === 'mute_toggle' && v) {
      const nextMuted = !(typeof window.__ytmUserMuted === 'boolean' ? window.__ytmUserMuted : !!v.muted);
      window.__ytmUserMuted = nextMuted;
      if (!nextMuted && (typeof window.__ytmUserVolume !== 'number' || window.__ytmUserVolume <= 0.01)) {
        window.__ytmUserVolume = 0.5;
        if (window.__ytmSetAutoMixOrigVol) window.__ytmSetAutoMixOrigVol(0.5);
      }
      if (!window.__ytmIsAutoMixFading) {
        try {
          v.muted = nextMuted;
          if (!nextMuted && v.volume <= 0.01) v.volume = window.__ytmUserVolume || 0.5;
        } catch {}
      }
      pushState(true);
    }
  };

  window.addEventListener('keydown', function(e) {
    if (e.key === 'F11') {
      e.preventDefault();
      if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage('__key:F11');
    } else if (e.key === 'Escape') {
      if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage('__key:Escape');
    }
  }, true);

  setInterval(() => pushState(false), 240);
})();
";
        }

        private static string GetAutoMixScript()
        {
            return @"
(function() {
  if (location.hostname !== 'music.youtube.com') return;
  if (window.__ytmAutoMixInjected) return;
  window.__ytmAutoMixInjected = true;

  let cfg = { enabled: true, style: 'dj_bend', fadeSeconds: 5.0, trimSilence: true, tempoBend: true };
  let phase = 'idle'; // 'idle' | 'armed' | 'fading_out' | 'fading_in' | 'handover_wait'
  let origVol = 1.0;
  let fadeStartMs = 0;
  let fadeInStartMs = 0;
  let activeTrackSig = '';
  let mixTriggeredForSig = '';
  let preloadedForSig = '';
  let deckBReadyVid = '';
  let dualOverlapStarted = false;
  let handoverWaitingTarget = -1;
  let handoverSafetyTimer = 0;
  let parkedSent = false;
  let lastStatusSent = '';

  function getVideo() {
    return document.querySelector('video.html5-main-video') || document.querySelector('video');
  }

  function getCurrentSig(v) {
    const bar = document.querySelector('ytmusic-player-bar');
    const title = bar && bar.querySelector('.title.ytmusic-player-bar') ? bar.querySelector('.title.ytmusic-player-bar').textContent.trim() : '';
    const dur = v && isFinite(v.duration) ? Math.round(v.duration) : 0;
    return title + '|' + dur;
  }

  function extractVideoIdFromItem(item) {
    if (!item) return '';
    try {
      const d = item.data || (item.__data && item.__data.data) || null;
      if (d) {
        if (d.videoId) return d.videoId;
        if (d.navigationEndpoint && d.navigationEndpoint.watchEndpoint && d.navigationEndpoint.watchEndpoint.videoId) {
          return d.navigationEndpoint.watchEndpoint.videoId;
        }
      }
      const a = item.querySelector('a[href*=""watch""]');
      if (a && a.href) {
        const u = new URL(a.href, location.origin);
        return u.searchParams.get('v') || '';
      }
    } catch {}
    return '';
  }

  function getNextQueueMeta() {
    try {
      const items = document.querySelectorAll('ytmusic-player-queue #contents ytmusic-player-queue-item, ytmusic-player-queue ytmusic-player-queue-item');
      for (let i = 0; i < items.length; i++) {
        const item = items[i];
        const overlay = item.querySelector('ytmusic-item-thumbnail-overlay-renderer');
        const pbs = overlay ? overlay.getAttribute('play-button-state') : '';
        const isCurrent = item.hasAttribute('selected') || pbs === 'playing' || pbs === 'paused';
        if (isCurrent) {
          const next = items[i + 1];
          if (next) {
            const d = next.data || (next.__data && next.__data.data) || {};
            const t = next.querySelector('.song-title');
            const a = next.querySelector('.byline');
            const img = next.querySelector('img');
            const titleRun = d.title && d.title.runs && d.title.runs[0] ? d.title.runs[0].text : '';
            const artistRun = d.longBylineText && d.longBylineText.runs && d.longBylineText.runs[0] ? d.longBylineText.runs[0].text : '';
            return {
              nextVideoId: extractVideoIdFromItem(next),
              nextTitle: (t && t.textContent.trim()) || titleRun || '',
              nextArtist: (a && a.textContent.trim()) || artistRun || '',
              nextArtworkUrl: img && img.src ? img.src : ''
            };
          }
          break;
        }
      }
    } catch {}
    return { nextVideoId: '', nextTitle: '', nextArtist: '', nextArtworkUrl: '' };
  }

  function extractDeckBMeta() {
    let title = '', artist = '', album = '', artworkUrl = '';
    const bar = document.querySelector('ytmusic-player-bar');
    if (bar) {
      const tEl = bar.querySelector('.title.ytmusic-player-bar');
      if (tEl && tEl.textContent) title = tEl.textContent.trim();
      const byEl = bar.querySelector('.byline.ytmusic-player-bar');
      if (byEl && byEl.textContent) {
        const parts = byEl.textContent.split(/[\u2022•]/).map(s => s.trim()).filter(Boolean);
        if (parts.length > 0) artist = parts[0];
        if (parts.length > 1 && !/^\d/.test(parts[1]) && !/views|plays/i.test(parts[1])) album = parts[1];
      }
      const img = bar.querySelector('img.image.ytmusic-player-bar');
      if (img && img.src) artworkUrl = img.src;
    }
    if (artworkUrl && artworkUrl.includes('googleusercontent.com')) {
      artworkUrl = artworkUrl.replace(/=w\d+-h\d+[^&]*/i, '=w544-h544-l90-rj');
    }
    return { title, artist, album, artworkUrl };
  }

  function postMsg(obj) {
    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage(JSON.stringify(obj));
      }
    } catch {}
  }

  function restoreNormal(v) {
    window.__ytmHandoverOwnsDeckB = false;
    window.__ytmIsAutoMixFading = false;
    parkedSent = false;
    if (v) {
      try {
        const muted = !!window.__ytmUserMuted;
        v.muted = muted;
        v.volume = muted ? 0 : Math.max(0.05, Math.min(1, origVol));
        v.playbackRate = 1.0;
        v.preservesPitch = true;
      } catch {}
    }
    phase = 'idle';
    dualOverlapStarted = false;
    handoverWaitingTarget = -1;
    clearTimeout(handoverSafetyTimer);
  }

  window.__ytmSetAutoMixOrigVol = function(vol) {
    origVol = Math.max(0, Math.min(1, Number(vol) || 0));
  };

  function emitStatus(progress, remainingSec) {
    const q = getNextQueueMeta();
    const msg = {
      __type: 'automix',
      phase: phase === 'handover_wait' ? 'fading_in' : phase,
      nextTitle: q.nextTitle,
      nextArtist: q.nextArtist,
      nextArtworkUrl: q.nextArtworkUrl,
      progress: Number((progress || 0).toFixed(3)),
      remainingSec: Number((remainingSec || 0).toFixed(1))
    };
    const key = msg.phase + '|' + msg.nextTitle + '|' + Math.round(msg.progress * 20) + '|' + Math.round(msg.remainingSec);
    if (key === lastStatusSent) return;
    lastStatusSent = key;
    postMsg(msg);
  }

  function getFadeOutDuration() {
    const base = Math.max(2.0, Math.min(12.0, Number(cfg.fadeSeconds) || 5.0));
    if (cfg.style === 'tight') return Math.min(3.0, base * 0.6);
    if (cfg.style === 'smooth') return Math.min(12.0, base * 1.15);
    return base;
  }

  function triggerNextTrack() {
    const bar = document.querySelector('ytmusic-player-bar');
    const btn = bar && bar.querySelector('.next-button');
    if (btn) btn.click();
  }

  window.__ytmSetDeckBReady = function(vid) {
    deckBReadyVid = vid || '';
  };

  window.__ytmPrepareHandover = function(targetSec) {
    handoverWaitingTarget = targetSec;
    parkedSent = false;
    window.__ytmHandoverOwnsDeckB = true;
    clearTimeout(handoverSafetyTimer);
    handoverSafetyTimer = setTimeout(() => {
      const v = getVideo();
      restoreNormal(v);
      postMsg({ __type: 'automix_cancel_deckb' });
      if (window.__ytmPushNow) window.__ytmPushNow();
    }, 4500);
  };

  window.__ytmFinishHandover = function(targetVol, exactCt) {
    clearTimeout(handoverSafetyTimer);
    handoverWaitingTarget = -1;
    parkedSent = false;
    window.__ytmHandoverOwnsDeckB = false;
    const v = getVideo();
    if (!v) return;
    try {
      if (typeof exactCt === 'number' && isFinite(exactCt) && exactCt >= 0 && Math.abs((v.currentTime || 0) - exactCt) > 0.18) {
        v.currentTime = exactCt;
      }
      v.muted = false;
      v.volume = 0.02;
      v.playbackRate = 1.0;
      v.preservesPitch = true;
      v.play().then(() => {
        if (window.__ytmPushNow) window.__ytmPushNow();
      }).catch(() => {});
      const start = performance.now();
      const ramp = () => {
        const p = Math.min(1, (performance.now() - start) / 140);
        try { v.volume = Math.max(0.02, Math.min(1, targetVol * p)); } catch {}
        if (p < 1) requestAnimationFrame(ramp);
        else {
          restoreNormal(v);
          if (window.__ytmPushNow) window.__ytmPushNow();
        }
      };
      requestAnimationFrame(ramp);
    } catch {
      restoreNormal(v);
      if (window.__ytmPushNow) window.__ytmPushNow();
    }
  };

  window.__ytmCancelAutoMixForUserAction = function() {
    const v = getVideo();
    if (phase !== 'idle') {
      restoreNormal(v);
      emitStatus(0, v && isFinite(v.duration) ? Math.max(0, v.duration - v.currentTime) : 0);
      if (window.__ytmPushNow) window.__ytmPushNow();
    }
  };

  window.__ytmSetAutoMixConfig = function(nextCfg) {
    if (!nextCfg) return;
    cfg = Object.assign({}, cfg, nextCfg);
    if (!cfg.enabled) {
      restoreNormal(getVideo());
      postMsg({ __type: 'automix_cancel_deckb' });
      emitStatus(0, 0);
    }
  };

  window.__ytmMixNow = function() {
    const v = getVideo();
    if (!v || v.paused) return;
    if (phase === 'idle' || phase === 'armed') {
      origVol = v.volume > 0.05 ? v.volume : origVol;
      mixTriggeredForSig = getCurrentSig(v);
      beginOutroFade(v);
    }
  };

  function beginOutroFade(v) {
    const q = getNextQueueMeta();
    const fadeOutDur = getFadeOutDuration();
    phase = 'fading_out';
    window.__ytmIsAutoMixFading = true;
    fadeStartMs = performance.now();
    if (q.nextVideoId && deckBReadyVid === q.nextVideoId) {
      dualOverlapStarted = true;
      postMsg({
        __type: 'automix_overlap_start',
        videoId: q.nextVideoId,
        origVol,
        fadeSec: fadeOutDur,
        tempoBend: !!(cfg.tempoBend && cfg.style === 'dj_bend')
      });
    } else {
      dualOverlapStarted = false;
    }
  }

  function tick() {
    const v = getVideo();
    if (!v || !isFinite(v.duration) || v.duration <= 15) {
      if (phase !== 'idle' && phase !== 'handover_wait') restoreNormal(v);
      return;
    }

    const sig = getCurrentSig(v);
    if (sig !== activeTrackSig) {
      const wasFadingOut = (phase === 'fading_out');
      const wasDual = dualOverlapStarted;
      activeTrackSig = sig;
      deckBReadyVid = '';
      if (wasFadingOut && wasDual && cfg.enabled) {
        phase = 'handover_wait';
        window.__ytmIsAutoMixFading = true;
        window.__ytmHandoverOwnsDeckB = true;
        parkedSent = false;
        try {
          v.muted = true;
          v.volume = 0;
        } catch {}
        postMsg({ __type: 'automix_request_handover', origVol });
      } else if (wasFadingOut && cfg.enabled) {
        phase = 'fading_in';
        window.__ytmIsAutoMixFading = true;
        fadeInStartMs = performance.now();
        try {
          v.muted = false;
          v.volume = Math.max(0.04, origVol * 0.14);
          if (cfg.tempoBend && cfg.style === 'dj_bend') {
            v.preservesPitch = true;
            v.playbackRate = 1.032;
          }
        } catch {}
      } else {
        restoreNormal(v);
      }
    }

    if (phase === 'handover_wait') {
      if (handoverWaitingTarget > 0 && v.readyState >= 1) {
        try {
          if (!v.seeking && Math.abs(v.currentTime - handoverWaitingTarget) > 0.25) {
            v.currentTime = handoverWaitingTarget;
          }
          if (!v.paused) v.pause();
          if (!parkedSent && v.readyState >= 2 && !v.seeking && Math.abs(v.currentTime - handoverWaitingTarget) <= 0.35) {
            parkedSent = true;
            postMsg({ __type: 'automix_decka_parked' });
          }
        } catch {}
      }
      emitStatus(0.95, Math.max(0, v.duration - v.currentTime));
      return;
    }

    if (!cfg.enabled || v.paused) {
      if (phase !== 'idle' && !cfg.enabled) restoreNormal(v);
      return;
    }

    if (phase === 'idle' || phase === 'armed') {
      if (!v.muted && v.volume > 0.05) origVol = v.volume;
    }

    const rem = Math.max(0, v.duration - v.currentTime);
    const fadeOutDur = getFadeOutDuration();
    const trimExtra = cfg.trimSilence ? 1.5 : 0;
    const armWindow = Math.max(16, fadeOutDur + 8);

    // Preload Deck B up to 18s early for true overlapping crossfade
    if (rem <= 18 && preloadedForSig !== sig) {
      const q = getNextQueueMeta();
      if (q.nextVideoId) {
        preloadedForSig = sig;
        postMsg({ __type: 'automix_preload', videoId: q.nextVideoId });
      }
    }

    if (phase === 'fading_in') {
      const fadeInDur = Math.min(2.8, fadeOutDur * 0.55);
      const p = Math.min(1, (performance.now() - fadeInStartMs) / (fadeInDur * 1000));
      const volGain = 0.14 + 0.86 * Math.sin(p * Math.PI * 0.5);
      try {
        v.volume = Math.min(1, origVol * volGain);
        if (cfg.tempoBend && cfg.style === 'dj_bend') {
          v.preservesPitch = true;
          v.playbackRate = 1.0 + (1 - p) * 0.032;
        }
      } catch {}
      emitStatus(p, rem);
      if (p >= 1) {
        restoreNormal(v);
        emitStatus(0, rem);
      }
      return;
    }

    if (phase === 'fading_out') {
      const durMs = Math.min(fadeOutDur, Math.max(1.2, rem + 0.2)) * 1000;
      const p = Math.min(1, (performance.now() - fadeStartMs) / durMs);
      const volGain = dualOverlapStarted ? Math.max(0, Math.cos(p * Math.PI * 0.5)) : Math.max(0.12, Math.cos(p * Math.PI * 0.44));
      try {
        v.volume = Math.max(0, origVol * volGain);
        if (cfg.tempoBend && cfg.style === 'dj_bend') {
          v.preservesPitch = true;
          v.playbackRate = 1.0 + p * 0.042;
        }
      } catch {}
      emitStatus(p, rem);
      if (p >= 1 || rem <= 0.35) {
        if (dualOverlapStarted) {
          try { v.muted = true; v.volume = 0; } catch {}
        }
        triggerNextTrack();
      }
      return;
    }

    if (rem <= fadeOutDur + trimExtra && mixTriggeredForSig !== sig) {
      mixTriggeredForSig = sig;
      beginOutroFade(v);
      emitStatus(0, rem);
    } else if (rem <= armWindow) {
      phase = 'armed';
      emitStatus(0, rem);
    } else {
      if (phase !== 'idle') phase = 'idle';
      emitStatus(0, rem);
    }
  }

  setInterval(tick, 60);
})();
";
        }

        private static string GetDeckBScript()
        {
            return @"
(function() {
  if (location.hostname !== 'music.youtube.com') return;
  if (window.__ytmDeckBInjected) return;
  window.__ytmDeckBInjected = true;

  let active = false;
  let stopping = false;
  let readyReportedVid = '';
  let targetVol = 1.0;
  let fadeDurSec = 5.0;
  let useTempo = true;
  let startPerfMs = 0;
  let stopPerfMs = 0;

  function getVidParam() {
    try { return new URL(location.href).searchParams.get('v') || ''; } catch { return ''; }
  }

  function getVideo() {
    return document.querySelector('video.html5-main-video') || document.querySelector('video');
  }

  function extractDeckBMeta() {
    let title = '', artist = '', album = '', artworkUrl = '';
    const bar = document.querySelector('ytmusic-player-bar');
    if (bar) {
      const tEl = bar.querySelector('.title.ytmusic-player-bar');
      if (tEl && tEl.textContent) title = tEl.textContent.trim();
      const byEl = bar.querySelector('.byline.ytmusic-player-bar');
      if (byEl && byEl.textContent) {
        const parts = byEl.textContent.split(/[\u2022•]/).map(s => s.trim()).filter(Boolean);
        if (parts.length > 0) artist = parts[0];
        if (parts.length > 1 && !/^\d/.test(parts[1]) && !/views|plays/i.test(parts[1])) album = parts[1];
      }
      const img = bar.querySelector('img.image.ytmusic-player-bar');
      if (img && img.src) artworkUrl = img.src;
    }
    if (artworkUrl && artworkUrl.includes('googleusercontent.com')) {
      artworkUrl = artworkUrl.replace(/=w\d+-h\d+[^&]*/i, '=w544-h544-l90-rj');
    }
    return { title, artist, album, artworkUrl };
  }

  function postMsg(obj) {
    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage(JSON.stringify(obj));
      }
    } catch {}
  }

  window.__deckBStart = function(vol, durSec, tempoBend) {
    targetVol = Math.max(0.05, Math.min(1, Number(vol) || 1));
    fadeDurSec = Math.max(1.2, Number(durSec) || 5);
    useTempo = !!tempoBend;
    active = true;
    stopping = false;
    startPerfMs = performance.now();
    const v = getVideo();
    if (v) {
      try {
        v.muted = false;
        v.volume = 0.02;
        v.currentTime = 0;
        if (useTempo) {
          v.preservesPitch = true;
          v.playbackRate = 1.032;
        }
        v.play().catch(() => {});
      } catch {}
    }
  };

  window.__deckBHandoverStop = function() {
    stopping = true;
    stopPerfMs = performance.now();
  };

  window.__deckBSetTargetVol = function(vol) {
    targetVol = Math.max(0, Math.min(1, Number(vol) || 0));
  };

  window.__deckBToggleMute = function() {
    const v = getVideo();
    if (v) v.muted = !v.muted;
  };

  setInterval(() => {
    const v = getVideo();
    const vid = getVidParam();
    if (!v || !vid) return;

    if (!active && !stopping) {
      try {
        if (!v.muted) v.muted = true;
        if (v.volume !== 0) v.volume = 0;
        if (!v.paused) v.pause();
        if (v.currentTime > 0.25) v.currentTime = 0;
        if (v.readyState >= 3 && isFinite(v.duration) && v.duration > 5 && readyReportedVid !== vid) {
          readyReportedVid = vid;
          postMsg({ __type: 'deckb_ready', videoId: vid });
        }
      } catch {}
      return;
    }

    if (stopping) {
      const p = Math.min(1, (performance.now() - stopPerfMs) / 140);
      try {
        v.volume = Math.max(0, targetVol * (1 - p));
        if (p >= 1) {
          v.muted = true;
          v.pause();
          active = false;
          stopping = false;
        }
      } catch {}
      return;
    }

    if (active) {
      const p = Math.min(1, (performance.now() - startPerfMs) / (fadeDurSec * 1000));
      const gain = 0.04 + 0.96 * Math.sin(p * Math.PI * 0.5);
      let rate = 1.0;
      try {
        v.muted = false;
        v.volume = Math.min(1, targetVol * gain);
        if (useTempo) {
          rate = 1.0 + (1 - p) * 0.032;
          v.preservesPitch = true;
          v.playbackRate = rate;
        } else {
          v.playbackRate = 1.0;
        }
      } catch {}
      const meta = extractDeckBMeta();
      postMsg({
        __type: 'deckb_tick',
        currentTime: isFinite(v.currentTime) ? v.currentTime : 0,
        durationSec: isFinite(v.duration) ? v.duration : 0,
        playbackRate: rate,
        title: meta.title,
        artist: meta.artist,
        album: meta.album,
        artworkUrl: meta.artworkUrl,
        videoId: vid
      });
    }
  }, 40);
})();
";
        }
    }
}
