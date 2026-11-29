using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using NativeWrite.App.Controls;
using NativeWrite.App.Editor;
using NativeWrite.App.Shell;
using Windows.Graphics.DirectX;

using Page = NativeWrite.Core.Document.Page;
using RectF = NativeWrite.Core.Geometry.RectF;

namespace NativeWrite.App.Presenter;

/// <summary>
/// Presenter view on the teacher's display: the live slide with its ink (a second ink surface on
/// the same annotation document, so writing on either display appears on both), the next slide,
/// speaker notes, a timer and navigation.
/// </summary>
public sealed class PresenterWindow : Window
{
    private readonly ShowWindow _show;
    private readonly InkCanvasHost _canvas;
    private readonly LiveShowBackgrounds _backgrounds = new();
    private readonly Image _next = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _notes = Theme.Text("", 18);
    private readonly TextBlock _timer = Theme.Text("0:00", 28, bold: true);
    private readonly TextBlock _counter = Theme.Text("", 16, color: Theme.TextSecondary);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _tick;

    public PresenterWindow(ShowWindow show, IShell shell)
    {
        _show = show;
        Title = "Presenter view — NativeWrite";
        var root = new Grid { Background = new SolidColorBrush(Theme.Workspace), Padding = new Thickness(20), ColumnSpacing = 20, RowSpacing = 14 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _canvas = new InkCanvasHost(EditorSession.ForLayer(show.Annotations.Layer), shell.Prefs) { WorkspaceColor = Theme.Workspace };
        _canvas.Backgrounds = _backgrounds;
        _canvas.SizeChanged += (_, _) => Fit();
        root.Children.Add(new Border { Child = _canvas, CornerRadius = new CornerRadius(12) });

        _notes.TextWrapping = TextWrapping.Wrap;
        _notes.VerticalAlignment = VerticalAlignment.Top;
        var side = new Grid { RowSpacing = 12 };
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        side.Children.Add(Theme.Text("Next", 13, color: Theme.TextSecondary));
        var nextCard = new Border { Child = _next, Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(10), Height = 200 };
        Grid.SetRow(nextCard, 1); side.Children.Add(nextCard);
        var notesCard = new Border { Background = new SolidColorBrush(Theme.Surface), CornerRadius = new CornerRadius(14), Padding = new Thickness(16), Child = new ScrollViewer { Content = _notes } };
        Grid.SetRow(notesCard, 2); side.Children.Add(notesCard);
        Grid.SetColumn(side, 1); root.Children.Add(side);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var prev = new ToolButton(Glyphs.Left, "Previous", 56, 22); prev.Click += (_, _) => _show.Previous();
        var next = new ToolButton(Glyphs.Right, "Next", 56, 22); next.Click += (_, _) => _show.Next();
        var end = new ToolButton(Glyphs.Close, "End show", 56, 20); end.Click += (_, _) => _show.End();
        var reset = new ToolButton("\uE72C", "Reset timer", 44, 16); reset.Click += (_, _) => _clock.Restart();
        foreach (var e in new UIElement[] { prev, _counter, next, _timer, reset, end }) bar.Children.Add(e);
        Grid.SetRow(bar, 1); Grid.SetColumnSpan(bar, 2); root.Children.Add(bar);
        Content = root;

        // Open on the display the show is not using.
        var displays = DisplayArea.FindAll();
        var showDisplay = DisplayArea.GetFromWindowId(show.AppWindow.Id, DisplayAreaFallback.Primary);
        for (int i = 0; i < displays.Count; i++)
            if (displays[i].DisplayId.Value != showDisplay.DisplayId.Value) { AppWindow.MoveAndResize(displays[i].WorkArea); break; }
        if (AppWindow.Presenter is OverlappedPresenter op) op.Maximize();

        _tick = root.DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromSeconds(1);
        _tick.Tick += (_, _) => _timer.Text = _clock.Elapsed.ToString(_clock.Elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
        _tick.Start();
        Closed += (_, _) => _tick.Stop();
    }

    private void Fit()
    {
        var page = _backgrounds.Current;
        if (page is null || _canvas.ActualWidth < 2) return;
        _canvas.Controller.LockedPage = _show.Annotations.Layer.Pages.ToList().IndexOf(page);
        _canvas.Controller.FitPage(8);
    }

    public void SetFrame(byte[] rgba, int w, int h)
    {
        if (_canvas.Device is not { } device) return;
        _backgrounds.SetFrame(CanvasBitmap.CreateFromBytes(device, rgba, w, h, DirectXPixelFormat.R8G8B8A8UIntNormalized, 96));
    }

    public void Update()
    {
        var info = _show.Info;
        _counter.Text = info.Ended ? "End of show" : $"Slide {info.Slide + 1} of {info.SlideCount}";
        var layer = _show.Annotations.Layer;
        var ids = _show.Engine.State.SlideIds;
        _backgrounds.Current = info.Slide < ids.Count ? _show.Annotations.PageFor(ids[info.Slide]) : null;
        Fit();
        _notes.Text = _show.Engine.TryExecute("slide.inspect", new { index = info.Slide }, out _)?["notes"]?.GetValue<string>() ?? "";
        _ = RenderNextAsync(info.Next);
    }

    private async Task RenderNextAsync(int? index)
    {
        if (index is not int i) { _next.Source = null; return; }
        using var snap = _show.Engine.Snapshot();
        if (snap is null) return;
        int w = 480, h = (int)(480 * snap.SlideHeightPt / Math.Max(1, snap.SlideWidthPt));
        var px = await Task.Run(() => snap.Render(i, w, h));
        if (px is null) return;
        var wb = new WriteableBitmap(w, h);
        using (var s = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(wb.PixelBuffer))
        {
            for (int k = 0; k < px.Length; k += 4) (px[k], px[k + 2]) = (px[k + 2], px[k]); // RGBA → BGRA
            await s.WriteAsync(px);
        }
        wb.Invalidate();
        _next.Source = wb;
    }
}
