namespace Axphi.Presentation.Timeline;

/// <summary>
/// 离散取值的属性 (开关 bool、枚举, 如假 note、note 种类) 的可选值。时间线轨道头上它们的数值是单击切换的蓝字:
/// 不能拖动、不弹出输入框, 单击换成下一个值 (Shift+单击换成上一个), 见 <see cref="TimelineViewModel.CycleValueAtPlayhead"/>。
/// </summary>
public static class ValueChoices
{
    private static readonly object[] Bools = [false, true];
    private static readonly Dictionary<Type, object[]> Enums = [];

    /// <summary>
    /// <paramref name="type"/> 的所有取值, 按切换的顺序 (bool: 关、开; 枚举: 声明顺序, 例如 Tap → Drag → Hold → Flick);
    /// 不是离散类型 (数值、坐标) 时返回 null。
    /// </summary>
    public static IReadOnlyList<object>? Of(Type type)
    {
        if (type == typeof(bool)) return Bools;
        if (!type.IsEnum) return null;
        lock (Enums)
        {
            if (!Enums.TryGetValue(type, out var values))
                Enums[type] = values = [.. Enum.GetValuesAsUnderlyingType(type).Cast<object>().Select(v => Enum.ToObject(type, v))];
            return values;
        }
    }

    /// <summary>是不是离散取值的类型 (轨道头上显示成单击切换的蓝字)。</summary>
    public static bool IsChoice(Type type) => Of(type) is not null;

    /// <summary>轨道头上这个数值的提示, 例如 "种类: 单击切换 (Tap → Drag → Hold → Flick), Shift+单击往回切换"。</summary>
    public static string Tooltip(string name, Type type) =>
        $"{name}: 单击切换 ({string.Join(" → ", (Of(type) ?? []).Select(ValueFormat.Format))}), Shift+单击往回切换。有关键帧时改游标处的关键帧";

    /// <summary>
    /// <paramref name="current"/> 往后数 <paramref name="step"/> 个的值 (首尾相接; 负数往前)。
    /// 不在可选值里 (例如存档里的未知枚举值) 时: 往后从第一个开始, 往前从最后一个开始。
    /// </summary>
    public static object Step(object current, int step)
    {
        var values = Of(current.GetType()) ?? throw new ArgumentException($"{current.GetType().Name} 不是离散取值的类型", nameof(current));
        int n = values.Count;
        int i = -1;
        for (int k = 0; k < n; k++)
            if (Equals(values[k], current)) i = k;
        if (i < 0) i = step >= 0 ? -1 : n;
        return values[(((i + step) % n) + n) % n];
    }
}
