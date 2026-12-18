using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 属性行上直接编辑双向关键帧: 游标在双向关键帧上时数值区分成 "进入值 → 离开值", 两边都能拖动 / 输入 (一步撤销);
/// 关键帧导航的右键菜单把游标处的关键帧转成双向 / 普通的。
/// 轨道头宽 330: 数值区 x 190~324, 进入值 190~250, "→" 250~264, 离开值 264~324 (Vec2 每边两个 30 像素的分量)。
/// 数值只在文字本身上可以拖动 (默认的文字测量: 每个字符 0.6 字号): 进入值靠右 (右边缘 247 / Vec2 217、247), 离开值靠左。
/// </summary>
[TestClass]
public sealed class SplitKeyframeRowTests
{
    /// <summary>单分量: 进入值 "30°" 靠右 (约 224~247), 离开值 "10°" 靠左 (264~287); 不分开时数值靠左从 190 开始。</summary>
    private const double InX = 240, OutX = 280, PlainX = 200;

    /// <summary>Vec2 (字号 11): 进入值两个分量靠右 (右边缘 217、247), 离开值靠左 (264、294 起)。</summary>
    private const double InVecX = 212, InVecX1 = 240, OutVecX = 270, OutVecX1 = 300;

    /// <summary>旋转在第 0、1、2 拍有关键帧 (0, 10, 20), 第 1 拍是双向的 (进入值 30); 游标在第 1 拍。</summary>
    private static (DocumentSession S, TimelineViewModel T, AnimatedProperty<double> Rot) Create(bool split = true)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 2000);
        t.ScrollTo(ms: 0, y: 0);
        var line = s.Chart.Lines[0];
        var rot = line.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(0), 0));
        rot.Add(new Keyframe<double>(TimeRef.Beat(1), 10) { InValue = split ? 30.0 : null });
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 20));
        s.MarkDirty();
        t.ExpandLine(line);
        t.Playhead.Ms = 500;
        return (s, t, rot);
    }

    private static PropertyRow Prop(TimelineViewModel t, string id) =>
        t.Rows.OfType<PropertyRow>().First(r => r.Id == id && r.Owner is not null && r.NoteOwner is null);

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    private static Keyframe<T> KeyAt<T>(DocumentSession s, AnimatedProperty<T> p, int index) where T : struct =>
        p.Resolve(s.Chart.Rulers).Keyframes[index];

    private static void Drag(TimelineViewModel t, double x0, double x1, double y)
    {
        t.HeaderPointerPressed(x0, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved((x0 + x1) / 2, y, InputModifiers.None);
        t.HeaderPointerMoved(x1, y, InputModifiers.None);
        t.HeaderPointerReleased(x1, y, InputModifiers.None);
    }

    [TestMethod]
    public void Layout_SplitsValueAreaIntoInArrowOut()
    {
        var l = new HeaderLayout(330);
        Assert.AreEqual((190.0, 60.0), l.SplitValueComponent(true, 0, 1));
        Assert.AreEqual(250, l.SplitArrowX, 1e-9);
        Assert.AreEqual((264.0, 60.0), l.SplitValueComponent(false, 0, 1));
        Assert.AreEqual((220.0, 30.0), l.SplitValueComponent(true, 1, 2));
        Assert.AreEqual((294.0, 30.0), l.SplitValueComponent(false, 1, 2));
    }

    [TestMethod]
    public void HitTest_SplitOnlyWhenPlayheadOnSplitKeyframe()
    {
        var (_, t, _) = Create();
        var row = Prop(t, "rotation");
        double y = CenterY(t, row);
        Assert.IsNotNull(t.SplitKeyframeAtPlayhead(row));
        Assert.AreEqual(HeaderZone.InValue0, t.HitTestHeader(InX, y).Zone);
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(257, y).Zone); // "→"
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(OutX, y).Zone);

        // 游标离开双向关键帧: 恢复成一整块数值
        t.Playhead.Ms = 750;
        Assert.IsNull(t.SplitKeyframeAtPlayhead(Prop(t, "rotation")));
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(PlainX, y).Zone);

        // 普通关键帧上也不分
        t.Playhead.Ms = 0;
        Assert.IsNull(t.SplitKeyframeAtPlayhead(Prop(t, "rotation")));
    }

    [TestMethod]
    public void ScrubInValue_OneUndoStep_OutValueKept()
    {
        var (s, t, rot) = Create();
        var row = Prop(t, "rotation");
        int before = s.History.UndoCount;
        Drag(t, InX, InX + 12, CenterY(t, row)); // 旋转每像素 1°
        var k = KeyAt(s, rot, 1);
        Assert.AreEqual(42.0, k.InValue);
        Assert.AreEqual(10, k.Value);
        Assert.AreEqual(before + 1, s.History.UndoCount);
        Assert.AreEqual("修改旋转进入值", s.History.UndoDescription);

        s.History.Undo();
        Assert.AreEqual(30.0, KeyAt(s, rot, 1).InValue);
    }

    [TestMethod]
    public void ScrubOutValue_OnSplitKeyframe_KeepsInValue()
    {
        var (s, t, rot) = Create();
        var row = Prop(t, "rotation");
        int before = s.History.UndoCount;
        Drag(t, OutX, OutX - 5, CenterY(t, row));
        var k = KeyAt(s, rot, 1);
        Assert.AreEqual(5, k.Value);
        Assert.AreEqual(30.0, k.InValue);
        Assert.AreEqual(before + 1, s.History.UndoCount);
    }

    [TestMethod]
    public void ClickInValue_RequestsEdit_TypingSetsIt()
    {
        var (s, t, rot) = Create();
        var row = Prop(t, "rotation");
        (PropertyRow Row, int Component)? inEdit = null;
        bool outEdit = false;
        Fakes.HostOf(t).OnEditInValue += (r, c) => inEdit = (r, c);
        Fakes.HostOf(t).OnEditValue += (_, _) => outEdit = true;
        double y = CenterY(t, row);
        t.HeaderPointerPressed(InX, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(InX, y, InputModifiers.None);
        Assert.IsNotNull(inEdit);
        Assert.AreEqual(0, inEdit.Value.Component);
        Assert.IsFalse(outEdit);
        Assert.AreEqual((190.0, 60.0), t.ValueBoxOf(row, inValue: true, 0));
        Assert.AreEqual((264.0, 60.0), t.ValueBoxOf(row, inValue: false, 0));

        Assert.IsTrue(t.TrySetInValueFromText(row, "-=5"));
        Assert.AreEqual(25.0, KeyAt(s, rot, 1).InValue);
        Assert.IsFalse(t.TrySetInValueFromText(row, "abc"));
        Assert.AreEqual(25.0, KeyAt(s, rot, 1).InValue);
        Assert.AreEqual(10, KeyAt(s, rot, 1).Value);
    }

    [TestMethod]
    public void Vec2_TwoComponentsPerSide()
    {
        var (s, t, _) = Create();
        var pos = s.Chart.Lines[0].Properties.Position;
        pos.Add(new Keyframe<Vec2>(TimeRef.Beat(0), new Vec2(0, 0)));
        pos.Add(new Keyframe<Vec2>(TimeRef.Beat(1), new Vec2(1, 2)) { InValue = new Vec2(3, 4) });
        s.MarkDirty();
        var row = Prop(t, "position");
        double y = CenterY(t, row);
        Assert.AreEqual(HeaderZone.InValue0, t.HitTestHeader(InVecX, y).Zone);
        Assert.AreEqual(HeaderZone.InValue1, t.HitTestHeader(InVecX1, y).Zone);
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(OutVecX, y).Zone);
        Assert.AreEqual(HeaderZone.Value1, t.HitTestHeader(OutVecX1, y).Zone);

        Drag(t, InVecX1, InVecX1 + 50, y); // 每像素 0.02: 进入值的 Y +1
        var k = KeyAt(s, pos, 1);
        Assert.AreEqual(new Vec2(3, 5), k.InValue);
        Assert.AreEqual(new Vec2(1, 2), k.Value);

        Assert.IsTrue(t.TrySetInValueFromText(Prop(t, "position"), "-7", component: 0));
        Assert.AreEqual(new Vec2(-7, 5), KeyAt(s, pos, 1).InValue);
        Assert.AreEqual("5", TimelineViewModel.ComponentText(new Vec2(-7, 5), 1));
    }

    [TestMethod]
    public void ToggleSplitAtPlayhead_ConvertsBothWays_AndAddsWhenNoKeyframe()
    {
        var (s, t, rot) = Create(split: false);
        var row = Prop(t, "rotation");
        Assert.AreEqual("转为双向关键帧 (进入值 → 离开值)", t.SplitAtPlayheadHeader(row));
        Assert.IsTrue(t.ToggleSplitAtPlayhead(row));
        var k = KeyAt(s, rot, 1);
        Assert.AreEqual(10.0, k.InValue); // 进入值先取原来的值, 画面不变
        Assert.IsNotNull(t.SplitKeyframeAtPlayhead(Prop(t, "rotation")));
        Assert.AreEqual("转为普通关键帧", t.SplitAtPlayheadHeader(Prop(t, "rotation")));

        Assert.IsTrue(t.ToggleSplitAtPlayhead(Prop(t, "rotation")));
        Assert.IsFalse(KeyAt(s, rot, 1).IsSplit);
        s.History.Undo();
        Assert.IsTrue(KeyAt(s, rot, 1).IsSplit);

        // 游标处没有关键帧: 添加一个双向关键帧 (两个值都是当前值)
        t.Playhead.Ms = 750;
        Assert.AreEqual("在游标处添加双向关键帧", t.SplitAtPlayheadHeader(Prop(t, "rotation")));
        Assert.IsTrue(t.ToggleSplitAtPlayhead(Prop(t, "rotation")));
        var added = KeyAt(s, rot, 2);
        Assert.AreEqual(750, s.Chart.Rulers.ToMs(added.Time), 1e-6);
        Assert.AreEqual(added.Value, added.InValue);
        Assert.HasCount(1, t.Selection.Keyframes);
    }

    [TestMethod]
    public void DiamondContextMenu_ListsPlayheadKeyframeActions()
    {
        var (s, t, rot) = Create(split: false);
        var row = Prop(t, "rotation");
        double diamondX = t.Layout.NavX + HeaderLayout.NavButtonWidth * 1.5;
        var actions = t.HeaderContextActions(diamondX, CenterY(t, row));
        CollectionAssert.AreEqual(new[] { "删除游标处的关键帧", "转为双向关键帧 (进入值 → 离开值)", "-", "编辑关键帧表达式…", "移除关键帧表达式" },
            actions.Select(a => a.Header).ToArray());
        actions[1].Execute!();
        Assert.IsTrue(KeyAt(s, rot, 1).IsSplit);

        // 属性行的普通右键菜单里也有
        Assert.IsTrue(t.HeaderContextActions(60, CenterY(t, Prop(t, "rotation"))).Any(a => a.Header == "转为普通关键帧"));
    }

    [TestMethod]
    public void BpmAndDiscreteProperties_HaveNoSplit()
    {
        var (s, t, _) = Create();
        t.ExpandAudio();
        var bpm = t.Rows.OfType<PropertyRow>().First(r => r.Id == TimelineViewModel.BpmRowId);
        Assert.IsNull(t.SplitAtPlayheadHeader(bpm));
        Assert.IsFalse(t.PlayheadKeyframeActions(bpm).Any(a => a.Header.Contains("双向")));
        Assert.IsFalse(t.ToggleSplitAtPlayhead(bpm));

        var line = s.Chart.Lines[0];
        var note = new Note { HitTime = TimeRef.Beat(1) };
        var fake = new PropertyRow("isFake", "假", note.Properties.IsFake, line);
        note.Properties.IsFake.Add(new Keyframe<bool>(TimeRef.Beat(1), true));
        Assert.IsNull(t.SplitAtPlayheadHeader(fake));
        Assert.IsNull(t.SplitKeyframeAtPlayhead(fake));
        Assert.IsFalse(t.SetInValueAtPlayhead(fake, false));
    }

    [TestMethod]
    public void ActiveExpression_ShowsPlainValue()
    {
        var (s, t, rot) = Create();
        s.Execute(new SetExpressionCommand(rot, true, "value + 1"));
        Assert.IsNull(t.SplitKeyframeAtPlayhead(Prop(t, "rotation")));
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(PlainX, CenterY(t, Prop(t, "rotation"))).Zone);
    }
}
