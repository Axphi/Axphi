using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>提示的级别。</summary>
public enum NoticeLevel
{
    /// <summary>简短提示 (例如"此处不允许创建尺子"): 浮出一下就消失。</summary>
    Hint,

    /// <summary>需要用户看到的警告 (例如设置父级时无法完全保持位置; 操作已经完成, 可以撤销): 弹出对话框。</summary>
    Warning,

    /// <summary>等着用户确认的操作 (例如删除尺子): 一直显示, 直到 <see cref="ITimelineHost.HideNotice"/> 或换了一条提示。</summary>
    Confirm,
}

/// <summary>时间线给用户的一条提示 (创建 / 删除尺子的提示、设置父级的警告……都走这一个通道)。</summary>
public sealed record TimelineNotice(string Message, NoticeLevel Level, string? Title = null);

/// <summary>
/// 时间线要视图做的事 (显示输入框、编辑框、菜单、提示): 视图实现它, 并设给 <see cref="TimelineViewModel.Host"/>。
/// 换一个界面框架 (例如 WPF) 时, 实现这个接口就是要做的全部清单。没有设置时这些请求被忽略。
/// 对话框、剪贴板、启动新实例等通用服务另有接口 (见 <see cref="Services"/>), 不在这里。
/// </summary>
public interface ITimelineHost
{
    /// <summary>在 <paramref name="row"/> 的名字上显示改名输入框。</summary>
    void EditName(TimelineRow row);

    /// <summary>在属性行的数值 (第 <paramref name="component"/> 个分量; -1 表示整个值) 上显示输入框。</summary>
    void EditValue(PropertyRow row, int component);

    /// <summary>在属性行游标处双向关键帧的进入值 (第 <paramref name="component"/> 个分量) 上显示输入框。</summary>
    void EditInValue(PropertyRow row, int component);

    /// <summary>在音频行的偏移或音量行的音量 (<paramref name="zone"/>) 上显示输入框。</summary>
    void EditAudioValue(HeaderZone zone);

    /// <summary>在某行的数值位置显示输入框 (输入拍号、连音的等分数、BPM 等), 提示文字是 <see cref="TimelinePrompt.Hint"/>。</summary>
    void ShowPrompt(TimelinePrompt prompt);

    /// <summary>打开属性表达式的编辑框。</summary>
    void EditExpression(ExpressionRow row);

    /// <summary>打开关键帧表达式的编辑框。</summary>
    void EditKeyframeExpression(KeyframeExpressionEdit edit);

    /// <summary>在 BPM 曲线连接条的数字上显示输入框 (改等分数)。</summary>
    void EditBpmSteps(BpmStepsEdit edit);

    /// <summary>打开 (<paramref name="ramp"/> 为 null 时关闭) BPM 曲线的采样方式编辑框。</summary>
    void ShowBpmRampEditor(TempoRamp? ramp);

    /// <summary>在判定线行的父级列弹出父级菜单 (<see cref="TimelineViewModel.ParentChoices"/>)。</summary>
    void ShowParentMenu(LineRow row);

    /// <summary>给用户一条提示 (见 <see cref="TimelineNotice"/>)。</summary>
    void ShowNotice(TimelineNotice notice);

    /// <summary>收起一直显示的提示 (<see cref="NoticeLevel.Confirm"/>: 确认了或取消了)。</summary>
    void HideNotice()
    {
    }
}
