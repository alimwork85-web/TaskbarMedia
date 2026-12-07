using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Windows.Media;

namespace TaskbarMedia;

/// <summary>
/// The large now-playing panel the island opens into.
/// Closes when you click anywhere outside it (it loses activation) or press Esc.
/// </summary>
public partial class NowPlayingPanel : Window
{
    private readonly MediaService _media;
    private readonly Action<MediaState> _onUpdated;
    private readonly SolidColorBrush _background = new(Colors.Transparent);
    private Palette _palette = Palette.For(null);
    private Color? _paletteSource;
    private IntPtr _hwnd;

    // Seek bar: moves on its own while the panel is open; while dragging it follows the mouse.
    private readonly DispatcherTimer _seekTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private TimeSpan _duration;
    private bool _canSeek;
    private bool _dragging;
    private bool _volDragging;
    private TimeSpan? _seekHeld;      // where we just jumped to, shown until the app reports the new position
    private DateTime _seekHeldUntil;
    private bool _playing;
    private IReadOnlyList<LyricLine> _lyrics = Array.Empty<LyricLine>();
    private string _lyricsKey = "";
    private CancellationTokenSource? _lyricsCts;

    private static readonly FontFamily Amiri = new(new Uri("pack://application:,,,/"), "./Fonts/#Amiri");

    public NowPlayingPanel(MediaService media)
    {
        InitializeComponent();
        _media = media;
        _onUpdated = state => Dispatcher.InvokeAsync(() => Apply(state));
        _media.Updated += _onUpdated;

        Root.BorderBrush = _palette.Edge;
        Root.Background = Palette.Surface(_background);
        _background.Color = _palette.Background;
        Foreground = _palette.Foreground;
        Resources["ProgressBrush"] = _palette.Progress;
        DiscCover.Hole = _background;
        SourceBadge.Background = _background;
        CardFadeStop.Color = _palette.Background;

        WaveSeek.Scrubbing += f =>
        {
            if (_duration > TimeSpan.Zero) DrawSeek(_duration * f);
        };
        WaveSeek.SeekRequested += async f =>
        {
            if (_duration <= TimeSpan.Zero) return;
            var target = _duration * f;
            _seekHeld = target;
            _seekHeldUntil = DateTime.UtcNow.AddSeconds(2);
            DrawSeek(target);
            await _media.SeekAsync(target);
        };
        SquiggleSeek.Scrubbing += f =>
        {
            if (_duration > TimeSpan.Zero) DrawSeek(_duration * f);
        };
        SquiggleSeek.SeekRequested += async f =>
        {
            if (_duration <= TimeSpan.Zero) return;
            var target = _duration * f;
            _seekHeld = target;
            _seekHeldUntil = DateTime.UtcNow.AddSeconds(2);
            DrawSeek(target);
            await _media.SeekAsync(target);
        };

        Apply(_media.Current);

        _seekTimer.Tick += (_, _) => UpdateSeekBar();
        VisualRoot.RenderTransform = _scale;

        Deactivated += (_, _) => { if (!HoldOpen && !Settings.PanelPinned) ClosePanel(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !Settings.PanelPinned) ClosePanel(); };
        PreviewMouseWheel += OnMouseWheel;
        VolumeBar.SizeChanged += (_, _) => RefreshVolume();
    }

    protected override void OnClosed(EventArgs e)
    {
        _lyricsCts?.Cancel();
        LiveSpectrum.Running = false;
        _media.Updated -= _onUpdated;
        _seekTimer.Stop();
        base.OnClosed(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;

        // No Alt+Tab entry.
        int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW);
        SyncWindowActivation();
    }

