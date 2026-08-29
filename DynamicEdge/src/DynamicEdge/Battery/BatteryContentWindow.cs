using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DynamicEdge.Interop;
using DynamicEdge.Island;
using DynamicEdge.Theme;
using static DynamicEdge.Theme.ContentWindowSupport;

namespace DynamicEdge.Battery;

/// <summary>
/// Battery/charging telemetry - not in any reference screenshot; built from the
/// reference app's own feature description ("Battery and charging telemetry with clean
/// neon-green status indicators"). No laptop is guaranteed present on every machine
/// this runs on, so GetSystemPowerStatus's "no battery" case is a real, expected path,
/// not an error - see BatteryFlag handling below.
///
/// The battery glyph is drawn from primitives (Border + Rectangle fill) rather than a
/// Segoe MDL2 Assets battery-level glyph: Segoe MDL2 has ten separate Battery0..Battery9
/// codepoints for different charge levels, and getting the exact mapping right without
/// being able to render-test each one risks silently showing the wrong level (or a
/// missing-glyph box) instead. A hand-drawn fill bar is unambiguous at any percentage.
/// </summary>
internal sealed class BatteryContentWindow : Window
{
    private readonly IslandWindow _island;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(5) };

    private readonly Grid _root = new();
    private readonly Rectangle _fill = new() { RadiusX = 2, RadiusY = 2 };
    private readonly TextBlock _percentText = new()
    {
        FontSize = 28, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Consolas"),
        Foreground = Brush(Tokens.TextPrimary)
    };
    private readonly TextBlock _statusText = new() { FontSize = 12, Foreground = Brush(Tokens.TextSecondary) };

    private readonly Button _chevronLeft = ChevronButton("◂");
    private readonly Button _chevronRight = ChevronButton("▸");

    private const double BodyWidth = 64, BodyHeight = 30, BodyPadding = 3;

    public BatteryContentWindow(IslandWindow island)
    {
        _island = island;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        Focusable = false;
        Visibility = Visibility.Hidden;
        Width = Tokens.BatteryWidth;
        Height = Tokens.BatteryHeight;

        BuildLayout();
        Content = _root;

        SourceInitialized += (_, _) => ConfigureNoActivate(this);
        _island.SettledChanged += OnIslandSettled;
        _poll.Tick += (_, _) => Refresh();

        _chevronLeft.Click += (_, _) => _island.PreviousWidget();
        _chevronRight.Click += (_, _) => _island.NextWidget();
        MouseEnter += (_, _) => _island.NotifyExternalMouseEnter();
        MouseLeave += (_, _) => _island.NotifyExternalMouseLeave();
        MouseWheel += (_, e) => { if (e.Delta < 0) _island.NextWidget(); else _island.PreviousWidget(); };

        Refresh();
    }

    private void BuildLayout()
    {
        var card = new Border
        {
            Background = Brush(Tokens.Surface),
            CornerRadius = new CornerRadius(0, 0, Tokens.CornerRadiusExpanded, Tokens.CornerRadiusExpanded),
            ClipToBounds = true
        };

        var content = new Grid { Margin = new Thickness(24, 0, 24, 0) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Battery glyph: outer body outline + terminal nub + inner fill.
        var glyphHost = new Grid { Width = BodyWidth + 6, Height = BodyHeight, VerticalAlignment = VerticalAlignment.Center };
        var body = new Border
        {
            Width = BodyWidth, Height = BodyHeight, CornerRadius = new CornerRadius(4),
            BorderBrush = Brush(Tokens.TextSecondary), BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var nub = new Border
        {
            Width = 5, Height = 12, Background = Brush(Tokens.TextSecondary), CornerRadius = new CornerRadius(0, 2, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, -1, 0)
        };
        _fill.Height = BodyHeight - BodyPadding * 2;
        _fill.HorizontalAlignment = HorizontalAlignment.Left;
        _fill.VerticalAlignment = VerticalAlignment.Center;
        _fill.Margin = new Thickness(BodyPadding, 0, 0, 0);
        glyphHost.Children.Add(_fill);
        glyphHost.Children.Add(body);
        glyphHost.Children.Add(nub);
        Grid.SetColumn(glyphHost, 0);
        content.Children.Add(glyphHost);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
        textStack.Children.Add(_percentText);
        textStack.Children.Add(_statusText);
        Grid.SetColumn(textStack, 1);
        content.Children.Add(textStack);

        var overlay = new Grid();
        overlay.Children.Add(content);
        _chevronLeft.HorizontalAlignment = HorizontalAlignment.Left;
        _chevronLeft.VerticalAlignment = VerticalAlignment.Center;
        _chevronLeft.Margin = new Thickness(2, 0, 0, 0);
        _chevronRight.HorizontalAlignment = HorizontalAlignment.Right;
        _chevronRight.VerticalAlignment = VerticalAlignment.Center;
        _chevronRight.Margin = new Thickness(0, 0, 2, 0);
        overlay.Children.Add(_chevronLeft);
        overlay.Children.Add(_chevronRight);

        card.Child = overlay;
        _root.Children.Add(card);
    }

    private void OnIslandSettled(IslandState state, IslandWidget widget)
    {
        bool shouldShow = widget == IslandWidget.Battery && state is IslandState.Expanded or IslandState.Pinned;

        if (!shouldShow)
        {
            Visibility = Visibility.Hidden;
            _poll.Stop();
            return;
        }

        var (x, y, w, h) = _island.GetScreenRectFor(state, widget);
        Left = x;
        Top = y;
        Width = w / _island.DpiScale;
        Height = h / _island.DpiScale;

        Visibility = Visibility.Visible;
        _poll.Start();
        Refresh();
    }

    private void Refresh()
    {
        if (!Win32.GetSystemPowerStatus(out var status))
        {
            _percentText.Text = "--";
            _statusText.Text = "Unavailable";
            _fill.Width = 0;
            return;
        }

        // BatteryFlag == 128 (0x80): "no system battery" - a desktop PC, not an error.
        if (status.BatteryFlag == 128 || status.BatteryLifePercent == 255)
        {
            _percentText.Text = "--";
            _statusText.Text = "No battery";
            _fill.Width = 0;
            return;
        }

        bool charging = (status.BatteryFlag & 0x08) != 0;
        bool online = status.ACLineStatus == 1;
        int percent = Math.Clamp((int)status.BatteryLifePercent, 0, 100);

        _percentText.Text = $"{percent}%";
        _fill.Width = (BodyWidth - BodyPadding * 2) * (percent / 100.0);

        var color = percent <= 15 && !charging ? Tokens.AccentDanger : Tokens.AccentMint;
        _fill.Fill = Brush(color);
        _percentText.Foreground = Brush(color);

        _statusText.Text = charging ? "Charging" : online ? "Plugged in" : "On battery";
    }
}
