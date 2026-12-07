using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TaskbarMedia;

/// <summary>
/// The island: a floating capsule with the cover, title and quick controls (see Island).
/// Never takes focus, so the app you are using stays active.
/// </summary>
public partial class QuickBar : Window
{
    private readonly MediaService _media;
    private readonly Action<MediaState> _onUpdated;

    /// <summary>Raised when the cover is clicked (opens the large panel).</summary>
    public event Action? CoverClicked;
    private readonly SolidColorBrush _background = new(Colors.Transparent);
    private Palette _palette = Palette.For(null);
    private Color? _paletteSource;
    private IntPtr _hwnd;
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _volHudTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private DateTime _hoverEnteredUtc = DateTime.MaxValue;
    private bool _playing;

    public QuickBar(MediaService media)
    {
        InitializeComponent();
        _media = media;
        _onUpdated = state => Dispatcher.InvokeAsync(() => Apply(state));
        _media.Updated += _onUpdated;

        Root.BorderBrush = _palette.Edge;
        Root.Background = Palette.Surface(_background);
        Root.Tag = _background; // the cover tooltip is placed on Root and takes its background from here (App.xaml)
        VisualRoot.RenderTransform = new TransformGroup { Children = { _enterScale, _enterSlide } };
        _background.Color = _palette.Background;
        Foreground = _palette.Foreground;
        Resources["ProgressBrush"] = _palette.Progress;
        DiscCover.Hole = _background;
        _progressTimer.Tick += (_, _) => UpdateProgress();
        _volHudTimer.Tick += (_, _) => { _volHudTimer.Stop(); VolumeHud.Visibility = Visibility.Collapsed; };

        MouseEnter += (_, _) => _hoverEnteredUtc = DateTime.UtcNow;
        MouseLeave += (_, _) => _hoverEnteredUtc = DateTime.MaxValue;
        PreviewMouseWheel += OnMouseWheel;

        ApplyStyle();
        Apply(_media.Current);
        CoverGrid.MouseLeftButtonUp += (_, _) => CoverClicked?.Invoke();
    }

    protected override void OnClosed(EventArgs e)
    {
        _media.Updated -= _onUpdated;
        base.OnClosed(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;

        // No activation (keeps focus in the user's app) and no Alt+Tab entry.
        int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
    }

    /// <summary>
    /// Shows the capsule at <paramref name="anchor"/> (see Popups.Place), with fully rounded ends.
    /// </summary>
    internal void ShowAt(Native.RECT anchor, bool top)
    {
        // WPF's Show() only the first time; after that the window is hidden/shown directly
        // through Win32 so WPF doesn't redo its show/activation logic every time.
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        bool appearing = !IsShown;
        if (!IsShown)
        {
            if (Settings.PanelShape == "Capsule")
            {
                // Pad the ends by half the height so the cover and buttons stay clear of the curve.
                Root.Padding = new Thickness(8, 6, 8, 6);
                UpdateLayout();
                double radius = Root.ActualHeight / 2;
                Root.CornerRadius = new CornerRadius(radius);
                Root.Padding = new Thickness(Math.Max(8, radius * 0.5), 6, Math.Max(8, radius * 0.5), 6);
                UpdateLayout();
            }
            else
            {
                Root.CornerRadius = new CornerRadius(Settings.PanelShape == "Sharp" ? 6 : 14);
                Root.Padding = new Thickness(10, 6, 10, EffectiveStyle == "Ribbon" ? 5 : 6);
            }
        }

        Popups.Place(this, _hwnd, anchor, top);
        if (!appearing) return; // the guard timer calls this only when needed; animate only a real appearance

        IsShown = true;
        TitleText.Running = ArtistText.Running = true;
        RefreshMotion();

        BeginAnimation(OpacityProperty, Motion.To(1, 160, Motion.EaseOut));
        if (Motion.Reduced) return;
        // Grow from 0.96 and slide 4px out of the edge it hangs from.
        VisualRoot.RenderTransformOrigin = new Point(0.5, top ? 0 : 1);
        _enterScale.BeginAnimation(ScaleTransform.ScaleXProperty, Motion.To(1, 160, Motion.EaseOut, 0.96));
        _enterScale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion.To(1, 160, Motion.EaseOut, 0.96));
        _enterSlide.BeginAnimation(TranslateTransform.YProperty, Motion.To(0, 160, Motion.EaseOut, top ? -4 : 4));
    }

    private readonly ScaleTransform _enterScale = new();
    private readonly TranslateTransform _enterSlide = new();

    /// <summary>Whether the bar is currently on screen (WPF's IsVisible stays true once shown).</summary>
    public bool IsShown { get; private set; }

