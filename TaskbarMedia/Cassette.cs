using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace TaskbarMedia;

/// <summary>
/// Handcrafted dual-reel cassette tape control: two counter-rotating mechanical spools
/// whose tape diameters dynamically wind from left to right with track Progress.
/// </summary>
public sealed class Cassette : Grid
{
    private readonly ImageBrush _cover = new() { Stretch = Stretch.UniformToFill };
    private readonly ImageBrush _oldCoverBrush = new() { Stretch = Stretch.UniformToFill };
    private readonly Border _oldCover = new() { Opacity = 0, IsHitTestVisible = false, CornerRadius = new CornerRadius(6) };

    private readonly Ellipse _leftSpool = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _rightSpool = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly RotateTransform _leftRotate = new();
    private readonly RotateTransform _rightRotate = new();
    private readonly AnimationClock _leftClock;
    private readonly AnimationClock _rightClock;

    private bool _spinning;

    public Cassette()
    {
        Width = 168;
        Height = 108;
        FlowDirection = FlowDirection.LeftToRight;

        // Outer cassette shell
        var shell = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Frozen(Color.FromArgb(0xD8, 0x16, 0x16, 0x18)),
            BorderBrush = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
        };

        var layout = new Grid { Margin = new Thickness(8) };

        // Label window with album art + dark readability wash
        var label = new Border
        {
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 16),
            BorderBrush = Frozen(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
        };
        var labelLayers = new Grid();
        labelLayers.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = _cover });
        _oldCover.Background = _oldCoverBrush;
        labelLayers.Children.Add(_oldCover);
        labelLayers.Children.Add(new Border
        {
            Background = new LinearGradientBrush(
                Color.FromArgb(0x55, 0x0A, 0x0A, 0x0C),
                Color.FromArgb(0xA8, 0x0A, 0x0A, 0x0C),
                90),
        });

        // Tape window + dual reels centered inside the label
        var tapeWindow = new Border
        {
            Width = 112,
            Height = 42,
            CornerRadius = new CornerRadius(21),
            Background = Frozen(Color.FromArgb(0xCC, 0x0D, 0x0D, 0x10)),
            BorderBrush = Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
        };

        var reelsGrid = new Grid();
        reelsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        reelsGrid.ColumnDefinitions.Add(new ColumnDefinition());

        var leftHost = BuildReel(_leftSpool, _leftRotate);
        Grid.SetColumn(leftHost, 0);
        var rightHost = BuildReel(_rightSpool, _rightRotate);
        Grid.SetColumn(rightHost, 1);
        reelsGrid.Children.Add(leftHost);
        reelsGrid.Children.Add(rightHost);
        tapeWindow.Child = reelsGrid;
        labelLayers.Children.Add(tapeWindow);
        label.Child = labelLayers;
        layout.Children.Add(label);

        // Corner screw dots
        foreach (var (h, v) in new[]
        {
            (HorizontalAlignment.Left, VerticalAlignment.Top),
            (HorizontalAlignment.Right, VerticalAlignment.Top),
            (HorizontalAlignment.Left, VerticalAlignment.Bottom),
            (HorizontalAlignment.Right, VerticalAlignment.Bottom),
        })
        {
            layout.Children.Add(new Ellipse
            {
                Width = 4,
                Height = 4,
                Fill = Frozen(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = h,
                VerticalAlignment = v,
                Margin = new Thickness(2),
            });
        }

        // Bottom trapezoidal tape bridge
        layout.Children.Add(new Border
        {
            Width = 84,
            Height = 12,
            CornerRadius = new CornerRadius(3, 3, 1, 1),
            Background = Frozen(Color.FromArgb(0xAA, 0x28, 0x28, 0x2C)),
            BorderBrush = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1, 1, 1, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, -4),
        });

        shell.Child = layout;
        Children.Add(shell);

        var animL = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(3.2)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(animL, 30);
        _leftClock = animL.CreateClock();
        _leftRotate.ApplyAnimationClock(RotateTransform.AngleProperty, _leftClock);
        _leftClock.Controller!.Pause();

        var animR = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(3.2)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(animR, 30);
        _rightClock = animR.CreateClock();
        _rightRotate.ApplyAnimationClock(RotateTransform.AngleProperty, _rightClock);
        _rightClock.Controller!.Pause();

        UpdateSpools();
    }

    private static Grid BuildReel(Ellipse spool, RotateTransform rotate)
    {
        var host = new Grid { Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        spool.Fill = Frozen(Color.FromRgb(0x1E, 0x1A, 0x18));
        spool.Stroke = Frozen(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
        spool.StrokeThickness = 1;
        host.Children.Add(spool);

        // Mechanical 6-tooth hub
        var hub = new Grid
        {
            Width = 18,
            Height = 18,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = rotate,
            CacheMode = new BitmapCache(),
        };
        hub.Children.Add(new Ellipse
        {
            Stroke = Frozen(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 1.4, 1.2 },
            Fill = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        });
        hub.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = Frozen(Color.FromRgb(0x0D, 0x0D, 0x10)),
        });
        host.Children.Add(hub);
        return host;
    }

    public ImageSource? Cover { set => Motion.CrossFade(_cover, _oldCoverBrush, _oldCover, value ?? Disc.NoCoverSquare); }

    public bool Spinning
    {
        set
        {
            if (value == _spinning) return;
            _spinning = value;
            if (Motion.Reduced || !value)
            {
                _leftClock.Controller!.Pause();
                _rightClock.Controller!.Pause();
                return;
            }
            _leftClock.Controller!.Resume();
            _rightClock.Controller!.Resume();
        }
    }

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(Cassette), new PropertyMetadata(0.0, (d, _) => ((Cassette)d).UpdateSpools()));

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    private void UpdateSpools()
    {
        double p = Math.Clamp(double.IsFinite(Progress) ? Progress : 0, 0, 1);
        _leftSpool.Width = _leftSpool.Height = 36 - 14 * p;
        _rightSpool.Width = _rightSpool.Height = 22 + 14 * p;
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
