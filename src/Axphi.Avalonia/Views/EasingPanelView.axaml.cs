using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Axphi.Presentation.Easings;

namespace Axphi.Views;

/// <summary>属性面板里的缓动页。逻辑全在 <see cref="Presentation.Easings.EasingPanelViewModel"/>。</summary>
public partial class EasingPanelView : UserControl
{
    public EasingPanelView()
    {
        InitializeComponent();
    }

    /// <summary>点击收藏: 已选中的收藏再点一次也重新载入 (选择没变时 SelectedItem 不会通知)。</summary>
    private void OnFavoriteTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is EasingPanelViewModel vm && (e.Source as StyledElement)?.DataContext is EasingFavorite f)
            vm.UseFavorite(f);
    }
}
