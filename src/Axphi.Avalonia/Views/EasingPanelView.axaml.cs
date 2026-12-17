using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Axphi.Presentation.Easings;

namespace Axphi.Views;

/// <summary>收藏网格的第一格 (+, 收藏当前曲线)。</summary>
public sealed class AddFavoriteTile
{
    public static AddFavoriteTile Instance { get; } = new();

    private AddFavoriteTile() { }
}

/// <summary>
/// 缓动面板。逻辑全在 <see cref="Presentation.Easings.EasingPanelViewModel"/>;
/// 这里只有收藏网格 (+ 和收藏拼成一个列表, 排在同一个居中网格里)、收藏的名称框、右键菜单和拖动排序,
/// 以及自定义栏公式框的回车 / 失去焦点。
/// </summary>
public partial class EasingPanelView : UserControl
{
    /// <summary>收藏网格的内容: <see cref="AddFavoriteTile"/> 在最前, 后面是 ViewModel 的收藏 (保持同步)。</summary>
    private readonly ObservableCollection<object> _favoriteTiles = [AddFavoriteTile.Instance];
    private EasingPanelViewModel? _subscribed;

    public EasingPanelView()
    {
        InitializeComponent();
        FavoritesList.ItemsSource = _favoriteTiles;
        // 收藏格子是按钮, 按下事件会被按钮处理掉, 所以用隧道路由先看到
        FavoritesList.AddHandler(PointerPressedEvent, OnFavoritePointerPressed, RoutingStrategies.Tunnel);
        FavoritesList.AddHandler(PointerMovedEvent, OnFavoritePointerMoved, RoutingStrategies.Tunnel);
        FavoritesList.AddHandler(PointerReleasedEvent, OnFavoritePointerReleased, RoutingStrategies.Tunnel);
        FavoritesList.PointerCaptureLost += (_, _) => EndFavoriteDrag(commit: false);
    }

