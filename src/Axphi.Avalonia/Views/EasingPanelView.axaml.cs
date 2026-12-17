using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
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
/// 这里只有收藏网格 (+ 和收藏拼成一个列表, 排在同一个居中网格里)、收藏的名称框和右键菜单, 以及自定义栏公式框的回车 / 失去焦点。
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