    /// <summary>
    /// Hides the bar with a short fade; <paramref name="instant"/> skips it (full-screen apps, style changes).
    /// A ShowAt during the fade cancels the hide.
    /// </summary>
    public void HideBar(bool instant = false)
    {
        if (!IsShown) return;
        IsShown = false;
        TitleText.Running = ArtistText.Running = false;
        RefreshMotion();
        if (instant)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
            return;
        }
        var fade = Motion.To(0, 120, Motion.EaseOut);
        fade.Completed += (_, _) => { if (!IsShown) Native.ShowWindow(_hwnd, Native.SW_HIDE); };
        BeginAnimation(OpacityProperty, fade);
    }

    private MediaState? _lastState;

    /// <summary>Re-tints with the current accent mode (called when the setting changes).</summary>
    internal void RefreshAccent()
    {
        if (_lastState != null && Theme.PopupSource(_lastState.CoverColor) != _paletteSource) Apply(_lastState);
    }

    private static string EffectiveStyle => Settings.BarStyle == "Match" ? Settings.Style : Settings.BarStyle;

    /// <summary>Switches the collapsed bar between Disc, Ribbon, and Minimal (matching the panel or overridden).</summary>
    internal void ApplyStyle()
    {
        string style = EffectiveStyle;
        bool disc = style == "Disc";
        bool minimal = style == "Minimal";
        DiscCover.Visibility = disc ? Visibility.Visible : Visibility.Collapsed;
        SquareCover.Visibility = disc ? Visibility.Collapsed : Visibility.Visible;
        ArtistText.Visibility = disc ? Visibility.Visible : Visibility.Collapsed;
        ProgressLine.Visibility = (disc || minimal) ? Visibility.Collapsed : Visibility.Visible;
        PrevButton.Visibility = NextButton.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        MinimalHalo.Visibility = minimal ? Visibility.Visible : Visibility.Collapsed;
        if (_lastState != null) Apply(_lastState);
        HideBar(instant: true); // shape and size are worked out again on the next show
    }

    /// <summary>Spinning, halo, and the progress timer run only while the bar is on screen and something plays.</summary>
    private void RefreshMotion()
    {
        bool live = IsShown && _playing;
        string style = EffectiveStyle;
        DiscCover.Spinning = live && style == "Disc";
        UpdateMinimalHalo(live && style == "Minimal");
        if (live) _progressTimer.Start(); else _progressTimer.Stop();
        UpdateProgress();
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

    private void UpdateProgress()
    {
        var t = _media.GetTimeline();
        double fraction = t is { } v ? v.Position / v.Duration : 0;
        fraction = Math.Clamp(double.IsFinite(fraction) ? fraction : 0, 0, 1);
        double ms = _progressTimer.Interval.TotalMilliseconds;
        Motion.Glide(DiscCover, Disc.ProgressProperty, fraction, ms, 1);
        double width = ProgressLine.ActualWidth;
        if (width > 0) Motion.Glide(ProgressFill, WidthProperty, width * fraction, ms, width);
    }

    private void Apply(MediaState state)
    {
        bool ribbon = EffectiveStyle == "Ribbon";
        TitleText.FadeTo(ribbon && state.Artist.Length > 0 && state.Title.Length > 0 ? state.Title + " — " + state.Artist : state.Title);
        ArtistText.FadeTo(state.Artist);
        Motion.CrossFade(CoverBrush, OldCoverBrush, OldCover, state.Cover ?? Disc.NoCoverSquare);
        DiscCover.Cover = state.Cover;
        Body.Opacity = state.IsPlaying ? 1 : 0.75;

        _lastState = state;

        // Recolor (with a fade) only when the song's color actually changes.
        var source = Theme.PopupSource(state.CoverColor);
        if (source != _paletteSource)
        {
            _paletteSource = source;
            _palette = Palette.For(source);
            _palette.ApplyTo(this, Root, _background);
        }

        Motion.SwapGlyph(PlayPauseButton, state.IsPlaying ? "\uF8AE" : "\uF5B0");
        PrevButton.IsEnabled = state.CanPrevious;
        PlayPauseButton.IsEnabled = state.CanPlayPause;
        NextButton.IsEnabled = state.CanNext;

        _playing = state.IsPlaying;
        RefreshMotion();
        if (!state.HasSession) HideBar();
    }

    private void OnMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (_hoverEnteredUtc == DateTime.MaxValue || (DateTime.UtcNow - _hoverEnteredUtc).TotalMilliseconds < 150)
            return;
        e.Handled = true;
        var v = VolumeService.Adjust(e.Delta > 0 ? 0.05f : -0.05f, _lastState?.SourceApp, Settings.VolumeMode == "App");
        VolumeHudGlyph.Text = v.Muted || v.Level <= 0.001f ? "\uE74F"
            : v.Level < 0.34f ? "\uE993"
            : v.Level < 0.67f ? "\uE994"
            : "\uE995";
        VolumeHudText.Text = $"{Math.Round(v.Level * 100)}%";
        VolumeHud.Visibility = Visibility.Visible;
        _volHudTimer.Stop();
        _volHudTimer.Start();
    }

    private async void Prev_Click(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    private async void PlayPause_Click(object sender, RoutedEventArgs e) => await _media.TogglePlayPauseAsync();
    private async void Next_Click(object sender, RoutedEventArgs e) => await _media.NextAsync();
}
