using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DynamicEdge.Island;
using DynamicEdge.Theme;
using static DynamicEdge.Theme.ContentWindowSupport;

namespace DynamicEdge.Clipboard;

/// <summary>
/// Clipboard shelf content, laid over the island's settled Clipboard-shaped card. No
/// reference screenshot exists for the CARD LAYOUT itself (see Tokens.ClipboardWidth/
/// Height) - it matches the app's established visual language (same surface/accent
/// tokens, same card chrome, same chevron paging) rather than reproducing a specific
/// design. The FEATURE SET (filter chips, search, drag-out, confirm-clear) is real,
/// though, taken from the reference app's own description rather than a screenshot.
/// </summary>
internal sealed class ClipboardContentWindow : Window
{
    private readonly IslandWindow _island;
    private readonly ClipboardHistoryService _history;

    private ClipboardFilter _activeFilter = ClipboardFilter.All;
    private string _searchQuery = "";

    private readonly Grid _root = new();
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _emptyLabel = new()
    {
        Text = "Copy something to see it here", FontSize = 12,
        Foreground = Brush(Tokens.TextSecondary), HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 24, 0, 0)
    };
    private readonly TextBlock _footerCount = new() { FontSize = 11, Foreground = Brush(Tokens.TextSecondary) };
    private readonly Button _clearAll = new()
    {
        Content = new TextBlock { Text = "Clear all", FontSize = 11, Foreground = Brush(Tokens.TextSecondary) },
        Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false,
        Cursor = Cursors.Hand
    };

    private readonly TextBox _search = new()
    {
        FontSize = 11, Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
        Foreground = Brush(Tokens.TextPrimary), CaretBrush = Brush(Tokens.TextPrimary),
        Width = 120, VerticalContentAlignment = VerticalAlignment.Center
    };

    private readonly StackPanel _filterRow = new() { Orientation = Orientation.Horizontal };
    private readonly List<(Border Pill, TextBlock Text, ClipboardFilter Filter)> _filterPills = new();

    /// <summary>Confirmation flyout for Clear All - a Popup rather than an inline
    /// two-click toggle, so pinned items surviving a clear (see
    /// ClipboardHistoryService.ClearAll) is stated explicitly at the moment of the
    /// destructive action rather than left implicit.</summary>
    private readonly Popup _clearConfirmPopup;

    private readonly Button _chevronLeft = ChevronButton("◂");
    private readonly Button _chevronRight = ChevronButton("▸");

    // Drag-out state: DoDragDrop is only started once the pointer has actually moved
    // past the system drag threshold with the button held, not on the initial press -
    // otherwise every plain click-to-restore would also fire a (zero-distance) drag.
    private Point _dragStartPoint;
    private bool _dragArmed;
    private bool _dragStarted;

    public ClipboardContentWindow(IslandWindow island, ClipboardHistoryService history)
    {
        _island = island;
        _history = history;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        Focusable = false;
        Visibility = Visibility.Hidden;
        Width = Tokens.ClipboardWidth;
        Height = Tokens.ClipboardHeight;

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        _clearConfirmPopup = BuildClearConfirmPopup();

        BuildLayout();
        Content = _root;

        SourceInitialized += (_, _) => ConfigureNoActivate(this);
        _island.SettledChanged += OnIslandSettled;
        _history.Changed += RenderList;

        _clearAll.Click += (_, _) => _clearConfirmPopup.IsOpen = true;
        _search.TextChanged += (_, _) => { _searchQuery = _search.Text; RenderList(); };
        _chevronLeft.Click += (_, _) => _island.PreviousWidget();
        _chevronRight.Click += (_, _) => _island.NextWidget();

        // See MediaContentWindow's remarks - the island's own retract-on-leave never
        // fires once a content window is on top of it, so each content window forwards
        // its own real enter/leave here.
        MouseEnter += (_, _) => _island.NotifyExternalMouseEnter();
        MouseLeave += (_, _) => _island.NotifyExternalMouseLeave();

        // ScrollViewer marks MouseWheel Handled while it still has room to scroll, so
        // this bubbled window-level handler only ever fires once the list is scrolled
        // to an end (or the pointer is over the header/footer, outside the list) -
        // exactly the point at which "page to the next widget" is the right behavior
        // rather than fighting the list's own scroll.
        MouseWheel += (_, e) => { if (e.Delta < 0) _island.NextWidget(); else _island.PreviousWidget(); };

        RenderList();
    }

    private Popup BuildClearConfirmPopup()
    {
        var message = new TextBlock
        {
            Text = "Clear all unpinned items? Pinned items are kept.", FontSize = 11,
            Foreground = Brush(Tokens.TextPrimary), TextWrapping = TextWrapping.Wrap, Width = 180,
            Margin = new Thickness(0, 0, 0, 8)
        };

        var cancelBtn = new Button
        {
            Content = new TextBlock { Text = "Cancel", FontSize = 11, Foreground = Brush(Tokens.TextSecondary) },
            Background = Brush(Tokens.SurfaceRaised), BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Focusable = false, Cursor = Cursors.Hand
        };
        var confirmBtn = new Button
        {
            Content = new TextBlock { Text = "Clear", FontSize = 11, Foreground = Brush(Tokens.TextOnAccent) },
            Background = Brush(Tokens.AccentDanger), BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 4, 10, 4), Focusable = false, Cursor = Cursors.Hand
        };

        var popup = new Popup { PlacementTarget = _clearAll, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true };
        cancelBtn.Click += (_, _) => popup.IsOpen = false;
        confirmBtn.Click += (_, _) => { _history.ClearAll(); popup.IsOpen = false; };

        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttonRow.Children.Add(cancelBtn);
        buttonRow.Children.Add(confirmBtn);

        var box = new StackPanel();
        box.Children.Add(message);
        box.Children.Add(buttonRow);

        popup.Child = new Border
        {
            Background = Brush(Tokens.SettingsCard), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12), Child = box,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.5 }
        };
        return popup;
    }

    private void BuildLayout()
    {
        var card = new Border
        {
            Background = Brush(Tokens.Surface),
            CornerRadius = new CornerRadius(0, 0, Tokens.CornerRadiusExpanded, Tokens.CornerRadiusExpanded),
            ClipToBounds = true
        };

        var content = new Grid { Margin = new Thickness(16, 14, 16, 12) };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header + search
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // filter chips
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // list
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // footer

        var headerRow = new Grid();
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var header = new TextBlock
        {
            Text = "Clipboard", FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = Brush(Tokens.TextPrimary), VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(header, 0);
        headerRow.Children.Add(header);

        var searchHost = new Border
        {
            Background = Brush(Tokens.SurfaceRaised), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Right
        };
        // Plain WPF TextBox has no built-in placeholder text - a watermark overlay that
        // hides itself once there is real content is the standard, dependency-free way
        // to fake one.
        var placeholder = new TextBlock
        {
            Text = "Search...", FontSize = 11, Foreground = Brush(Tokens.TextSecondary),
            IsHitTestVisible = false
        };
        var searchOverlay = new Grid();
        searchOverlay.Children.Add(placeholder);
        searchOverlay.Children.Add(_search);
        _search.TextChanged += (_, _) => placeholder.Visibility = string.IsNullOrEmpty(_search.Text) ? Visibility.Visible : Visibility.Collapsed;
        searchHost.Child = searchOverlay;
        Grid.SetColumn(searchHost, 1);
        headerRow.Children.Add(searchHost);

        Grid.SetRow(headerRow, 0);
        content.Children.Add(headerRow);

        BuildFilterChips();
        _filterRow.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(_filterRow, 1);
        content.Children.Add(_filterRow);

        Grid.SetRow(_scroll, 2);
        _scroll.Margin = new Thickness(0, 8, 0, 8);
        content.Children.Add(_scroll);
        _list.Children.Add(_emptyLabel);

        var footer = new Grid();
        footer.Children.Add(_footerCount);
        _clearAll.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(_clearAll);
        Grid.SetRow(footer, 3);
        content.Children.Add(footer);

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

    private void BuildFilterChips()
    {
        var options = new[]
        {
            (ClipboardFilter.All, "All"), (ClipboardFilter.Text, "Text"), (ClipboardFilter.Images, "Images"),
            (ClipboardFilter.Urls, "URLs"), (ClipboardFilter.Pinned, "Pinned")
        };

        foreach (var (filter, label) in options)
        {
            var text = new TextBlock { Text = label, FontSize = 10, FontWeight = FontWeights.Medium };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 5, 0), Cursor = Cursors.Hand, Child = text
            };
            pill.MouseLeftButtonUp += (_, _) => { _activeFilter = filter; RenderFilterChips(); RenderList(); };
            _filterPills.Add((pill, text, filter));
            _filterRow.Children.Add(pill);
        }
        RenderFilterChips();
    }

    private void RenderFilterChips()
    {
        foreach (var (pill, text, filter) in _filterPills)
        {
            bool selected = filter == _activeFilter;
            pill.Background = Brush(selected ? Tokens.AccentPurple : Tokens.SurfaceRaised);
            text.Foreground = Brush(selected ? Tokens.TextOnAccent : Tokens.TextSecondary);
        }
    }

    private void OnIslandSettled(IslandState state, IslandWidget widget)
    {
        bool shouldShow = widget == IslandWidget.Clipboard && state is IslandState.Expanded or IslandState.Pinned;

        if (!shouldShow)
        {
            Visibility = Visibility.Hidden;
            _clearConfirmPopup.IsOpen = false;
            return;
        }

        var (x, y, w, h) = _island.GetScreenRectFor(state, widget);
        Left = x;
        Top = y;
        Width = w / _island.DpiScale;
        Height = h / _island.DpiScale;

        Visibility = Visibility.Visible;
        RenderList();
    }

    private void RenderList()
    {
        _list.Children.Clear();

        var visible = _history.Entries.Where(e => e.MatchesFilter(_activeFilter) && e.MatchesSearch(_searchQuery)).ToList();
        _footerCount.Text = $"{_history.Entries.Count} item{(_history.Entries.Count == 1 ? "" : "s")} stored";

        if (visible.Count == 0)
        {
            _emptyLabel.Text = _history.Entries.Count == 0 ? "Copy something to see it here" : "No matches";
            _list.Children.Add(_emptyLabel);
            return;
        }

        foreach (var entry in visible)
            _list.Children.Add(BuildRow(entry));
    }

    private Border BuildRow(ClipboardEntry entry)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var kindTag = new TextBlock
        {
            Text = entry.Kind switch { ClipboardEntryKind.Image => "IMG", ClipboardEntryKind.File => "FILE", _ => entry.IsUrl ? "URL" : "TXT" },
            FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Brush(entry.IsUrl ? Tokens.AccentBlue : Tokens.TextSecondary),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        };
        Grid.SetColumn(kindTag, 0);
        row.Children.Add(kindTag);

        FrameworkElement preview = entry.Kind switch
        {
            ClipboardEntryKind.Image => new Image { Source = entry.ImagePreview, Height = 32, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left },
            ClipboardEntryKind.File => new TextBlock
            {
                Text = Truncate(entry.FilePaths is { Count: > 0 } ? string.Join(", ", entry.FilePaths.Select(System.IO.Path.GetFileName)) : "(file)", 60),
                FontSize = 12, Foreground = Brush(Tokens.TextPrimary), TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center
            },
            _ => new TextBlock
            {
                Text = Truncate(entry.Text ?? "", 80), FontSize = 12, Foreground = Brush(Tokens.TextPrimary),
                TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        Grid.SetColumn(preview, 1);
        row.Children.Add(preview);

        var pinBtn = new Button
        {
            Content = new TextBlock { Text = entry.Pinned ? "📌" : "📍", FontSize = 11, Foreground = Brush(entry.Pinned ? Tokens.AccentPurple : Tokens.TextSecondary) },
            Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = false, Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand
        };
        pinBtn.Click += (_, _) => _history.TogglePin(entry);
        Grid.SetColumn(pinBtn, 2);
        row.Children.Add(pinBtn);

        var deleteBtn = new Button
        {
            Content = new TextBlock { Text = "✕", FontSize = 10, Foreground = Brush(Tokens.TextSecondary) },
            Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = false, Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand
        };
        deleteBtn.Click += (_, _) => _history.Delete(entry);
        Grid.SetColumn(deleteBtn, 3);
        row.Children.Add(deleteBtn);

        var border = new Border
        {
            Background = Brush(entry.Pinned ? Tokens.SurfaceRaised : Tokens.Surface),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 6, 6),
            Child = row, Cursor = Cursors.Hand
        };

        // Click-to-restore anywhere on the row except the pin/delete buttons, which
        // handle their own clicks and stop them bubbling to this handler - but ONLY if
        // this press didn't turn into a drag (see PreviewMouseMove below).
        border.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragStartPoint = e.GetPosition(null);
            _dragArmed = e.OriginalSource == border || e.OriginalSource == preview || e.OriginalSource == kindTag;
            _dragStarted = false;
        };
        border.PreviewMouseMove += (_, e) =>
        {
            if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed || _dragStarted) return;

            var pos = e.GetPosition(null);
            if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            _dragStarted = true;
            var data = BuildDragData(entry);
            if (data is not null)
                DragDrop.DoDragDrop(border, data, DragDropEffects.Copy);
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            bool wasDrag = _dragStarted;
            _dragArmed = false;
            _dragStarted = false;
            if (wasDrag) return;
            if (e.OriginalSource == border || e.OriginalSource == preview || e.OriginalSource == kindTag)
                _history.Restore(entry);
        };

        return border;
    }

    private static System.Windows.DataObject? BuildDragData(ClipboardEntry entry) => entry.Kind switch
    {
        ClipboardEntryKind.Text when entry.Text is not null => new System.Windows.DataObject(DataFormats.Text, entry.Text),
        ClipboardEntryKind.Image when entry.ImagePreview is not null => new System.Windows.DataObject(DataFormats.Bitmap, entry.ImagePreview),
        ClipboardEntryKind.File when entry.FilePaths is { Count: > 0 } =>
            new System.Windows.DataObject(DataFormats.FileDrop, entry.FilePaths.ToArray()),
        _ => null
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
