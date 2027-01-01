using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using JustDownIt.Desktop.Services;

namespace JustDownIt.Desktop.Controls;

/// <summary>
/// Five live chart visualizers ported from JustDownIt V2, with SmoothWave kept as V1's default.
/// </summary>
public enum SpeedChartStyle
{
    SmoothWave,
    TaskManager,
    BarHistogram,
    MinimalLine,
    Oscilloscope
}

public static class SpeedChartStyleExtensions
{
    public static SpeedChartStyle Parse(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return SpeedChartStyle.SmoothWave;
        }

        return id.Trim().ToLowerInvariant() switch
        {
            "smoothwave" or "smooth_wave" or "wave" => SpeedChartStyle.SmoothWave,
            "taskmanager" or "task_manager" or "taskmgr" => SpeedChartStyle.TaskManager,
            "barhistogram" or "bar_histogram" or "bars" or "histogram" => SpeedChartStyle.BarHistogram,
            "minimalline" or "minimal_line" or "minimal" => SpeedChartStyle.MinimalLine,
            "oscilloscope" or "scope" or "crt" => SpeedChartStyle.Oscilloscope,
            _ => SpeedChartStyle.SmoothWave
        };
    }

    public static string ToId(this SpeedChartStyle style) => style switch
    {
        SpeedChartStyle.SmoothWave => "SmoothWave",
        SpeedChartStyle.TaskManager => "TaskManager",
        SpeedChartStyle.BarHistogram => "BarHistogram",
        SpeedChartStyle.MinimalLine => "MinimalLine",
        SpeedChartStyle.Oscilloscope => "Oscilloscope",
        _ => "SmoothWave"
    };
}

