namespace Axphi.Core.Animation;

/// <summary>
/// 全局计数: 任何属性上"有没有表达式"可能变了 (开关或文本改了, 加入 / 删掉 / 替换了带表达式的关键帧) 就递增。
/// 表达式引擎据此在谱面别的修改 (拖动关键帧、note 等) 之后跳过没有表达式的判定线, 不必每次检查每个 note 的每个属性。
/// 只会多递增 (保守), 不会漏。
/// </summary>
public static class ExpressionEpoch
{
    private static long _current;

    public static long Current => Interlocked.Read(ref _current);

    internal static void Advance() => Interlocked.Increment(ref _current);
}
