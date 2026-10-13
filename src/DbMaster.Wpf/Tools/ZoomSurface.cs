using System.Windows;
using System.Windows.Media;
using DbMaster.Wpf.Services;

namespace DbMaster.Wpf.Tools;

/// <summary>
/// Base for the custom-drawn, pannable and zoomable canvases (ER diagram, plan graph). The content is drawn once in
/// world coordinates into a child visual whose transform carries pan and zoom, so panning and zooming only change a
/// matrix (no re-render); the optional dot grid is a tiled brush whose viewport follows the pan.
/// </summary>
public abstract class ZoomSurface : FrameworkElement
{
    private readonly DrawingVisual _content = new();
    private readonly MatrixTransform _transform = new();
    private DrawingBrush? _dots;
    private double _dotsStep;
    private Vector _offset;
    private double _zoom = 1;

    protected ZoomSurface()
    {
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        _content.Transform = _transform;
        AddVisualChild(_content);
        Loaded += (_, _) =>
        {
            Appearance.Changed -= OnAppearance;
            Appearance.Changed += OnAppearance;
            // the palette may have changed while this view was out of the tree
            if (_drawnVersion != _paletteVersion) OnAppearance();
        };
        Unloaded += (_, _) => Appearance.Changed -= OnAppearance;
    }

    private static int _paletteVersion;
    private int _drawnVersion;

    static ZoomSurface() => Appearance.Changed += () => _paletteVersion++;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        OnAppearance(); // cached text was laid out for the old DPI
    }

    /// <summary>Screen offset of the world origin.</summary>
    protected Vector Offset { get => _offset; set { _offset = value; ApplyView(); } }

    /// <summary>World-to-screen scale.</summary>
    public double Zoom { get => _zoom; protected set { _zoom = value; ApplyView(); } }

    /// <summary>Spacing of the background dot grid in world units; 0 = no grid.</summary>
    protected double DotSpacing { get; set; }

    protected double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => index == 0 ? _content : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Sets offset and zoom together (one transform update).</summary>
    protected void SetView(Vector offset, double zoom)
    {
        _offset = offset;
        _zoom = zoom;
        ApplyView();
    }

    private void ApplyView()
    {
        _transform.Matrix = new Matrix(_zoom, 0, 0, _zoom, _offset.X, _offset.Y);
        UpdateDots();
    }

    protected Point ToWorld(Point screen) => new((screen.X - _offset.X) / _zoom, (screen.Y - _offset.Y) / _zoom);

    /// <summary>Zooms around a screen point, keeping that point still.</summary>
    protected void ZoomAround(Point screen, double newZoom)
    {
        var old = _zoom;
        SetView(new Vector(screen.X - (screen.X - _offset.X) * newZoom / old, screen.Y - (screen.Y - _offset.Y) * newZoom / old), newZoom);
    }

    /// <summary>Re-renders the world content (call after the model, selection or hover changed).</summary>
    public void Redraw()
    {
        using var dc = _content.RenderOpen();
        DrawContent(dc);
    }

    /// <summary>Draws the content in world coordinates.</summary>
    protected abstract void DrawContent(DrawingContext dc);

    /// <summary>Palette changed: drop cached brushes and drawings, then draw again.</summary>
    protected virtual void OnPaletteChanged() { }

    private void OnAppearance()
    {
        _drawnVersion = _paletteVersion;
        OnPaletteChanged();
        _dots = null;
        _dotsStep = 0;
        UpdateDots();
        Redraw();
        InvalidateVisual();
    }

    private void UpdateDots()
    {
        var step = DotSpacing * _zoom;
        if (DotSpacing <= 0 || step <= 8)
        {
            if (_dots != null) { _dots = null; InvalidateVisual(); }
            return;
        }
        if (_dots == null || Math.Abs(_dotsStep - step) > 0.01)
        {
            var g = new DrawingGroup();
            g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, step, step))));
            g.Children.Add(new GeometryDrawing(UiKit.Res("BorderBrush"), null, new RectangleGeometry(new Rect(0, 0, 1.2, 1.2))));
            g.Freeze();
            _dots = new DrawingBrush(g)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, step, step),
            };
            _dotsStep = step;
            InvalidateVisual(); // OnRender picks up the new brush
        }
        // an unfrozen brush: changing its viewport re-renders the background without OnRender
        _dots.Viewport = new Rect(Mod(_offset.X, step), Mod(_offset.Y, step), step, step);
    }

    private static double Mod(double a, double m) => a - Math.Floor(a / m) * m;

    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(RenderSize);
        dc.DrawRectangle(UiKit.Res("Bg0"), null, r); // also makes the whole area hit-testable
        if (_dots != null) dc.DrawRectangle(_dots, null, r);
    }

    protected static Pen FrozenPen(Brush b, double thickness)
    {
        var p = new Pen(b, thickness);
        p.Freeze();
        return p;
    }
}
