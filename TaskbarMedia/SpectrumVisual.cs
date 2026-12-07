using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskbarMedia;

/// <summary>
/// Real-audio reactive visualizer powered by AudioSpectrumService (WASAPI Loopback).
/// Supports "Plasma" (fluid glowing thread) and "Orb" (bass-reactive pulse orb).
/// Stops capture and timer completely when hidden, paused, or set to "Off".
/// </summary>
public sealed class SpectrumVisual : Grid
{
    private readonly AudioSpectrumService _audio = new();
    private readonly float[] _bands = new float[12];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(42) };

    // Plasma thread elements
    private readonly Path _plasmaEcho = new() { StrokeThickness = 1.5, Opacity = 0.35, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly Path _plasmaMain = new() { StrokeThickness = 2.2, Opacity = 0.9, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly PathFigure _figMain = new();
    private readonly PathFigure _figEcho = new();
    private readonly PolyQuadraticBezierSegment _segMain = new();
    private readonly PolyQuadraticBezierSegment _segEcho = new();
    private readonly PathGeometry _geoMain = new();
    private readonly PathGeometry _geoEcho = new();

    // Pulse Orb elements
    private readonly Ellipse _orbRing = new() { Width = 18, Height = 18, StrokeThickness = 1.5, Opacity = 0.35, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Ellipse _orbCore = new() { Width = 10, Height = 10, Opacity = 0.9, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform _ringScale = new(1, 1);
    private readonly ScaleTransform _coreScale = new(1, 1);

    private string _mode = "Plasma";
    private bool _running;
    private double _phase;

    public SpectrumVisual()
    {
        IsHitTestVisible = false;
        FlowDirection = FlowDirection.LeftToRight;

        _plasmaMain.SetResourceReference(Shape.StrokeProperty, "ProgressBrush");
        _plasmaEcho.SetResourceReference(Shape.StrokeProperty, "ProgressBrush");
        _figMain.Segments.Add(_segMain);
        _geoMain.Figures.Add(_figMain);
        _plasmaMain.Data = _geoMain;

        _figEcho.Segments.Add(_segEcho);
        _geoEcho.Figures.Add(_figEcho);
        _plasmaEcho.Data = _geoEcho;

        _orbRing.SetResourceReference(Shape.StrokeProperty, "ProgressBrush");
        _orbCore.SetResourceReference(Shape.FillProperty, "ProgressBrush");
        _orbRing.RenderTransform = _ringScale;
        _orbCore.RenderTransform = _coreScale;

        Children.Add(_plasmaEcho);
        Children.Add(_plasmaMain);
        Children.Add(_orbRing);
        Children.Add(_orbCore);

        _timer.Tick += (_, _) => RenderFrame();
        SizeChanged += (_, _) => RenderFrame();
        ApplyModeVisibility();
    }

    public string Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            ApplyModeVisibility();
            SyncState();
        }
    }

    public bool Running
    {
        get => _running;
        set
        {
            if (_running == value) return;
            _running = value;
            SyncState();
        }
    }

    private void ApplyModeVisibility()
    {
        bool plasma = _mode == "Plasma";
        bool orb = _mode == "Orb";
        _plasmaMain.Visibility = _plasmaEcho.Visibility = plasma ? Visibility.Visible : Visibility.Collapsed;
        _orbRing.Visibility = _orbCore.Visibility = orb ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncState()
    {
        bool active = _running && _mode != "Off" && !Motion.Reduced;
        if (active)
        {
            _audio.Start();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _audio.Stop();
            Array.Clear(_bands);
            RenderIdle();
        }
    }

    private void RenderIdle()
    {
        if (_mode == "Orb")
        {
            _coreScale.ScaleX = _coreScale.ScaleY = 0.85;
            _ringScale.ScaleX = _ringScale.ScaleY = 0.9;
            _orbRing.Opacity = 0.25;
            return;
        }
        DrawFlatPlasma();
    }

    private void RenderFrame()
    {
        if (!_running || _mode == "Off" || Motion.Reduced)
        {
            RenderIdle();
            return;
        }

        _phase += 0.25;
        _audio.CopySpectrum(_bands, out float bass);

        if (_mode == "Orb")
        {
            double s = 0.85 + bass * 0.75;
            _coreScale.ScaleX = _coreScale.ScaleY = s;
            _ringScale.ScaleX = _ringScale.ScaleY = 0.95 + bass * 1.15;
            _orbRing.Opacity = 0.25 + bass * 0.65;
            return;
        }

        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        double midY = h / 2;
        double maxAmp = (h - 4) / 2;
        _segMain.Points.Clear();
        _segEcho.Points.Clear();

        _figMain.StartPoint = new Point(0, midY);
        _figEcho.StartPoint = new Point(0, midY);

        int count = _bands.Length;
        for (int i = 0; i < count; i++)
        {
            double x = w * (i + 0.5) / count;
            double dir = (i % 2 == 0) ? 1.0 : -1.0;
            double energy = Math.Max(0.06, _bands[i]);
            double wave = Math.Sin(_phase + i * 0.7) * 0.35 + 0.65;
            double yMain = midY + dir * energy * wave * maxAmp;
            double yEcho = midY - dir * energy * wave * maxAmp * 0.65;
            _segMain.Points.Add(new Point(x, yMain));
            _segEcho.Points.Add(new Point(x, yEcho));
        }
        _segMain.Points.Add(new Point(w, midY));
        _segEcho.Points.Add(new Point(w, midY));
    }

    private void DrawFlatPlasma()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;
        double midY = h / 2;
        _segMain.Points.Clear();
        _segEcho.Points.Clear();
        _figMain.StartPoint = new Point(0, midY);
        _figEcho.StartPoint = new Point(0, midY);
        _segMain.Points.Add(new Point(w / 2, midY));
        _segMain.Points.Add(new Point(w, midY));
        _segEcho.Points.Add(new Point(w / 2, midY));
        _segEcho.Points.Add(new Point(w, midY));
    }
}
