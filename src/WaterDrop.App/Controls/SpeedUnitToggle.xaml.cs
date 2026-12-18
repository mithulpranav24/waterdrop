using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WaterDrop.App.Controls;

/// <summary>
/// Segmented pill selector switching speed displays between MB/s and Mbps.
/// </summary>
public sealed partial class SpeedUnitToggle : UserControl
{
    public static readonly DependencyProperty PreferMbpsProperty = DependencyProperty.Register(
        nameof(PreferMbps),
        typeof(bool),
        typeof(SpeedUnitToggle),
        new PropertyMetadata(false, OnPreferMbpsChanged));

    public SpeedUnitToggle()
    {
        InitializeComponent();
        UpdateVisualState();
    }

    public bool PreferMbps
    {
        get => (bool)GetValue(PreferMbpsProperty);
        set => SetValue(PreferMbpsProperty, value);
    }

    private static void OnPreferMbpsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SpeedUnitToggle toggle)
        {
            toggle.UpdateVisualState();
        }
    }

    private void MbPerSec_Click(object sender, RoutedEventArgs e) => PreferMbps = false;

    private void Mbps_Click(object sender, RoutedEventArgs e) => PreferMbps = true;

    private void UpdateVisualState()
    {
        Brush activeBackground = GetThemeBrush("ControlFillColorDefaultBrush", Colors.DimGray);
        Brush inactiveBackground = new SolidColorBrush(Colors.Transparent);
        Brush activeForeground = GetThemeBrush("TextFillColorPrimaryBrush", Colors.White);
        Brush inactiveForeground = GetThemeBrush("TextFillColorSecondaryBrush", Colors.Gray);

        bool mbps = PreferMbps;

        MbPerSecButton.Background = mbps ? inactiveBackground : activeBackground;
        MbPerSecLabel.Foreground = mbps ? inactiveForeground : activeForeground;
        MbPerSecLabel.FontWeight = mbps ? FontWeights.Normal : FontWeights.SemiBold;

        MbpsButton.Background = mbps ? activeBackground : inactiveBackground;
        MbpsLabel.Foreground = mbps ? activeForeground : inactiveForeground;
        MbpsLabel.FontWeight = mbps ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private static Brush GetThemeBrush(string key, Windows.UI.Color fallback)
    {
        if (Application.Current.Resources.TryGetValue(key, out object? val) && val is Brush brush)
        {
            return brush;
        }

        return new SolidColorBrush(fallback);
    }
}
