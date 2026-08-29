using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DynamicEdge.Island;
using DynamicEdge.Startup;
using DynamicEdge.Theme;
using static DynamicEdge.Theme.ContentWindowSupport;

namespace DynamicEdge.Settings;

/// <summary>
/// A separate, ordinary titled window - unlike every other window in this app, this one
/// is meant to take focus normally (no NOACTIVATE, no click-through, no composition
/// tree). Sidebar nav pattern per CLAUDE.md's Phase 5 spec, with exactly three sections:
/// Position & Docking, Interaction & Physics, About & Shortcuts.
///
/// Deliberately NOT included: Appearance &amp; Themes and Widgets &amp; Apps sections
/// from the original spec, and several individual controls within the two sections that
/// are included (dock location other than Top, top gap offset, Quiet Feed Mode, Silent
/// Mode). See SettingsService's class remarks for why each one has nothing real behind
/// it yet - they are listed in About rather than shipped as dead controls.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private readonly SettingsService _settings;
    private readonly IslandWindow _island;

    private readonly Border _navPosition;
    private readonly Border _navInteraction;
    private readonly Border _navSystem;
    private readonly Border _navAbout;
    private readonly Grid _pagePosition = new();
    private readonly Grid _pageInteraction = new();
    private readonly Grid _pageSystem = new();
    private readonly Grid _pageAbout = new();

    public SettingsWindow(SettingsService settings, IslandWindow island)
    {
        _settings = settings;
        _island = island;

        Title = "Dynamic Edge Settings";
        Width = 720;
        Height = 560;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanMinimize;
        Background = Brush(Tokens.SettingsBg);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ---- sidebar ----
        var sidebar = new Border { Background = Brush(Tokens.SettingsSidebar) };
        var navStack = new StackPanel { Margin = new Thickness(12, 20, 12, 12) };

        _navPosition = NavItem("Position && Docking");
        _navInteraction = NavItem("Interaction && Physics");
        _navSystem = NavItem("System && Startup");
        _navAbout = NavItem("About && Shortcuts");
        navStack.Children.Add(_navPosition);
        navStack.Children.Add(_navInteraction);
        navStack.Children.Add(_navSystem);
        navStack.Children.Add(_navAbout);
        sidebar.Child = navStack;

        _navPosition.MouseLeftButtonUp += (_, _) => ShowPage(Page.Position);
        _navInteraction.MouseLeftButtonUp += (_, _) => ShowPage(Page.Interaction);
        _navSystem.MouseLeftButtonUp += (_, _) => ShowPage(Page.System);
        _navAbout.MouseLeftButtonUp += (_, _) => ShowPage(Page.About);

        Grid.SetColumn(sidebar, 0);
        root.Children.Add(sidebar);

        // ---- content ----
        var contentHost = new Grid { Margin = new Thickness(28, 24, 28, 24) };
        BuildPositionPage();
        BuildInteractionPage();
        BuildSystemPage();
        BuildAboutPage();
        contentHost.Children.Add(_pagePosition);
        contentHost.Children.Add(_pageInteraction);
        contentHost.Children.Add(_pageSystem);
        contentHost.Children.Add(_pageAbout);
        Grid.SetColumn(contentHost, 1);
        root.Children.Add(contentHost);

        Content = root;

        ShowPage(Page.Position);
    }

    private enum Page { Position, Interaction, System, About }

    private void ShowPage(Page page)
    {
        _pagePosition.Visibility = page == Page.Position ? Visibility.Visible : Visibility.Collapsed;
        _pageInteraction.Visibility = page == Page.Interaction ? Visibility.Visible : Visibility.Collapsed;
        _pageSystem.Visibility = page == Page.System ? Visibility.Visible : Visibility.Collapsed;
        _pageAbout.Visibility = page == Page.About ? Visibility.Visible : Visibility.Collapsed;

        SetNavSelected(_navPosition, page == Page.Position);
        SetNavSelected(_navInteraction, page == Page.Interaction);
        SetNavSelected(_navSystem, page == Page.System);
        SetNavSelected(_navAbout, page == Page.About);
    }

    // ------------------------------------------------------------------ sidebar chrome

    private static Border NavItem(string text) => new()
    {
        Background = Brushes.Transparent,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 9, 12, 9),
        Margin = new Thickness(0, 0, 0, 2),
        Cursor = Cursors.Hand,
        Child = new TextBlock
        {
            Text = text, FontSize = 13, FontWeight = FontWeights.Medium,
            Foreground = Brush(Tokens.TextSecondary)
        }
    };

    private static void SetNavSelected(Border item, bool selected)
    {
        item.Background = selected ? Brush(Tokens.AccentPurple) : Brushes.Transparent;
        ((TextBlock)item.Child).Foreground = Brush(selected ? Tokens.TextOnAccent : Tokens.TextSecondary);
        ((TextBlock)item.Child).FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium;
    }

    // ------------------------------------------------------------------ shared card chrome

    private static TextBlock PageTitle(string text) => new()
    {
        Text = text, FontSize = 20, FontWeight = FontWeights.Bold,
        Foreground = Brush(Tokens.TextPrimary), Margin = new Thickness(0, 0, 0, 20)
    };

    private static Border Card(string title, string description, FrameworkElement control)
    {
        var layout = new Grid { Margin = new Thickness(18, 14, 18, 14) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        textStack.Children.Add(new TextBlock
        {
            Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brush(Tokens.TextPrimary)
        });
        textStack.Children.Add(new TextBlock
        {
            Text = description, FontSize = 11, Foreground = Brush(Tokens.TextSecondary),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
        });
        Grid.SetColumn(textStack, 0);
        layout.Children.Add(textStack);

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        layout.Children.Add(control);

        return new Border
        {
            Background = Brush(Tokens.SettingsCard),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 12),
            Child = layout
        };
    }

    /// <summary>A pill toggle switch - the same visual language as everything else in
    /// this app (circular thumb, filled track) rather than WPF's default CheckBox chrome.</summary>
    private static FrameworkElement Toggle(Func<bool> getter, Action<bool> setter, string onLabel, string offLabel)
    {
        var track = new Border { Width = 44, Height = 24, CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand };
        var thumb = new Ellipse { Width = 18, Height = 18, Fill = Brushes.White };
        var thumbHost = new Canvas { Width = 44, Height = 24 };
        Canvas.SetTop(thumb, 3);
        thumbHost.Children.Add(thumb);
        track.Child = thumbHost;

        var label = new TextBlock { FontSize = 11, Foreground = Brush(Tokens.TextSecondary), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };

        void Render()
        {
            bool on = getter();
            track.Background = Brush(on ? Tokens.AccentPurple : Tokens.Track);
            Canvas.SetLeft(thumb, on ? 44 - 18 - 3 : 3);
            label.Text = on ? onLabel : offLabel;
        }

        track.MouseLeftButtonUp += (_, _) => { setter(!getter()); Render(); };
        Render();

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(label);
        row.Children.Add(track);
        return row;
    }

    /// <summary>A draggable numeric slider on a Canvas, the same recipe as the media
    /// scrub bar and timer progress fill - reused here instead of WPF's native Slider so
    /// it matches the app's own visual language rather than the OS default control chrome.</summary>
    private static FrameworkElement NumericSlider(double min, double max, Func<double> getter, Action<double> setter, Func<double, string> format)
    {
        const double width = 160, height = 16;
        var canvas = new Canvas { Width = width, Height = height, Background = Brushes.Transparent };
        var track = new Rectangle { Width = width, Height = 4, Fill = Brush(Tokens.Track), RadiusX = 2, RadiusY = 2 };
        var fill = new Rectangle { Height = 4, Fill = Brush(Tokens.AccentMint), RadiusX = 2, RadiusY = 2 };
        var thumb = new Ellipse { Width = 12, Height = 12, Fill = Brush(Tokens.AccentMint) };
        Canvas.SetTop(track, 6);
        Canvas.SetTop(fill, 6);
        Canvas.SetTop(thumb, 2);
        canvas.Children.Add(track);
        canvas.Children.Add(fill);
        canvas.Children.Add(thumb);

        var readout = new TextBlock
        {
            FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = Brush(Tokens.AccentMint),
            Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };

        void Render()
        {
            double ratio = Math.Clamp((getter() - min) / (max - min), 0, 1);
            fill.Width = width * ratio;
            Canvas.SetLeft(thumb, Math.Clamp(width * ratio - thumb.Width / 2, 0, width - thumb.Width));
            readout.Text = format(getter());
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

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(canvas);
        row.Children.Add(new Border { Width = 10 });
        row.Children.Add(readout);
        return row;
    }

    /// <summary>Segmented pill row for a small set of discrete named choices - the same
    /// pattern as the Timer/Stopwatch segmented control, used here for the animation
    /// preset picker instead of a ComboBox.</summary>
    private static FrameworkElement SegmentedChoice(IReadOnlyList<(string Key, string Label)> options, Func<string> getter, Action<string> setter)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var pills = new List<(Border Pill, TextBlock Text, string Key)>();

        void Render()
        {
            string current = getter();
            foreach (var (pill, text, key) in pills)
            {
                bool selected = key == current;
                pill.Background = Brush(selected ? Tokens.AccentMint : Tokens.Track);
                text.Foreground = Brush(selected ? Tokens.TextOnAccent : Tokens.TextSecondary);
            }
        }

        foreach (var (key, label) in options)
        {
            var text = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Medium };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, Child = text
            };
            pill.MouseLeftButtonUp += (_, _) => { setter(key); Render(); };
            pills.Add((pill, text, key));
            row.Children.Add(pill);
        }

        Render();
        return row;
    }

    // ------------------------------------------------------------------ pages

    private void BuildPositionPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("Position & Docking"));

        stack.Children.Add(Card(
            "Screen Edge Dock Location",
            "Top Edge is the only supported location in this build - see About for the side-dock limitation.",
            new TextBlock { Text = "Top Edge", FontSize = 12, Foreground = Brush(Tokens.TextSecondary) }));

        stack.Children.Add(Card(
            "Thin Line Idle Strip Thickness",
            "Hairline thickness while idle, in pixels.",
            NumericSlider(2, 10, () => _settings.HairlineThicknessPx, v => _settings.HairlineThicknessPx = (float)v, v => $"{v:0}px")));

        stack.Children.Add(Card(
            "Quick Hide / Show Hotkey",
            "Forces the island fully hidden regardless of what it's doing - the escape hatch if it's ever in the way.",
            new TextBlock { Text = _island.BoundHotkeyLabel ?? "Unavailable - every candidate was already bound", FontSize = 12, Foreground = Brush(Tokens.TextSecondary) }));

        _pagePosition.Children.Add(stack);
    }

    private void BuildInteractionPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("Interaction & Physics"));

        stack.Children.Add(Card(
            "Animation Dynamics & Speed",
            "How fast and snappy the island expands and collapses on hover.",
            SegmentedChoice(
                new (string, string)[] { ("gentle", "Gentle"), ("standard", "Standard"), ("snappy", "Snappy"), ("instant", "Instant") },
                () => _settings.AnimationPresetName,
                v => _settings.AnimationPresetName = v)));

        stack.Children.Add(Card(
            "Hover Sensitivity / Dwell Delay",
            "How long the cursor must rest on the hairline before it reacts.",
            NumericSlider(40, 500, () => _settings.DwellMs, v => _settings.DwellMs = (int)v, v => $"{v:0}ms")));

        stack.Children.Add(Card(
            "Retract Grace Period",
            "How long a departing cursor is forgiven before the island collapses.",
            NumericSlider(80, 1200, () => _settings.RetractGraceMs, v => _settings.RetractGraceMs = (int)v, v => $"{v:0}ms")));

        stack.Children.Add(Card(
            "Auto-Collapse to Thin Line Strip",
            "When off, the island stays open once expanded instead of shrinking back down on its own.",
            Toggle(() => _settings.AutoCollapseEnabled, v => _settings.AutoCollapseEnabled = v, "Enabled", "Disabled")));

        stack.Children.Add(Card(
            "Reduce Motion",
            "Skips spring animations entirely and snaps instantly between states, overriding the preset above.",
            Toggle(() => _settings.ReduceMotionEnabled, v => _settings.ReduceMotionEnabled = v, "Reduced", "Normal")));

        _pageInteraction.Children.Add(stack);
    }

    private void BuildSystemPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("System & Startup"));

        stack.Children.Add(Card(
            "Run at Login",
            "Launch Dynamic Edge automatically when you sign in to Windows.",
            Toggle(() => StartupManager.IsEnabled, v => StartupManager.SetEnabled(v), "Enabled", "Disabled")));

        stack.Children.Add(Card(
            "Suppress in Fullscreen",
            "Fully hides the island while a fullscreen game or presentation is active - not just visually, but as a window, since even an invisible-but-present topmost window can cost a fullscreen game a frame of latency.",
            Toggle(() => _settings.SuppressInFullscreen, v => _settings.SuppressInFullscreen = v, "Enabled", "Disabled")));

        _pageSystem.Children.Add(stack);
    }

    private void BuildAboutPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(PageTitle("About & Shortcuts"));

        stack.Children.Add(Card("Dynamic Edge", "A clean-room reimplementation for Windows 10 19045.",
            new TextBlock { Text = "v0.5 (Phase 5)", FontSize = 12, Foreground = Brush(Tokens.TextSecondary) }));

        stack.Children.Add(Card("Escape Hotkey", "Forces the island hidden from anywhere.",
            new TextBlock { Text = _island.BoundHotkeyLabel ?? "None bound", FontSize = 12, Foreground = Brush(Tokens.TextSecondary) }));

        var limitations = new TextBlock
        {
            FontSize = 11, Foreground = Brush(Tokens.TextSecondary), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 8, 2, 0),
            Text = "Known limitations in this build:\n" +
                   "- Left/Right edge docking is not implemented; the island only docks top-center.\n" +
                   "- Top gap offset is not implemented; the island is always flush to the screen edge.\n" +
                   "- Quiet Feed Mode and Silent/Dormant Mode have no automatic-popup system to suppress: this build only ever opens on hover or the escape hotkey, never on its own.\n" +
                   "- No second cosmetic theme exists; Reduce Motion (System & Startup) is the accessibility knob this build offers instead of a light/dark switch.\n" +
                   "- Timer completion attempts a real Action Center toast (AUMID + Start Menu shortcut registration, no MSIX packaging needed) and falls back to a system sound if that fails. Toast delivery could not be independently confirmed on the dev test machine - see Notifications/ToastService.cs for what was and wasn't verified. Clicking the toast has no special action either way - full click-to-activate needs a separate COM activator this build doesn't register."
        };
        stack.Children.Add(new Border
        {
            Background = Brush(Tokens.SettingsCard), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 18, 14), Child = limitations
        });

        _pageAbout.Children.Add(stack);
    }
}
