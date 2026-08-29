using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DynamicEdge.Interop;
using DynamicEdge.Island;
using DynamicEdge.Theme;
using static DynamicEdge.Theme.ContentWindowSupport;

namespace DynamicEdge.QuickLaunch;

/// <summary>
/// Three quick-launch slots - not in any reference screenshot; built from the reference
/// app's own feature description ("3 customizable quick launcher slots for instant
/// access to apps, terminals, or folders"). Each slot: click to launch if configured,
/// click to configure (file picker) if empty, right-click to clear.
/// </summary>
internal sealed class QuickLaunchContentWindow : Window
{
    private readonly IslandWindow _island;
    private readonly QuickLaunchService _launch;

    private readonly Grid _root = new();
    private readonly Border[] _slotBorders = new Border[QuickLaunchService.SlotCount];
    private readonly Image[] _slotIcons = new Image[QuickLaunchService.SlotCount];
    private readonly TextBlock[] _slotLabels = new TextBlock[QuickLaunchService.SlotCount];

    private readonly Button _chevronLeft = ChevronButton("◂");
    private readonly Button _chevronRight = ChevronButton("▸");

    public QuickLaunchContentWindow(IslandWindow island, QuickLaunchService launch)
    {
        _island = island;
        _launch = launch;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        Focusable = false;
        Visibility = Visibility.Hidden;
        Width = Tokens.QuickLaunchWidth;
        Height = Tokens.QuickLaunchHeight;

        BuildLayout();
        Content = _root;

        SourceInitialized += (_, _) => ConfigureNoActivate(this);
        _island.SettledChanged += OnIslandSettled;
        _launch.Changed += RenderSlots;

        _chevronLeft.Click += (_, _) => _island.PreviousWidget();
        _chevronRight.Click += (_, _) => _island.NextWidget();
        MouseEnter += (_, _) => _island.NotifyExternalMouseEnter();
        MouseLeave += (_, _) => _island.NotifyExternalMouseLeave();
        MouseWheel += (_, e) => { if (e.Delta < 0) _island.NextWidget(); else _island.PreviousWidget(); };

        RenderSlots();
    }

    private void BuildLayout()
    {
        var card = new Border
        {
            Background = Brush(Tokens.Surface),
            CornerRadius = new CornerRadius(0, 0, Tokens.CornerRadiusExpanded, Tokens.CornerRadiusExpanded),
            ClipToBounds = true
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        for (int i = 0; i < QuickLaunchService.SlotCount; i++)
        {
            int index = i;

            var icon = new Image { Width = 32, Height = 32 };
            var label = new TextBlock
            {
                Text = "+", FontSize = 20, Foreground = Brush(Tokens.TextSecondary),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };

            var stack = new Grid();
            stack.Children.Add(icon);
            stack.Children.Add(label);

            var slot = new Border
            {
                Width = 76, Height = 76, CornerRadius = new CornerRadius(12), Background = Brush(Tokens.SurfaceRaised),
                Margin = new Thickness(8, 0, 8, 0), Child = stack, Cursor = System.Windows.Input.Cursors.Hand
            };

            slot.MouseLeftButtonUp += (_, _) => OnSlotClick(index);
            slot.MouseRightButtonUp += (_, _) => _launch.SetSlot(index, null);

            _slotBorders[i] = slot;
            _slotIcons[i] = icon;
            _slotLabels[i] = label;
            content.Children.Add(slot);
        }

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

    private void OnSlotClick(int index)
    {
        string? path = _launch.GetSlot(index);

        if (string.IsNullOrEmpty(path))
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose an app, shortcut, or file to launch",
                Filter = "Programs and shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*"
            };
            if (dialog.ShowDialog(this) == true)
                _launch.SetSlot(index, dialog.FileName);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // Target moved/deleted since it was configured - clear the dead slot rather
            // than leave a button that silently does nothing on every future click.
            _launch.SetSlot(index, null);
        }
    }

    private void RenderSlots()
    {
        for (int i = 0; i < QuickLaunchService.SlotCount; i++)
        {
            string? path = _launch.GetSlot(i);
            var icon = _slotIcons[i];
            var label = _slotLabels[i];

            if (string.IsNullOrEmpty(path))
            {
                icon.Source = null;
                label.Text = "+";
                label.Visibility = Visibility.Visible;
                continue;
            }

            label.Visibility = Visibility.Collapsed;
            icon.Source = TryExtractIcon(path);
        }
    }

    private static BitmapSource? TryExtractIcon(string path)
    {
        try
        {
            var large = new IntPtr[1];
            int extracted = Win32.ExtractIconExW(path, 0, large, null, 1);
            if (extracted <= 0 || large[0] == IntPtr.Zero) return null;

            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                Win32.DestroyIcon(large[0]);
            }
        }
        catch
        {
            return null;
        }
    }

    private void OnIslandSettled(IslandState state, IslandWidget widget)
    {
        bool shouldShow = widget == IslandWidget.QuickLaunch && state is IslandState.Expanded or IslandState.Pinned;

        if (!shouldShow)
        {
            Visibility = Visibility.Hidden;
            return;
        }

        var (x, y, w, h) = _island.GetScreenRectFor(state, widget);
        Left = x;
        Top = y;
        Width = w / _island.DpiScale;
        Height = h / _island.DpiScale;

        Visibility = Visibility.Visible;
        RenderSlots();
    }
}
