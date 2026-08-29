using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DynamicEdge.Island;
using DynamicEdge.Media;
using DynamicEdge.Theme;
using Windows.Devices.Radios;
using static DynamicEdge.Theme.ContentWindowSupport;

namespace DynamicEdge.QuickControls;

/// <summary>
/// The PC-relevant subset of iOS Control Center: Wi-Fi/Bluetooth/Airplane Mode toggles,
/// a Power Plan switch (the real equivalent of Low Power Mode - three actual profiles
/// rather than one on/off switch), brightness and volume sliders, and one-click
/// Magnifier / Game Bar recording shortcuts. Not in any reference screenshot - built
/// from a direct request rather than the original app's design, so the layout is
/// whatever fits this app's own established card language rather than a reproduction.
/// </summary>
internal sealed class QuickControlsContentWindow : Window
{
    private readonly IslandWindow _island;
    private readonly RadioControl _radio = new();
    private readonly SystemVolumeControl _volume = new();
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(4) };

    private bool _wifiOn;
    private bool _bluetoothOn;
    private Action _refreshWifiPill = () => { };
    private Action _refreshBluetoothPill = () => { };
    private Action _refreshAirplanePill = () => { };
    private Action _refreshBrightnessSlider = () => { };
    private Action _refreshVolumeSlider = () => { };

    private readonly Grid _root = new();
    private readonly Button _chevronLeft = ChevronButton("◂");
    private readonly Button _chevronRight = ChevronButton("▸");

    public QuickControlsContentWindow(IslandWindow island)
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
        Width = Tokens.QuickControlsWidth;
        Height = Tokens.QuickControlsHeight;

        BuildLayout();
        Content = _root;

        SourceInitialized += (_, _) => ConfigureNoActivate(this);
        _island.SettledChanged += OnIslandSettled;
        _poll.Tick += async (_, _) =>
        {
            await RefreshRadiosAsync();
            // Volume/brightness can change from OUTSIDE this widget while it sits open
            // (the Media widget's own mute button, a laptop's hardware brightness keys,
            // Windows' own volume flyout) - keep the sliders honest rather than only
            // updating them in response to dragging this specific control.
            _refreshBrightnessSlider();
            _refreshVolumeSlider();
        };

        _chevronLeft.Click += (_, _) => _island.PreviousWidget();
        _chevronRight.Click += (_, _) => _island.NextWidget();
        MouseEnter += (_, _) => _island.NotifyExternalMouseEnter();
        MouseLeave += (_, _) => _island.NotifyExternalMouseLeave();
        MouseWheel += (_, e) => { if (e.Delta < 0) _island.NextWidget(); else _island.PreviousWidget(); };
    }

    private void BuildLayout()
    {
        var card = new Border
        {
            Background = Brush(Tokens.Surface),
            CornerRadius = new CornerRadius(0, 0, Tokens.CornerRadiusExpanded, Tokens.CornerRadiusExpanded),
            ClipToBounds = true
        };

        var content = new StackPanel { Margin = new Thickness(24, 16, 24, 16) };

        content.Children.Add(new TextBlock
        {
            Text = "Quick Controls", FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = Brush(Tokens.TextPrimary), Margin = new Thickness(0, 0, 0, 12)
        });

        // Row 1: radio toggles
        var radioRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        var (wifiPill, wifiRefresh) = PillToggle("Wi-Fi", () => _wifiOn,
            async on => { await _radio.SetOnAsync(RadioKind.WiFi, on); _wifiOn = on; }, Tokens.AccentBlue);
        var (btPill, btRefresh) = PillToggle("Bluetooth", () => _bluetoothOn,
            async on => { await _radio.SetOnAsync(RadioKind.Bluetooth, on); _bluetoothOn = on; }, Tokens.AccentBlue);
        var (airplanePill, airplaneRefresh) = PillToggle("Airplane Mode", () => _radio.IsAirplaneModeActive,
            async _ => { await _radio.ToggleAirplaneModeAsync(); await RefreshRadiosAsync(); }, Tokens.AccentPurple);
        _refreshWifiPill = wifiRefresh;
        _refreshBluetoothPill = btRefresh;
        _refreshAirplanePill = airplaneRefresh;
        radioRow.Children.Add(wifiPill);
        radioRow.Children.Add(btPill);
        radioRow.Children.Add(airplanePill);
        content.Children.Add(radioRow);

        // Row 2: power plan
        var powerLabel = new TextBlock { Text = "Power Plan", FontSize = 11, Foreground = Brush(Tokens.TextSecondary), Margin = new Thickness(0, 0, 0, 4) };
        content.Children.Add(powerLabel);
        var powerRow = SegmentedChoice<PowerPlan?>(
            new (PowerPlan?, string)[] { (PowerPlan.PowerSaver, "Power Saver"), (PowerPlan.Balanced, "Balanced"), (PowerPlan.HighPerformance, "High Performance") },
            PowerPlanControl.GetCurrentPlan, plan => PowerPlanControl.SetPlan(plan!.Value), Tokens.AccentMint);
        powerRow.Margin = new Thickness(0, 0, 0, 14);
        content.Children.Add(powerRow);

        // Row 3: sliders
        var sliderGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        sliderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sliderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var brightnessStack = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        brightnessStack.Children.Add(new TextBlock { Text = "Brightness", FontSize = 11, Foreground = Brush(Tokens.TextSecondary), Margin = new Thickness(0, 0, 0, 4) });
        if (BrightnessControl.IsAvailable)
        {
            var (element, refresh) = NumericSliderWithRefresh(220, 0, 100,
                () => BrightnessControl.GetBrightnessPercent() ?? 0,
                v => BrightnessControl.SetBrightnessPercent((int)v),
                Tokens.AccentMint, v => $"{v:0}%");
            brightnessStack.Children.Add(element);
            _refreshBrightnessSlider = refresh;
        }
        else
        {
            brightnessStack.Children.Add(new TextBlock { Text = "No controllable panel found", FontSize = 10, Foreground = Brush(Tokens.TextSecondary) });
        }
        Grid.SetColumn(brightnessStack, 0);
        sliderGrid.Children.Add(brightnessStack);

        var volumeStack = new StackPanel();
        volumeStack.Children.Add(new TextBlock { Text = "Volume", FontSize = 11, Foreground = Brush(Tokens.TextSecondary), Margin = new Thickness(0, 0, 0, 4) });
        if (_volume.IsAvailable)
        {
            var (element, refresh) = NumericSliderWithRefresh(220, 0, 100,
                () => _volume.GetVolumeScalar() * 100,
                v => _volume.SetVolumeScalar((float)(v / 100.0)),
                Tokens.AccentPurple, v => $"{v:0}%");
            volumeStack.Children.Add(element);
            _refreshVolumeSlider = refresh;
        }
        else
        {
            volumeStack.Children.Add(new TextBlock { Text = "No audio endpoint found", FontSize = 10, Foreground = Brush(Tokens.TextSecondary) });
        }
        Grid.SetColumn(volumeStack, 1);
        sliderGrid.Children.Add(volumeStack);

        content.Children.Add(sliderGrid);

        // Row 4: shortcuts
        var shortcutRow = new StackPanel { Orientation = Orientation.Horizontal };
        var magnifierBtn = ShortcutPill("Magnifier", () => SystemShortcuts.IsMagnifierRunning());
        magnifierBtn.Pill.MouseLeftButtonUp += (_, _) => { SystemShortcuts.ToggleMagnifier(); magnifierBtn.Refresh(); };
        var recordBtn = ShortcutPill("Screen Recording", () => false); // Game Bar exposes no queryable "is recording" state
        recordBtn.Pill.MouseLeftButtonUp += (_, _) => SystemShortcuts.ToggleGameBarRecording();
        shortcutRow.Children.Add(magnifierBtn.Pill);
        shortcutRow.Children.Add(recordBtn.Pill);
        content.Children.Add(shortcutRow);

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

    /// <summary>A pill that reflects a live boolean via a Refresh callback, for actions
    /// (Magnifier) where the caller wants a click AND an external state check, distinct
    /// from PillToggle's built-in click-flips-state assumption which doesn't fit
    /// "toggle by launching/killing a process" as cleanly.</summary>
    private static (Border Pill, Action Refresh) ShortcutPill(string label, Func<bool> isActive)
    {
        var text = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Medium };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0), Cursor = System.Windows.Input.Cursors.Hand, Child = text
        };
        void Render()
        {
            bool on = isActive();
            pill.Background = Brush(on ? Tokens.AccentMint : Tokens.SurfaceRaised);
            text.Foreground = Brush(on ? Tokens.TextOnAccent : Tokens.TextSecondary);
        }
        Render();
        return (pill, Render);
    }

    private async Task RefreshRadiosAsync()
    {
        _wifiOn = await _radio.IsOnAsync(RadioKind.WiFi) ?? false;
        _bluetoothOn = await _radio.IsOnAsync(RadioKind.Bluetooth) ?? false;
        _refreshWifiPill();
        _refreshBluetoothPill();
        _refreshAirplanePill();
    }

    private void OnIslandSettled(IslandState state, IslandWidget widget)
    {
        bool shouldShow = widget == IslandWidget.QuickControls && state is IslandState.Expanded or IslandState.Pinned;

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
        _ = RefreshRadiosAsync();
    }
}
