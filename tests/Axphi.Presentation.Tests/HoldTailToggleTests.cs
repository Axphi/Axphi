using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>速度行上的"Hold 尾部"开关: 只在实时模式显示, 单击切换 (不变 / 变化), 一次撤销一步, 预览随之更新。</summary>
[TestClass]
public sealed class HoldTailToggleTests
{
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        s.Chart.Lines[0].SpeedMode = SpeedMode.Realtime; // 新判定线默认积分; 这个开关只在实时模式下有
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 600);
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static PropertyRow SpeedRow(TimelineViewModel t)
    {
        var lineRow = t.Rows.OfType<LineRow>().First();
        if (!lineRow.IsExpanded) t.ToggleExpand(lineRow);
        return t.Rows.OfType<PropertyRow>().First(r => TimelineViewModel.IsSpeedModeRow(r));
    }

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    private static double ButtonX(TimelineViewModel t) => t.Layout.HoldTailX + HeaderLayout.HoldTailWidth / 2;

    private static void Click(TimelineViewModel t, double x, double y)
    {
        t.HeaderPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(x, y, InputModifiers.None);
    }

    [TestMethod]
    public void Button_OnlyInRealtimeMode_LeftOfSpeedModeButton()
    {
        var (s, t) = Create();
        var line = s.Chart.Lines[0];
        Assert.AreEqual(SpeedMode.Realtime, line.SpeedMode);
        var row = SpeedRow(t);
        double y = CenterY(t, row);
        var l = t.Layout;
        Assert.IsLessThanOrEqualTo(l.SpeedModeX, l.HoldTailX + HeaderLayout.HoldTailWidth, "在流速模式按钮左边, 不重叠");
        Assert.IsTrue(TimelineViewModel.ShowsHoldTail(row));
        Assert.AreEqual(HeaderZone.HoldTail, t.HitTestHeader(ButtonX(t), y).Zone);
        Assert.AreEqual(HeaderZone.SpeedMode, t.HitTestHeader(l.SpeedModeX + 2, y).Zone);

        // 切到积分: 开关不显示, 那里是属性名 (单击选中属性)
        Click(t, l.SpeedModeX + 2, y);
        Assert.AreEqual(SpeedMode.Integral, line.SpeedMode);
        row = SpeedRow(t);
        Assert.IsFalse(TimelineViewModel.ShowsHoldTail(row));
        Assert.AreEqual(HeaderZone.Name, t.HitTestHeader(ButtonX(t), CenterY(t, row)).Zone);
        Click(t, ButtonX(t), CenterY(t, row));
        Assert.AreEqual(HoldTailMode.Fixed, line.HoldTail, "积分模式下点那里不会改设置");

        // 其他属性行没有这个开关
        var rotation = t.Rows.OfType<PropertyRow>().First(r => r.Id == "rotation" && r.NoteOwner is null);
        Assert.IsFalse(TimelineViewModel.ShowsHoldTail(rotation));
        Assert.AreNotEqual(HeaderZone.HoldTail, t.HitTestHeader(ButtonX(t), CenterY(t, rotation)).Zone);
    }

    [TestMethod]
    public void Click_Toggles_EachClickIsOneUndoStep()
    {
        var (s, t) = Create();
        var line = s.Chart.Lines[0];
        Assert.AreEqual(HoldTailMode.Fixed, line.HoldTail);
        int changes = 0;
        s.ModelChanged += (_, _) => changes++;
        int undo0 = s.History.UndoCount;

        double y = CenterY(t, SpeedRow(t));
        Click(t, ButtonX(t), y);
        Assert.AreEqual(HoldTailMode.Varying, line.HoldTail);
        Assert.AreEqual(undo0 + 1, s.History.UndoCount);
        Assert.AreEqual("切换 Hold 尾部", s.History.UndoDescription);
        Assert.IsGreaterThan(0, changes, "谱面变了 (预览缓存作废)");

        Click(t, ButtonX(t), y);
        Assert.AreEqual(HoldTailMode.Fixed, line.HoldTail);
        Assert.AreEqual(undo0 + 2, s.History.UndoCount, "连续两次是两步, 不合并");

        Assert.IsTrue(s.History.Undo());
        Assert.AreEqual(HoldTailMode.Varying, line.HoldTail);
        Assert.IsTrue(s.History.Undo());
        Assert.AreEqual(HoldTailMode.Fixed, line.HoldTail);
        Assert.AreEqual(undo0, s.History.UndoCount);
        Assert.IsTrue(s.History.Redo());
        Assert.AreEqual(HoldTailMode.Varying, line.HoldTail);
    }

    [TestMethod]
    public void Toggle_UpdatesPreview()
    {
        var (s, t) = Create();
        var line = s.Chart.Lines[0];
        line.Properties.Speed.SetAll([
            new(TimeRef.Ms(0), 1.0, Core.Animation.Easing.Linear),
            new(TimeRef.Ms(2000), 3.0, Core.Animation.Easing.Linear)]);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(2000)) { HoldEnd = TimeRef.Ms(2500) });
        s.MarkDirty();
        var cache = new FrameCache(s);
        double Length() => cache.Get(0).Notes.Single().HoldLength;
        Assert.AreEqual(SceneMetrics.FlowPerSecond * 3 * 0.5, Length(), 1e-3, "不变: 打击到结束的线速积分 (线速 3 × 0.5 秒)");

        t.ToggleHoldTail(line);
        Assert.AreEqual(SceneMetrics.FlowPerSecond * 1 * 0.5, Length(), 1e-3, "变化: 当前线速 1");
        s.History.Undo();
        Assert.AreEqual(SceneMetrics.FlowPerSecond * 3 * 0.5, Length(), 1e-3);
    }

    [TestMethod]
    public void Tooltip_ExplainsBothSettings_AndCurrentOne()
    {
        string f = TimelineViewModel.HoldTailTooltip(HoldTailMode.Fixed);
        string v = TimelineViewModel.HoldTailTooltip(HoldTailMode.Varying);
        StringAssert.StartsWith(f, "Hold 尾部: 不变");
        StringAssert.StartsWith(v, "Hold 尾部: 变化");
        foreach (var tip in new[] { f, v })
        {
            StringAssert.Contains(tip, "不变:");
            StringAssert.Contains(tip, "变化:");
            StringAssert.Contains(tip, "官谱");
        }
        Assert.AreEqual("尾不变", TimelineViewModel.HoldTailName(HoldTailMode.Fixed));
        Assert.AreEqual("尾变化", TimelineViewModel.HoldTailName(HoldTailMode.Varying));
    }

    [TestMethod]
    public void VaryingCountsAsModified_ForRevealModified()
    {
        var (s, t) = Create();
        var line = s.Chart.Lines[0];
        line.SpeedMode = SpeedMode.Integral; // 默认值 (Create 里改成了实时, 实时本身就算改过)
        t.Selection.ClearLayers();
        t.RevealProperties(RevealMode.Modified, toggle: false);
        Assert.DoesNotContain("speed", t.Rows.OfType<PropertyRow>().Select(r => r.Id).ToList(), "什么都没改");
        // UU (显示改过的属性): Hold 尾部改过, 速度属性也算改过
        t.ToggleHoldTail(line);
        t.RevealProperties(RevealMode.Modified, toggle: false);
        CollectionAssert.Contains(t.Rows.OfType<PropertyRow>().Select(r => r.Id).ToList(), "speed");
    }
}
