using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace TaskbarMedia;

/// <summary>
/// The cover as a record: a round cover that spins while playing (and stops in place when paused),
/// a hole in the middle, and an optional progress ring around it. Ring and hole follow the window's colors.
/// </summary>
public sealed class Disc : Grid
{
    private readonly ImageBrush _cover = new() { Stretch = Stretch.UniformToFill };
    private readonly ImageBrush _oldCoverBrush = new() { Stretch = Stretch.UniformToFill };
    private readonly Ellipse _oldCover = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly RotateTransform _rotate = new();
    private readonly AnimationClock _clock;
    private readonly Ellipse _track = new() { Opacity = 0.25 };
    private readonly Path _ring = new() { StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly Ellipse _hole = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _thumb = new() { Opacity = 0, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly TranslateTransform _thumbShift = new();
    private readonly ArcSegment _ringArc = new() { SweepDirection = SweepDirection.Clockwise, IsStroked = true };
    private readonly PathFigure _ringFigure = new();
    private readonly PathGeometry _ringGeometry = new();
    private readonly EllipseGeometry _fullRingGeometry = new();
    private readonly Grid _vinyl = new() { IsHitTestVisible = false }; // grooves, rim and sheen over the cover
    private bool _spinning;
    private bool _thumbShown;

    /// <summary>Ring thickness; 0 = no ring.</summary>
    public double RingThickness { get; set; }

    /// <summary>Gap between the ring and the cover.</summary>
    public double RingGap { get; set; } = 2;

    /// <summary>Hole diameter as a share of the cover's.</summary>
    public double HoleScale { get; set; } = 0.28;

    private readonly ContentControl _holeContent = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Focusable = false };

    /// <summary>An element shown on the hole (e.g. the play button); it stays still while the record spins.</summary>
    public UIElement? HoleContent
    {
        get => _holeContent.Content as UIElement;
        set => _holeContent.Content = value;
    }

    public Disc()
    {
        FlowDirection = FlowDirection.LeftToRight; // the ring always runs clockwise
        var cover = new Ellipse { Fill = _cover, RenderTransform = _rotate, RenderTransformOrigin = new Point(0.5, 0.5), CacheMode = new BitmapCache() };
        var face = new Grid();
        face.Children.Add(cover);
        _oldCover.Fill = _oldCoverBrush; // the previous song's cover, fading out over the new one
        _oldCover.RenderTransform = _rotate;
        _oldCover.RenderTransformOrigin = new Point(0.5, 0.5);
        _oldCover.CacheMode = new BitmapCache();
        _thumb.RenderTransform = _thumbShift;
        _ringFigure.Segments.Add(_ringArc);
        _ringGeometry.Figures.Add(_ringFigure);
        face.Children.Add(_oldCover);
        face.Children.Add(_vinyl);
        face.Children.Add(_hole);
        face.Children.Add(_holeContent);
        Children.Add(_track);
        Children.Add(_ring);
        Children.Add(face);
        Children.Add(_thumb);
        Loaded += (_, _) => Layout(face);

        foreach (var shape in new Shape[] { _track, _hole })
            shape.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Window), 1) });
        _ring.SetResourceReference(Shape.StrokeProperty, "ProgressBrush"); // Palette.Progress, set on the window
        _thumb.SetResourceReference(Shape.FillProperty, "ProgressBrush");

        var spinAnim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(6)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(spinAnim, 30);
        _clock = spinAnim.CreateClock();
        _rotate.ApplyAnimationClock(RotateTransform.AngleProperty, _clock);
        _clock.Controller!.Pause();
    }

    private void Layout(Grid face)
    {
        double inset = RingThickness > 0 ? RingThickness + RingGap : 0;
        face.Margin = new Thickness(inset);
        _track.StrokeThickness = _ring.StrokeThickness = RingThickness;
        _track.Visibility = _ring.Visibility = RingThickness > 0 ? Visibility.Visible : Visibility.Collapsed;
        double faceSize = Width - 2 * inset;
        _hole.Width = _hole.Height = faceSize * HoleScale;
        _hole.StrokeThickness = 0;
        _thumb.Width = _thumb.Height = RingThickness * 2.5;
        BuildVinyl(faceSize);
        DrawRing();
    }

    /// <summary>
    /// Vinyl details: 3 faint grooves (concentric, so they need not spin), a thin dark rim, and a still
    /// diagonal sheen. Grooves only on a face of 60 or more; on the capsule's small disc they read as noise.
    /// </summary>
    private void BuildVinyl(double faceSize)
    {
        _vinyl.Children.Clear();
        if (faceSize >= 60)
            foreach (double share in new[] { 0.92, 0.78, 0.64 })
                _vinyl.Children.Add(new Ellipse
                {
                    Stroke = Frozen(Color.FromArgb(0x18, 0, 0, 0)),
                    StrokeThickness = 1,
                    Margin = new Thickness(faceSize * (1 - share) / 2),
                });
        _vinyl.Children.Add(new Ellipse { Stroke = Frozen(Color.FromArgb(0x40, 0, 0, 0)), StrokeThickness = 1 });
        var sheen = new LinearGradientBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), Color.FromArgb(0, 0xFF, 0xFF, 0xFF), new Point(0.15, 0.15), new Point(0.6, 0.6));
        sheen.Freeze();
        _vinyl.Children.Add(new Ellipse { Fill = sheen });
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>No cover: the record label art; it spins (and stays still with reduced motion) like a real cover.</summary>
    public ImageSource? Cover { set => Motion.CrossFade(_cover, _oldCoverBrush, _oldCover, value ?? NoCoverDisc); }

    /// <summary>
    /// Default covers for songs without one (Blender renders, see assets/blender). Display only: ColorExtractor
    /// never sees them, so the island keeps its no-cover colors.
    /// </summary>
    public static readonly ImageSource NoCoverDisc = Art("no-cover-disc.jpg"), NoCoverSquare = Art("no-cover-square.jpg");

    private static ImageSource Art(string name)
    {
        var image = new BitmapImage(new Uri("pack://application:,,,/Art/" + name));
        image.Freeze();
        return image;
    }

    /// <summary>The hole shows the window's background through the record.</summary>
    public Brush? Hole { set => _hole.Fill = value; }

    /// <summary>
    /// Spins only while true; false slows it to a stop where it is (keep it false while hidden to save CPU).
    /// Speeding up and slowing down take 500ms. With reduced motion it never spins.
    /// </summary>
    public bool Spinning
    {
        set
        {
            if (value == _spinning) return;
            _spinning = value;
            if (Motion.Reduced)
            {
                _clock.Controller!.Pause();
                return;
            }
            if (value)
            {
                _clock.Controller!.SpeedRatio = Math.Max(_speed, MinSpeed);
                _clock.Controller.Resume();
            }
            if (_ramping) return;
            _ramping = true;
            _rampLast = DateTime.UtcNow;
            CompositionTarget.Rendering += Ramp; // detached again as soon as the speed settles
        }
    }

    private const double MinSpeed = 0.01; // the clock's speed ratio must stay above 0
    private double _speed;
    private bool _ramping;
    private DateTime _rampLast;

    private void Ramp(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        double step = (now - _rampLast).TotalMilliseconds / 500;
        _rampLast = now;
        double target = _spinning ? 1 : 0;
        _speed = target > _speed ? Math.Min(target, _speed + step) : Math.Max(target, _speed - step);
        if (_speed == target)
        {
            CompositionTarget.Rendering -= Ramp;
            _ramping = false;
            if (_speed == 0) _clock.Controller!.Pause();
        }
        if (_speed > 0) _clock.Controller!.SpeedRatio = Math.Max(_speed, MinSpeed);
    }

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(Disc), new PropertyMetadata(0.0, (d, _) => ((Disc)d).DrawRing()));

    /// <summary>0..1 of the track played; drawn as the ring. Animatable (see Motion.Glide).</summary>
    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    /// <summary>Shows a dot at the head of the ring (fades 120ms): while the pointer is over the ring or dragging it.</summary>
    public bool ShowThumb
    {
        set
        {
            if (value == _thumbShown) return;
            _thumbShown = value;
            _thumb.BeginAnimation(OpacityProperty, Motion.To(value ? 1 : 0, 120, Motion.EaseOut));
        }
    }

    private void DrawRing()
    {
        if (RingThickness <= 0 || double.IsNaN(Width)) return;
        double progress = Math.Clamp(double.IsFinite(Progress) ? Progress : 0, 0, 1);
        double c = Width / 2, r = c - RingThickness / 2;
        double a = 2 * Math.PI * progress;
        var head = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
        _thumbShift.X = head.X - _thumb.Width / 2;
        _thumbShift.Y = head.Y - _thumb.Height / 2;
        if (progress <= 0) { _ring.Data = null; return; }
        if (progress >= 0.999)
        {
            _fullRingGeometry.Center = new Point(c, c);
            _fullRingGeometry.RadiusX = r;
            _fullRingGeometry.RadiusY = r;
            _ring.Data = _fullRingGeometry;
            return;
        }
        _ringFigure.StartPoint = new Point(c, c - r);
        _ringArc.Point = head;
        _ringArc.Size = new Size(r, r);
        _ringArc.IsLargeArc = progress > 0.5;
        if (!ReferenceEquals(_ring.Data, _ringGeometry)) _ring.Data = _ringGeometry;
    }
}
