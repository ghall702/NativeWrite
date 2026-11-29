using Microsoft.UI.Xaml.Controls;

namespace NativeWrite.App.Controls;

public static class Menus
{
    public static MenuFlyoutItem Add(MenuFlyout m, string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph, FontFamily = Theme.Icons } };
        item.Click += (_, _) => action();
        m.Items.Add(item);
        return item;
    }
}