    private EasingPanelViewModel? Vm => DataContext as EasingPanelViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is not null) _subscribed.Favorites.CollectionChanged -= OnFavoritesChanged;
        _subscribed = Vm;
        if (_subscribed is not null) _subscribed.Favorites.CollectionChanged += OnFavoritesChanged;
        SyncFavoriteTiles();
    }

    private void OnFavoritesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncFavoriteTiles();

    private void SyncFavoriteTiles()
    {
        while (_favoriteTiles.Count > 1) _favoriteTiles.RemoveAt(_favoriteTiles.Count - 1);
        if (_subscribed is null) return;
        foreach (var f in _subscribed.Favorites) _favoriteTiles.Add(f);
    }

    private static EasingFavorite? FavoriteOf(object? sender) => (sender as Control)?.DataContext as EasingFavorite;

    private void OnAddFavorite(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && sender is Control target)
            ShowNameBox(target, "", "收藏", name => vm.AddFavorite(name));
    }

    private void OnRenameFavorite(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || FavoriteOf(sender) is not { } f) return;
        // 名称框贴在收藏的缩略图上 (菜单项所在的 ContextMenu 挂在缩略图按钮上)
        var target = (sender as Control)?.FindLogicalAncestorOfType<ContextMenu>()?.PlacementTarget ?? this;
        ShowNameBox(target, f.Name, "改名", name => vm.RenameFavorite(f, name));
    }

    private void OnMoveFavoriteBack(object? sender, RoutedEventArgs e)
    {
        if (FavoriteOf(sender) is { } f) Vm?.MoveFavoriteBackCommand.Execute(f);
    }

    private void OnMoveFavoriteForward(object? sender, RoutedEventArgs e)
    {
        if (FavoriteOf(sender) is { } f) Vm?.MoveFavoriteForwardCommand.Execute(f);
    }

    private void OnDeleteFavorite(object? sender, RoutedEventArgs e)
    {
        if (FavoriteOf(sender) is { } f) Vm?.DeleteFavoriteCommand.Execute(f);
    }

    // ================= 收藏: 拖动排序 =================
    // 左键按住收藏格子拖动超过几个像素即开始拖动: 指针捕获到网格上 (按钮失去捕获, 松开时不会当成点击),
    // 被拖的格子变淡, 插入位置画一条竖线; 松开放下 (写入文件), Esc 或拖出网格松开取消。

    /// <summary>开始拖动前要移动的距离 (像素), 小于它算点击。</summary>
    private const double DragThreshold = 4;

    /// <summary>指针离开网格多远 (像素) 以内仍算在网格上; 更远时不显示插入线, 松开即取消。</summary>
    private const double DropSlack = 12;

    private EasingFavorite? _dragFavorite;
    private Control? _dragContainer;
    private Point _dragStart;
    private bool _dragging;
    private int _dropIndex = -1;
    private TopLevel? _dragTopLevel;

    private void OnDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_dragging) return;
        EndFavoriteDrag(commit: false);
        e.Handled = true;
    }

    private void OnFavoritePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(FavoritesList).Properties.IsLeftButtonPressed) return;
        if (FavoriteContainerAt(e.Source) is not ({ } container, { } favorite)) return;
        _dragFavorite = favorite;
        _dragContainer = container;
        _dragStart = e.GetPosition(FavoritesList);
        _dragging = false;
    }

    private void OnFavoritePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragFavorite is null) return;
        var p = e.GetPosition(FavoritesList);
        if (!_dragging)
        {
            if (Math.Abs(p.X - _dragStart.X) < DragThreshold && Math.Abs(p.Y - _dragStart.Y) < DragThreshold) return;
            _dragging = true;
            e.Pointer.Capture(FavoritesList);
            if (_dragContainer is not null) _dragContainer.Opacity = 0.4;
            // 格子不接受焦点, 焦点可能在别的面板: Esc 在窗口上拦
            _dragTopLevel = TopLevel.GetTopLevel(this);
            _dragTopLevel?.AddHandler(KeyDownEvent, OnDragKeyDown, RoutingStrategies.Tunnel);
        }
        UpdateDropIndicator(p);
        e.Handled = true;
    }

    private void OnFavoritePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragFavorite is null) return;
        if (_dragging) e.Handled = true;
        EndFavoriteDrag(commit: _dragging);
    }

    /// <summary>结束拖动 (放下或取消), 恢复格子和插入线。</summary>
    private void EndFavoriteDrag(bool commit)
    {
        var favorite = _dragFavorite;
        int index = _dropIndex;
        bool wasDragging = _dragging;
        _dragFavorite = null;
        _dragging = false;
        _dropIndex = -1;
        if (_dragContainer is not null) _dragContainer.Opacity = 1;
        _dragContainer = null;
        DropIndicator.IsVisible = false;
        _dragTopLevel?.RemoveHandler(KeyDownEvent, OnDragKeyDown);
        _dragTopLevel = null;
        if (wasDragging && commit && favorite is not null && index >= 0) Vm?.MoveFavoriteTo(favorite, index);
    }

    /// <summary>事件源所在的收藏格子 (网格里的容器) 和它的收藏; + 格子或网格空白处为 null。</summary>
    private (Control? Container, EasingFavorite? Favorite) FavoriteContainerAt(object? source)
    {
        for (var c = source as Visual; c is not null && c != FavoritesList; c = c.GetVisualParent())
            if (c is Control { DataContext: EasingFavorite f } control && control.GetVisualParent() == FavoritesList.ItemsPanelRoot)
                return (control, f);
        return (null, null);
    }

    /// <summary>
    /// 按指针位置算插入位置 (收藏列表里"插在第几个之前") 并画插入线: 先找指针所在的行 (在两行之间时取近的),
    /// 再在这一行里找第一个中心在指针右边的格子, 插在它前面; 没有就插在这一行最后一个后面。
    /// </summary>
    private void UpdateDropIndicator(Point p)
    {
        var bounds = new Rect(FavoritesList.Bounds.Size).Inflate(DropSlack);
        var tiles = new List<(int Index, Rect Rect)>();
        if (bounds.Contains(p) && Vm is { } vm)
            for (int i = 0; i < vm.Favorites.Count; i++)
                if (FavoritesList.ContainerFromIndex(i + 1) is { } c && c.TranslatePoint(default, FavoritesList) is { } o)
                    tiles.Add((i, new Rect(o, c.Bounds.Size)));
        if (tiles.Count == 0)
        {
            _dropIndex = -1;
            DropIndicator.IsVisible = false;
            return;
        }

        var rows = tiles.GroupBy(t => Math.Round(t.Rect.Y)).OrderBy(g => g.Key).Select(g => g.OrderBy(t => t.Rect.X).ToList()).ToList();
        var row = rows.MinBy(r => p.Y < r[0].Rect.Top ? r[0].Rect.Top - p.Y : p.Y > r[0].Rect.Bottom ? p.Y - r[0].Rect.Bottom : 0)!;
        var before = row.FirstOrDefault(t => t.Rect.Center.X > p.X);
        double x;
        if (before.Rect.Width > 0)
        {
            _dropIndex = before.Index;
            x = before.Rect.Left - 2; // 格子间距 4 的正中
        }
        else
        {
            _dropIndex = row[^1].Index + 1;
            x = row[^1].Rect.Right + 2;
        }
        // 竖线与缩略图同高 (格子里上面 40 像素是缩略图, 下面是名字)
        Canvas.SetLeft(DropIndicator, x - DropIndicator.Width / 2);
        Canvas.SetTop(DropIndicator, row[0].Rect.Top - 2);
        DropIndicator.Height = 44;
        DropIndicator.IsVisible = true;
    }

    /// <summary>公式框回车: 把一行写法 "f(x); a, b" 拆到三个框里。</summary>
    private void OnFormulaKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Vm?.CommitCustomFormula();
        e.Handled = true;
    }

    private void OnFormulaLostFocus(object? sender, FocusChangedEventArgs e) => Vm?.CommitCustomFormula();

    /// <summary>在 <paramref name="target"/> 下方弹出名称框: 回车或点按钮确认, Esc 或点别处取消。</summary>
    private static void ShowNameBox(Control target, string initial, string confirm, Action<string> commit)
    {
        var box = new TextBox { Text = initial, PlaceholderText = "名称", Width = 140, FontSize = 12, MinHeight = 24 };
        var ok = new Button { Content = confirm, Classes = { "accent" }, MinHeight = 24, Padding = new Avalonia.Thickness(10, 0) };
        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { box, ok } },
        };
        void Done()
        {
            flyout.Hide();
            commit(box.Text ?? "");
        }
        ok.Click += (_, _) => Done();
        box.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Enter) { Done(); ke.Handled = true; }
            else if (ke.Key == Key.Escape) { flyout.Hide(); ke.Handled = true; }
        };
        flyout.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        flyout.ShowAt(target);
    }
}
