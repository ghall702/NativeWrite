using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Controls;
using NativeWrite.App.Editor;
using NativeWrite.App.Rendering;
using NativeWrite.Core.Document;

namespace NativeWrite.App.Panels;

/// <summary>Page thumbnails: navigate, add, duplicate, delete and reorder (drag or buttons).</summary>
public sealed class PageOverviewPanel : FloatingPanel
{
    private readonly EditorView _view;
    private readonly VariableSizedWrapGrid _grid;
    private int _dragFrom = -1;

    public PageOverviewPanel(EditorView view, CanvasDevice? device) : base("Pages", Math.Min(980, Math.Max(420, view.ActualWidth - 80)))
    {
        _view = view;
        MaxHeight = Math.Max(300, view.ActualHeight - 60);
        var add = new ToolButton(Glyphs.Add, "Add page at end", 32, 14);
        add.Click += (_, _) => { view.Controller.AddPage(view.Controller.Doc.Pages.Count); Populate(); };
        HeaderActions.Children.Insert(0, add);
        _grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 168, ItemHeight = 250 };
        Body = new ScrollViewer { Content = _grid, MaxHeight = MaxHeight - 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Populate();
    }

    private void Populate()
    {
        _grid.Children.Clear();
        var doc = _view.Controller.Doc;
        int current = _view.Controller.CurrentPageIndex;
        for (int i = 0; i < doc.Pages.Count; i++)
        {
            int index = i;
            var page = doc.Pages[i];
            double w = 140, h = Math.Min(200, w / page.Size.AspectRatio);
            var cc = new CanvasControl { Width = w, Height = h, ClearColor = Colors.Transparent };
            cc.Draw += (s, a) =>
            {
                float scale = (float)(w / page.Size.Width);
                a.DrawingSession.Transform = Matrix3x2.CreateScale(scale);
                PagePainter.Paint(a.DrawingSession, s.Device, page, doc.Settings, _view.Canvas.Images, scale);
            };
            var frame = new Border
            {
                Child = cc, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(i == current ? 2 : 1),
                BorderBrush = new SolidColorBrush(i == current ? Theme.Accent : Theme.Divider),
            };
            var label = Theme.Text($"{i + 1}", 12, color: Theme.TextSecondary);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var stack = new StackPanel { Spacing = 6, Children = { frame, label } };
            var b = new Button { Content = stack, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(6) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"Page {i + 1}");
            b.Click += (_, _) => { _view.Controller.GoToPage(index); Hide(); };

            var menu = new MenuFlyout();
            EditorView.Add(menu, "Insert page before", Glyphs.Add, () => { _view.Controller.Undo.Execute(new InsertPageCommand(index, doc.CreateBlankPage())); Populate(); });
            EditorView.Add(menu, "Insert page after", Glyphs.Add, () => { _view.Controller.Undo.Execute(new InsertPageCommand(index + 1, doc.CreateBlankPage())); Populate(); });
            EditorView.Add(menu, "Duplicate", Glyphs.Duplicate, () => { _view.Controller.Undo.Execute(new InsertPageCommand(index + 1, page.Duplicate(), "Duplicate page")); Populate(); });
            if (index > 0) EditorView.Add(menu, "Move earlier", Glyphs.Left, () => { _view.Controller.Undo.Execute(new MovePageCommand(index, index - 1)); Populate(); });
            if (index < doc.Pages.Count - 1) EditorView.Add(menu, "Move later", Glyphs.Right, () => { _view.Controller.Undo.Execute(new MovePageCommand(index, index + 1)); Populate(); });
            menu.Items.Add(new MenuFlyoutSeparator());
            EditorView.Add(menu, "Delete page", Glyphs.Delete, () => { _view.Controller.Undo.Execute(new DeletePageCommand(page)); Populate(); });
            b.ContextFlyout = menu;

            // Drag to reorder.
            b.CanDrag = true;
            b.AllowDrop = true;
            b.DragStarting += (_, e) => { _dragFrom = index; e.Data.SetText($"page:{index}"); };
            b.DragOver += (_, e) => { if (_dragFrom >= 0) e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move; };
            b.Drop += (_, _) =>
            {
                if (_dragFrom >= 0 && _dragFrom != index) _view.Controller.Undo.Execute(new MovePageCommand(_dragFrom, index));
                _dragFrom = -1;
                Populate();
            };
            _grid.Children.Add(b);
        }
    }
}
