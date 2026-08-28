using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DynamicEdge.Interop;

namespace DynamicEdge.Theme;

/// <summary>
/// Shared plumbing for every widget's content window (MediaContentWindow,
/// TimerContentWindow, and the Clipboard shelf to follow): the WPF/WinRT color bridge,
/// the circular icon-button chrome used throughout the reference screenshots, and the
/// native-style configuration (NOACTIVATE + WM_MOUSEACTIVATE hook) so a content window
/// never steals focus from the app underneath, matching the island itself.
///
/// Extracted after MediaContentWindow (Phase 2) so Phase 3's TimerContentWindow doesn't
/// re-introduce the same bugs found and fixed once already (the Windows.UI.Color vs
/// System.Windows.Media.Color mismatch, the double-applied alpha).
/// </summary>
internal static class ContentWindowSupport
{
    /// <summary>Windows.UI.Color (WinRT, used by Tokens since Windows.UI.Composition
    /// needs that type too) and System.Windows.Media.Color (WPF) have identical shape
    /// but no implicit conversion between them.</summary>
    public static SolidColorBrush Brush(Windows.UI.Color c) =>
        new(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));

    public static Button IconButton(string glyph, double diameter, Windows.UI.Color bg, Windows.UI.Color fg, double glyphScale = 0.42)
    {
        var btn = new Button
        {
            Width = diameter,
            Height = diameter,
            Background = Brush(bg),
            BorderThickness = new Thickness(0),
            Content = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Foreground = Brush(fg), FontSize = diameter * glyphScale,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            },
            Focusable = false,
            Template = CircularButtonTemplate()
        };
        return btn;
    }

    /// <summary>Minimal circular chrome without pulling in a full custom-control
    /// library: draws an Ellipse background instead of the default rectangular button
    /// chrome, so these read as the filled circular icon buttons in the reference.</summary>
    public static ControlTemplate CircularButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));

        var ellipse = new FrameworkElementFactory(typeof(Ellipse));
        ellipse.SetBinding(Ellipse.WidthProperty, new System.Windows.Data.Binding("ActualWidth")
        { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        ellipse.SetBinding(Ellipse.HeightProperty, new System.Windows.Data.Binding("ActualHeight")
        { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        ellipse.SetBinding(Ellipse.FillProperty, new System.Windows.Data.Binding("Background")
        { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.AppendChild(ellipse);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        grid.AppendChild(content);

        template.VisualTree = grid;
        return template;
    }

    /// <summary>Applies WS_EX_NOACTIVATE/TOOLWINDOW and answers WM_MOUSEACTIVATE with
    /// MA_NOACTIVATE, exactly mirroring the island's own approach - so clicking a widget's
    /// buttons never steals focus from whatever app the user was in. Call from a Window's
    /// SourceInitialized handler once its HWND exists.</summary>
    public static void ConfigureNoActivate(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;

        long ex = Win32.GetWindowLongPtrW(hwnd, Win32.GWL_EXSTYLE).ToInt64();
        ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW;
        Win32.SetWindowLongPtrW(hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));

        HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if ((uint)msg != Win32.WM_MOUSEACTIVATE) return IntPtr.Zero;
            handled = true;
            return new IntPtr(Win32.MA_NOACTIVATE);
        });
    }

    /// <summary>The `‹ ›` chevrons every widget card uses to page between widgets. Plain
    /// Unicode triangles (U+25C2/U+25B8), not Segoe MDL2 Assets glyphs - that font only
    /// maps its own Private Use Area codepoints, not ordinary Unicode punctuation, so it
    /// is deliberately NOT set here and the default UI font is left to render them.</summary>
    public static Button ChevronButton(string glyph) => new()
    {
        Width = 22, Height = 22, Background = System.Windows.Media.Brushes.Transparent,
        BorderThickness = new Thickness(0), Focusable = false,
        Content = new TextBlock
        {
            Text = glyph, FontSize = 12,
            Foreground = Brush(Tokens.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        }
    };
}
