using System.Collections.Generic;
using System.Threading.Tasks;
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

    /// <summary>A standalone pill toggle chip - label inside the pill, whole pill fills
    /// solid when on. Distinct from SettingsWindow's private Toggle (a track+thumb
    /// switch with an external label): this is for a ROW of independent quick-toggle
    /// buttons (Wi-Fi / Bluetooth / Airplane Mode) where each one IS the control, not a
    /// switch next to a settings row.</summary>
    /// <summary>Returns the pill plus a Refresh action - needed because radio state
    /// (Wi-Fi/Bluetooth) is loaded asynchronously and can also change from OUTSIDE this
    /// app (the user's own Windows Settings), so the caller needs a way to re-render
    /// after an async load or poll completes, not just after its own click handler.</summary>
    public static (Border Pill, Action Refresh) PillToggle(string label, Func<bool> getter, Func<bool, Task> setter, Windows.UI.Color onColor)
    {
        var text = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Medium };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0), Cursor = System.Windows.Input.Cursors.Hand, Child = text
        };

        void Render()
        {
            bool on = getter();
            pill.Background = Brush(on ? onColor : Tokens.SurfaceRaised);
            text.Foreground = Brush(on ? Tokens.TextOnAccent : Tokens.TextSecondary);
        }

        pill.MouseLeftButtonUp += async (_, _) => { await setter(!getter()); Render(); };
        Render();
        return (pill, Render);
    }

    /// <summary>Segmented row of discrete named choices - the same pattern used for the
    /// Settings window's Animation Preset picker and the Timer/Stopwatch switch,
    /// promoted here so QuickControls' Power Plan picker doesn't re-implement it.</summary>
    public static FrameworkElement SegmentedChoice<T>(IReadOnlyList<(T Value, string Label)> options, Func<T> getter, Action<T> setter, Windows.UI.Color activeColor)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var pills = new List<(Border Pill, TextBlock Text, T Value)>();

        void Render()
        {
            var current = getter();
            foreach (var (pill, text, value) in pills)
            {
                bool selected = EqualityComparer<T>.Default.Equals(value, current);
                pill.Background = Brush(selected ? activeColor : Tokens.Track);
                text.Foreground = Brush(selected ? Tokens.TextOnAccent : Tokens.TextSecondary);
            }
        }

        foreach (var (value, label) in options)
        {
            var text = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Medium };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 0), Cursor = System.Windows.Input.Cursors.Hand, Child = text
            };
            pill.MouseLeftButtonUp += (_, _) => { setter(value); Render(); };
            pills.Add((pill, text, value));
            row.Children.Add(pill);
        }

        Render();
        return row;
    }

    /// <summary>A draggable numeric slider on a Canvas - the same recipe as the media
    /// scrub bar, the Settings window's sliders, and the Timer progress bar, promoted
    /// here so QuickControls' brightness/volume sliders don't re-implement it a third
    /// time.</summary>
    /// <summary>Returns the slider element plus a Refresh action - needed for values
    /// that can change from OUTSIDE this control (system volume changed via the Media
    /// widget's own mute button or Windows' own volume flyout; brightness changed via
    /// a laptop's hardware keys), so a caller with a poll timer can keep the displayed
    /// position honest without waiting for the user to touch this specific slider.</summary>
    public static (FrameworkElement Element, Action Refresh) NumericSliderWithRefresh(double width, double min, double max, Func<double> getter, Action<double> setter, Windows.UI.Color fillColor, Func<double, string>? format = null)
    {
        const double height = 16;
        var canvas = new Canvas { Width = width, Height = height, Background = System.Windows.Media.Brushes.Transparent };
        var track = new Rectangle { Width = width, Height = 4, Fill = Brush(Tokens.Track), RadiusX = 2, RadiusY = 2 };
        var fill = new Rectangle { Height = 4, Fill = Brush(fillColor), RadiusX = 2, RadiusY = 2 };
        var thumb = new Ellipse { Width = 12, Height = 12, Fill = Brush(fillColor) };
        Canvas.SetTop(track, 6);
        Canvas.SetTop(fill, 6);
        Canvas.SetTop(thumb, 2);
        canvas.Children.Add(track);
        canvas.Children.Add(fill);
        canvas.Children.Add(thumb);

        TextBlock? readout = format is null ? null : new TextBlock
        {
            FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = Brush(fillColor),
            Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };

        void Render()
        {
            double ratio = max > min ? Math.Clamp((getter() - min) / (max - min), 0, 1) : 0;
            fill.Width = width * ratio;
            Canvas.SetLeft(thumb, Math.Clamp(width * ratio - thumb.Width / 2, 0, width - thumb.Width));
            if (readout is not null && format is not null) readout.Text = format(getter());
        }

        bool dragging = false;
        void ApplyFromPointer(Point p)
        {
            double ratio = Math.Clamp(p.X / width, 0, 1);
            setter(min + ratio * (max - min));
            Render();
        }

        canvas.MouseLeftButtonDown += (_, e) => { dragging = true; canvas.CaptureMouse(); ApplyFromPointer(e.GetPosition(canvas)); };
        canvas.MouseMove += (_, e) => { if (dragging) ApplyFromPointer(e.GetPosition(canvas)); };
        canvas.MouseLeftButtonUp += (_, _) => { dragging = false; canvas.ReleaseMouseCapture(); };

        Render();

        if (readout is null) return (canvas, Render);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(canvas);
        row.Children.Add(new Border { Width = 10 });
        row.Children.Add(readout);
        return (row, Render);
    }
}
