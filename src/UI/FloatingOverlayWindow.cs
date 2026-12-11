using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using YtmLyrics.Interop;
using YtmLyrics.Models;
using YtmLyrics.Services;

namespace YtmLyrics.UI
{
    public class FloatingOverlayWindow : Window
    {
        private readonly SyncCoordinator _coordinator;
        private readonly DispatcherTimer _tickTimer;
        private readonly HttpClient _artClient = new HttpClient();

        private Border _rootCard;
        private Border _artBorder;
        private Image _artImage;
        private TextBlock _artFallbackIcon;
        private TextBlock _metaText;
        private Ellipse _sourceDot;
        private TextBlock _currentLineText;
        private TextBlock _nextLineText;
        private StackPanel _hoverControls;
        private Button _playPauseBtn;
        private Button _lockBtn;

        private string _lastTrackKey = string.Empty;
        private string _lastArtUrl = string.Empty;
        private string _lastMainLine = string.Empty;
        private string _lastNextLine = string.Empty;
        private bool _hasPositioned = false;

        public FloatingOverlayWindow(SyncCoordinator coordinator)
        {
            _coordinator = coordinator;
            _artClient.Timeout = TimeSpan.FromSeconds(5);

            Title = "Lyrica Overlay";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Height;
            Width = Math.Max(420, _coordinator.Settings.Settings.Overlay.Width);

            BuildVisualTree();

            SourceInitialized += OnSourceInitialized;
            MouseLeftButtonDown += OnMouseLeftButtonDown;
            MouseEnter += (s, e) => FadeControls(1.0);
            MouseLeave += (s, e) => FadeControls(0.0);

            _coordinator.OverlaySettingsChanged += () => Dispatcher.BeginInvoke(new Action(ApplySettings));

            _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _tickTimer.Tick += (s, e) => RefreshView();
            _tickTimer.Start();

            ApplySettings();
            RefreshView();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            ApplyPosition();
            ApplyClickThrough();
        }

        private void BuildVisualTree()
        {
            Grid outer = new Grid { Margin = new Thickness(12) };

            _rootCard = new Border
            {
                CornerRadius = new CornerRadius(18),
                Background = new SolidColorBrush(Color.FromArgb(224, 18, 19, 24)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 12, 16, 13),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 22,
                    ShadowDepth = 4,
                    Opacity = 0.55
                }
            };

            StackPanel mainStack = new StackPanel();

