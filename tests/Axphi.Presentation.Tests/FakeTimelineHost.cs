using Axphi.Core.Timing;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 假的时间线视图 (<see cref="ITimelineHost"/>): 记下每次请求 (<see cref="Calls"/>), 测试可以挂上回调 (<c>host.OnEditValue += ...</c>)。
/// 用 <see cref="Fakes.HostOf"/> 取 (没有时创建并设给时间线)。
/// </summary>
internal sealed class FakeTimelineHost : ITimelineHost
{
    /// <summary>收到的请求, 按顺序 (方法名)。</summary>
    public List<string> Calls { get; } = [];

    /// <summary>收到的提示。</summary>
    public List<TimelineNotice> Notices { get; } = [];

    public Action<TimelineRow>? OnEditName;
    public Action<PropertyRow, int>? OnEditValue;
    public Action<PropertyRow, int>? OnEditInValue;
    public Action<HeaderZone>? OnEditAudioValue;
    public Action<TimelinePrompt>? OnShowPrompt;
    public Action<ExpressionRow>? OnEditExpression;
    public Action<KeyframeExpressionEdit>? OnEditKeyframeExpression;
    public Action<BpmStepsEdit>? OnEditBpmSteps;
    public Action<TempoRamp?>? OnShowBpmRampEditor;
    public Action<LineRow>? OnShowParentMenu;
    public Action<TimelineNotice>? OnShowNotice;

    public void EditName(TimelineRow row) => Record(nameof(EditName), OnEditName, row);
    public void EditValue(PropertyRow row, int component) { Calls.Add(nameof(EditValue)); OnEditValue?.Invoke(row, component); }
    public void EditInValue(PropertyRow row, int component) { Calls.Add(nameof(EditInValue)); OnEditInValue?.Invoke(row, component); }
    public void EditAudioValue(HeaderZone zone) => Record(nameof(EditAudioValue), OnEditAudioValue, zone);
    public void ShowPrompt(TimelinePrompt prompt) => Record(nameof(ShowPrompt), OnShowPrompt, prompt);
    public void EditExpression(ExpressionRow row) => Record(nameof(EditExpression), OnEditExpression, row);
    public void EditKeyframeExpression(KeyframeExpressionEdit edit) => Record(nameof(EditKeyframeExpression), OnEditKeyframeExpression, edit);
    public void EditBpmSteps(BpmStepsEdit edit) => Record(nameof(EditBpmSteps), OnEditBpmSteps, edit);
    public void ShowBpmRampEditor(TempoRamp? ramp) => Record(nameof(ShowBpmRampEditor), OnShowBpmRampEditor, ramp);
    public void ShowParentMenu(LineRow row) => Record(nameof(ShowParentMenu), OnShowParentMenu, row);

    public void ShowNotice(TimelineNotice notice)
    {
        Notices.Add(notice);
        Record(nameof(ShowNotice), OnShowNotice, notice);
    }

    /// <summary>收起了一直显示的提示的次数。</summary>
    public int HiddenNotices { get; private set; }

    public void HideNotice()
    {
        HiddenNotices++;
        Calls.Add(nameof(HideNotice));
    }

    private void Record<T>(string name, Action<T>? callback, T arg)
    {
        Calls.Add(name);
        callback?.Invoke(arg);
    }
}
