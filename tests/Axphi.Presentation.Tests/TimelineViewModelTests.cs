using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class TimelineViewModelTests
{
    // 120 BPM: 1 拍 = 500ms; 默认缩放 0.1 px/ms => 1 拍 = 50px
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static PropertyRow ExpandAndGet(TimelineViewModel t, string propId)
    {
        var lineRow = t.Rows.OfType<LineRow>().First();
        if (!lineRow.IsExpanded) t.ToggleExpand(lineRow);
        return t.Rows.OfType<PropertyRow>().First(r => r.Id == propId);
    }

    private static double RowCenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    /// <summary>旋转: 第 0、1、2 拍各一个关键帧 (0, 10, 20)。放大 16 倍 (1 拍 = 800px), 展开旋转行。</summary>
    private static (DocumentSession S, TimelineViewModel T, AnimatedProperty<double> Rot, double Y) ThreeRotationKeys()
    {
        var (s, t) = Create();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(0), 0));
        rot.Add(new Keyframe<double>(TimeRef.Beat(1), 10));
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 20));
        s.MarkDirty();
        var row = ExpandAndGet(t, "rotation");
        t.ZoomAt(16, 0);
        return (s, t, rot, RowCenterY(t, row));
    }

    [TestMethod]
    public void DragKeyframeOntoAnother_ReplacesIt_OneUndoStep()
    {
        var (s, t, rot, y) = ThreeRotationKeys();
        double from = t.MsToX(500), to = t.MsToX(1000);
        t.GraphPointerPressed(from, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved((from + to) / 2, y, InputModifiers.None);
        t.GraphPointerMoved(to, y, InputModifiers.None);
        t.GraphPointerReleased(to, y, InputModifiers.None);

        Assert.HasCount(2, rot.Keyframes);
        var (sorted, times) = rot.Resolve(s.Chart.Rulers);
        Assert.AreEqual(1000, times[1], 1e-9);
        Assert.AreEqual(10, sorted[1].Value); // 拖过去的覆盖原来的 20
        Assert.HasCount(1, t.Selection.Keyframes);

        s.History.Undo();
        Assert.HasCount(3, rot.Keyframes);
        CollectionAssert.AreEqual(new[] { 0.0, 10, 20 }, rot.Resolve(s.Chart.Rulers).Keyframes.Select(k => k.Value).ToArray());
    }

    [TestMethod]
    public void SplitKeyframe_EditInValue_Unsplit_ViaContextMenu()
    {
        var (s, t, rot, y) = ThreeRotationKeys();
        double x = t.MsToX(500);
        var actions = t.GraphContextActions(x, y); // 右键: 选中它
        Assert.HasCount(1, t.Selection.Keyframes);
        Assert.IsTrue(actions.Single(a => a.Header == "转为双向关键帧").IsEnabled);
        Assert.IsFalse(actions.Single(a => a.Header == "转为普通关键帧").IsEnabled);
        Assert.IsEmpty(t.GraphContextActions(t.MsToX(250), y)); // 空白处没有菜单

        actions.Single(a => a.Header == "转为双向关键帧").Execute!();
        var k = rot.Resolve(s.Chart.Rulers).Keyframes[1];
        Assert.AreEqual(10.0, k.InValue); // 进入值先取原来的值, 画面不变

        Assert.IsTrue(t.SetSelectedInValue(30.0));
        var time = s.Chart.Rulers;
        Assert.AreEqual(15, rot.Evaluate(250, time), 1e-9);   // 0 → 30 的一半
        Assert.AreEqual(10, rot.Evaluate(500, time), 1e-9);   // 这一时刻起是离开值
        Assert.AreEqual(15, rot.Evaluate(750, time), 1e-9);

        // 游标在双向关键帧上改值: 改的是离开值, 进入值保留
        t.Playhead.Ms = 500;
        t.SetValueAtPlayhead(rot, "旋转", 12.0);
        k = rot.Resolve(time).Keyframes[1];
        Assert.AreEqual(12, k.Value);
        Assert.AreEqual(30.0, k.InValue);

        Assert.IsTrue(t.UnsplitKeyframesCommand.CanExecute(null));
        t.UnsplitKeyframesCommand.Execute(null);
        Assert.IsFalse(rot.Resolve(time).Keyframes[1].IsSplit);
        Assert.AreEqual(6, rot.Evaluate(250, time), 1e-9);

        s.History.Undo();
        Assert.AreEqual(30.0, rot.Resolve(time).Keyframes[1].InValue);
    }

    [TestMethod]
    public void Rows_AudioThenLines_PropertiesWhenExpanded()
    {
        var (s, t) = Create();
        // 新工程音频行默认展开; 先折叠: 音量、BPM、拍号都藏在里面
        Assert.IsTrue(s.Metadata.AudioTrackExpanded);
        Assert.IsTrue(t.Rows[0].IsExpanded);
        t.ToggleExpand(t.Rows[0]);
        Assert.IsFalse(s.Metadata.AudioTrackExpanded);
        Assert.IsInstanceOfType<AudioRow>(t.Rows[0]);
        Assert.IsInstanceOfType<LineRow>(t.Rows[1]);
        Assert.HasCount(2, t.Rows);
        Assert.AreEqual(t.Rows[0].Bottom, t.Rows[1].Top, 1e-9);

        // 展开: 音量 (波形)、BPM、拍号缩进一级, 判定线跟在后面; 展开状态存在工程元数据里
        t.ToggleExpand(t.Rows[0]);
        Assert.IsTrue(s.Metadata.AudioTrackExpanded);
        Assert.IsTrue(t.Rows[0].IsExpanded);
        Assert.IsInstanceOfType<AudioVolumeRow>(t.Rows[1]);
        Assert.AreEqual(TimelineViewModel.BpmRowId, ((PropertyRow)t.Rows[2]).Id);
        Assert.IsInstanceOfType<MeterRow>(t.Rows[3]);
        Assert.IsInstanceOfType<LineRow>(t.Rows[4]);
        Assert.HasCount(5, t.Rows);
        CollectionAssert.AreEqual(new[] { 0, 1, 1, 1, 0 }, t.Rows.Select(r => r.Depth).ToArray());
        Assert.AreEqual(TimelineViewModel.RowHeight, t.Rows[0].Height, 1e-9);
        Assert.AreEqual(TimelineViewModel.AudioVolumeRowHeight, t.Rows[1].Height, 1e-9);
        for (int i = 1; i < t.Rows.Count; i++) Assert.AreEqual(t.Rows[i - 1].Bottom, t.Rows[i].Top, 1e-9);

        // 轨道头: 音量在音量行的第一行, 偏移在音频行
        var l = t.Layout;
        Assert.AreEqual(HeaderZone.AudioOffset, t.HitTestHeader(l.ValueX + 5, RowCenterY(t, t.Rows[0])).Zone);
        Assert.AreEqual(HeaderZone.AudioVolume, t.HitTestHeader(l.ValueX + 5, t.Rows[1].Top + 5 - t.ScrollY).Zone);
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(l.ValueX + 5, t.Rows[1].Bottom - 5 - t.ScrollY).Zone);

        // 再折叠: 都藏起来
        t.ToggleExpand(t.Rows[0]);
        Assert.HasCount(2, t.Rows);

        ExpandAndGet(t, "position");
        // 合法模式也有缩放 (只能 ±100%, 用来翻转)
        CollectionAssert.AreEqual(new[] { "anchor", "position", "scale", "rotation", "opacity", "speed" },
            t.Rows.OfType<PropertyRow>().Where(r => r.Owner is not null).Select(r => r.Id).ToArray());
    }

    [TestMethod]
    public void IllegalMode_ShowsScale()
    {
        var (s, t) = Create();
        s.Chart.IsIllegalMode = true;
        s.MarkDirty();
        ExpandAndGet(t, "position");
        Assert.IsTrue(t.Rows.OfType<PropertyRow>().Any(r => r.Id == "scale"));
    }

    [TestMethod]
    public void ToggleKeyframe_AddsAtPlayheadOnGrid()
    {
        var (s, t) = Create();
        var row = ExpandAndGet(t, "rotation");
        t.Playhead.Ms = 1000; // 拍 2
        t.ToggleKeyframeAtPlayhead(row);
        var k = row.Property.KeyframeList.Single();
        Assert.AreEqual(TimeRef.Beat(2), k.Time);

        t.ToggleKeyframeAtPlayhead(row);
        Assert.HasCount(0, row.Property.KeyframeList);
        s.History.Undo();
        Assert.HasCount(1, row.Property.KeyframeList);
    }

    [TestMethod]
    public void DragKeyframe_SnapsToGridAndIsOneUndo()
    {
        var (s, t) = Create();
        var row = ExpandAndGet(t, "rotation");
        t.Playhead.Ms = 500;
        t.ToggleKeyframeAtPlayhead(row);   // 拍 1, x = 50
        double y = RowCenterY(t, row);

        t.GraphPointerPressed(50, y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = 52; x <= 112; x += 3) t.GraphPointerMoved(x, y, InputModifiers.None);
        t.GraphPointerReleased(112, y, InputModifiers.None);

        // 112px = 1120ms = 2.24 拍, 吸附到 1/4 拍网格 => 2.25 拍
        var k = row.Property.KeyframeList.Single();
        Assert.AreEqual(TimeRef.Beat(2.25), k.Time);
        Assert.AreEqual("移动关键帧", s.History.UndoDescription);
        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(1), row.Property.KeyframeList.Single().Time);
        Assert.AreEqual("添加关键帧", s.History.UndoDescription);
    }

    [TestMethod]
    public void DragKeyframe_AltDisablesSnap_EscRollsBack()
    {
        var (s, t) = Create();
        var row = ExpandAndGet(t, "rotation");
        t.Playhead.Ms = 500;
        t.ToggleKeyframeAtPlayhead(row);
        double y = RowCenterY(t, row);

        t.GraphPointerPressed(50, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(73, y, InputModifiers.Shift);
        Assert.AreEqual(1.46875, row.Property.KeyframeList.Single().Time.Local, 1e-9); // 730ms → 最小单位
        t.CancelInteraction();
        Assert.AreEqual(TimeRef.Beat(1), row.Property.KeyframeList.Single().Time);
        Assert.AreEqual("添加关键帧", s.History.UndoDescription);
        Assert.HasCount(1, t.Selection.Keyframes);
        Assert.AreSame(row.Property.KeyframeList[0], t.Selection.Keyframes.Single().Keyframe);
    }

    [TestMethod]
    public void MultiDrag_KeepsRelativeBeats()
    {
        var (_, t) = Create();
        var row = ExpandAndGet(t, "rotation");
        foreach (double ms in new[] { 500.0, 750 })
        {
            t.Playhead.Ms = ms;
            t.ToggleKeyframeAtPlayhead(row);
        }
        double y = RowCenterY(t, row);
        // 框选两个
        t.GraphPointerPressed(10, y - 8, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(200, y + 8, InputModifiers.None);
        t.GraphPointerReleased(200, y + 8, InputModifiers.None);
        Assert.HasCount(2, t.Selection.Keyframes);

        t.GraphPointerPressed(50, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(100, y, InputModifiers.None);
        t.GraphPointerReleased(50, y, InputModifiers.None);
        CollectionAssert.AreEquivalent(new[] { 2.0, 2.5 }, row.Property.KeyframeList.Select(k => k.Time.Local).ToArray());
    }

    [TestMethod]
    public void Scrub_ChangesInitialValue_OneUndo()
    {
        var (s, t) = Create();
        var row = ExpandAndGet(t, "rotation");
        double y = RowCenterY(t, row);
        double vx = t.Layout.ValueX + 5;
        t.HeaderPointerPressed(vx, y, InputModifiers.None, PointerButton.Left, 1);
        for (int i = 1; i <= 30; i++) t.HeaderPointerMoved(vx + i, y, InputModifiers.None);
        t.HeaderPointerReleased(vx + 30, y, InputModifiers.None);
        Assert.AreEqual(30.0, row.Property.BoxedInitialValue);
        s.History.Undo();
        Assert.AreEqual(0.0, row.Property.BoxedInitialValue);
        Assert.IsFalse(s.History.CanUndo);
    }

    [TestMethod]
    public void SetValue_OnAnimatedProperty_WritesKeyframeAtPlayhead()
    {
        var (_, t) = Create();
        var row = ExpandAndGet(t, "position");
        t.Playhead.Ms = 0;
        t.ToggleKeyframeAtPlayhead(row);
        t.Playhead.Ms = 1000;
        Assert.IsTrue(t.TrySetValueFromText(row, "3, -2"));
        Assert.HasCount(2, row.Property.KeyframeList);
        Assert.IsTrue(t.TrySetValueFromText(row, "5", component: 1)); // 只改 Y
        Assert.AreEqual(new Vec2(3, 5), t.CurrentValue(row));
        Assert.HasCount(2, row.Property.KeyframeList);
        Assert.IsFalse(t.TrySetValueFromText(row, "abc"));
    }

    [TestMethod]
    public void GroupUngroupAndDeleteGroup()
    {
        var (s, t) = Create();
        t.NewLineCommand.Execute(null);
        t.NewLineCommand.Execute(null);
        Assert.HasCount(3, s.Chart.Lines);

        t.SelectAllLayersCommand.Execute(null);
        t.GroupSelectionCommand.Execute(null);
        var group = (LineGroup)s.Chart.Layout.Children.Single();
        Assert.HasCount(3, group.Children);

        t.UngroupCommand.Execute(null);
        Assert.HasCount(3, s.Chart.Layout.Children);
        s.History.Undo();
        Assert.HasCount(1, s.Chart.Layout.Children);

        t.SelectRow(t.Rows.OfType<GroupRow>().Single(), false, false);
        t.DeleteSelectionCommand.Execute(null);
        Assert.HasCount(0, s.Chart.Lines);
        s.History.Undo();
        Assert.HasCount(3, s.Chart.Lines);
        Assert.HasCount(3, ((LineGroup)s.Chart.Layout.Children.Single()).Children);
    }

    [TestMethod]
    public void DragRowIntoGroupAndReorder()
    {
        var (s, t) = Create();
        t.NewLineCommand.Execute(null); // "2", 选中
        t.NewGroupCommand.Execute(null); // 线组, 在判定线 2 之后
        var rows = t.Rows;
        var line1 = rows.OfType<LineRow>().First(r => r.Line.Name == "1");
        var groupRow = rows.OfType<GroupRow>().Single();

        // 把判定线 1 拖进线组 (线组行的中间)
        t.HeaderPointerPressed(t.Layout.NameX(0) + 5, RowCenterY(t, line1), InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(100, RowCenterY(t, groupRow), InputModifiers.None);
        Assert.IsNotNull(t.CurrentDrop?.IntoGroup);
        t.HeaderPointerReleased(100, RowCenterY(t, groupRow), InputModifiers.None);

        Assert.AreSame(groupRow.Group, s.Chart.Layout.FindTrack(line1.Line.Id)!.Parent);
        Assert.AreEqual("移动图层", s.History.UndoDescription);
    }

    [TestMethod]
    public void CannotDropGroupIntoItself()
    {
        var (_, t) = Create();
        t.NewGroupCommand.Execute(null);
        var g = t.Rows.OfType<GroupRow>().Single();
        t.HeaderPointerPressed(t.Layout.NameX(0) + 5, RowCenterY(t, g), InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(100, RowCenterY(t, g), InputModifiers.None);
        Assert.IsNull(t.CurrentDrop);
        t.HeaderPointerReleased(100, RowCenterY(t, g), InputModifiers.None);
    }

    [TestMethod]
    public void Zoom_KeepsAnchorTime()
    {
        var (_, t) = Create();
        double before = t.XToMs(300);
        t.ZoomAt(2, 300);
        Assert.AreEqual(before, t.XToMs(300), 1e-6);
        Assert.AreEqual(0.2, t.PxPerMs, 1e-12);
    }

    [TestMethod]
    public void BeatGrid_LabelsMeasures()
    {
        var (_, t) = Create();
        var grid = t.BeatGrid();
        Assert.IsTrue(grid.Any(g => g.Level == 3 && g.Label == "2" && Math.Abs(g.X - 200) < 1e-6)); // 第 2 小节 (第 4 拍, 4/4)
        Assert.IsTrue(grid.Any(g => g.Level == 2 && g.Label == "1.2" && Math.Abs(g.X - 50) < 1e-6)); // 第 1 小节第 2 拍
        Assert.IsTrue(grid.Any(g => g.Level == 1));                     // 50px/拍: 1/4 细分 12.5px, 画
        Assert.IsFalse(grid.Any(g => g.Level == 0));                    // 1/8 拍只有 6.25px, 不画

        // 放大: 动态加细, 最细到 1/128 小节 (1/32 拍)
        t.ZoomAt(64, 0); // 放到最大 (2 px/ms: 1/32 拍 = 31px)
        Assert.AreEqual(32, t.UnitsPerBeat);
        var fine = t.BeatGrid();
        Assert.IsTrue(fine.Any(g => g.Level == 0));
        double minGap = fine.Zip(fine.Skip(1), (a, b) => b.X - a.X).Min();
        Assert.IsGreaterThanOrEqualTo(TimelineViewModel.MinGridPx - 1e-6, minGap);
        double beatPx = t.PxPerMs * 500;
        Assert.AreEqual(beatPx / 32, minGap, 0.01, "放到最大时画到 1/32 拍");

        // 最小单位固定为 1/32 拍; 细分只有 2 的幂 (三连音靠派生尺子)
        t.Snapper.BeatDivision = 3;
        Assert.AreEqual(4, t.Snapper.BeatDivision);
        Assert.AreEqual(32, t.UnitsPerBeat);
        t.Snapper.BeatDivision = 64;
        Assert.AreEqual(32, t.Snapper.BeatDivision);
    }

    [TestMethod]
    public void BeatGrid_FollowsTimeSignatures()
    {
        var (s, t) = Create();
        // 0 拍起 3/4, 第 3 小节 (第 6 拍) 起 6/8
        s.Chart.Meters.SetPoints([new MeterPoint(0, new TimeSignature(3, 4)), new MeterPoint(6, new TimeSignature(6, 8))]);
        s.MarkDirty();
        var grid = t.BeatGrid();
        double[] bars = grid.Where(g => g.Level == 3).Select(g => Math.Round(g.X / 50, 6)).ToArray(); // 以拍计
        CollectionAssert.IsSubsetOf(new double[] { 0, 3, 6, 9, 12, 15 }, bars);
        Assert.IsFalse(bars.Contains(4), "3/4 的小节线不在第 4 拍");
        Assert.IsTrue(grid.Any(g => g.Level == 3 && g.Label == "3" && Math.Abs(g.X - 300) < 1e-6));
        Assert.IsTrue(grid.Any(g => g.Level == 3 && g.Label == "4" && Math.Abs(g.X - 450) < 1e-6));
        // 6/8: 每个八分音符 (半拍 = 25px) 一条拍线
        Assert.IsTrue(grid.Any(g => g.Level == 2 && Math.Abs(g.X - 325) < 1e-6 && g.Label is null));
        // 拍号不改变时间
        Assert.AreEqual(3000, s.Chart.Rulers.ToMs(TimeRef.Beat(6)), 1e-9);
        Assert.AreEqual("小节 1.1 · 拍 0", t.PlayheadBeat);
        t.Playhead.Ms = 3250; // 第 6.5 拍: 第 3 小节第 2 个八分音符
        Assert.AreEqual("小节 3.2 · 拍 6+1/2", t.PlayheadBeat);
    }

    [TestMethod]
    public void Playhead_IsDiscrete_UnlessFree_PlaybackContinuous_QuantizedOnPause()
    {
        var (s, t) = Create();
        // 拖动时间尺: 落在 1/32 拍 (15.625ms) 上
        t.RulerPointerPressed(73.3, InputModifiers.None);
        t.RulerPointerReleased();
        Assert.AreEqual(734.375, t.Playhead.Ms, 1e-9);
        Assert.AreEqual(TimeRef.Beat(1.46875), t.Grid.PlayheadTimeRef());

        // 自由游标: 按毫秒
        t.Grid.FreePlayhead = true;
        t.RulerPointerPressed(73.3, InputModifiers.None);
        t.RulerPointerReleased();
        Assert.AreEqual(733, t.Playhead.Ms, 1e-9);
        // 关掉自由游标: 落回最近的单位
        t.Grid.FreePlayhead = false;
        Assert.AreEqual(734.375, t.Playhead.Ms, 1e-9);

        // 冻结 (BPM=0) 区间里拍子分不出时刻: 按毫秒
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(5000), 0));
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(10000), 120));
        s.MarkDirty();
        Assert.AreEqual(7001, t.Grid.QuantizeTime(7000.6), 1e-9);
    }

    [TestMethod]
    public void Snapper_FreePlacementInsideFreezeUsesMs()
    {
        var s = new DocumentSession();
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(5000), 0));
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(10000), 120));
        var r = TimePlacement.Free(7000, s.Chart.Rulers);
        Assert.AreEqual(TimeRef.Ms(7000), r);
        Assert.AreEqual(RulerId.Beat, TimePlacement.Free(3000, s.Chart.Rulers).Ruler);
    }

    [TestMethod]
    public void TimeFormat_Beats()
    {
        Assert.AreEqual("12+1/4", TimeFormat.Beat(12.25));
        Assert.AreEqual("3+2/3", TimeFormat.Beat(3 + 2.0 / 3));
        Assert.AreEqual("7", TimeFormat.Beat(7.0000000001));
        Assert.AreEqual("01:05.250", TimeFormat.Clock(65250));
    }

    [TestMethod]
    public void ValueFormat_Vec2Variants()
    {
        var cur = new Vec2(1, 2);
        Assert.IsTrue(ValueFormat.TryParse(typeof(Vec2), "3 4", cur, out var a));
        Assert.AreEqual(new Vec2(3, 4), a);
        Assert.IsTrue(ValueFormat.TryParse(typeof(Vec2), ", 9", cur, out var b));
        Assert.AreEqual(new Vec2(1, 9), b);
        Assert.IsTrue(ValueFormat.TryParse(typeof(double), "+=5", 10.0, out var c));
        Assert.AreEqual(15.0, c);
        Assert.IsFalse(ValueFormat.TryParse(typeof(Vec2), "1,2,3", cur, out _));
    }
}
