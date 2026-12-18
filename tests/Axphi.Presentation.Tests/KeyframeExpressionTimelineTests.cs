using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 时间线上的关键帧表达式: 右键菜单 (关键帧区域、关键帧导航), 编辑请求与提交 / 取消 (一步撤销),
/// 轨道头显示 (表达式颜色、求出的值), 拖动 / 输入改存的常量, 错误状态, 复制粘贴。
/// 轨道头宽 330: 数值区 x 190~324 (默认的文字测量: 每个字符 0.6 字号)。
/// </summary>
[TestClass]
public sealed class KeyframeExpressionTimelineTests
{
    /// <summary>旋转在 0、1000、2000 ms 有关键帧 (0, 10, 20); 游标在 1000 ms。</summary>
    private static (DocumentSession S, TimelineViewModel T, AnimatedProperty<double> Rot) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 2000);
        t.ScrollTo(ms: 0, y: 0);
        var line = s.Chart.Lines[0];
        var rot = line.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Ms(0), 0));
        rot.Add(new Keyframe<double>(TimeRef.Ms(1000), 10));
        rot.Add(new Keyframe<double>(TimeRef.Ms(2000), 20));
        s.MarkDirty();
        t.ExpandLine(line);
        t.Playhead.Ms = 1000;
        return (s, t, rot);
    }

    private static PropertyRow Prop(TimelineViewModel t, string id) =>
        t.Rows.OfType<PropertyRow>().First(r => r.Id == id && r.Owner is not null && r.NoteOwner is null);

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    private static double KeyframeToggleX(TimelineViewModel t) => t.Layout.NavX + HeaderLayout.NavButtonWidth * 1.5;

    private static Keyframe<double> Middle(AnimatedProperty<double> rot) => rot.Keyframes[1];

    private static void SetMiddle(DocumentSession s, AnimatedProperty<double> rot, Keyframe<double> k)
    {
        rot.Replace(1, k);
        s.MarkDirty(); // 重新挂接表达式
    }

    private static TimelineAction Find(IReadOnlyList<TimelineAction> actions, string header) =>
        actions.FirstOrDefault(a => a.Header == header) ?? throw new AssertFailedException($"没有菜单项 {header}: " + string.Join(", ", actions.Select(a => a.Header)));

    // ================= 菜单 =================

    [TestMethod]
    public void GraphMenu_OnKeyframe_EditAndRemove_EditRaisesRequestForThatKeyframe()
    {
        var (_, t, rot) = Create();
        var row = Prop(t, "rotation");
        KeyframeExpressionEdit? requested = null;
        Fakes.HostOf(t).OnEditKeyframeExpression += e => requested = e;

        var actions = t.GraphContextActions(t.MsToX(1000), CenterY(t, row));
        var edit = Find(actions, "编辑关键帧表达式…");
        Assert.IsFalse(Find(actions, "移除关键帧表达式").IsEnabled, "没有表达式时不能移除");
        edit.Execute!();
        Assert.IsNotNull(requested);
        Assert.AreSame(Middle(rot), requested.Keyframe);
        Assert.IsFalse(requested.InSlot);
        Assert.AreEqual(TimelineViewModel.DefaultExpression, TimelineViewModel.KeyframeExpressionInitialText(requested.Keyframe, requested.InSlot));
        StringAssert.Contains(t.KeyframeExpressionTitle(requested), "旋转");
    }

    [TestMethod]
    public void GraphMenu_SplitKeyframe_OffersInAndOutSeparately()
    {
        var (s, t, rot) = Create();
        SetMiddle(s, rot, Middle(rot) with { InValue = 30 });
        var row = Prop(t, "rotation");
        KeyframeExpressionEdit? requested = null;
        Fakes.HostOf(t).OnEditKeyframeExpression += e => requested = e;
        var actions = t.GraphContextActions(t.MsToX(1000), CenterY(t, row));
        Assert.IsFalse(actions.Any(a => a.Header == "编辑关键帧表达式…"));
        Find(actions, "编辑关键帧表达式 (进入值)…").Execute!();
        Assert.IsTrue(requested!.InSlot);
        Find(actions, "编辑关键帧表达式 (离开值)…").Execute!();
        Assert.IsFalse(requested.InSlot);
    }

    [TestMethod]
    public void NoMenuItems_ForDiscreteOrBpmProperties()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var kind = new AnimatedProperty<NoteKind>();
        var k = new Keyframe<NoteKind>(TimeRef.Ms(0), NoteKind.Tap, Easing.Hold);
        kind.Add(k);
        var row = new PropertyRow("kind", "种类", kind);
        Assert.IsEmpty(t.KeyframeExpressionActions(row, k));
        t.ExpandAudio();
        var bpm = t.Rows.OfType<PropertyRow>().First(r => r.Id == TimelineViewModel.BpmRowId);
        Assert.IsFalse(bpm.Property.SupportsKeyframeExpressions);
        Assert.IsFalse(t.PlayheadKeyframeActions(bpm).Any(a => a.Header.Contains("表达式")));
    }

    [TestMethod]
    public void NavMenu_PlayheadOnKeyframe_HasExpressionItems()
    {
        var (_, t, _) = Create();
        var row = Prop(t, "rotation");
        var actions = t.HeaderContextActions(KeyframeToggleX(t), CenterY(t, row));
        Find(actions, "编辑关键帧表达式…");
        Find(actions, "移除关键帧表达式");
        t.Playhead.Ms = 1500;
        actions = t.HeaderContextActions(KeyframeToggleX(t), CenterY(t, row));
        Assert.IsFalse(actions.Any(a => a.Header.StartsWith("编辑关键帧表达式", StringComparison.Ordinal)), "游标不在关键帧上");
    }

    // ================= 提交 / 取消 / 撤销 =================

    [TestMethod]
    public void Commit_SetsExpression_OneUndoStep_UnchangedTextIsNoOp_EmptyRemoves()
    {
        var (s, t, rot) = Create();
        var k = Middle(rot);
        int undoBefore = s.History.UndoCount;

        Assert.IsTrue(t.CommitKeyframeExpression(rot, k, false, "value * 3\r\n"));
        Assert.AreEqual("value * 3", Middle(rot).ValueExpression);
        Assert.AreEqual(10.0, Middle(rot).Value, "常量不变");
        Assert.AreEqual(undoBefore + 1, s.History.UndoCount);
        Assert.AreEqual("添加关键帧表达式", s.History.UndoDescription);
        // 引擎已挂接: 游标处的值是表达式的结果
        Assert.AreEqual(30.0, (double)t.CurrentValue(Prop(t, "rotation")), 1e-9);

        Assert.IsFalse(t.CommitKeyframeExpression(rot, Middle(rot), false, "value * 3"), "没有变化");
        Assert.IsFalse(t.CommitKeyframeExpression(rot, k, false, "value"), "旧的关键帧已不在属性里");

        Assert.IsTrue(t.CommitKeyframeExpression(rot, Middle(rot), false, "value * 4"));
        Assert.AreEqual("修改关键帧表达式", s.History.UndoDescription);
        Assert.IsTrue(t.CommitKeyframeExpression(rot, Middle(rot), false, "  "));
        Assert.AreEqual("移除关键帧表达式", s.History.UndoDescription);
        Assert.IsNull(Middle(rot).ValueExpression);

        s.History.Undo();
        Assert.AreEqual("value * 4", Middle(rot).ValueExpression);
        s.History.Undo();
        s.History.Undo();
        Assert.IsNull(Middle(rot).ValueExpression);
        Assert.AreEqual(10.0, (double)t.CurrentValue(Prop(t, "rotation")), 1e-9);
        s.History.Redo();
        Assert.AreEqual("value * 3", Middle(rot).ValueExpression);
    }

    [TestMethod]
    public void Cancel_IsJustNotCommitting_NothingChanges()
    {
        var (s, t, rot) = Create();
        int undoBefore = s.History.UndoCount;
        t.RequestKeyframeExpressionEdit(Prop(t, "rotation"), Middle(rot), false);
        Assert.AreEqual(undoBefore, s.History.UndoCount, "打开编辑框不改谱面");
        Assert.IsNull(Middle(rot).ValueExpression);
    }

    [TestMethod]
    public void RemoveMenu_RemovesBothSlotsOfAllSelected_OneUndo()
    {
        var (s, t, rot) = Create();
        SetMiddle(s, rot, Middle(rot) with { InValue = 30, InValueExpression = "value", ValueExpression = "value + 1" });
        rot.Replace(0, rot.Keyframes[0] with { ValueExpression = "value - 1" });
        s.MarkDirty();
        var row = Prop(t, "rotation");
        t.Selection.SelectKeyframes(rot.Keyframes.Take(2).Select(k => new KeyframeRef(rot, k)));
        int undoBefore = s.History.UndoCount;
        var actions = t.GraphContextActions(t.MsToX(1000), CenterY(t, row));
        var remove = Find(actions, "移除关键帧表达式");
        Assert.IsTrue(remove.IsEnabled);
        remove.Execute!();
        Assert.IsFalse(rot.HasKeyframeExpressions);
        Assert.AreEqual(30.0, Middle(rot).InValue, "只去掉表达式");
        Assert.AreEqual(undoBefore + 1, s.History.UndoCount);
        s.History.Undo();
        Assert.AreEqual("value", Middle(rot).InValueExpression);
        Assert.AreEqual("value - 1", rot.Keyframes[0].ValueExpression);
    }

    [TestMethod]
    public void ToggleSplit_CopiesExpressionToInSlot_UnsplitDropsIt()
    {
        var (s, t, rot) = Create();
        SetMiddle(s, rot, Middle(rot) with { ValueExpression = "value * 2" });
        var row = Prop(t, "rotation");
        double before = rot.Evaluate(999, s.Chart.Rulers);
        Assert.IsTrue(t.ToggleSplitAtPlayhead(row));
        Assert.IsTrue(Middle(rot).IsSplit);
        Assert.AreEqual("value * 2", Middle(rot).InValueExpression);
        Assert.AreEqual(before, rot.Evaluate(999, s.Chart.Rulers), 1e-9, "求值结果不变");
        Assert.IsTrue(t.ToggleSplitAtPlayhead(row));
        Assert.IsFalse(Middle(rot).IsSplit);
        Assert.IsNull(Middle(rot).InValueExpression);
        Assert.AreEqual("value * 2", Middle(rot).ValueExpression);
    }

    // ================= 轨道头 =================

    [TestMethod]
    public void HeaderValue_AtExpressionKeyframe_ShowsResultInExpressionColour()
    {
        var (s, t, rot) = Create();
        var row = Prop(t, "rotation");
        Assert.IsFalse(t.ValueSlots(row).Single().IsExpression);
        SetMiddle(s, rot, Middle(rot) with { ValueExpression = "value + 5" });
        var slot = t.ValueSlots(row).Single();
        Assert.IsTrue(slot.IsExpression);
        Assert.AreEqual("15", slot.Number);
        Assert.AreSame(Middle(rot), t.ExpressionKeyframeAtPlayhead(row));
        StringAssert.Contains(t.KeyframeExpressionTooltip(row, Middle(rot)), "value + 5");
        // 游标离开关键帧: 不再标成表达式
        t.Playhead.Ms = 1500;
        Assert.IsFalse(t.ValueSlots(row).Single().IsExpression);
    }

    [TestMethod]
    public void HeaderValue_SplitKeyframe_EachSideMarkedSeparately()
    {
        var (s, t, rot) = Create();
        SetMiddle(s, rot, Middle(rot) with { InValue = 30, InValueExpression = "value * 2" });
        var slots = t.ValueSlots(Prop(t, "rotation"));
        var inSlot = slots.Single(x => x.Zone == HeaderZone.InValue0);
        var outSlot = slots.Single(x => x.Zone == HeaderZone.Value0);
        Assert.IsTrue(inSlot.IsExpression);
        Assert.AreEqual("60", inSlot.Number);
        Assert.IsFalse(outSlot.IsExpression);
        Assert.AreEqual("10", outSlot.Number);
    }

    [TestMethod]
    public void ScrubAndTyping_AtExpressionKeyframe_EditStoredConstant()
    {
        var (s, t, rot) = Create();
        SetMiddle(s, rot, Middle(rot) with { ValueExpression = "value + 100" });
        var row = Prop(t, "rotation");
        Assert.AreEqual(10.0, (double)t.EditBaseValue(row));
        Assert.AreEqual(110.0, (double)t.CurrentValue(row), 1e-9);

        double y = CenterY(t, row);
        double x = t.Layout.ValueX + 5;
        t.HeaderPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(x + 3, y, InputModifiers.None);
        t.HeaderPointerMoved(x + 6, y, InputModifiers.None);
        t.HeaderPointerReleased(x + 6, y, InputModifiers.None);
        Assert.AreEqual(16.0, Middle(rot).Value, 1e-9, "从存的值 10 开始拖 (每像素 1°)");
        Assert.AreEqual("value + 100", Middle(rot).ValueExpression, "表达式不变");

        Assert.IsTrue(t.TrySetValueFromText(row, "42"));
        Assert.AreEqual(42.0, Middle(rot).Value);
        Assert.AreEqual("value + 100", Middle(rot).ValueExpression);
        Assert.AreEqual(142.0, (double)t.CurrentValue(row), 1e-9);
    }

    [TestMethod]
    public void ErrorState_SyntaxError_FallsBackAndIsReported()
    {
        var (s, t, rot) = Create();
        var row = Prop(t, "rotation");
        Assert.AreEqual(KeyframeExpressionState.None, t.KeyframeExpressionStateOf(rot, Middle(rot)));
        SetMiddle(s, rot, Middle(rot) with { ValueExpression = "value +* 1" });
        Assert.AreEqual(KeyframeExpressionState.Error, t.KeyframeExpressionStateOf(rot, Middle(rot)));
        Assert.IsNotNull(t.KeyframeExpressionErrorOf(rot, Middle(rot), false));
        Assert.AreEqual(10.0, (double)t.CurrentValue(row), 1e-9, "出错时按存的值");
        StringAssert.Contains(t.KeyframeExpressionTooltip(row, Middle(rot)), "⚠");

        Assert.IsTrue(t.CommitKeyframeExpression(rot, Middle(rot), false, "value + 1"));
        Assert.AreEqual(KeyframeExpressionState.Active, t.KeyframeExpressionStateOf(rot, Middle(rot)));
    }

    // ================= 复制粘贴 =================

    [TestMethod]
    public async Task CopyPaste_CarriesExpressions()
    {
        var (s, t, rot) = Create();
        SetMiddle(s, rot, Middle(rot) with { InValue = 30, InValueExpression = "value * 2", ValueExpression = "value + 1" });
        var clipboard = new FakeClipboard();
        var notes = new NoteSelection(s);
        var editor = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, notes);
        var c = new ClipboardController(s, t.Grid, t.Selection, t, notes, editor, clipboard);
        t.Selection.SelectKeyframes([new KeyframeRef(rot, Middle(rot))]);
        await c.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Keyframes, ClipboardPayload.TryParse(clipboard.Text)!.Kind);

        t.Selection.ClearKeyframes();
        t.Playhead.Ms = 3000;
        await c.PasteCommand.ExecuteAsync(null);
        var (kfs, times) = rot.Resolve(s.Chart.Rulers);
        Assert.HasCount(4, kfs);
        Assert.AreEqual(3000, times[3], 1e-6);
        Assert.AreEqual("value + 1", kfs[3].ValueExpression);
        Assert.AreEqual("value * 2", kfs[3].InValueExpression);
        Assert.AreEqual(30.0, kfs[3].InValue);
        // 粘贴后已挂接
        Assert.AreEqual(11.0, rot.Evaluate(3500, s.Chart.Rulers), 1e-9);
    }
}