            // Top row: album art + track info + hover controls
            Grid topRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _artBorder = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 9, 0)
            };

            Grid artGrid = new Grid();
            _artFallbackIcon = new TextBlock
            {
                Text = "♪",
                Foreground = new SolidColorBrush(Color.FromRgb(255, 78, 106)),
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _artImage = new Image { Stretch = Stretch.UniformToFill };
            artGrid.Children.Add(_artFallbackIcon);
            artGrid.Children.Add(_artImage);
            _artBorder.Child = artGrid;
            Grid.SetColumn(_artBorder, 0);
            topRow.Children.Add(_artBorder);

            StackPanel metaPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            _sourceDot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(Color.FromRgb(120, 130, 150)),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _metaText = new TextBlock
            {
                Text = "YouTube Music",
                Foreground = new SolidColorBrush(Color.FromArgb(185, 235, 238, 245)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 310,
                VerticalAlignment = VerticalAlignment.Center
            };
            metaPanel.Children.Add(_sourceDot);
            metaPanel.Children.Add(_metaText);
            Grid.SetColumn(metaPanel, 1);
            topRow.Children.Add(metaPanel);

            _hoverControls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Opacity = 0.0,
                VerticalAlignment = VerticalAlignment.Center
            };

            _hoverControls.Children.Add(MakeMiniButton("-10", "Back 10 seconds", async () =>
            {
                SnapshotPayload snap = _coordinator.GetSnapshot();
                if (snap.track != null && snap.track.HasTrack)
                    await _coordinator.SendControlAsync("seek", Math.Max(0, snap.track.PositionSec - 10));
            }));
            _hoverControls.Children.Add(MakeMiniButton("⏮", "Previous", async () => await _coordinator.SendControlAsync("prev", 0)));
            _playPauseBtn = MakeMiniButton("▶", "Play / Pause", async () => await _coordinator.SendControlAsync("toggle", 0));
            _hoverControls.Children.Add(_playPauseBtn);
            _hoverControls.Children.Add(MakeMiniButton("⏭", "Next", async () => await _coordinator.SendControlAsync("next", 0)));
            _hoverControls.Children.Add(MakeMiniButton("+10", "Forward 10 seconds", async () =>
            {
                SnapshotPayload snap = _coordinator.GetSnapshot();
                if (snap.track != null && snap.track.HasTrack)
                {
                    double target = snap.track.PositionSec + 10;
                    if (snap.track.DurationSec > 0) target = Math.Min(snap.track.DurationSec, target);
                    await _coordinator.SendControlAsync("seek", target);
                }
            }));
            _hoverControls.Children.Add(MakeMiniButton("A-", "Smaller text", () =>
            {
                _coordinator.UpdateOverlaySettings(o => o.FontSize = Math.Max(14, o.FontSize - 2));
            }));
            _hoverControls.Children.Add(MakeMiniButton("A+", "Larger text", () =>
            {
                _coordinator.UpdateOverlaySettings(o => o.FontSize = Math.Min(34, o.FontSize + 2));
            }));
            _lockBtn = MakeMiniButton("🔓", "Lock click-through (Ctrl+Alt+L)", () =>
            {
                _coordinator.UpdateOverlaySettings(o => o.ClickThrough = !o.ClickThrough);
            });
            _hoverControls.Children.Add(_lockBtn);
            _hoverControls.Children.Add(MakeMiniButton("⚡", "Launch Kinetic Stage (Ctrl+Alt+K)", () => _coordinator.RequestOpenKinetic()));
            _hoverControls.Children.Add(MakeMiniButton("↗", "Open Full Lyrics App", () => _coordinator.RequestOpenFullApp()));
            _hoverControls.Children.Add(MakeMiniButton("✕", "Hide Overlay (Ctrl+Alt+Y)", () =>
            {
                _coordinator.UpdateOverlaySettings(o => o.Visible = false);
            }));

            Grid.SetColumn(_hoverControls, 2);
            topRow.Children.Add(_hoverControls);

            mainStack.Children.Add(topRow);

            // Lyrics area
            _currentLineText = new TextBlock
            {
                Text = "Waiting for YouTube Music...",
                Foreground = Brushes.White,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 4, 2),
                RenderTransform = new TranslateTransform(0, 0)
            };

            _nextLineText = new TextBlock
            {
                Text = string.Empty,
                Foreground = new SolidColorBrush(Color.FromArgb(145, 225, 230, 242)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2, 4, 0)
            };

            mainStack.Children.Add(_currentLineText);
            mainStack.Children.Add(_nextLineText);

            _rootCard.Child = mainStack;
            outer.Children.Add(_rootCard);
            Content = outer;
        }

        private Button MakeMiniButton(string glyph, string tooltip, Action onClick)
        {
            Button btn = new Button
            {
                Content = glyph,
                ToolTip = tooltip,
                Width = 24,
                Height = 22,
                Margin = new Thickness(2, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
                Foreground = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)),
                BorderThickness = new Thickness(0),
                FontSize = 11,
                Cursor = Cursors.Hand,
                Focusable = false
            };

            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            tpl.VisualTree = border;
            btn.Template = tpl;

            btn.MouseEnter += (s, e) => btn.Background = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255));
            btn.MouseLeave += (s, e) => btn.Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
            btn.Click += (s, e) =>
            {
                e.Handled = true;
                onClick();
            };
            return btn;
        }

        private void FadeControls(double target)
        {
            DoubleAnimation anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(160));
            _hoverControls.BeginAnimation(OpacityProperty, anim);
        }

        private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed && !_coordinator.Settings.Settings.Overlay.ClickThrough)
            {
                try
                {
                    DragMove();
                    _coordinator.UpdateOverlaySettings(o =>
                    {
                        o.Left = Left;
                        o.Top = Top;
                    });
                }
                catch { }
            }
        }

        public void ApplySettings()
        {
            OverlaySettings o = _coordinator.Settings.Settings.Overlay;
            Width = Math.Max(420, o.Width);
            _currentLineText.FontSize = o.FontSize;
            _nextLineText.FontSize = Math.Max(11.5, o.FontSize * 0.66);
            _nextLineText.Visibility = o.ShowNextLine ? Visibility.Visible : Visibility.Collapsed;

            byte bgAlpha = (byte)Math.Max(60, Math.Min(250, (int)(o.Opacity * 250)));
            _rootCard.Background = new SolidColorBrush(Color.FromArgb(bgAlpha, 18, 19, 24));
            _lockBtn.Content = o.ClickThrough ? "🔒" : "🔓";

            if (o.Left < 0 || o.Top < 0)
            {
                _hasPositioned = false;
                ApplyPosition();
            }

            if (o.Visible)
            {
                if (!IsVisible) Show();
                ApplyClickThrough();
            }
            else
            {
                if (IsVisible) Hide();
            }
        }

        private void ApplyPosition()
        {
            if (_hasPositioned) return;
            OverlaySettings o = _coordinator.Settings.Settings.Overlay;
            Rect wa = SystemParameters.WorkArea;
            if (o.Left >= 0 && o.Top >= 0 && o.Left < wa.Right - 80 && o.Top < wa.Bottom - 50)
            {
                Left = o.Left;
                Top = o.Top;
            }
            else
            {
                Left = wa.Left + (wa.Width - Width) / 2.0;
                Top = wa.Bottom - 140;
            }
            _hasPositioned = true;
        }

        private void ApplyClickThrough()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            Win32Api.SetClickThrough(hwnd, _coordinator.Settings.Settings.Overlay.ClickThrough);
            Win32Api.SetWindowPos(hwnd, Win32Api.HWND_TOPMOST, 0, 0, 0, 0,
                Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE);
        }

        private void RefreshView()
        {
            if (!IsVisible) return;
            SnapshotPayload snap = _coordinator.GetSnapshot();
            TrackState t = snap.track;
            LyricsDocument l = snap.lyrics;

            if (!t.HasTrack)
            {
                _metaText.Text = "YouTube Music · Ready";
                _sourceDot.Fill = new SolidColorBrush(Color.FromRgb(115, 122, 138));
                _playPauseBtn.Content = "▶";
                UpdateLyricLines("Play a song on YouTube Music", "Auto-syncs with browser & Windows Media");
                UpdateArtwork(string.Empty, string.Empty);
                return;
            }

            _metaText.Text = t.Title + " — " + t.Artist;
            _playPauseBtn.Content = t.IsPlaying ? "⏸" : "▶";
            _sourceDot.Fill = (t.SyncSource == "extension" || t.SyncSource == "builtin")
                ? new SolidColorBrush(Color.FromRgb(52, 211, 153))
                : new SolidColorBrush(Color.FromRgb(56, 189, 248));

            UpdateArtwork(t.TrackKey, t.ArtworkUrl);

            if (l.Status == "loading")
            {
                UpdateLyricLines("Finding synced lyrics...", t.Title);
            }
            else if (l.Status == "instrumental")
            {
                UpdateLyricLines("♪ Instrumental ♪", t.Title + " — " + t.Artist);
            }
            else if (l.Status == "synced" && l.Lines != null && l.Lines.Count > 0)
            {
                int idx = snap.activeLineIndex;
                if (idx < 0)
                {
                    string first = l.Lines[0].Text;
                    UpdateLyricLines("♪  •  •  •", string.IsNullOrWhiteSpace(first) ? string.Empty : first);
                }
                else
                {
                    string cur = string.IsNullOrWhiteSpace(l.Lines[idx].Text) ? "♪  •  •  •" : l.Lines[idx].Text;
                    string nxt = (idx + 1 < l.Lines.Count) ? l.Lines[idx + 1].Text : string.Empty;
                    UpdateLyricLines(cur, nxt);
                }
            }
            else if (l.Status == "plain")
            {
                UpdateLyricLines("Unsynced lyrics available", "Open Full App to read full lyrics");
            }
            else
            {
                UpdateLyricLines("No synced lyrics found", "Click ↗ to search alternate versions");
            }
        }

        private void UpdateLyricLines(string main, string next)
        {
            if (!string.Equals(main, _lastMainLine, StringComparison.Ordinal))
            {
                _lastMainLine = main;
                _currentLineText.Text = main;

                // Subtle slide-up + fade-in animation
                TranslateTransform tt = _currentLineText.RenderTransform as TranslateTransform;
                if (tt != null)
                {
                    DoubleAnimation slide = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    };
                    tt.BeginAnimation(TranslateTransform.YProperty, slide);
                }
                DoubleAnimation fade = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(220));
                _currentLineText.BeginAnimation(OpacityProperty, fade);
            }

            if (!string.Equals(next, _lastNextLine, StringComparison.Ordinal))
            {
                _lastNextLine = next;
                _nextLineText.Text = next;
            }
        }

        private void UpdateArtwork(string trackKey, string artUrl)
        {
            string combined = trackKey + "|" + artUrl;
            if (string.Equals(combined, _lastArtUrl, StringComparison.Ordinal)) return;
            _lastArtUrl = combined;

            if (string.IsNullOrWhiteSpace(artUrl))
            {
                _artImage.Source = null;
                _artFallbackIcon.Visibility = Visibility.Visible;
                return;
            }

            Task.Run(async () =>
            {
                try
                {
                    byte[] bytes = null;
                    if (artUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        int comma = artUrl.IndexOf(',');
                        if (comma > 0) bytes = Convert.FromBase64String(artUrl.Substring(comma + 1));
                    }
                    else if (artUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        bytes = await _artClient.GetByteArrayAsync(artUrl);
                    }

                    if (bytes == null || bytes.Length == 0) return;

                    BitmapImage bmp = new BitmapImage();
                    using (MemoryStream ms = new MemoryStream(bytes))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.DecodePixelWidth = 64;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();
                    }

                    await Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (string.Equals(_lastArtUrl, combined, StringComparison.Ordinal))
                        {
                            _artImage.Source = bmp;
                            _artFallbackIcon.Visibility = Visibility.Collapsed;
                        }
                    }));
                }
                catch { }
            });
        }

        protected override void OnClosed(EventArgs e)
        {
            _tickTimer.Stop();
            base.OnClosed(e);
        }
    }
}
