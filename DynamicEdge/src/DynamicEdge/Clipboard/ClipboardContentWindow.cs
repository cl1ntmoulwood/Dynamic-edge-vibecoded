using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicEdge.Island;
using DynamicEdge.Theme;
using static DynamicEdge.Theme.ContentWindowSupport;

namespace DynamicEdge.Clipboard;

/// <summary>
/// Clipboard shelf content, laid over the island's settled Clipboard-shaped card. No
/// reference screenshot exists for this widget (see Tokens.ClipboardWidth/Height) - the
/// layout below matches the established visual language (same surface/accent tokens,
/// same card chrome, same chevron paging) rather than reproducing a specific design.
/// </summary>
internal sealed class ClipboardContentWindow : Window
{
    private readonly IslandWindow _island;
    private readonly ClipboardHistoryService _history;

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
        Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false
    };

    private readonly Button _chevronLeft = ChevronButton("◂");
    private readonly Button _chevronRight = ChevronButton("▸");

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

        BuildLayout();
        Content = _root;

        SourceInitialized += (_, _) => ConfigureNoActivate(this);
        _island.SettledChanged += OnIslandSettled;
        _history.Changed += RenderList;

        _clearAll.Click += (_, _) => _history.ClearAll();
        _chevronLeft.Click += (_, _) => _island.PreviousWidget();
        _chevronRight.Click += (_, _) => _island.NextWidget();

        // See MediaContentWindow's remarks - the island's own retract-on-leave never
        // fires once a content window is on top of it, so each content window forwards
        // its own real enter/leave here.
        MouseEnter += (_, _) => _island.NotifyExternalMouseEnter();
        MouseLeave += (_, _) => _island.NotifyExternalMouseLeave();

        RenderList();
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
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new TextBlock
        {
            Text = "Clipboard", FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = Brush(Tokens.TextPrimary)
        };
        Grid.SetRow(header, 0);
        content.Children.Add(header);

        Grid.SetRow(_scroll, 1);
        _scroll.Margin = new Thickness(0, 10, 0, 8);
        content.Children.Add(_scroll);
        _list.Children.Add(_emptyLabel);

        var footer = new Grid();
        footer.Children.Add(_footerCount);
        _clearAll.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(_clearAll);
        Grid.SetRow(footer, 2);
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

    private void OnIslandSettled(IslandState state, IslandWidget widget)
    {
        bool shouldShow = widget == IslandWidget.Clipboard && state is IslandState.Expanded or IslandState.Pinned;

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
        RenderList();
    }

    private void RenderList()
    {
        _list.Children.Clear();
        _footerCount.Text = $"{_history.Entries.Count} item{(_history.Entries.Count == 1 ? "" : "s")} stored";

        if (_history.Entries.Count == 0)
        {
            _list.Children.Add(_emptyLabel);
            return;
        }

        foreach (var entry in _history.Entries)
            _list.Children.Add(BuildRow(entry));
    }

    private Border BuildRow(ClipboardEntry entry)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement preview = entry.Kind == ClipboardEntryKind.Text
            ? new TextBlock
            {
                Text = Truncate(entry.Text ?? "", 80), FontSize = 12, Foreground = Brush(Tokens.TextPrimary),
                TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            }
            : new Image { Source = entry.ImagePreview, Height = 32, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };

        Grid.SetColumn(preview, 0);
        row.Children.Add(preview);

        var pinBtn = new Button
        {
            Content = new TextBlock { Text = entry.Pinned ? "📌" : "📍", FontSize = 11, Foreground = Brush(entry.Pinned ? Tokens.AccentPurple : Tokens.TextSecondary) },
            Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = false, Margin = new Thickness(6, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand
        };
        pinBtn.Click += (_, _) => _history.TogglePin(entry);
        Grid.SetColumn(pinBtn, 1);
        row.Children.Add(pinBtn);

        var deleteBtn = new Button
        {
            Content = new TextBlock { Text = "✕", FontSize = 10, Foreground = Brush(Tokens.TextSecondary) },
            Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = false, Margin = new Thickness(4, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand
        };
        deleteBtn.Click += (_, _) => _history.Delete(entry);
        Grid.SetColumn(deleteBtn, 2);
        row.Children.Add(deleteBtn);

        var border = new Border
        {
            Background = Brush(entry.Pinned ? Tokens.SurfaceRaised : Tokens.Surface),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 6, 6),
            Child = row, Cursor = System.Windows.Input.Cursors.Hand
        };
        // Click-to-restore anywhere on the row except the pin/delete buttons, which
        // handle their own clicks and stop them bubbling to this handler.
        border.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource == border || e.OriginalSource == preview) _history.Restore(entry); };

        return border;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
