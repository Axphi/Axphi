using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>时间线上照 AE 做的行为: 拖动合成结尾不乱滚、框选时滚动、选中关键帧即选中图层、U / UU。</summary>
[TestClass]
public sealed class TimelineAeBehaviourTests
{
    // 120 BPM: 1 拍 = 500ms; 0.1 px/ms => 1 拍 = 50px
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s, new FakeAudioEngine(), new ManualTime());
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static JudgeLine AddLine(DocumentSession s, string name)
    {
        var line = new JudgeLine { Name = name };
        s.Chart.AddLine(line);
        s.NotifyViewStateChanged();
        return line;
    }

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    private static PropertyRow Row(TimelineViewModel t, JudgeLine line, string id) =>
        t.Rows.OfType<PropertyRow>().First(r => ReferenceEquals(r.Owner, line) && r.NoteOwner is null && r.Id == id);

    /// <summary>判定线的属性行 Id (不含音频里的 BPM 行)。</summary>
    private static string[] LineProps(TimelineViewModel t) =>
        t.Rows.OfType<PropertyRow>().Where(r => r.Owner is not null).Select(r => r.Id).ToArray();

    private static void ExpandAll(TimelineViewModel t)
    {
        foreach (var r in t.Rows.OfType<LineRow>().ToList())
            if (!r.IsExpanded) t.ToggleExpand(t.Rows.OfType<LineRow>().First(x => ReferenceEquals(x.Line, r.Line)));
    }

    // ================= 1. 拖动合成结尾 =================

    [TestMethod]
    public void DragDurationEndLeft_ViewDoesNotRunAway_LineStaysUnderPointer()
    {
        var (s, t) = Create();
        s.Chart.Duration = TimeRef.Ms(8000); // 800px, 整个合成都在视图里: 滚动上限 = 8000 + 2000 - 10000 = 0
        s.MarkDirty();
        _ = t.Rows;
        double y = 300; // 行下面的空白处
        Assert.IsTrue(t.HitTestDurationEnd(800, y));

        t.GraphPointerPressed(800, y, InputModifiers.None, PointerButton.Left, 1);
        foreach (double x in new[] { 700.0, 650, 600, 550 })
        {
            t.GraphPointerMoved(x, y, InputModifiers.None);
            _ = t.Rows; // 视图每次重绘都会重建行 (以前这里会按新的时长收紧滚动范围, 视图左移, 结尾线一路飞到开头)
            Assert.AreEqual(0, t.ScrollMs, 1e-9, "拖动中视图不动");
            Assert.AreEqual(x * 10, t.DurationMs, 1e-6, "结尾线一直在指针下");
            Assert.AreEqual(x, t.MsToX(t.DurationMs), 1e-6);
            Assert.IsFalse(t.AutoScrollTick(), "指针不在边缘, 不自动滚动");
        }
        t.GraphPointerReleased(550, y, InputModifiers.None);
        Assert.AreEqual(5500, t.DurationMs, 1e-6);
        Assert.IsLessThanOrEqualTo(t.MaxScrollMs + 1e-9, t.ScrollMs, "松开后滚动范围按新的时长");
    }

    [TestMethod]
    public void DragDurationEnd_RightThenBackLeft_NoFeedback()
    {
        var (s, t) = Create();
        s.Chart.Duration = TimeRef.Ms(8000);
        s.MarkDirty();
        double y = 300;
        t.GraphPointerPressed(800, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(900, y, InputModifiers.None);
        _ = t.Rows;
        Assert.AreEqual(9000, t.DurationMs, 1e-6);
        t.GraphPointerMoved(400, y, InputModifiers.None);
        _ = t.Rows;
        t.GraphPointerMoved(300, y, InputModifiers.None);
        _ = t.Rows;
        Assert.AreEqual(0, t.ScrollMs, 1e-9);
        Assert.AreEqual(3000, t.DurationMs, 1e-6);
        t.GraphPointerReleased(300, y, InputModifiers.None);
    }

    [TestMethod]
    public void AutoScrollStep_OnlyNearOrBeyondEdge_ProportionalAndCapped()
    {
        double w = 1000, m = TimelineViewModel.AutoScrollMargin;
        Assert.AreEqual(0, TimelineViewModel.AutoScrollStep(500, w));
        Assert.AreEqual(0, TimelineViewModel.AutoScrollStep(m, w));
        Assert.AreEqual(0, TimelineViewModel.AutoScrollStep(w - m, w));
        Assert.AreEqual(-2, TimelineViewModel.AutoScrollStep(m - 1, w), "刚进边缘: 最慢");
        Assert.AreEqual(-12, TimelineViewModel.AutoScrollStep(0, w), 1e-9);
        Assert.AreEqual(-40, TimelineViewModel.AutoScrollStep(-500, w), "越过很远: 封顶");
        Assert.AreEqual(40, TimelineViewModel.AutoScrollStep(2000, w));
    }

    [TestMethod]
    public void KeyframeDrag_AutoScrollsOnlyAtEdge_KeyframeFollowsPointer()
    {
        var (s, t) = Create();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        var k = new Keyframe<double>(TimeRef.Ms(5000), 1);
        rot.Add(k);
        s.MarkDirty();
        t.ScrollTo(ms: 2000);
        ExpandAll(t);
        double y = CenterY(t, Row(t, s.Chart.Lines[0], "rotation"));
        double x = t.MsToX(5000);
        t.GraphPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(200, y, InputModifiers.None);
        Assert.IsFalse(t.AutoScrollTick());
        t.GraphPointerMoved(0, y, InputModifiers.None);
        double before = t.ScrollMs;
        Assert.IsTrue(t.AutoScrollTick());
        Assert.AreEqual(before - 120, t.ScrollMs, 1e-6, "每次 12px");
        t.GraphPointerReleased(0, y, InputModifiers.None);
        Assert.AreEqual(t.XToMs(0), s.Chart.Rulers.ToMs(rot.Keyframes.Single().Time), 500.0 / 32 + 1e-6, "关键帧跟着指针 (落在最小单位上)");
    }

    // ================= 2. 框选 + 滚动 =================

    /// <summary>框选画出来的框 (视图坐标) 和选中的关键帧必须一致: 菱形 (中心 ± 半径) 碰到框的才选中。</summary>
    private static void AssertMarqueeMatchesSelection(TimelineViewModel t)
    {
        var (x0, y0, x1, y1) = t.Marquee!.Value;
        double l = Math.Min(x0, x1), r = Math.Max(x0, x1), top = Math.Min(y0, y1), bottom = Math.Max(y0, y1);
        double reach = TimelineViewModel.MarqueeKeyframeReach;
        foreach (var row in t.Rows.OfType<PropertyRow>())
        {
            double cy = CenterY(t, row);
            var (kfs, times) = t.KeyframesOf(row);
            for (int i = 0; i < kfs.Count; i++)
            {
                double kx = t.MsToX(times[i]);
                bool inside = kx + reach >= l && kx - reach <= r && cy + reach >= top && cy - reach <= bottom;
                Assert.AreEqual(inside, t.Selection.IsSelected(new KeyframeRef(row.Property, kfs[i])),
                    $"{row.Name} @ {times[i]}ms: 画出来的框{(inside ? "包含" : "不包含")}它");
            }
        }
    }

    [TestMethod]
    public void Marquee_HorizontalWheelDuringDrag_AnchorFixedInTime_BoxExtends()
    {
        var (s, t) = Create();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        foreach (int ms in new[] { 1000, 3000, 5000, 7000 }) rot.Add(new Keyframe<double>(TimeRef.Ms(ms), ms));
        s.MarkDirty();
        ExpandAll(t);
        double y = CenterY(t, Row(t, s.Chart.Lines[0], "rotation"));

        t.GraphPointerPressed(250, y - 8, InputModifiers.None, PointerButton.Left, 1); // 2500ms, 空白处
        t.GraphPointerMoved(350, y + 8, InputModifiers.None); // 到 3500ms
        Assert.HasCount(1, t.Selection.Keyframes);
        AssertMarqueeMatchesSelection(t);

        // 指针不动, Shift+滚轮横向滚动 300px (3000ms): 起点留在 2500ms, 框伸长到 6500ms
        t.Wheel(350, 0, -5, InputModifiers.Shift, overRuler: false);
        Assert.AreEqual(3000, t.ScrollMs, 1e-9);
        var (x0, _, x1, _) = t.Marquee!.Value;
        Assert.AreEqual(-50, x0, 1e-6, "起点跟着内容移动");
        Assert.AreEqual(350, x1, 1e-6);
        Assert.HasCount(2, t.Selection.Keyframes, "3000 和 5000ms, 随滚动立即更新");
        AssertMarqueeMatchesSelection(t);

        // Alt+滚轮缩放也一样
        t.Wheel(350, 0, 1, InputModifiers.Alt, overRuler: false);
        AssertMarqueeMatchesSelection(t);
        Assert.AreEqual(2500, t.XToMs(t.Marquee!.Value.X0), 1e-6);

        t.GraphPointerReleased(350, y + 8, InputModifiers.None);
        Assert.IsNull(t.Marquee);
    }

    [TestMethod]
    public void Marquee_VerticalWheelAndAutoScroll_AnchorFixedInContent_SelectionMatchesBox()
    {
        var (s, t) = Create();
        var lines = new List<JudgeLine> { s.Chart.Lines[0] };
        for (int i = 1; i < 4; i++) lines.Add(AddLine(s, "线" + i));
        foreach (var l in lines)
        {
            l.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(2000), 1));
            l.Properties.Opacity.Add(new Keyframe<double>(TimeRef.Ms(2000), 1));
        }
        s.MarkDirty();
        ExpandAll(t);
        Assert.IsGreaterThan(200, t.MaxScrollY, "内容比视图高");

        var firstRot = Row(t, lines[0], "rotation");
        double y0 = CenterY(t, firstRot) - 9;
        t.GraphPointerPressed(100, y0, InputModifiers.None, PointerButton.Left, 1); // 1000ms
        t.GraphPointerMoved(300, y0 + 30, InputModifiers.None);
        AssertMarqueeMatchesSelection(t);
        int before = t.Selection.Keyframes.Count;
        Assert.IsGreaterThanOrEqualTo(1, before);

        // 滚轮向下滚: 起点留在第一条线的旋转行上 (随内容上移), 框向下伸长, 选中更多
        t.Wheel(300, 0, -6, InputModifiers.None, overRuler: false); // 合法模式也有缩放行: 滚够一条线的高度
        Assert.IsGreaterThan(0, t.ScrollY);
        Assert.AreEqual(firstRot.Top + firstRot.Height / 2 - 9 - t.ScrollY, t.Marquee!.Value.Y0, 1e-6);
        Assert.IsGreaterThan(before, t.Selection.Keyframes.Count);
        AssertMarqueeMatchesSelection(t);

        // 指针拖到视图下面: 纵向自动滚动, 框继续伸长
        t.GraphPointerMoved(300, 420, InputModifiers.None);
        double sy = t.ScrollY;
        Assert.IsTrue(t.AutoScrollTick());
        Assert.IsGreaterThan(sy, t.ScrollY);
        AssertMarqueeMatchesSelection(t);
        while (t.AutoScrollTick()) { }
        AssertMarqueeMatchesSelection(t);
        Assert.HasCount(lines.Count * 2, t.Selection.Keyframes, "一直滚到底: 全部框住");
        CollectionAssert.AreEquivalent(lines, t.Selection.Lines.ToList(), "框到的关键帧所在的图层都选中 (同 AE)");
        t.GraphPointerReleased(300, 420, InputModifiers.None);
        Assert.HasCount(lines.Count * 2, t.Selection.Keyframes);
    }

    [TestMethod]
    public void Marquee_RowEdge_OnlySelectsWhenBoxTouchesDiamond()
    {
        var (s, t) = Create();
        var line = s.Chart.Lines[0];
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(2000), 1));
        s.MarkDirty();
        ExpandAll(t);
        var row = Row(t, line, "rotation");
        double top = row.Top - t.ScrollY;
        // 框只碰到行的上沿 (离菱形还远): 不选
        t.GraphPointerPressed(100, top - 20, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(300, top + 2, InputModifiers.None);
        Assert.IsEmpty(t.Selection.Keyframes);
        AssertMarqueeMatchesSelection(t);
        t.GraphPointerMoved(300, CenterY(t, row) - 3, InputModifiers.None);
        Assert.HasCount(1, t.Selection.Keyframes);
        AssertMarqueeMatchesSelection(t);
        t.GraphPointerReleased(300, CenterY(t, row) - 3, InputModifiers.None);
    }

    // ================= 选中关键帧即选中图层 =================

    [TestMethod]
    public void ClickingKeyframe_SelectsItsLayer_ShiftAddsOtherLayer()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        var b = AddLine(s, "B");
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 1));
        b.Properties.Opacity.Add(new Keyframe<double>(TimeRef.Ms(2000), 1));
        s.MarkDirty();
        ExpandAll(t);

        double ya = CenterY(t, Row(t, a, "rotation")), yb = CenterY(t, Row(t, b, "opacity"));
        t.GraphPointerPressed(100, ya, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(100, ya, InputModifiers.None);
        CollectionAssert.AreEqual(new[] { a }, t.Selection.Lines.ToList());

        t.GraphPointerPressed(200, yb, InputModifiers.Shift, PointerButton.Left, 1);
        t.GraphPointerReleased(200, yb, InputModifiers.Shift);
        CollectionAssert.AreEquivalent(new[] { a, b }, t.Selection.Lines.ToList());
        Assert.HasCount(2, t.Selection.Keyframes);

        t.GraphPointerPressed(200, yb, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(200, yb, InputModifiers.None);
        CollectionAssert.AreEqual(new[] { b }, t.Selection.Lines.ToList(), "单击 (不拖动) 只选它和它的图层");
    }

    [TestMethod]
    public void ClickingPropertyName_SelectsPropertyKeyframesAndLayer()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        var b = AddLine(s, "B");
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 1));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(2000), 2));
        s.MarkDirty();
        ExpandAll(t);
        t.Selection.SelectLine(b, toggle: false);

        var row = Row(t, a, "rotation");
        double nameX = t.Layout.NameX(row.Depth) + 4;
        Assert.AreEqual(HeaderZone.Name, t.HitTestHeader(nameX, CenterY(t, row)).Zone);
        t.HeaderPointerPressed(nameX, CenterY(t, row), InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(nameX, CenterY(t, row), InputModifiers.None);
        Assert.IsTrue(t.IsSelected(Row(t, a, "rotation")));
        Assert.HasCount(2, t.Selection.Keyframes);
        CollectionAssert.AreEqual(new[] { a }, t.Selection.Lines.ToList());

        // 单击图层: 属性取消选中
        t.SelectRow(t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, b)), false, false);
        Assert.IsEmpty(t.Selection.Properties);
    }

    // ================= 4. U / UU =================

    [TestMethod]
    public void N_ThenShiftU_KeepsNoteRowsAndAddsAnimations()
    {
        var (s, t) = Create();
        s.Chart.Lines[0].Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(100), 3));
        AddLine(s, "B");
        t.Selection.ClearLayers();
        t.RevealProperty(TimelineViewModel.NotesRevealId, false);
        t.AddAnimatedPropertiesCommand.Execute(null);
        Assert.AreEqual(2, t.Rows.OfType<NoteRow>().Count());
        Assert.AreEqual(1, t.Rows.OfType<PropertyRow>().Count(r => r.Id == "rotation"));
    }

    [TestMethod]
    public void U_NoSelection_AllLayers_ShowOnlyAnimated_IncludingExpressions_UAgainCollapses()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        var b = AddLine(s, "B");
        var c = AddLine(s, "C"); // 没有动画
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 1));
        b.Properties.Opacity.ExpressionText = "value * 0.5"; // 只有表达式 (停用的也算)
        b.Properties.Opacity.ExpressionEnabled = false;
        s.MarkDirty();
        t.Selection.ClearLayers();
        var clock = 0L;
        t.RevealClock = () => clock;

        t.RevealAnimatedPropertiesCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { "rotation" }, t.Rows.OfType<PropertyRow>().Where(r => ReferenceEquals(r.Owner, a)).Select(r => r.Id).ToArray());
        CollectionAssert.AreEqual(new[] { "opacity" }, t.Rows.OfType<PropertyRow>().Where(r => ReferenceEquals(r.Owner, b)).Select(r => r.Id).ToArray());
        Assert.IsFalse(t.IsLineExpanded(c), "没有动画的线折叠");
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any(), "U 只显示属性");
        Assert.IsTrue(t.IsRevealFiltered(a));

        clock += 1000; // 不是连按
        t.RevealAnimatedPropertiesCommand.Execute(null);
        Assert.IsFalse(t.Rows.OfType<PropertyRow>().Any(r => r.Owner is not null), "再按一次 U 收起");
        Assert.IsFalse(t.IsLineExpanded(a));
        Assert.IsFalse(t.IsRevealFiltered(a));
    }

    [TestMethod]
    public void U_SelectedLayersOnly_TwirlClearsFilter()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        var b = AddLine(s, "B");
        a.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(1, 2)));
        b.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 1));
        s.MarkDirty();
        t.Selection.SelectLine(a, toggle: false);
        t.RevealClock = () => 0;

        t.RevealAnimatedPropertiesCommand.Execute(null);
        Assert.IsTrue(t.IsLineExpanded(a));
        Assert.IsFalse(t.IsLineExpanded(b), "只作用于选中的图层");
        CollectionAssert.AreEqual(new[] { "position" }, LineProps(t));

        // 点小三角: 筛选中的线折叠并清除筛选; 再点展开全部属性 (同 AE)
        var lineRow = t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, a));
        t.ToggleExpand(lineRow);
        Assert.IsFalse(t.IsLineExpanded(a));
        Assert.IsFalse(t.IsRevealFiltered(a));
        t.ToggleExpand(t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, a)));
        int all = PropertyCatalog.Visible(PropertyCatalog.Line, s.Chart.IsIllegalMode).Count();
        Assert.AreEqual(all, t.Rows.OfType<PropertyRow>().Count(r => ReferenceEquals(r.Owner, a)));
        Assert.IsTrue(t.Rows.OfType<NoteRow>().Any(r => ReferenceEquals(r.Line, a)));
    }

    [TestMethod]
    public void UU_ShowsModifiedProperties_NonDefaultValuesToo()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 1));
        a.Properties.Opacity.InitialValue = 0.5; // 改过的值, 没有关键帧
        s.MarkDirty();
        t.Selection.ClearLayers();
        long clock = 10_000;
        t.RevealClock = () => clock;

        t.RevealAnimatedPropertiesCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { "rotation" }, LineProps(t));
        clock += 200; // 快速按第二下: UU
        t.RevealAnimatedPropertiesCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { "rotation", "opacity" }, LineProps(t));

        // 速度属性的流速模式改过也算
        t.ToggleSpeedMode(a);
        t.RevealProperties(RevealMode.Modified, toggle: false);
        CollectionAssert.Contains(t.Rows.OfType<PropertyRow>().Select(r => r.Id).ToList(), "speed");

        clock += 2000;
        t.RevealAnimatedPropertiesCommand.Execute(null);
        Assert.IsFalse(t.IsLineExpanded(a), "之后单按 U 收起");
    }

    [TestMethod]
    public void Paste_IntoFilteredLine_RevealsPastedProperty()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 1));
        s.MarkDirty();
        t.RevealClock = () => 0;
        t.RevealProperties(RevealMode.Animated);
        t.ExpandLine(a, "opacity");
        CollectionAssert.AreEqual(new[] { "rotation", "opacity" }, LineProps(t));
        t.ExpandLine(a);
        Assert.IsFalse(t.IsRevealFiltered(a), "不指定属性时显示全部");
    }
}
