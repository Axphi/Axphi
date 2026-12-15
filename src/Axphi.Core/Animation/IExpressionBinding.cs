using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>
/// 挂在属性上的已编译表达式 (运行时对象, 不存文件)。由表达式引擎 (Axphi.Expressions) 在谱面变化后重新挂接;
/// Core 只通过这个接口调用, 不依赖具体的脚本引擎。
/// </summary>
public interface IExpressionBinding
{
    /// <summary>
    /// 求表达式的值。<paramref name="value"/> 是关键帧插值得到的原值 (表达式里的 value)。
    /// 出错时返回原值 (错误由引擎记录, 供界面显示)。
    /// </summary>
    object Apply(double ms, ITimeResolver time, object value);

    /// <summary>
    /// 结果可能变化的计数: 表达式会引用其他属性, 谱面任何修改后引擎都会递增它。
    /// 缓存表达式结果的地方 (例如速度积分表) 据此失效。
    /// </summary>
    long Generation { get; }
}

/// <summary>可以挂表达式的属性 (不带泛型的视图)。</summary>
public interface IExpressionTarget
{
    bool ExpressionEnabled { get; set; }
    string ExpressionText { get; set; }
    IExpressionBinding? ExpressionBinding { get; set; }
}
