using System.Numerics;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Platform;
using NativeWrite.App.Shell;
using NativeWrite.Core.Profiles;

namespace NativeWrite.App.Onboarding;

/// <summary>First launch: "How will you be using NativeWrite?" with three illustrated options.</summary>
public sealed class OnboardingView : Grid
{
    private readonly MainWindow _shell;
    private readonly Func<Task> _done;
    private readonly List<(DeviceProfileKind Kind, Border Card)> _cards = new();
    private DeviceProfileKind _choice;
    private readonly ToggleSwitch _left;

    public OnboardingView(MainWindow shell, Func<Task> done)
    {
        _shell = shell;
        _done = done;
        Background = new SolidColorBrush(Theme.Workspace);
        var drag = new Border { Height = 48, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Colors.Transparent) };
        Children.Add(drag);
        Loaded += (_, _) => shell.SetTitleBarDragRegion(drag);

        var hw = HardwareDetector.Detect();
        var (recommended, reason) = ProfileRecommender.Recommend(hw);
        _choice = recommended;

        var stack = new StackPanel { Spacing = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 1100, Padding = new Thickness(24) };
        var title = Theme.Text("How will you be using NativeWrite?", 30, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var sub = Theme.Text("We'll set up the toolbar, touch behaviour and layout for your device. You can change this any time in Settings.", 15, color: Theme.TextSecondary);
        sub.HorizontalAlignment = HorizontalAlignment.Center; sub.TextWrapping = TextWrapping.Wrap; sub.TextAlignment = TextAlignment.Center;
        stack.Children.Add(title);
        stack.Children.Add(sub);

        var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, HorizontalAlignment = HorizontalAlignment.Center };
        cards.Children.Add(Card(DeviceProfileKind.Tablet, "Tablet or Microsoft Surface", "Pen-first handwriting, finger scrolling and zooming, palm rejection.", recommended, reason));
        cards.Children.Add(Card(DeviceProfileKind.Smartboard, "Interactive smartboard", "Large controls, bottom toolbar, finger or board-pen drawing, teaching mode.", recommended, reason));
        cards.Children.Add(Card(DeviceProfileKind.Desktop, "Desktop or laptop", "Compact interface, keyboard shortcuts, mouse and drawing-tablet support.", recommended, reason));
        stack.Children.Add(new ScrollViewer { Content = cards, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled });

        _left = new ToggleSwitch { Header = "I write with my left hand", HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(_left);

        var go = new Button
        {
            Content = Theme.Text("Get started", 16, bold: true, color: Colors.White), Background = new SolidColorBrush(Theme.Accent),
            CornerRadius = new CornerRadius(24), Padding = new Thickness(48, 12, 48, 12), HorizontalAlignment = HorizontalAlignment.Center,
        };
        go.Click += async (_, _) => await FinishAsync();
        stack.Children.Add(go);
        Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Select(_choice);
    }

    private UIElement Card(DeviceProfileKind kind, string title, string body, DeviceProfileKind recommended, string reason)
    {
        var art = new CanvasControl { Width = 240, Height = 150, ClearColor = Colors.Transparent };
        art.Draw += (s, a) => Illustrate(a.DrawingSession, kind, 240, 150);
        var t = Theme.Text(title, 17, bold: true);
        var b = Theme.Text(body, 13, color: Theme.TextSecondary);
        b.TextWrapping = TextWrapping.Wrap;
        var content = new StackPanel { Spacing = 10, Width = 260 };
        content.Children.Add(art);
        content.Children.Add(t);
        content.Children.Add(b);
        if (kind == recommended)
        {
            var badge = new Border { Background = new SolidColorBrush(Theme.AccentSoft), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left };
            badge.Child = Theme.Text($"Recommended · {reason}", 12, color: Theme.Accent);
            ((TextBlock)badge.Child).TextWrapping = TextWrapping.Wrap;
            content.Children.Add(badge);
        }
        var card = new Border
        {
            Child = content, Background = new SolidColorBrush(Theme.Surface), CornerRadius = new CornerRadius(24),
            Padding = new Thickness(20), BorderThickness = new Thickness(2), MinHeight = 330,
        };
        var btn = new Button { Content = card, Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, title);
        btn.Click += (_, _) => Select(kind);
        btn.DoubleTapped += async (_, _) => { Select(kind); await FinishAsync(); };
        _cards.Add((kind, card));
        return btn;
    }

    private void Select(DeviceProfileKind kind)
    {
        _choice = kind;
        foreach (var (k, card) in _cards)
            card.BorderBrush = new SolidColorBrush(k == kind ? Theme.Accent : Colors.Transparent);
    }

    private async Task FinishAsync()
    {
        var p = _shell.Prefs;
        p.Profile = _choice;
        p.Handedness = _left.IsOn ? Handedness.Left : Handedness.Right;
        p.OnboardingComplete = true;
        _shell.SavePreferences();
        await _done();
    }

    /// <summary>Original line illustrations of each device class.</summary>
    private static void Illustrate(Microsoft.Graphics.Canvas.CanvasDrawingSession ds, DeviceProfileKind kind, float w, float h)
    {
        var line = Theme.TextPrimary;
        var soft = Theme.Workspace;
        var accent = Theme.Accent;
        switch (kind)
        {
            case DeviceProfileKind.Tablet:
                ds.FillRoundedRectangle(40, 18, 160, 112, 12, 12, soft);
                ds.DrawRoundedRectangle(40, 18, 160, 112, 12, 12, line, 3);
                ds.FillRectangle(56, 32, 128, 84, Colors.White);
                for (int i = 0; i < 4; i++) ds.DrawLine(64, 50 + i * 16, 170, 50 + i * 16, Windows.UI.Color.FromArgb(255, 210, 216, 224), 1);
                ds.DrawLine(70, 76, 90, 64, accent, 3); ds.DrawLine(90, 64, 104, 80, accent, 3); ds.DrawLine(104, 80, 122, 62, accent, 3);
                ds.DrawLine(150, 128, 196, 40, line, 6);
                ds.FillCircle(150, 128, 3, line);
                break;
            case DeviceProfileKind.Smartboard:
                ds.FillRoundedRectangle(14, 10, 212, 116, 8, 8, soft);
                ds.DrawRoundedRectangle(14, 10, 212, 116, 8, 8, line, 3);
                ds.FillRectangle(26, 20, 188, 96, Colors.White);
                ds.DrawLine(120, 126, 120, 146, line, 4); ds.DrawLine(86, 146, 154, 146, line, 4);
                ds.DrawCircle(70, 62, 18, accent, 3); ds.DrawLine(100, 44, 150, 80, accent, 3); ds.DrawLine(150, 44, 100, 80, accent, 3);
                ds.FillRoundedRectangle(80, 104, 80, 8, 4, 4, Windows.UI.Color.FromArgb(255, 210, 216, 224));
                break;
            default:
                ds.FillRoundedRectangle(46, 16, 148, 96, 8, 8, soft);
                ds.DrawRoundedRectangle(46, 16, 148, 96, 8, 8, line, 3);
                ds.FillRectangle(58, 26, 124, 76, Colors.White);
                ds.FillRoundedRectangle(26, 116, 188, 14, 6, 6, line);
                ds.DrawLine(72, 70, 100, 50, accent, 3); ds.DrawLine(100, 50, 130, 76, accent, 3);
                ds.FillRoundedRectangle(196, 92, 22, 34, 11, 11, soft); ds.DrawRoundedRectangle(196, 92, 22, 34, 11, 11, line, 2.5f);
                break;
        }
    }
}
