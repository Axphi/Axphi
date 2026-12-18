using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 选择服务 (<see cref="SelectionService"/>): 改关键帧、撤销、重做、取消拖动时选中的关键帧自动换成对应的关键帧;
/// 谱面变化后清理; 选别的东西时取消尺子的选中; note 和关键帧互斥。
/// 120 BPM: 1 拍 = 500ms; 0.1 px/ms => 1 拍 = 50px。
/// </summary>
[TestClass]
public sealed class SelectionServiceTests
{
    private sealed record Env(DocumentSession S, TimelineViewModel T, SelectionService Sel, JudgeLine Line)
    {
        public AnimatedProperty<double> Rotation => Line.Properties.Rotation;
    }

    private static Env Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s, new FakeAudioEngine(), new ManualTime());
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        return new Env(s, t, t.Selection, s.Chart.Lines[0]);
    }

    /// <summary>在旋转上加关键帧 (一步撤销), 返回它们。</summary>
    private static Keyframe<double>[] AddRotationKeys(Env e, params double[] beats)
    {
        var keys = beats.Select(b => new Keyframe<double>(TimeRef.Beat(b), b * 10)).ToArray();
        e.S.Execute(new KeyframesCommand("加关键帧", keys.Select(k => new KeyframeChange(e.Rotation, null, k))));
        return keys;
    }

    private static KeyframeRef Ref(Env e, IKeyframe k) => new(e.Rotation, k);

    private static IKeyframe SelectedSingle(Env e) => e.Sel.Keyframes.Single().Keyframe;

    // ================= 自动跟着换 =================

    [TestMethod]
    public void ChangeValue_ThenUndoRedo_SelectionStaysOnTheCorrespondingKeyframe()
    {
        var e = Create();
        var k = AddRotationKeys(e, 0, 2);
        e.Sel.SelectKeyframes([Ref(e, k[0])]);

        e.T.Playhead.Ms = 0;
        e.T.SetValueAtPlayhead(e.Rotation, "旋转", 45.0);
        var changed = e.Rotation.Keyframes[0];
        Assert.AreNotSame(k[0], changed);
        Assert.AreSame(changed, SelectedSingle(e), "改值: 选择换成新的关键帧");

        Assert.IsTrue(e.S.History.Undo());
        Assert.AreSame(k[0], SelectedSingle(e), "撤销: 选中的仍是这个关键帧 (换回原来的对象)");

        Assert.IsTrue(e.S.History.Redo());
        Assert.AreSame(changed, SelectedSingle(e), "重做: 又换成改过的");
    }

    [TestMethod]
    public void AnyKeyframesCommand_OnlySelectedOnesFollow_UnselectedStayUnselected()
    {
        var e = Create();
        var k = AddRotationKeys(e, 0, 2, 4);
        e.Sel.SelectKeyframes([Ref(e, k[0]), Ref(e, k[2])]);

        // 一条命令同时改三个 (例如缓动面板): 选中的两个跟着换, 没选中的不会被选上
        var eased = k.Select(x => ((IKeyframe)x).WithEasing(Easing.Hold)).ToArray();
        e.S.Execute(new KeyframesCommand("改缓动", k.Select((x, i) => new KeyframeChange(e.Rotation, x, eased[i]))));
        CollectionAssert.AreEquivalent(new[] { eased[0], eased[2] }, e.Sel.Keyframes.Select(r => r.Keyframe).ToArray());

        e.S.History.Undo();
        CollectionAssert.AreEquivalent(new IKeyframe[] { k[0], k[2] }, e.Sel.Keyframes.Select(r => r.Keyframe).ToArray());
    }

    [TestMethod]
    public void DragKeyframe_UndoReselectsTheOriginal_CancelRestoresIt()
    {
        var e = Create();
        var k = AddRotationKeys(e, 2);
        e.T.ExpandLine(e.Line);
        var row = e.T.Rows.OfType<PropertyRow>().First(r => ReferenceEquals(r.Property, e.Rotation));
        double y = row.Top + row.Height / 2 - e.T.ScrollY, x = e.T.MsToX(1000);

        // 拖动 2 拍 (100px) 后松开
        e.T.GraphPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerMoved(x + 50, y, InputModifiers.None);
        e.T.GraphPointerMoved(x + 100, y, InputModifiers.None);
        e.T.GraphPointerReleased(x + 100, y, InputModifiers.None);
        var moved = e.Rotation.Keyframes.Single();
        Assert.AreEqual(TimeRef.Beat(4), moved.Time);
        Assert.AreSame(moved, SelectedSingle(e));

        e.S.History.Undo();
        Assert.AreSame(k[0], SelectedSingle(e), "撤销拖动: 选中原来的关键帧");
        e.S.History.Redo();
        Assert.AreSame(moved, SelectedSingle(e));

        // 拖动中按 Esc: 回滚, 选择回到拖动前的关键帧
        e.T.GraphPointerPressed(e.T.MsToX(2000), y, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerMoved(e.T.MsToX(2000) + 60, y, InputModifiers.None);
        Assert.AreNotSame(moved, SelectedSingle(e), "拖动中选中的是拖动中的关键帧");
        e.T.CancelInteraction();
        Assert.AreSame(moved, e.Rotation.Keyframes.Single());
        Assert.AreSame(moved, SelectedSingle(e));
    }

    [TestMethod]
    public void SetParentKeepingPlacement_SelectedKeyframesFollowTheConvertedOnes_AndBackOnUndo()
    {
        var e = Create();
        var parent = new JudgeLine { Name = "父" };
        e.S.Execute(new AddLineCommand(e.S.Chart, parent));
        parent.Properties.Position.InitialValue = new Vec2(2, 1);
        var key = new Keyframe<Vec2>(TimeRef.Beat(1), new Vec2(1, 1));
        e.S.Execute(new KeyframesCommand("加", [new KeyframeChange(e.Line.Properties.Position, null, key)]));
        e.Sel.SelectKeyframes([new KeyframeRef(e.Line.Properties.Position, key)]);
        e.T.Preferences.ParentingBehavior = ParentingBehavior.KeepPlacement;

        Assert.AreEqual(1, e.T.SetParents([e.Line], parent));
        var converted = e.Line.Properties.Position.Keyframes.Single();
        Assert.AreNotSame(key, converted, "保持位置: 关键帧换算过");
        Assert.AreSame(converted, SelectedSingle(e));

        e.S.History.Undo();
        Assert.AreSame(key, SelectedSingle(e));
    }

    [TestMethod]
    public void UndoAddingASelectedKeyframe_PrunesIt_AndNotifies()
    {
        var e = Create();
        e.T.ExpandLine(e.Line);
        var row = e.T.Rows.OfType<PropertyRow>().First(r => ReferenceEquals(r.Property, e.Rotation));
        e.T.Playhead.Ms = 1000;
        e.T.ToggleKeyframeAtPlayhead(row);
        Assert.HasCount(1, e.Sel.Keyframes, "新加的关键帧被选中");

        int changed = 0;
        e.Sel.Changed += (_, _) => changed++;
        e.S.History.Undo();
        Assert.HasCount(0, e.Sel.Keyframes);
        Assert.AreEqual(1, changed);
    }

    [TestMethod]
    public void UndoSplit_SplitCommandsFollowTheReselectedKeyframe()
    {
        var e = Create();
        var k = AddRotationKeys(e, 1);
        e.Sel.SelectKeyframes([Ref(e, k[0])]);
        Assert.IsTrue(e.T.SplitKeyframesCommand.CanExecute(null));

        e.T.SplitKeyframesCommand.Execute(null);
        Assert.IsTrue(SelectedSingle(e).IsSplit);
        Assert.IsFalse(e.T.SplitKeyframesCommand.CanExecute(null));
        Assert.IsTrue(e.T.UnsplitKeyframesCommand.CanExecute(null));

        int notified = 0;
        e.T.SplitKeyframesCommand.CanExecuteChanged += (_, _) => notified++;
        e.S.History.Undo();
        Assert.AreSame(k[0], SelectedSingle(e));
        Assert.IsGreaterThan(0, notified, "撤销后能不能转双向要刷新");
        Assert.IsTrue(e.T.SplitKeyframesCommand.CanExecute(null));
        Assert.IsFalse(e.T.UnsplitKeyframesCommand.CanExecute(null));
    }

    // ================= 尺子 =================

    [TestMethod]
    public void SelectingSomethingElse_UnselectsTheRuler_RemovedRulerIsUnselected()
    {
        var e = Create();
        Assert.IsTrue(e.T.RulerService.MakeTuplet(0, 1, TupletMode.PerPulse, 3));
        var id = e.S.Chart.Rulers.Rulers.Single(r => !r.IsRoot).Id;
        int rulerChanged = 0;
        e.Sel.RulerChanged += (_, _) => rulerChanged++;

        e.Sel.SelectRuler(id);
        Assert.AreEqual(id, e.Sel.Ruler);
        e.Sel.SelectLine(e.Line, toggle: false);
        Assert.IsNull(e.Sel.Ruler, "选了图层: 尺子取消选中");

        e.Sel.SelectRuler(RulerId.Time);
        Assert.IsNull(e.Sel.Ruler, "毫秒尺不能选");

        e.Sel.SelectRuler(id);
        e.S.History.Undo(); // 撤销生成连音尺
        Assert.IsNull(e.Sel.Ruler);
        Assert.AreEqual(4, rulerChanged);
    }

    // ================= note 和关键帧 =================

    [TestMethod]
    public void SelectingNewNotes_DropsKeyframes_UnlessAdditiveOrAlongsideAMarquee()
    {
        var e = Create();
        var k = AddRotationKeys(e, 0);
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        var b = new Note(NoteKind.Tap, TimeRef.Beat(2));
        e.S.Execute(new AddNotesCommand([(e.Line, a), (e.Line, b)]));

        e.Sel.SelectKeyframes([Ref(e, k[0])]);
        e.Sel.Notes.Set([a], additive: true);
        Assert.HasCount(1, e.Sel.Keyframes, "加选 note: 关键帧保留");
        e.Sel.SelectNotesAlongsideKeyframes([a, b], additive: false);
        Assert.HasCount(1, e.Sel.Keyframes, "框选同时框到关键帧和 note: 两者都保留");
        e.Sel.Notes.Clear();
        e.Sel.Notes.Set([b]);
        Assert.HasCount(0, e.Sel.Keyframes, "不按修饰键选中新的 note: 取消选中关键帧");
    }

    [TestMethod]
    public void ItemNotes_ExcludeNotesWhoseOwnKeyframesAreSelected()
    {
        var e = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        var b = new Note(NoteKind.Tap, TimeRef.Beat(2));
        e.S.Execute(new AddNotesCommand([(e.Line, a), (e.Line, b)]));
        var speed = a.Properties.Speed;
        var key = new Keyframe<double>(TimeRef.Beat(1), 2);
        e.S.Execute(new KeyframesCommand("加", [new KeyframeChange(speed, null, key)]));

        e.Sel.Notes.Set([a, b]);
        e.Sel.SelectKeyframes([new KeyframeRef(speed, key)]);
        Assert.AreSame(b, e.Sel.ItemNotes().Single().Note, "a 只是选中关键帧的主人");
    }
}