    internal void SyncWindowActivation()
    {
        if (_hwnd == IntPtr.Zero) return;
        int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        int next = Settings.PanelPinned ? (ex | Native.WS_EX_NOACTIVATE) : (ex & ~Native.WS_EX_NOACTIVATE);
        if (next != ex) Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, next);
    }

    /// <summary>Opens the panel over the island (<paramref name="anchor"/>, see Popups.Place) and focuses it so Esc / click-outside close it.</summary>
    internal void ShowAt(Native.RECT anchor, bool top, Size from, bool activate = true)
    {
        // WPF's Show() only the first time; afterwards hide/show through Win32 (see QuickBar).
        _closing = false;
        Opacity = 0;
        if (!IsVisible) Show();
        SyncWindowActivation();
        ApplyStyle();
        ApplyShape();
        Popups.Place(this, _hwnd, anchor, top);
        IsShown = true;
        TitleText.Running = ArtistText.Running = true;
        RefreshSpin();
        RefreshSessions();
        RefreshVolume();
        UpdateSeekBar();
        if (activate && !Settings.PanelPinned) Activate();

        // Grow out of the island: start at the capsule's size, pinned to the edge it hangs from, and ease out to full size.
        _from = from;
        _scale.CenterX = Root.ActualWidth / 2;
        _scale.CenterY = top ? 0 : Root.ActualHeight;
        Morph(1, 1, 1, null);
    }

    internal void RepositionAt(Native.RECT anchor, bool top)
    {
        if (!IsShown || _hwnd == IntPtr.Zero) return;
        Popups.Place(this, _hwnd, anchor, top);
    }

    private readonly ScaleTransform _scale = new();
    private Size _from;
    private bool _closing;

    /// <summary>
    /// Opening (<paramref name="sx"/> &gt;= 1): the surface shows at once and grows out of the capsule
    /// (280ms, EaseMorph) while the content fades in behind it, so it is never seen squashed.
    /// Closing: the content fades first (80ms), then the surface shrinks back (180ms, EaseOut).
    /// With reduced motion only the fades run.
    /// </summary>
    private void Morph(double sx, double sy, double opacity, EventHandler? done)
    {
        bool opening = sx >= 1;
        bool reduced = Motion.Reduced;
        double nowX = _scale.ScaleX, nowY = _scale.ScaleY; // the animated values, before the animations are cleared
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        if (opening && Opacity == 0)
        {
            // Opening from closed: start at the capsule's size.
            _scale.ScaleX = reduced ? 1 : Ratio(_from.Width, Root.ActualWidth);
            _scale.ScaleY = reduced ? 1 : Ratio(_from.Height, Root.ActualHeight);
        }
        else
        {
            // Reopened while closing (or the reverse): carry on from where the scale is now.
            _scale.ScaleX = nowX;
            _scale.ScaleY = nowY;
        }

        var spline = opening ? Motion.EaseMorph : Motion.EaseOut;
        double ms = opening ? 280 : 180, delay = opening ? 0 : 60;
        DoubleAnimationUsingKeyFrames Shape(double to)
        {
            var a = Motion.To(to, ms, spline);
            a.BeginTime = TimeSpan.FromMilliseconds(delay);
            return a;
        }

        var x = Shape(reduced ? 1 : sx);
        if (done != null) x.Completed += done;
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, x);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Shape(reduced ? 1 : sy));

        if (opening)
        {
            BeginAnimation(OpacityProperty, Motion.To(opacity, 60, Motion.EaseOut));
            var content = new DoubleAnimationUsingKeyFrames();
            double start = Opacity == 0 ? 0 : Inner.Opacity; // reopening mid-close keeps what is visible
            content.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            content.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));
            content.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240)), Motion.EaseOut));
            Inner.BeginAnimation(OpacityProperty, content);
        }
        else
        {
            Inner.BeginAnimation(OpacityProperty, Motion.To(0, 80, Motion.EaseOut));
            var fade = Motion.To(opacity, ms, Motion.EaseOut);
            fade.BeginTime = TimeSpan.FromMilliseconds(delay);
            BeginAnimation(OpacityProperty, fade);
        }
    }

    /// <summary>Configures the large panel for the active design: Disc, Ribbon, Cassette, Wave, Card, or Minimal.</summary>
    internal void ApplyStyle()
    {
        string style = Settings.Style;
        bool disc = style == "Disc";
        bool ribbon = style == "Ribbon";
        bool cassette = style == "Cassette";
        bool wave = style == "Wave";
        bool card = style == "Card";
        bool minimal = style == "Minimal";

        DiscCover.Visibility = disc ? Visibility.Visible : Visibility.Collapsed;
        CassetteDeck.Visibility = cassette ? Visibility.Visible : Visibility.Collapsed;
        SquareCover.Visibility = (disc || cassette) ? Visibility.Collapsed : Visibility.Visible;
        bool useSquiggle = !disc && !wave && Settings.ProgressStyle == "Squiggle";
        SeekBar.Visibility = (!disc && !wave && !useSquiggle) ? Visibility.Visible : Visibility.Collapsed;
        SquiggleSeek.Visibility = useSquiggle ? Visibility.Visible : Visibility.Collapsed;
        WaveSeek.Visibility = wave ? Visibility.Visible : Visibility.Collapsed;
        CardFadeMask.Visibility = card ? Visibility.Visible : Visibility.Collapsed;
        MinimalHalo.Visibility = minimal ? Visibility.Visible : Visibility.Collapsed;

        PlaceDockControls(wave);
        PlacePlayButton(disc, wave, minimal);

        // Grid placement
        if (card)
        {
            Grid.SetRow(CoverHost, 0);
            Grid.SetColumn(CoverHost, 0);
            Grid.SetColumnSpan(CoverHost, 4);
            CoverHost.HorizontalAlignment = HorizontalAlignment.Center;
            CoverHost.Margin = new Thickness(0, 0, 0, 10);
            GapCol.Width = new GridLength(0);
            Grid.SetRow(ContentStack, 2);
            Grid.SetColumn(ContentStack, 0);
            Grid.SetColumnSpan(ContentStack, 4);
        }
        else
        {
            Grid.SetRow(CoverHost, 0);
            Grid.SetColumn(CoverHost, 0);
            Grid.SetColumnSpan(CoverHost, 1);
            CoverHost.HorizontalAlignment = HorizontalAlignment.Left;
            CoverHost.Margin = new Thickness(0);
            GapCol.Width = new GridLength(wave ? 14 : 20);
            Grid.SetRow(ContentStack, 0);
            Grid.SetColumn(ContentStack, 2);
            Grid.SetColumnSpan(ContentStack, 1);
        }

        // Cover dimensions & corner radius
        if (ribbon)
        {
            SquareCover.Width = 120;
            SquareCover.Height = double.NaN;
            SquareCover.MinHeight = 160;
            SquareCoverBorder.CornerRadius = new CornerRadius(10);
        }
        else if (wave)
        {
            SquareCover.Width = 52;
            SquareCover.Height = 52;
            SquareCover.MinHeight = 0;
            SquareCoverBorder.CornerRadius = new CornerRadius(10);
        }
        else if (card)
        {
            SquareCover.Width = 268;
            SquareCover.Height = 220;
            SquareCover.MinHeight = 0;
            SquareCoverBorder.CornerRadius = new CornerRadius(14);
        }
        else if (minimal)
        {
            SquareCover.Width = 84;
            SquareCover.Height = 84;
            SquareCover.MinHeight = 0;
            SquareCoverBorder.CornerRadius = new CornerRadius(12);
        }

        // Typography & row order
        Grid.SetRow(TitleText, ribbon ? 1 : 0);
        Grid.SetRow(ArtistText, ribbon ? 0 : 1);
        TitleText.CenterWhenFits = ArtistText.CenterWhenFits = !(wave || minimal);

        if (ribbon)
        {
            TitleText.SetValue(TextElement.FontFamilyProperty, Amiri);
            TitleText.SetValue(TextElement.FontSizeProperty, 30.0);
            TitleText.SetValue(TextElement.FontWeightProperty, FontWeights.Normal);
            TitleText.Margin = new Thickness(0, 2, 0, 6);
            ArtistText.SetValue(TextElement.FontSizeProperty, 13.0);
            ArtistText.Margin = new Thickness(0);
        }
        else
        {
            TitleText.ClearValue(TextElement.FontFamilyProperty);
            TitleText.SetValue(TextElement.FontSizeProperty, wave ? 14.0 : card ? 18.0 : minimal ? 16.0 : 17.0);
            TitleText.SetValue(TextElement.FontWeightProperty, FontWeights.SemiBold);
            TitleText.Margin = new Thickness(0);
            ArtistText.SetValue(TextElement.FontSizeProperty, wave ? 11.5 : minimal ? 12.5 : 13.0);
            ArtistText.Margin = new Thickness(0, wave ? 1 : 4, 0, 0);
        }

        // Seek & time readout
        SeekArea.Width = wave ? 190 : card ? 248 : minimal ? 230 : 240;
        SeekArea.Margin = new Thickness(0, wave ? 4 : minimal ? 8 : 12, 0, 0);
        LyricsText.TextAlignment = (wave || minimal) ? TextAlignment.Left : TextAlignment.Center;
        LyricsText.MaxWidth = SeekArea.Width;
        LiveSpectrum.Mode = Settings.SpectrumStyle;
        LiveSpectrum.Width = SeekArea.Width;
        LiveSpectrum.Visibility = (Settings.SpectrumStyle != "Off" && !wave) ? Visibility.Visible : Visibility.Collapsed;
        TimesRow.Visibility = (ribbon || card) ? Visibility.Visible : Visibility.Collapsed;
        TimeText.Visibility = (disc || cassette || minimal) ? Visibility.Visible : Visibility.Collapsed;

        // Transport & volume density
        bool showExtra = !(wave || minimal);
        ShuffleHost.Visibility = RepeatHost.Visibility = showExtra ? Visibility.Visible : Visibility.Collapsed;
        PrevButton.Width = PrevButton.Height = NextButton.Width = NextButton.Height = wave ? 32 : 44;
        PrevButton.FontSize = NextButton.FontSize = wave ? 14 : 17;
        VolumeRow.Width = wave ? 116 : card ? 248 : minimal ? 230 : 240;

        // Source app badge
        SourceBadge.HorizontalAlignment = disc ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        SourceBadge.VerticalAlignment = disc ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        SourceBadge.Margin = disc ? new Thickness(96, 96, 0, 0) : new Thickness(0, 0, -5, -5);

        Root.MaxWidth = ribbon ? 760 : wave ? 690 : card ? 320 : minimal ? 420 : double.PositiveInfinity;

        if (!card)
        {
            CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CoverScale.ScaleX = CoverScale.ScaleY = 1;
        }

        RefreshSpin();
    }

    private void PlaceDockControls(bool wave)
    {
        if (wave && DockSidePanel.Children.Count == 0)
        {
            ContentStack.Children.Remove(ControlsRow);
            ContentStack.Children.Remove(VolumeRow);
            ControlsRow.Margin = new Thickness(0);
            VolumeRow.Margin = new Thickness(10, 0, 0, 0);
            DockSidePanel.Children.Add(ControlsRow);
            DockSidePanel.Children.Add(VolumeRow);
            DockSidePanel.Visibility = Visibility.Visible;
        }
        else if (!wave && DockSidePanel.Children.Count > 0)
        {
            DockSidePanel.Children.Remove(ControlsRow);
            DockSidePanel.Children.Remove(VolumeRow);
            DockSidePanel.Visibility = Visibility.Collapsed;
            ControlsRow.Margin = new Thickness(0, 8, 0, 0);
            VolumeRow.Margin = new Thickness(0, 6, 0, 0);
            ContentStack.Children.Add(ControlsRow);
            ContentStack.Children.Add(VolumeRow);
        }
    }

    /// <summary>
    /// "Disc": play/pause sits in the record's hole (44, round). Others: filled circle in the transport row.
    /// </summary>
    private void PlacePlayButton(bool disc, bool wave, bool minimal)
    {
        bool inHole = DiscCover.HoleContent == PlayPauseButton;
        if (disc && !inHole)
        {
            PlayHost.Children.Remove(PlayPauseButton);
            DiscCover.HoleContent = PlayPauseButton;
        }
        else if (!disc && inHole)
        {
            DiscCover.HoleContent = null;
            PlayHost.Children.Add(PlayPauseButton);
        }
        PlayPauseButton.Width = PlayPauseButton.Height = disc ? 44 : wave ? 36 : minimal ? 42 : 48;
        PlayPauseButton.FontSize = disc ? 20 : wave ? 16 : minimal ? 19 : 22;
        MinimalHalo.Width = MinimalHalo.Height = 50;
        TintPlayButton();
    }

    private void TintPlayButton()
    {
        if (Settings.Style == "Disc")
        {
            PlayPauseButton.ClearValue(BackgroundProperty);
            PlayPauseButton.ClearValue(ForegroundProperty);
            return;
        }
        PlayPauseButton.Background = _palette.Foreground;
        var bg = _palette.Background;
        PlayPauseButton.Foreground = new SolidColorBrush(Color.FromRgb(bg.R, bg.G, bg.B));
    }

    /// <summary>The record/cassette/halo spins, waveform ripples, and the seek timer ticks only while open and playing.</summary>
    private void RefreshSpin()
    {
        bool live = IsShown && _playing;
        string style = Settings.Style;
        DiscCover.Spinning = live && style == "Disc";
        CassetteDeck.Spinning = live && style == "Cassette";
        WaveSeek.Running = live && style == "Wave";
        SquiggleSeek.Running = live && style is not ("Disc" or "Wave") && Settings.ProgressStyle == "Squiggle";
        LiveSpectrum.Running = live && style != "Wave" && Settings.SpectrumStyle != "Off";
        UpdateMinimalHalo(live && style == "Minimal");
        UpdateCardAliveState();
        _seekTimer.Interval = TimeSpan.FromMilliseconds(Settings.ShowLyrics && _lyrics.Count > 0 ? 200 : 500);
        if (live) _seekTimer.Start(); else _seekTimer.Stop();
    }

    private void UpdateMinimalHalo(bool spin)
    {
        if (spin && !Motion.Reduced)
        {
            if (HaloRotate.HasAnimatedProperties) return;
            var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(10)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(anim, 24);
            HaloRotate.BeginAnimation(RotateTransform.AngleProperty, anim);
        }
        else if (HaloRotate.HasAnimatedProperties)
        {
            double cur = HaloRotate.Angle;
            HaloRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            HaloRotate.Angle = cur;
        }
    }

    private void UpdateCardAliveState()
    {
        if (Settings.Style != "Card") return;
        double target = IsShown && _playing ? 1.0 : 0.94;
        if (Motion.Reduced)
        {
            CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CoverScale.ScaleX = CoverScale.ScaleY = target;
            return;
        }
        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, Motion.To(target, 280, Motion.EaseMorph));
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion.To(target, 280, Motion.EaseMorph));
    }

    private static double Ratio(double part, double whole) => whole > 0 ? Math.Clamp(part / whole, 0.05, 1) : 1;

    /// <summary>Normal: 18px corners. Sharp: 8px corners. Capsule: fully rounded ends (capped for portrait Card mode).</summary>
    internal void ApplyShape()
    {
        string shape = Settings.PanelShape;
        bool capsule = shape == "Capsule";
        bool card = Settings.Style == "Card";

        double side = capsule && !card ? 40 : Settings.Style == "Wave" ? 16 : 20;
        double vert = Settings.Style == "Wave" ? 12 : 20;
        Root.Padding = new Thickness(side, vert, side, vert);

        Root.Width = double.NaN; // size to content, so the seek times and buttons are never cut off
        UpdateLayout();
        double radius = shape switch
        {
            "Capsule" => card ? 28 : Root.ActualHeight / 2,
            "Sharp" => 8,
            _ => 18,
        };
        Root.CornerRadius = new CornerRadius(radius);
    }

    /// <summary>Whether the panel is currently on screen (WPF's IsVisible stays true once shown).</summary>
    public bool IsShown { get; private set; }

    /// <summary>The island's settings menu is open over the panel: losing focus to it must not close the panel.</summary>
    internal bool HoldOpen { get; set; }

    /// <summary>Raised when the panel closes, so the island can come back.</summary>
    public event Action? Hidden;

    public void ClosePanel(bool instant = false)
    {
        if (!IsShown || (_closing && !instant)) return;
        EndDrag();
        if (instant)
        {
            _closing = false;
            IsShown = false;
            TitleText.Running = ArtistText.Running = false;
            RefreshSpin();
            _seekTimer.Stop();
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
            Hidden?.Invoke();
            return;
        }
        _closing = true;

        // Shrink back into the island, then hide; the island fades back in when Hidden fires.
        Morph(Ratio(_from.Width, Root.ActualWidth), Ratio(_from.Height, Root.ActualHeight), 0, (_, _) =>
        {
            if (!_closing) return; // reopened while shrinking
            _closing = false;
            IsShown = false;
            TitleText.Running = ArtistText.Running = false;
            RefreshSpin();
            _seekTimer.Stop();
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
            Hidden?.Invoke();
        });
    }

    private MediaState? _lastState;

    /// <summary>Re-tints with the current accent mode (called when the setting changes).</summary>
    internal void RefreshAccent()
    {
        if (_lastState != null && Theme.PopupSource(_lastState.CoverColor) != _paletteSource) Apply(_lastState);
        if (_lastState != null) UpdateGlass(_lastState.Cover);
    }

    private ImageSource? _glassFor; // the cover the glass background was made from; null = no glass

    /// <summary>"Glass" mode: the blurred cover behind the panel, made once per cover.</summary>
    private void UpdateGlass(ImageSource? cover)
    {
        var want = Settings.AccentMode == "Glass" ? cover : null;
        if (ReferenceEquals(want, _glassFor)) return;
        _glassFor = want;
        Root.Background = Palette.Surface(_background, want != null ? Palette.Blurred(want) : null);
    }

    private string? _sourceApp;

    private async Task ShowSourceAsync(string app)
    {
        if (app == _sourceApp) return;
        _sourceApp = app;
        var icon = await MediaService.AppIconAsync(app);
        if (app != _sourceApp) return; // the song moved on meanwhile
        SourceBrush.ImageSource = icon;
        SourceBadge.Visibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Apply(MediaState state)
    {
        TitleText.FadeTo(state.Title);
        ArtistText.FadeTo(state.Artist);
        Motion.FlipSwap(CoverBrush, SquareCoverBorder, state.Cover ?? Disc.NoCoverSquare);
        DiscCover.Cover = state.Cover;
        CassetteDeck.Cover = state.Cover;
        UpdateGlass(state.Cover);
        _ = ShowSourceAsync(state.SourceApp);
        _ = LoadLyricsIfChangedAsync(state);
        _playing = state.IsPlaying;
        RefreshSpin();
        if (IsShown) UpdateSeekBar();

        _lastState = state;

        // Recolor (with a fade) only when the song's color actually changes.
        var source = Theme.PopupSource(state.CoverColor);
        if (source != _paletteSource)
        {
            _paletteSource = source;
            _palette = Palette.For(source);
            _palette.ApplyTo(this, Root, _background);
            CardFadeStop.Color = _palette.Background;
            TintPlayButton();
        }

        RefreshSessions();
        RefreshVolume();

        Motion.SwapGlyph(PlayPauseButton, state.IsPlaying ? "\uF8AE" : "\uF5B0");
        CoverPlayGlyph.Text = state.IsPlaying ? "\uF8AE" : "\uF5B0";
        PrevButton.IsEnabled = state.CanPrevious;
        PlayPauseButton.IsEnabled = state.CanPlayPause;
        NextButton.IsEnabled = state.CanNext;

        // Shuffle/repeat only work when the source app supports them.
        ShuffleButton.IsEnabled = state.CanShuffle;
        bool shuffleOn = state.CanShuffle && state.IsShuffle;
        ShuffleButton.Foreground = shuffleOn ? _palette.Active : _palette.Inactive;
        ShuffleDot.Fill = _palette.Active;
        ShuffleDot.Visibility = shuffleOn ? Visibility.Visible : Visibility.Hidden;

        RepeatButton.IsEnabled = state.CanRepeat;
        RepeatButton.Content = state.Repeat == MediaPlaybackAutoRepeatMode.Track ? "\uE8ED" : "\uE8EE";
        bool repeatOn = state.CanRepeat && state.Repeat != MediaPlaybackAutoRepeatMode.None;
        RepeatButton.Foreground = repeatOn ? _palette.Active : _palette.Inactive;
        RepeatDot.Fill = _palette.Active;
        RepeatDot.Visibility = repeatOn ? Visibility.Visible : Visibility.Hidden;

        if (!state.HasSession) ClosePanel();
    }

    private void UpdateSeekBar()
    {
        if (_dragging) return;

        var timeline = _media.GetTimeline();
        if (timeline is not { } t)
        {
            // No length to show (no track, or a live stream): keep the bar's space but grey it out.
            _duration = TimeSpan.Zero;
            _canSeek = false;
            SeekArea.Opacity = 0.35;
            SeekBar.Cursor = null;
            DrawSeek(TimeSpan.Zero);
            DurationText.Text = "0:00";
            return;
        }

        _duration = t.Duration;
        _canSeek = t.CanSeek;
        SeekArea.Opacity = 1;
        SeekBar.Cursor = t.CanSeek ? Cursors.Hand : null;
        DurationText.Text = FormatTime(t.Duration);

        var position = t.Position;
        if (_seekHeld is { } held)
        {
            // Apps report the new position a little late; don't let the bar jump back meanwhile.
            if (DateTime.UtcNow < _seekHeldUntil && (position - held).Duration() > TimeSpan.FromSeconds(2))
                position = held;
            else
                _seekHeld = null;
        }
        DrawSeek(position);
    }

    private void DrawSeek(TimeSpan position)
    {
        double fraction = _duration > TimeSpan.Zero ? Math.Clamp(position / _duration, 0, 1) : 0;
        double width = SeekBar.ActualWidth;
        SeekFill.Width = width * fraction;
        Motion.Glide(DiscCover, Disc.ProgressProperty, fraction, _dragging ? 0 : _seekTimer.Interval.TotalMilliseconds, 1);
        CassetteDeck.Progress = fraction;
        WaveSeek.Progress = fraction;
        SquiggleSeek.Progress = fraction;
        UpdateLyricLine(position);
        SeekThumb.Margin = new Thickness(Math.Clamp(width * fraction - SeekThumb.Width / 2, 0, Math.Max(0, width - SeekThumb.Width)), 0, 0, 0);
        ElapsedText.Text = FormatTime(position);
        TimeText.Text = FormatTime(position) + " / " + FormatTime(_duration);
    }

    internal void RefreshLyricsVisibility()
    {
        if (!Settings.ShowLyrics)
        {
            LyricsText.Visibility = Visibility.Collapsed;
            return;
        }
        if (_lastState != null) _ = LoadLyricsIfChangedAsync(_lastState);
        UpdateSeekBar();
    }

    private async Task LoadLyricsIfChangedAsync(MediaState state)
    {
        if (!Settings.ShowLyrics || !state.HasSession || string.IsNullOrWhiteSpace(state.Title))
        {
            _lyrics = Array.Empty<LyricLine>();
            LyricsText.Visibility = Visibility.Collapsed;
            _seekTimer.Interval = TimeSpan.FromMilliseconds(500);
            return;
        }

        string key = $"{state.Artist}|{state.Title}";
        if (key == _lyricsKey) return;
        _lyricsKey = key;
        _lyrics = Array.Empty<LyricLine>();
        LyricsText.Visibility = Visibility.Collapsed;
        _seekTimer.Interval = TimeSpan.FromMilliseconds(500);

        _lyricsCts?.Cancel();
        var cts = _lyricsCts = new CancellationTokenSource();
        try { await Task.Delay(250, cts.Token); }
        catch (OperationCanceledException) { return; }

        var dur = _media.GetTimeline()?.Duration ?? TimeSpan.Zero;
        var lines = await LyricsService.GetAsync(state.Title, state.Artist, dur, cts.Token);
        if (cts.IsCancellationRequested || key != _lyricsKey) return;

        _lyrics = lines;
        _seekTimer.Interval = TimeSpan.FromMilliseconds(Settings.ShowLyrics && _lyrics.Count > 0 ? 200 : 500);
        if (IsShown) UpdateSeekBar();
    }

    private void UpdateLyricLine(TimeSpan position)
    {
        if (!Settings.ShowLyrics || _lyrics.Count == 0)
        {
            if (LyricsText.Visibility == Visibility.Visible) LyricsText.Visibility = Visibility.Collapsed;
            return;
        }
        string? line = LyricsService.LineAt(_lyrics, position + TimeSpan.FromMilliseconds(200));
        if (string.IsNullOrWhiteSpace(line))
        {
            if (LyricsText.Visibility == Visibility.Visible) LyricsText.Visibility = Visibility.Collapsed;
            return;
        }
        if (LyricsText.Text != line) LyricsText.Text = line;
        if (LyricsText.Visibility != Visibility.Visible) LyricsText.Visibility = Visibility.Visible;
    }

    private TimeSpan PositionAt(MouseEventArgs e)
    {
        if (Settings.Style == "Disc")
        {
            // Angle clockwise from 12 o'clock around the record's center = how far into the track.
            var p = e.GetPosition(DiscCover);
            double c = DiscCover.ActualWidth / 2;
            double turn = Math.Atan2(p.X - c, c - p.Y) / (2 * Math.PI);
            return _duration * (turn < 0 ? turn + 1 : turn);
        }
        double width = SeekBar.ActualWidth;
        double fraction = width > 0 ? Math.Clamp(e.GetPosition(SeekBar).X / width, 0, 1) : 0;
        return _duration * fraction;
    }

    private void Seek_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_canSeek || _duration <= TimeSpan.Zero) return;
        if (sender == DiscCover)
        {
            // Only the ring seeks; a click on the cover itself does nothing.
            if (!OnRing(e)) return;
        }
        _dragging = true;
        ((UIElement)sender).CaptureMouse();
        DrawSeek(PositionAt(e));
        e.Handled = true;
    }

    /// <summary>The transparent background makes the record's whole square clickable; this keeps it to a band around the ring.</summary>
    private bool OnRing(MouseEventArgs e)
    {
        var p = e.GetPosition(DiscCover);
        double c = DiscCover.ActualWidth / 2;
        double d = Math.Sqrt((p.X - c) * (p.X - c) + (p.Y - c) * (p.Y - c));
        return d >= c - DiscCover.RingThickness - DiscCover.RingGap - 6 && d <= c + 6;
    }

    private void Seek_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging) DrawSeek(PositionAt(e));
        if (sender == DiscCover) DiscCover.ShowThumb = _dragging || (_canSeek && OnRing(e));
    }

    private void Disc_MouseLeave(object sender, MouseEventArgs e) => DiscCover.ShowThumb = _dragging;

    private async void Seek_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        var target = PositionAt(e);
        EndDrag();
        DrawSeek(target);
        _seekHeld = target;
        _seekHeldUntil = DateTime.UtcNow.AddSeconds(2);
        await _media.SeekAsync(target);
    }

    private void EndDrag()
    {
        _dragging = false;
        _volDragging = false;
        DiscCover.ShowThumb = false;
        if (SeekBar.IsMouseCaptured) SeekBar.ReleaseMouseCapture();
        if (DiscCover.IsMouseCaptured) DiscCover.ReleaseMouseCapture();
        if (VolumeBar.IsMouseCaptured) VolumeBar.ReleaseMouseCapture();
    }

    internal void RefreshVolume() =>
        DrawVolume(VolumeService.Get(_lastState?.SourceApp, Settings.VolumeMode == "App"));

    private void DrawVolume(VolumeState v)
    {
        double width = VolumeBar.ActualWidth;
        if (width > 0)
        {
            double frac = Math.Clamp(v.Level, 0f, 1f);
            VolumeFill.Width = width * frac;
            VolumeThumb.Margin = new Thickness(Math.Clamp(width * frac - VolumeThumb.Width / 2, 0, Math.Max(0, width - VolumeThumb.Width)), 0, 0, 0);
        }
        VolumeText.Text = $"{Math.Round(v.Level * 100)}%";
        VolumeButton.Content = v.Muted || v.Level <= 0.001f ? "\uE74F"
            : v.Level < 0.34f ? "\uE993"
            : v.Level < 0.67f ? "\uE994"
            : "\uE995";
        VolumeButton.ToolTip = v.IsAppSession ? "صوت التطبيق (اضغط للكتم)" : "صوت النظام (اضغط للكتم)";
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        DrawVolume(VolumeService.Adjust(e.Delta > 0 ? 0.05f : -0.05f, _lastState?.SourceApp, Settings.VolumeMode == "App"));
    }

    private void VolumeMute_Click(object sender, RoutedEventArgs e) =>
        DrawVolume(VolumeService.ToggleMute(_lastState?.SourceApp, Settings.VolumeMode == "App"));

    private float VolumeAt(MouseEventArgs e)
    {
        double width = VolumeBar.ActualWidth;
        return width > 0 ? (float)Math.Clamp(e.GetPosition(VolumeBar).X / width, 0, 1) : 0f;
    }

    private void Volume_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _volDragging = true;
        VolumeBar.CaptureMouse();
        DrawVolume(VolumeService.Set(VolumeAt(e), _lastState?.SourceApp, Settings.VolumeMode == "App"));
        e.Handled = true;
    }

    private void Volume_MouseMove(object sender, MouseEventArgs e)
    {
        if (_volDragging)
            DrawVolume(VolumeService.Set(VolumeAt(e), _lastState?.SourceApp, Settings.VolumeMode == "App"));
    }

    private void Volume_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_volDragging) return;
        _volDragging = false;
        if (VolumeBar.IsMouseCaptured) VolumeBar.ReleaseMouseCapture();
        DrawVolume(VolumeService.Set(VolumeAt(e), _lastState?.SourceApp, Settings.VolumeMode == "App"));
    }

    private void RefreshSessions()
    {
        var sessions = _media.Sessions;
        SessionsRow.Children.Clear();
        if (sessions.Count <= 1)
        {
            SessionsRow.Visibility = Visibility.Collapsed;
            return;
        }
        SessionsRow.Visibility = Visibility.Visible;
        foreach (var s in sessions)
        {
            var btn = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(3, 0, 3, 0),
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                ToolTip = s.DisplayName,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(s.IsSelected ? 1.5 : 1),
                BorderBrush = s.IsSelected ? _palette.Active : _palette.Edge,
                Tag = s.SourceApp,
            };
            var img = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
            var fallback = new TextBlock
            {
                Text = s.DisplayName.Length > 0 ? s.DisplayName[..1].ToUpperInvariant() : "♪",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = _palette.Foreground,
            };
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 4,
                Height = 4,
                Fill = _palette.Active,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 1, 1),
                Visibility = s.IsPlaying ? Visibility.Visible : Visibility.Collapsed,
            };
            var grid = new Grid { Width = 22, Height = 22 };
            grid.Children.Add(fallback);
            grid.Children.Add(img);
            grid.Children.Add(dot);

            var tpl = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(13));
            borderFactory.SetValue(Border.BackgroundProperty, s.IsSelected ? new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent);
            borderFactory.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            borderFactory.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = new(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(cp);
            tpl.VisualTree = borderFactory;
            btn.Template = tpl;
            btn.Content = grid;
            btn.Click += (_, _) => _media.SelectSession(s.SourceApp);

            SessionsRow.Children.Add(btn);
            _ = LoadChipIconAsync(s.SourceApp, img, fallback);
        }
    }

    private static async Task LoadChipIconAsync(string aumid, Image img, TextBlock fallback)
    {
        var icon = await MediaService.AppIconAsync(aumid);
        if (icon != null)
        {
            img.Source = icon;
            fallback.Visibility = Visibility.Collapsed;
        }
    }

    private static string FormatTime(TimeSpan t) =>
        t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    private async void SquareCover_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        await _media.TogglePlayPauseAsync();
    }

    private void SquareCover_MouseEnter(object sender, MouseEventArgs e)
    {
        if (Settings.Style is "Minimal" or "Wave" or "Card")
            CoverPlayOverlay.BeginAnimation(OpacityProperty, Motion.To(1, 120, Motion.EaseOut));
    }

    private void SquareCover_MouseLeave(object sender, MouseEventArgs e) =>
        CoverPlayOverlay.BeginAnimation(OpacityProperty, Motion.To(0, 140, Motion.EaseOut));

    private async void Prev_Click(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    private async void PlayPause_Click(object sender, RoutedEventArgs e) => await _media.TogglePlayPauseAsync();
    private async void Next_Click(object sender, RoutedEventArgs e) => await _media.NextAsync();
    private async void Shuffle_Click(object sender, RoutedEventArgs e) => await _media.ToggleShuffleAsync();
    private async void Repeat_Click(object sender, RoutedEventArgs e) => await _media.CycleRepeatAsync();
}
