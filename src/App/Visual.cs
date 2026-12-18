using MingCleanUp.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Shapes;

namespace MingCleanUp;

internal static class Visuals
{
    internal const string Ink = "#171B23", Sub = "#505969", Muted = "#687180", Teal = "#16795B",
        Mint = "#ECF8F3", Edge = "#E7EAF0", Paper = "#FFFFFF", Blue = "#285ECD", Sky = "#EFF4FF", Green = "#50B998", Warning = "#B63A36";
    internal static readonly FontFamily Numbers = new("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
    internal static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static readonly Dictionary<string, SolidColorBrush> brushes = [];

    internal static SolidColorBrush Brush(string value)
    {
        if (brushes.TryGetValue(value, out var color)) return color;
        var result = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        result.Freeze();
        return brushes[value] = result;
    }

    internal static TextBlock T(string text, double size = 13, string color = Ink, bool bold = false, bool wrap = false)
    {
        return new TextBlock
        {
            Text = text, FontSize = size, Foreground = Brush(color),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
    }

    internal static TextBlock Num(string text, double size = 13, string color = Ink, bool bold = true)
    {
        var n = T(text, size, color, bold);
        n.FontFamily = Numbers;
        n.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        return n;
    }

    internal static TextBlock Symbol(string glyph, double size = 16, string? color = null)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = size,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        if (color != null) icon.Foreground = Brush(color);
        return icon;
    }

    internal static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var c in children) panel.Children.Add(c);
        return panel;
    }
    internal static StackPanel H(params UIElement[] children)
    {
        var panel = Stack(children);
        panel.Orientation = Orientation.Horizontal;
        panel.VerticalAlignment = VerticalAlignment.Center;
        return panel;
    }

    internal static Grid Cols(params double[] widths)
    {
        var grid = new Grid();
        foreach (var width in widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(width) });
        return grid;
    }

    internal static Grid Rows(params double[] heights)
    {
        var grid = new Grid();
        foreach (var height in heights)
            grid.RowDefinitions.Add(new RowDefinition { Height = Length(height) });
        return grid;
    }

    static GridLength Length(double n) => n == 0 ? GridLength.Auto :
        n < 0 ? new GridLength(-n, GridUnitType.Star) : new GridLength(n);

    internal static E Put<E>(this Grid grid, E element, int column = 0, int row = 0) where E : UIElement
    {
        Grid.SetColumn(element, column);
        Grid.SetRow(element, row);
        grid.Children.Add(element);
        return element;
    }

    internal static E Space<E>(this E e, double left = 0, double top = 0, double right = 0, double bottom = 0) where E : FrameworkElement
    {
        e.Margin = new Thickness(left, top, right, bottom);
        return e;
    }

    internal static Border Box(UIElement? element, string color = Paper, double radius = 12,
        double padding = 0, bool line = false)
    {
        return new Border
        {
            Child = element, Background = Brush(color), BorderBrush = Brush(Edge),
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(line ? 1 : 0),
            Padding = new Thickness(padding)
        };
    }

    internal static Border Tag(string text, string color = Teal, string background = Mint)
    {
        var b = Box(T(text, 11.5, color, true), background, 5);
        b.Padding = new Thickness(8, 4, 8, 4);
        b.VerticalAlignment = VerticalAlignment.Center;
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    internal static Button Button(string text, Action? action, string style = "Action", string glyph = "")
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource(style),
            Content = string.IsNullOrEmpty(glyph) ? text : H(Symbol(glyph, 15).Space(right: 8), new TextBlock { Text = text }),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(b, text);
        if (action != null) b.Click += (_, _) => action();
        return b;
    }

    internal static Button IconButton(string glyph, string label, Action action)
    {
        var b = Button(label, action, "Quiet");
        b.Content = Symbol(glyph, 15);
        b.ToolTip = label;
        b.Width = b.Height = 32;
        b.Padding = new Thickness(1);
        return b;
    }

    internal static ScrollViewer Scroll(UIElement element) => new()
    {
        Content = element, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0)
    };

    internal static Border Divider() => new() { Height = 1, Background = Brush(Edge) };

    internal static string Bytes(long bytes, bool sign = false)
    {
        double value = Math.Abs((double)bytes);
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        int i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        string prefix = bytes < 0 ? "−" : sign && bytes > 0 ? "+" : "";
        string format = i == 0 || value >= 100 ? "0" : value < 1 ? "0.00" : "0.#";
        return prefix + value.ToString(format) + " " + units[i];
    }

    internal static readonly BitmapImage Mark = new(new Uri("pack://application:,,,/MingCleanUp;component/Assets/Ming.png"));
    internal static Image Mascot(double size)
    {
        var image = new Image { Source = Mark, Width = size, Height = size, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    internal static (string name, string glyph, string color, string fill) Info(Category category) => category switch
    {
        Category.Iteration => ("工程迭代", "\uE81E", "#785FBE", "#F3F0FF"),
        Category.Software => ("软件", "\uECAA", "#B5644D", "#FFF2EC"),
        Category.Personal => ("闲置资料", "\uE8E5", "#B46B09", "#FFF5E2"),
        Category.Duplicate => ("重复文件", "\uE8C8", "#396FE6", "#EDF3FF"),
        Category.Cache or Category.Residue => ("缓存与残留", "\uE74D", "#158763", "#E9F8F1"),
        _ => ("大文件", "\uE8B7", "#B5644D", "#FFF2EC")
    };

    internal static Border Tile(Category category, double size = 36)
    {
        var (_, glyph, color, bg) = Info(category);
        var b = Box(Symbol(glyph, size * .5, color), bg, 9);
        b.Height = b.Width = size;
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }
}
