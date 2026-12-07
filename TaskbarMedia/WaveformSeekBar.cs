using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TaskbarMedia;

/// <summary>
/// Interactive 28-bar sculpted audio waveform seekbar.
/// Played bars gently ripple while playing (24fps GPU ScaleTransform); dragging or clicking scrubs directly.
/// </summary>
public sealed class WaveformSeekBar : Grid
{
    private const int BarCount = 28;
    private static readonly double[] Profile =
    {
        0.35, 0.55, 0.78, 0.45, 0.92, 0.68, 0.40, 0.85, 1.00, 0.62, 0.48, 0.88, 0.72, 0.36,
        0.74, 0.95, 0.58, 0.42, 0.82, 0.90, 0.52, 0.38, 0.76, 0.64, 0.84, 0.46, 0.60, 0.32,
    };

    private readonly Border[] _bars = new Border[BarCount];
    private readonly ScaleTransform[] _scales = new ScaleTransform[BarCount];
    private readonly StackPanel _row = new()
    {
        Orientation = Orientation.Horizontal,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private double _progress;
    private bool _running;
    private bool _dragging;

    public event Action<double>? Scrubbing;
    public event Action<double>? SeekRequested;

    public WaveformSeekBar()
    {
        Height = 26;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        FlowDirection = FlowDirection.LeftToRight;

        for (int i = 0; i < BarCount; i++)
        {
            var scale = new ScaleTransform(1, 1);
            var bar = new Border
            {
                Width = 3,
                Height = Math.Round(22 * Profile[i]),
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(i == 0 ? 0 : 2.5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale,
                Opacity = 0.25,
                CacheMode = new BitmapCache(),
            };
            bar.SetResourceReference(Border.BackgroundProperty, "ProgressBrush");
            _bars[i] = bar;
            _scales[i] = scale;
            _row.Children.Add(bar);
        }
        Children.Add(_row);

        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
    }

    public double Progress
    {
        get => _progress;
        set
        {
            _progress = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
            UpdateVisuals();
        }
    }

    public bool Running
    {
        get => _running;
        set
        {
            if (_running == value) return;
            _running = value;
            UpdateRipple();
        }
    }

    private void UpdateVisuals()
    {
        int activeCount = (int)Math.Round(_progress * BarCount);
        for (int i = 0; i < BarCount; i++)
        {
            _bars[i].Opacity = i < activeCount ? 1.0 : 0.25;
        }
        UpdateRipple();
    }

    private void UpdateRipple()
    {
        bool animate = _running && !Motion.Reduced;
        int activeCount = (int)Math.Round(_progress * BarCount);
        for (int i = 0; i < BarCount; i++)
        {
            if (animate && i < activeCount)
            {
                if (_scales[i].HasAnimatedProperties) continue;
                var anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                Timeline.SetDesiredFrameRate(anim, 24);
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.82, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320)), new SineEase { EasingMode = EasingMode.EaseInOut }));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.82, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(640)), new SineEase { EasingMode = EasingMode.EaseInOut }));
                anim.BeginTime = TimeSpan.FromMilliseconds((i % 6) * 85);
                _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            }
            else if (_scales[i].HasAnimatedProperties)
            {
                _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _scales[i].ScaleY = 1;
            }
        }
    }

    private double FractionAt(MouseEventArgs e)
    {
        double w = ActualWidth;
        return w > 0 ? Math.Clamp(e.GetPosition(this).X / w, 0, 1) : 0;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        CaptureMouse();
        double f = FractionAt(e);
        Progress = f;
        Scrubbing?.Invoke(f);
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        double f = FractionAt(e);
        Progress = f;
        Scrubbing?.Invoke(f);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        double f = FractionAt(e);
        Progress = f;
        SeekRequested?.Invoke(f);
    }
}
