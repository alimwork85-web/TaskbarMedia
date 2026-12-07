using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskbarMedia;

/// <summary>
/// Android 13/14-inspired living sinusoidal seekbar: the played segment undulates smoothly
/// while playing and flattens to a crisp line when paused. Supports click and drag seeking.
/// </summary>
public sealed class SquiggleSeekBar : Grid
{
    private readonly Line _unplayed = new() { StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0.25 };
    private readonly Path _played = new() { StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly PathFigure _figure = new();
    private readonly PolyLineSegment _poly = new();
    private readonly PathGeometry _geometry = new();
    private readonly Border _thumb = new() { Width = 4, Height = 14, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TranslateTransform _thumbShift = new();

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(42) };
    private double _progress;
    private double _phase;
    private double _amp;
    private bool _running;
    private bool _dragging;

    public event Action<double>? Scrubbing;
    public event Action<double>? SeekRequested;

    public SquiggleSeekBar()
    {
        Height = 18;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        FlowDirection = FlowDirection.LeftToRight;

        _unplayed.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Window), 1) });
        _played.SetResourceReference(Shape.StrokeProperty, "ProgressBrush");
        _thumb.SetResourceReference(Border.BackgroundProperty, "ProgressBrush");
        _thumb.RenderTransform = _thumbShift;

        _figure.Segments.Add(_poly);
        _geometry.Figures.Add(_figure);
        _played.Data = _geometry;

        Children.Add(_unplayed);
        Children.Add(_played);
        Children.Add(_thumb);

        _timer.Tick += (_, _) =>
        {
            _phase += 0.22;
            double targetAmp = _running && !Motion.Reduced ? 3.0 : 0.0;
            _amp += (targetAmp - _amp) * 0.22;
            if (!_running && _amp < 0.05)
            {
                _amp = 0;
                _timer.Stop();
            }
            Redraw();
        };

        SizeChanged += (_, _) => Redraw();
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
            Redraw();
        }
    }

    public bool Running
    {
        get => _running;
        set
        {
            if (_running == value) return;
            _running = value;
            if ((_running && !Motion.Reduced) || _amp > 0.05) _timer.Start();
            else Redraw();
        }
    }

    private void Redraw()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double midY = h / 2;
        double splitX = Math.Clamp(_progress * w, 0, w);

        _unplayed.X1 = splitX;
        _unplayed.Y1 = midY;
        _unplayed.X2 = w;
        _unplayed.Y2 = midY;

        _thumbShift.X = Math.Clamp(splitX - _thumb.Width / 2, 0, Math.Max(0, w - _thumb.Width));

        if (splitX < 2)
        {
            _played.Visibility = Visibility.Collapsed;
            return;
        }
        _played.Visibility = Visibility.Visible;

        _poly.Points.Clear();
        if (_amp <= 0.05)
        {
            _figure.StartPoint = new Point(0, midY);
            _poly.Points.Add(new Point(splitX, midY));
            return;
        }

        const double step = 3.0;
        const double freq = 0.26;
        _figure.StartPoint = new Point(0, midY + Math.Sin(_phase) * _amp);
        for (double x = step; x < splitX; x += step)
        {
            double edgeFade = Math.Min(1.0, (splitX - x) / 8.0);
            double y = midY + Math.Sin(x * freq + _phase) * _amp * edgeFade;
            _poly.Points.Add(new Point(x, y));
        }
        _poly.Points.Add(new Point(splitX, midY));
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
