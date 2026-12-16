using Axphi.Core.Animation;

namespace Axphi.Core.Model;

/// <summary>一个可动画属性的描述: 标识、显示名、是否属于"非法"属性, 以及从所属对象取出它的方法。</summary>
public sealed record PropertyDescriptor<TOwner>(string Id, string DisplayName, bool IsIllegal, Func<TOwner, IAnimatedProperty> Get);

/// <summary>判定线和 note 的属性清单 (决定时间线里属性行的顺序和非法模式下的可见性)。</summary>
public static class PropertyCatalog
{
    public static IReadOnlyList<PropertyDescriptor<JudgeLine>> Line { get; } =
    [
        new("anchor", "锚点", false, l => l.Properties.Anchor),
        new("position", "位置", false, l => l.Properties.Position),
        new("scale", "缩放", false, l => l.Properties.Scale), // 合法模式下只能 ±100% (翻转)
        new("rotation", "旋转", false, l => l.Properties.Rotation),
        new("opacity", "不透明度", false, l => l.Properties.Opacity),
        new("speed", "速度", false, l => l.Properties.Speed),
    ];

    public static IReadOnlyList<PropertyDescriptor<Note>> Note { get; } =
    [
        new("kind", "种类", false, n => n.Properties.Kind),
        new("fake", "假 note", false, n => n.Properties.IsFake),
        new("anchor", "锚点", false, n => n.Properties.Anchor),
        new("position", "位置", false, n => n.Properties.Position),
        new("scale", "缩放", true, n => n.Properties.Scale),
        new("rotation", "角度", false, n => n.Properties.Rotation),
        new("opacity", "不透明度", true, n => n.Properties.Opacity),
        new("speed", "速度", false, n => n.Properties.Speed),
    ];

    /// <summary>当前模式下应显示的属性。非法模式关闭时隐藏非法属性 (数据仍保留)。</summary>
    public static IEnumerable<PropertyDescriptor<T>> Visible<T>(IEnumerable<PropertyDescriptor<T>> all, bool illegalMode) =>
        illegalMode ? all : all.Where(p => !p.IsIllegal);
}
