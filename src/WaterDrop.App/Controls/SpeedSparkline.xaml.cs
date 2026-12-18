using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WaterDrop.App.Helpers;
using Windows.Foundation;

namespace WaterDrop.App.Controls;

/// <summary>
/// Lightweight WinUI 3 canvas sparkline rendering transfer throughput samples over time.
/// </summary>
public sealed partial class SpeedSparkline : UserControl
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples),
        typeof(IReadOnlyList<double>),
        typeof(SpeedSparkline),
        new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty SampleVersionProperty = DependencyProperty.Register(
        nameof(SampleVersion),
        typeof(int),
        typeof(SpeedSparkline),
        new PropertyMetadata(0, OnVisualPropertyChanged));

    public static readonly DependencyProperty PreferMbpsProperty = DependencyProperty.Register(
        nameof(PreferMbps),
        typeof(bool),
        typeof(SpeedSparkline),
        new PropertyMetadata(false, OnVisualPropertyChanged));

    public SpeedSparkline()
    {
        InitializeComponent();
    }

    public IReadOnlyList<double>? Samples
    {
        get => (IReadOnlyList<double>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public int SampleVersion
    {
        get => (int)GetValue(SampleVersionProperty);
        set => SetValue(SampleVersionProperty, value);
    }

    public bool PreferMbps
    {
        get => (bool)GetValue(PreferMbpsProperty);
        set => SetValue(PreferMbpsProperty, value);
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SpeedSparkline control)
        {
            control.Render();
        }
    }

    private void Container_SizeChanged(object sender, SizeChangedEventArgs e) => Render();

    private void Render()
    {
        PlotCanvas.Children.Clear();

        IReadOnlyList<double>? samples = Samples;
        double width = PlotCanvas.ActualWidth;
        double height = PlotCanvas.ActualHeight;

        if (samples is null || samples.Count == 0 || width <= 4 || height <= 4)
        {
            EmptyText.Visibility = Visibility.Visible;
            CurrentSpeedText.Text = string.Empty;
            return;
        }

        EmptyText.Visibility = Visibility.Collapsed;

        double maxSample = samples.Max();
        if (maxSample <= 0)
        {
            maxSample = 1.0;
        }

        double chartTop = 4.0;
        double chartBottom = Math.Max(chartTop + 1.0, height - 2.0);
        double chartHeight = chartBottom - chartTop;

        Brush accentBrush = Application.Current.Resources["AccentFillColorDefaultBrush"] as Brush
            ?? new SolidColorBrush(Colors.DodgerBlue);
        Brush gridBrush = Application.Current.Resources["DividerStrokeColorDefaultBrush"] as Brush
            ?? new SolidColorBrush(Colors.Gray);

        // Midpoint guide line.
        double midY = chartTop + (chartHeight * 0.5);
        Line midLine = new()
        {
            X1 = 0,
            X2 = width,
            Y1 = midY,
            Y2 = midY,
            Stroke = gridBrush,
            StrokeThickness = 1,
            StrokeDashArray = [3, 3]
        };
        PlotCanvas.Children.Add(midLine);

        PointCollection linePoints = [];
        PointCollection areaPoints = [];

        if (samples.Count == 1)
        {
            double y = chartBottom - (Math.Clamp(samples[0] / maxSample, 0.0, 1.0) * chartHeight);
            linePoints.Add(new Point(0, y));
            linePoints.Add(new Point(width, y));
            areaPoints.Add(new Point(0, chartBottom));
            areaPoints.Add(new Point(0, y));
            areaPoints.Add(new Point(width, y));
            areaPoints.Add(new Point(width, chartBottom));
        }
        else
        {
            areaPoints.Add(new Point(0, chartBottom));
            double stepX = width / (samples.Count - 1);

            for (int i = 0; i < samples.Count; i++)
            {
                double x = i * stepX;
                double ratio = Math.Clamp(samples[i] / maxSample, 0.0, 1.0);
                double y = chartBottom - (ratio * chartHeight);
                Point pt = new(x, y);
                linePoints.Add(pt);
                areaPoints.Add(pt);
            }

            areaPoints.Add(new Point(width, chartBottom));
        }

        Polygon area = new()
        {
            Points = areaPoints,
            Fill = accentBrush,
            Opacity = 0.16
        };

        Polyline stroke = new()
        {
            Points = linePoints,
            Stroke = accentBrush,
            StrokeThickness = 2.0,
            StrokeLineJoin = PenLineJoin.Round
        };

        PlotCanvas.Children.Add(area);
        PlotCanvas.Children.Add(stroke);

        double latestSample = samples[^1];
        CurrentSpeedText.Text = ByteSizeFormatter.FormatSpeed(latestSample, PreferMbps);
    }
}
