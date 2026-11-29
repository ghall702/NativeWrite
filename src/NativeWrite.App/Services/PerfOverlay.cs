using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.Core.Diagnostics;

namespace NativeWrite.App.Services;

/// <summary>Optional on-screen performance readout (Ctrl+Shift+F12). Costs nothing when off.</summary>
internal static class PerfOverlay
{
    private static TextBlock? _text;
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;

    public static void Toggle(Grid host, bool on)
    {
        if (!on)
        {
            _timer?.Stop();
            if (_text?.Parent is Panel p) p.Children.Remove(_text);
            _text = null;
            return;
        }
        if (_text is not null) return;
        _text = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"), FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            Padding = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12), IsHitTestVisible = false,
        };
        var border = new Border { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(180, 20, 20, 20)), CornerRadius = new CornerRadius(6), Child = null };
        Grid.SetRowSpan(_text, Math.Max(1, host.RowDefinitions.Count));
        host.Children.Add(_text);
        _text.Text = "measuring…";
        _timer = host.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(500);
        _timer.Tick += (_, _) =>
        {
            if (_text is null) return;
            long mem = GC.GetTotalMemory(false) / (1024 * 1024);
            long ws = Environment.WorkingSet / (1024 * 1024);
            _text.Text = $"{PerfStats.Summary()}\nmanaged {mem} MB | working set {ws} MB";
            _text.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black);
        };
        _timer.Start();
    }
}