/// <summary>
/// Lightweight vector-rendered live telemetry chart supporting 5 visual styles,
/// dual series (e.g. CPU App + System or Disk Read + Write), and automatic theme syncing.
/// </summary>
public sealed class TelemetryChartControl : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty =
        DependencyProperty.Register(
            nameof(Samples),
            typeof(IEnumerable<double>),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSamplesChanged));

    public static readonly DependencyProperty SecondarySamplesProperty =
        DependencyProperty.Register(
            nameof(SecondarySamples),
            typeof(IEnumerable<double>),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSecondarySamplesChanged));

    public static readonly DependencyProperty ChartStyleProperty =
        DependencyProperty.Register(
            nameof(ChartStyle),
            typeof(SpeedChartStyle),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(SpeedChartStyle.SmoothWave, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentColorProperty =
        DependencyProperty.Register(
            nameof(AccentColor),
            typeof(Color?),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryAccentColorProperty =
        DependencyProperty.Register(
            nameof(SecondaryAccentColor),
            typeof(Color?),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxValueOverrideProperty =
        DependencyProperty.Register(
            nameof(MaxValueOverride),
            typeof(double),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinAutoMaxProperty =
        DependencyProperty.Register(
            nameof(MinAutoMax),
            typeof(double),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(1024.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(
            nameof(CornerRadius),
            typeof(double),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowGridProperty =
        DependencyProperty.Register(
            nameof(ShowGrid),
            typeof(bool),
            typeof(TelemetryChartControl),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private INotifyCollectionChanged? _subscribedPrimary;
    private INotifyCollectionChanged? _subscribedSecondary;

    public TelemetryChartControl()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public IEnumerable<double>? Samples
    {
        get => (IEnumerable<double>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public IEnumerable<double>? SecondarySamples
    {
        get => (IEnumerable<double>?)GetValue(SecondarySamplesProperty);
        set => SetValue(SecondarySamplesProperty, value);
    }

    public SpeedChartStyle ChartStyle
    {
        get => (SpeedChartStyle)GetValue(ChartStyleProperty);
        set => SetValue(ChartStyleProperty, value);
    }

    public Color? AccentColor
    {
        get => (Color?)GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    public Color? SecondaryAccentColor
    {
        get => (Color?)GetValue(SecondaryAccentColorProperty);
        set => SetValue(SecondaryAccentColorProperty, value);
    }

    public double MaxValueOverride
    {
        get => (double)GetValue(MaxValueOverrideProperty);
        set => SetValue(MaxValueOverrideProperty, value);
    }

    public double MinAutoMax
    {
        get => (double)GetValue(MinAutoMaxProperty);
        set => SetValue(MinAutoMaxProperty, value);
    }

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public bool ShowGrid
    {
        get => (bool)GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeManagerService.GlobalAppearanceChanged += OnGlobalAppearanceChanged;
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeManagerService.GlobalAppearanceChanged -= OnGlobalAppearanceChanged;
        DetachCollection(ref _subscribedPrimary);
        DetachCollection(ref _subscribedSecondary);
    }

    private void OnGlobalAppearanceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            InvalidateVisual();
        }
        else if (!Dispatcher.HasShutdownStarted)
        {
            _ = Dispatcher.InvokeAsync(InvalidateVisual);
        }
    }

    private static void OnSamplesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (TelemetryChartControl)d;
        control.DetachCollection(ref control._subscribedPrimary);
        if (e.NewValue is INotifyCollectionChanged notify)
        {
            control._subscribedPrimary = notify;
            notify.CollectionChanged += control.OnCollectionChanged;
        }

        control.InvalidateVisual();
    }

    private static void OnSecondarySamplesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (TelemetryChartControl)d;
        control.DetachCollection(ref control._subscribedSecondary);
        if (e.NewValue is INotifyCollectionChanged notify)
        {
            control._subscribedSecondary = notify;
            notify.CollectionChanged += control.OnCollectionChanged;
        }

        control.InvalidateVisual();
    }

    private void DetachCollection(ref INotifyCollectionChanged? target)
    {
        if (target is not null)
        {
            target.CollectionChanged -= OnCollectionChanged;
            target = null;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            InvalidateVisual();
        }
        else if (!Dispatcher.HasShutdownStarted)
        {
            _ = Dispatcher.InvokeAsync(InvalidateVisual);
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var dc = drawingContext;

        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 2 || height <= 2 || double.IsNaN(width) || double.IsNaN(height))
        {
            return;
        }

        var rect = new Rect(0, 0, width, height);
        var radius = Math.Clamp(CornerRadius, 0, Math.Min(width, height) / 2.0);
        var bgColor = ResolveColor("App.GraphBg", Color.FromRgb(15, 23, 42));
        var gridColor = ResolveColor("App.GraphGridLine", Color.FromArgb(40, 148, 163, 184));
        var accent = AccentColor ?? ResolveColor("App.GraphStroke", Color.FromRgb(56, 189, 248));
        var secondary = SecondaryAccentColor ?? Color.FromRgb(167, 139, 250);

        // Clip to rounded rect so fills/glows never bleed past corners
        var clipGeom = new RectangleGeometry(rect, radius, radius);
        clipGeom.Freeze();
        dc.PushClip(clipGeom);

        // Background
        var bgBrush = ChartStyle == SpeedChartStyle.Oscilloscope
            ? new SolidColorBrush(Color.FromRgb(8, 18, 16))
            : new SolidColorBrush(bgColor);
        bgBrush.Freeze();
        dc.DrawRoundedRectangle(bgBrush, null, rect, radius, radius);

        var primaryValues = CopyValues(Samples);
        var secondaryValues = CopyValues(SecondarySamples);

        var maxVal = MaxValueOverride > 0
            ? MaxValueOverride
            : ComputeAutoMax(primaryValues, secondaryValues, Math.Max(1.0, MinAutoMax));

        // Grid layer
        if (ShowGrid)
        {
            DrawGrid(dc, width, height, gridColor, accent);
        }

        // Secondary series (drawn underneath primary)
        if (secondaryValues.Count > 0)
        {
            DrawSeries(dc, secondaryValues, width, height, maxVal, secondary, isSecondary: true);
        }

        // Primary series
        if (primaryValues.Count > 0)
        {
            DrawSeries(dc, primaryValues, width, height, maxVal, accent, isSecondary: false);
        }
        else
        {
            // Subtle baseline so empty chart still looks intentional
            var baselinePen = new Pen(CreateFrozenBrush(Color.FromArgb(80, accent.R, accent.G, accent.B)), 1.2);
            baselinePen.Freeze();
            dc.DrawLine(baselinePen, new Point(0, height - 3), new Point(width, height - 3));
        }

        // Task Manager crisp outer frame
        if (ChartStyle == SpeedChartStyle.TaskManager)
        {
            var borderPen = new Pen(CreateFrozenBrush(Color.FromArgb(140, accent.R, accent.G, accent.B)), 1.0);
            borderPen.Freeze();
            dc.DrawRoundedRectangle(null, borderPen, new Rect(0.5, 0.5, width - 1, height - 1), radius, radius);
        }

        dc.Pop();
    }

    private void DrawGrid(DrawingContext dc, double width, double height, Color gridColor, Color accent)
    {
        switch (ChartStyle)
        {
            case SpeedChartStyle.TaskManager:
            {
                var gridPen = new Pen(CreateFrozenBrush(Color.FromArgb(55, accent.R, accent.G, accent.B)), 0.8);
                gridPen.Freeze();
                const int cols = 10;
                const int rows = 4;
                for (var c = 1; c < cols; c++)
                {
                    var x = Math.Round(width * c / cols) + 0.5;
                    dc.DrawLine(gridPen, new Point(x, 0), new Point(x, height));
                }

                for (var r = 1; r < rows; r++)
                {
                    var y = Math.Round(height * r / rows) + 0.5;
                    dc.DrawLine(gridPen, new Point(0, y), new Point(width, y));
                }

                break;
            }
            case SpeedChartStyle.Oscilloscope:
            {
                var scopeGrid = Color.FromArgb(42, 34, 211, 153);
                var gridPen = new Pen(CreateFrozenBrush(scopeGrid), 0.75)
                {
                    DashStyle = new DashStyle([2, 4], 0)
                };
                gridPen.Freeze();
                for (var c = 1; c < 8; c++)
                {
                    var x = width * c / 8.0;
                    dc.DrawLine(gridPen, new Point(x, 0), new Point(x, height));
                }

                for (var r = 1; r < 4; r++)
                {
                    var y = height * r / 4.0;
                    dc.DrawLine(gridPen, new Point(0, y), new Point(width, y));
                }

                break;
            }
            case SpeedChartStyle.MinimalLine:
                // Minimal style draws only a single subtle midpoint line
                var midPen = new Pen(CreateFrozenBrush(Color.FromArgb(30, gridColor.R, gridColor.G, gridColor.B)), 0.75);
                midPen.Freeze();
                dc.DrawLine(midPen, new Point(0, height * 0.5), new Point(width, height * 0.5));
                break;

            default:
            {
                var pen = new Pen(CreateFrozenBrush(gridColor), 0.8);
                pen.Freeze();
                for (var r = 1; r <= 3; r++)
                {
                    var y = Math.Round(height * r / 4.0) + 0.5;
                    dc.DrawLine(pen, new Point(0, y), new Point(width, y));
                }

                break;
            }
        }
    }

    private void DrawSeries(
        DrawingContext dc,
        List<double> values,
        double width,
        double height,
        double maxVal,
        Color color,
        bool isSecondary)
    {
        if (values.Count == 0)
        {
            return;
        }

        const double padTop = 4.0;
        const double padBottom = 3.0;
        var usableHeight = Math.Max(4.0, height - padTop - padBottom);

        if (ChartStyle == SpeedChartStyle.BarHistogram && !isSecondary)
        {
            DrawBarHistogram(dc, values, width, height, padTop, padBottom, usableHeight, maxVal, color);
            return;
        }

        var points = MapPoints(values, width, height, padTop, padBottom, usableHeight, maxVal);
        if (points.Count == 1)
        {
            points.Insert(0, new Point(0, points[0].Y));
            points[1] = new Point(width, points[1].Y);
        }

        switch (ChartStyle)
        {
            case SpeedChartStyle.SmoothWave:
                DrawSmoothWave(dc, points, height, color, isSecondary);
                break;
            case SpeedChartStyle.TaskManager:
                DrawTaskManager(dc, points, height, color, isSecondary);
                break;
            case SpeedChartStyle.BarHistogram:
                // Secondary series on bar chart renders as crisp overlay line
                DrawMinimalLine(dc, points, height, color, isSecondary: true);
                break;
            case SpeedChartStyle.MinimalLine:
                DrawMinimalLine(dc, points, height, color, isSecondary);
                break;
            case SpeedChartStyle.Oscilloscope:
                DrawOscilloscope(dc, points, color, isSecondary);
                break;
        }
    }

    private static void DrawSmoothWave(DrawingContext dc, List<Point> points, double height, Color color, bool isSecondary)
    {
        var strokeGeom = BuildSmoothGeometry(points, closeArea: false, baselineY: height);
        var fillGeom = BuildSmoothGeometry(points, closeArea: true, baselineY: height);

        var fillBrush = new LinearGradientBrush(
            Color.FromArgb(isSecondary ? (byte)55 : (byte)110, color.R, color.G, color.B),
            Color.FromArgb(6, color.R, color.G, color.B),
            new Point(0, 0),
            new Point(0, 1));
        fillBrush.Freeze();
        dc.DrawGeometry(fillBrush, null, fillGeom);

        if (!isSecondary)
        {
            var glowPen = new Pen(CreateFrozenBrush(Color.FromArgb(64, color.R, color.G, color.B)), 5.0)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            glowPen.Freeze();
            dc.DrawGeometry(null, glowPen, strokeGeom);
        }

        var strokePen = new Pen(
            CreateFrozenBrush(isSecondary ? Color.FromArgb(185, color.R, color.G, color.B) : color),
            isSecondary ? 1.4 : 2.1)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        strokePen.Freeze();
        dc.DrawGeometry(null, strokePen, strokeGeom);

        if (!isSecondary && points.Count > 0)
        {
            var tip = points[^1];
            dc.DrawEllipse(CreateFrozenBrush(Color.FromArgb(90, color.R, color.G, color.B)), null, tip, 4.2, 4.2);
            dc.DrawEllipse(CreateFrozenBrush(color), null, tip, 2.2, 2.2);
        }
    }

    private static void DrawTaskManager(DrawingContext dc, List<Point> points, double height, Color color, bool isSecondary)
    {
        var fillGeom = BuildPolylineGeometry(points, closeArea: true, baselineY: height);
        var strokeGeom = BuildPolylineGeometry(points, closeArea: false, baselineY: height);

        var fillBrush = CreateFrozenBrush(Color.FromArgb(isSecondary ? (byte)36 : (byte)64, color.R, color.G, color.B));
        dc.DrawGeometry(fillBrush, null, fillGeom);

        var pen = new Pen(CreateFrozenBrush(color), isSecondary ? 1.2 : 1.7)
        {
            LineJoin = PenLineJoin.Miter
        };
        if (isSecondary)
        {
            pen.DashStyle = new DashStyle([3, 2], 0);
        }

        pen.Freeze();
        dc.DrawGeometry(null, pen, strokeGeom);
    }

    private static void DrawBarHistogram(
        DrawingContext dc,
        List<double> values,
        double width,
        double height,
        double padTop,
        double padBottom,
        double usableHeight,
        double maxVal,
        Color color)
    {
        var count = values.Count;
        var gap = count > 28 ? 1.5 : 2.5;
        var slotW = width / Math.Max(1, count);
        var barW = Math.Max(2.0, slotW - gap);

        var fillBrush = new LinearGradientBrush(
            Color.FromArgb(235, color.R, color.G, color.B),
            Color.FromArgb(85, color.R, color.G, color.B),
            new Point(0, 0),
            new Point(0, 1));
        fillBrush.Freeze();

        var capBrush = CreateFrozenBrush(Color.FromArgb(255, color.R, color.G, color.B));

        for (var i = 0; i < count; i++)
        {
            var ratio = Math.Clamp(values[i] / maxVal, 0.0, 1.0);
            var barH = Math.Max(2.0, ratio * usableHeight);
            var x = i * slotW + (slotW - barW) * 0.5;
            var y = height - padBottom - barH;
            var barRect = new Rect(x, y, barW, barH);
            dc.DrawRoundedRectangle(fillBrush, null, barRect, Math.Min(2.0, barW * 0.35), Math.Min(2.0, barW * 0.35));

            if (barH >= 4.0)
            {
                dc.DrawRectangle(capBrush, null, new Rect(x, y, barW, 1.6));
            }
        }
    }

    private static void DrawMinimalLine(DrawingContext dc, List<Point> points, double height, Color color, bool isSecondary)
    {
        var strokeGeom = BuildSmoothGeometry(points, closeArea: false, baselineY: height);
        if (!isSecondary)
        {
            var fillGeom = BuildSmoothGeometry(points, closeArea: true, baselineY: height);
            var subtleFill = new LinearGradientBrush(
                Color.FromArgb(32, color.R, color.G, color.B),
                Color.FromArgb(0, color.R, color.G, color.B),
                new Point(0, 0),
                new Point(0, 1));
            subtleFill.Freeze();
            dc.DrawGeometry(subtleFill, null, fillGeom);
        }

        var pen = new Pen(
            CreateFrozenBrush(isSecondary ? Color.FromArgb(150, color.R, color.G, color.B) : color),
            isSecondary ? 1.1 : 1.7)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, strokeGeom);
    }

    private static void DrawOscilloscope(DrawingContext dc, List<Point> points, Color color, bool isSecondary)
    {
        var phosphor = isSecondary
            ? Color.FromRgb(56, 189, 248)
            : Color.FromRgb(52, 211, 153);
        var strokeGeom = BuildSmoothGeometry(points, closeArea: false, baselineY: 0);

        var outerGlow = new Pen(CreateFrozenBrush(Color.FromArgb(isSecondary ? (byte)36 : (byte)64, phosphor.R, phosphor.G, phosphor.B)), isSecondary ? 4.5 : 7.0)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        outerGlow.Freeze();
        dc.DrawGeometry(null, outerGlow, strokeGeom);

        var midGlow = new Pen(CreateFrozenBrush(Color.FromArgb(isSecondary ? (byte)100 : (byte)150, phosphor.R, phosphor.G, phosphor.B)), isSecondary ? 2.0 : 3.2)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        midGlow.Freeze();
        dc.DrawGeometry(null, midGlow, strokeGeom);

        var coreColor = isSecondary ? phosphor : Color.FromRgb(209, 250, 229);
        var corePen = new Pen(CreateFrozenBrush(coreColor), isSecondary ? 1.0 : 1.45)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        corePen.Freeze();
        dc.DrawGeometry(null, corePen, strokeGeom);

        if (!isSecondary && points.Count > 0)
        {
            var tip = points[^1];
            dc.DrawEllipse(CreateFrozenBrush(Color.FromArgb(110, phosphor.R, phosphor.G, phosphor.B)), null, tip, 5.0, 5.0);
            dc.DrawEllipse(CreateFrozenBrush(coreColor), null, tip, 2.2, 2.2);
        }
    }

    private static List<Point> MapPoints(
        List<double> values,
        double width,
        double height,
        double padTop,
        double padBottom,
        double usableHeight,
        double maxVal)
    {
        var points = new List<Point>(values.Count);
        var stepX = values.Count > 1 ? width / (values.Count - 1) : width;
        for (var i = 0; i < values.Count; i++)
        {
            var x = i * stepX;
            var ratio = Math.Clamp(values[i] / maxVal, 0.0, 1.0);
            var y = height - padBottom - ratio * usableHeight;
            points.Add(new Point(x, Math.Clamp(y, padTop * 0.5, height - padBottom)));
        }

        return points;
    }

    private static StreamGeometry BuildPolylineGeometry(List<Point> points, bool closeArea, double baselineY)
    {
        var geom = new StreamGeometry();
        using var ctx = geom.Open();
        if (closeArea)
        {
            ctx.BeginFigure(new Point(points[0].X, baselineY), isFilled: true, isClosed: true);
            ctx.LineTo(points[0], isStroked: false, isSmoothJoin: false);
            for (var i = 1; i < points.Count; i++)
            {
                ctx.LineTo(points[i], isStroked: false, isSmoothJoin: false);
            }

            ctx.LineTo(new Point(points[^1].X, baselineY), isStroked: false, isSmoothJoin: false);
        }
        else
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (var i = 1; i < points.Count; i++)
            {
                ctx.LineTo(points[i], isStroked: true, isSmoothJoin: false);
            }
        }

        geom.Freeze();
        return geom;
    }

    private static StreamGeometry BuildSmoothGeometry(List<Point> points, bool closeArea, double baselineY)
    {
        var geom = new StreamGeometry();
        using var ctx = geom.Open();

        if (closeArea)
        {
            ctx.BeginFigure(new Point(points[0].X, baselineY), isFilled: true, isClosed: true);
            ctx.LineTo(points[0], isStroked: false, isSmoothJoin: false);
            AddSmoothSegments(ctx, points, isStroked: false);
            ctx.LineTo(new Point(points[^1].X, baselineY), isStroked: false, isSmoothJoin: false);
        }
        else
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            AddSmoothSegments(ctx, points, isStroked: true);
        }

        geom.Freeze();
        return geom;
    }

    private static void AddSmoothSegments(StreamGeometryContext ctx, List<Point> points, bool isStroked)
    {
        if (points.Count == 2)
        {
            ctx.LineTo(points[1], isStroked, isSmoothJoin: true);
            return;
        }

        // Smooth midpoint quadratic Beziers (no overshoot below 0 or above peak)
        for (var i = 0; i < points.Count - 1; i++)
        {
            var current = points[i];
            var next = points[i + 1];
            if (i == points.Count - 2)
            {
                ctx.QuadraticBezierTo(current, next, isStroked, isSmoothJoin: true);
            }
            else
            {
                var mid = new Point((current.X + next.X) * 0.5, (current.Y + next.Y) * 0.5);
                ctx.QuadraticBezierTo(current, mid, isStroked, isSmoothJoin: true);
            }
        }
    }

    private static List<double> CopyValues(IEnumerable<double>? source)
    {
        var list = new List<double>();
        if (source is null)
        {
            return list;
        }

        foreach (var v in source)
        {
            if (double.IsNaN(v) || double.IsInfinity(v))
            {
                list.Add(0);
            }
            else
            {
                list.Add(Math.Max(0, v));
            }
        }

        return list;
    }

    private static double ComputeAutoMax(List<double> primary, List<double> secondary, double minAutoMax)
    {
        var peak = minAutoMax;
        for (var i = 0; i < primary.Count; i++)
        {
            if (primary[i] > peak)
            {
                peak = primary[i];
            }
        }

        for (var i = 0; i < secondary.Count; i++)
        {
            if (secondary[i] > peak)
            {
                peak = secondary[i];
            }
        }

        return peak * 1.1;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private Color ResolveColor(string resourceKey, Color fallback)
    {
        try
        {
            var resource = TryFindResource(resourceKey) ?? Application.Current?.TryFindResource(resourceKey);
            return resource switch
            {
                SolidColorBrush scb => scb.Color,
                Color c => c,
                _ => fallback
            };
        }
        catch
        {
            return fallback;
        }
    }
}
