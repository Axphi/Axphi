using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using CoreEasing = Axphi.Core.Animation.Easing;

namespace Axphi.Controls.EasingEditor;

/// <summary>两条缓动是否相同 (按值比较), 用于高亮与当前曲线相同的预设、收藏、候选格子。</summary>
public sealed class EasingEqualsConverter : IMultiValueConverter
{
    public static EasingEqualsConverter Instance { get; } = new();

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Count == 2 && values[0] is CoreEasing a && values[1] is CoreEasing b && a.Equals(b);
}

/// <summary>
/// 附加属性: 为 true 时给控件加上样式类 <c>current</c>。XAML 里样式类不能用属性元素语法绑定 MultiBinding, 借这个属性中转。
/// </summary>
public sealed class CurrentClass : AvaloniaObject
{
    public static readonly AttachedProperty<bool> IsCurrentProperty =
        AvaloniaProperty.RegisterAttached<CurrentClass, StyledElement, bool>("IsCurrent");

    static CurrentClass()
    {
        IsCurrentProperty.Changed.AddClassHandler<StyledElement>((e, args) => e.Classes.Set("current", args.GetNewValue<bool>()));
    }

    public static bool GetIsCurrent(StyledElement element) => element.GetValue(IsCurrentProperty);

    public static void SetIsCurrent(StyledElement element, bool value) => element.SetValue(IsCurrentProperty, value);
}
