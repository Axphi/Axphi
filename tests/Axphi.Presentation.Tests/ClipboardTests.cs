using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>假的系统剪贴板 (两个"进程"共用一个就相当于跨进程复制)。</summary>
internal sealed class FakeClipboard : IClipboardService
{
    public string? Text { get; set; }
    public bool Fail { get; set; }

    public Task<string?> GetTextAsync() => Task.FromResult(Text);

    public Task<bool> SetTextAsync(string text)
    {
        if (Fail) return Task.FromResult(false);
        Text = text;
        return Task.FromResult(true);
    }
}

[TestClass]
public sealed class ClipboardTests
{
    private sealed record Env(DocumentSession S, TimelineViewModel T, NoteSelection Notes, LineEditorViewModel Editor, ClipboardController C)
    {
        public Chart Chart => S.Chart;
    }

    private static Env Create(FakeClipboard clipboard, double bpm = 120)
    {
        var s = new DocumentSession();
        s.Chart.Tempo.InitialBpm = bpm;
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        var notes = t.Notes; // 同一份选择 (应用里时间线、预览、判定线编辑区、剪贴板共用)
        var editor = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, notes);
        return new Env(s, t, notes, editor, new ClipboardController(s, t.Grid, t.Selection, t, notes, editor, clipboard));
    }

    private static JudgeLine AddLine(Env e, string name, LineGroup? group = null)
    {
        var line = new JudgeLine { Name = name };
        e.Chart.AddLine(line, group);
        e.S.NotifyViewStateChanged();
        return line;
    }

    // ================= 图层 =================

    [TestMethod]
    public async Task CopyLayers_PasteIntoOtherProcess_NewIds_ParentsRemapped_InsertedAfterSelection()
    {
        var clipboard = new FakeClipboard();
        var a = Create(clipboard);
        var outside = a.Chart.Lines[0];
        var parent = AddLine(a, "父");
        var child = AddLine(a, "子");
        parent.ParentId = outside.Id;
        child.ParentId = parent.Id;
        parent.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(1)));
        a.T.Selection.SelectLine(parent, toggle: false);
        a.T.Selection.SelectLine(child, toggle: true);

        await a.C.CopyCommand.ExecuteAsync(null);
        Assert.IsTrue(ClipboardPayload.LooksLikePayload(clipboard.Text));

        var b = Create(clipboard);
        var first = b.Chart.Lines[0];
        var last = AddLine(b, "最后");
        b.T.Selection.SelectLine(first, toggle: false);
        await b.C.PasteCommand.ExecuteAsync(null);

        Assert.HasCount(4, b.Chart.Lines);
        var order = b.Chart.Layout.Children.OfType<LineTrack>().Select(t => b.Chart.FindLine(t.LineId)!.Name).ToList();
        CollectionAssert.AreEqual(new[] { "1", "父", "子", "最后" }, order, "插在选中项之后");
        var p = b.Chart.Lines.Single(l => l.Name == "父");
        var c = b.Chart.Lines.Single(l => l.Name == "子");
        Assert.AreNotEqual(parent.Id, p.Id);
        Assert.IsNull(p.ParentId, "复制范围外的父级丢掉");
        Assert.AreEqual(p.Id, c.ParentId);
        Assert.HasCount(1, p.Notes);
        Assert.AreNotEqual(parent.Notes[0].Id, p.Notes[0].Id);
        CollectionAssert.AreEquivalent(new[] { p, c }, b.T.Selection.Lines.ToList(), "粘贴后选中新图层");

        Assert.AreEqual("粘贴图层", b.S.History.UndoDescription);
        b.S.History.Undo();
        CollectionAssert.AreEqual(new[] { first, last }, b.Chart.Lines.ToList());
        Assert.HasCount(2, b.Chart.Layout.Children);
    }

    [TestMethod]
    public async Task CopyGroup_PastesGroupStructure()
    {
        var clipboard = new FakeClipboard();
        var a = Create(clipboard);
        var group = new LineGroup { Name = "组" };
        a.Chart.Layout.Add(group);
        AddLine(a, "甲", group);
        AddLine(a, "乙", group);
        a.T.Selection.SelectNodes([group]);
        await a.C.CopyCommand.ExecuteAsync(null);

        var b = Create(clipboard);
        await b.C.PasteCommand.ExecuteAsync(null);
        var g = b.Chart.Layout.Children.OfType<LineGroup>().Single();
        Assert.AreEqual("组", g.Name);
        CollectionAssert.AreEqual(new[] { "甲", "乙" },
            g.Children.OfType<LineTrack>().Select(t => b.Chart.FindLine(t.LineId)!.Name).ToList());
        Assert.AreSame(g, b.T.Selection.Nodes.Single());

        b.S.History.Undo();
        Assert.HasCount(1, b.Chart.Lines);
        Assert.IsEmpty(b.Chart.Layout.Children.OfType<LineGroup>());
    }

    [TestMethod]
    public void Duplicate_InsertsCopyAfter_KeepsExternalParent_DoesNotTouchClipboard()
    {
        var clipboard = new FakeClipboard { Text = "别的东西" };
        var e = Create(clipboard);
        var root = e.Chart.Lines[0];
        var line = AddLine(e, "子");
        var tail = AddLine(e, "尾");
        line.ParentId = root.Id;
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(1), 45));
        e.T.Selection.SelectLine(line, toggle: false);

        Assert.IsTrue(e.C.DuplicateCommand.CanExecute(null));
        e.C.DuplicateCommand.Execute(null);

        Assert.AreEqual("别的东西", clipboard.Text);
        Assert.HasCount(4, e.Chart.Lines);
        var copy = e.T.Selection.Lines.Single();
        Assert.AreNotSame(line, copy);
        Assert.AreEqual("子1", copy.Name, "重复出来的重新编号");
        Assert.AreEqual(root.Id, copy.ParentId, "原地重复时保留父级");
        Assert.AreEqual(45.0, copy.Properties.Rotation.Keyframes.Single().Value);
        Assert.AreNotSame(line.Properties.Rotation.Keyframes[0], copy.Properties.Rotation.Keyframes[0]);
        Assert.AreEqual(2, e.Chart.Layout.IndexOf(e.Chart.Layout.FindTrack(copy.Id)!));
        Assert.AreEqual(3, e.Chart.Layout.IndexOf(e.Chart.Layout.FindTrack(tail.Id)!));

        Assert.AreEqual("重复图层", e.S.History.UndoDescription);
        e.S.History.Undo();
        Assert.HasCount(3, e.Chart.Lines);
    }

    [TestMethod]
    public void Duplicate_DisabledWithoutLayerSelection()
    {
        var e = Create(new FakeClipboard());
        Assert.IsFalse(e.C.DuplicateCommand.CanExecute(null));
        e.T.Selection.SelectLine(e.Chart.Lines[0], toggle: false);
        Assert.IsTrue(e.C.DuplicateCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task CutLayers_RemovesThem_OneUndoStep()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var line = AddLine(e, "剪我");
        e.T.Selection.SelectLine(line, toggle: false);

        await e.C.CutCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Layers, ClipboardPayload.TryParse(clipboard.Text)!.Kind);
        Assert.IsNull(e.Chart.FindLine(line.Id));
        Assert.AreEqual("剪切图层", e.S.History.UndoDescription);

        e.S.History.Undo();
        Assert.AreSame(line, e.Chart.FindLine(line.Id));
    }

    [TestMethod]
    public async Task Cut_WhenClipboardFails_DeletesNothing()
    {
        var e = Create(new FakeClipboard { Fail = true });
        var line = e.Chart.Lines[0];
        e.T.Selection.SelectLine(line, toggle: false);
        await e.C.CutCommand.ExecuteAsync(null);
        Assert.AreSame(line, e.Chart.FindLine(line.Id));
        Assert.IsFalse(e.S.History.CanUndo);
    }

    [TestMethod]
    public async Task Paste_ForeignText_DoesNothing()
    {
        var e = Create(new FakeClipboard { Text = "随便一段文字" });
        await e.C.PasteCommand.ExecuteAsync(null);
        Assert.IsFalse(e.S.History.CanUndo);
    }

    // ================= 关键帧 =================

    [TestMethod]
    public async Task PasteKeyframes_AtPlayhead_BeatsStayBeats_MsStayMs_Upserts()
    {
        var clipboard = new FakeClipboard();
        var a = Create(clipboard); // 120 BPM
        var src = a.Chart.Lines[0];
        var k0 = new Keyframe<double>(TimeRef.Beat(2), 10, new PresetEasing(EasingPreset.SineIn)); // 1000ms
        var k1 = new Keyframe<double>(TimeRef.Ms(1500), 20);
        src.Properties.Rotation.Add(k0);
        src.Properties.Rotation.Add(k1);
        a.T.Selection.SelectKeyframes([new KeyframeRef(src.Properties.Rotation, k0), new KeyframeRef(src.Properties.Rotation, k1)]);
        await a.C.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Keyframes, ClipboardPayload.TryParse(clipboard.Text)!.Kind);

        var b = Create(clipboard, bpm: 60); // 1 拍 = 1000ms
        var dst = b.Chart.Lines[0];
        var existing = new Keyframe<double>(TimeRef.Beat(3), 99);
        var other = new Keyframe<double>(TimeRef.Beat(10), 5);
        dst.Properties.Rotation.Add(existing);
        dst.Properties.Rotation.Add(other);
        b.T.Selection.SelectLine(dst, toggle: false);
        b.T.Playhead.Ms = 3000; // 拍 3

        await b.C.PasteCommand.ExecuteAsync(null);

        var (kfs, times) = dst.Properties.Rotation.Resolve(b.Chart.Rulers);
        Assert.HasCount(3, kfs, "拍 3 上原有的关键帧被替换");
        Assert.AreEqual(3000, times[0], 1e-6);
        Assert.AreEqual(10.0, kfs[0].Value);
        Assert.AreEqual(new PresetEasing(EasingPreset.SineIn), kfs[0].Easing);
        Assert.AreEqual(RulerId.Beat, kfs[0].Time.Ruler);
        Assert.AreEqual(3500, times[1], 1e-6, "毫秒时间按毫秒偏移 (500ms)");
        Assert.AreEqual(TimeRef.Ms(3500), kfs[1].Time);
        Assert.AreSame(other, kfs[2]);
        Assert.IsTrue(b.T.IsLineExpanded(dst));
        Assert.HasCount(2, b.T.Selection.Keyframes);

        Assert.AreEqual("粘贴关键帧", b.S.History.UndoDescription);
        b.S.History.Undo();
        CollectionAssert.AreEquivalent(new[] { existing, other }, dst.Properties.Rotation.Keyframes.ToList());
    }

    [TestMethod]
    public async Task PasteKeyframes_NothingSelected_GoesBackToSourceLine()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var line = e.Chart.Lines[0];
        var k = new Keyframe<Vec2>(TimeRef.Beat(0), new Vec2(1, 1));
        line.Properties.Position.Add(k);
        e.T.Selection.SelectKeyframes([new KeyframeRef(line.Properties.Position, k)]);
        await e.C.CopyCommand.ExecuteAsync(null);

        e.T.Selection.ClearLayers();
        e.T.Selection.ClearKeyframes();
        e.T.Playhead.Ms = 1000;
        await e.C.PasteCommand.ExecuteAsync(null);

        var (kfs, times) = line.Properties.Position.Resolve(e.Chart.Rulers);
        Assert.HasCount(2, kfs);
        Assert.AreEqual(1000, times[1], 1e-6);
        Assert.AreEqual(new Vec2(1, 1), kfs[1].Value);
    }

    [TestMethod]
    public async Task PasteKeyframes_SingleSource_IntoEverySelectedLine()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var a = e.Chart.Lines[0];
        var b = AddLine(e, "B");
        var c = AddLine(e, "C");
        var k = new Keyframe<double>(TimeRef.Beat(0), 0.5);
        a.Properties.Opacity.Add(k);
        e.T.Selection.SelectKeyframes([new KeyframeRef(a.Properties.Opacity, k)]);
        await e.C.CopyCommand.ExecuteAsync(null);

        e.T.Selection.ClearKeyframes();
        e.T.Selection.SelectLine(b, toggle: false);
        e.T.Selection.SelectLine(c, toggle: true);
        await e.C.PasteCommand.ExecuteAsync(null);

        Assert.AreEqual(0.5, b.Properties.Opacity.Keyframes.Single().Value);
        Assert.AreEqual(0.5, c.Properties.Opacity.Keyframes.Single().Value);
        Assert.HasCount(1, a.Properties.Opacity.Keyframes);

        e.S.History.Undo();
        Assert.IsFalse(b.Properties.Opacity.IsAnimated);
        Assert.IsFalse(c.Properties.Opacity.IsAnimated);
    }

    [TestMethod]
    public async Task PasteBpmKeyframes_GoToTempo()
    {
        var clipboard = new FakeClipboard();
        var a = Create(clipboard);
        var k = new TempoKeyframe(TimeRef.Beat(4), 200);
        a.Chart.Tempo.AddKeyframe(k);
        a.T.Selection.SelectKeyframes([new KeyframeRef(a.Chart.TempoProperty, k)]);
        await a.C.CopyCommand.ExecuteAsync(null);

        var b = Create(clipboard, bpm: 60);
        b.T.Playhead.Ms = 2000; // 拍 2
        await b.C.PasteCommand.ExecuteAsync(null);

        var pasted = b.Chart.Tempo.Keyframes.Single();
        Assert.AreEqual(200, pasted.Bpm);
        Assert.AreEqual(2, b.Chart.Rulers.ToBeat(pasted.Time), 1e-6);
        Assert.IsTrue(pasted.Time.Ruler.IsRoot);

        b.S.History.Undo();
        Assert.IsEmpty(b.Chart.Tempo.Keyframes);
    }

    [TestMethod]
    public async Task PasteBpmKeyframes_KeepCurveSettings()
    {
        var clipboard = new FakeClipboard();
        var a = Create(clipboard);
        var curve = new Core.Animation.PresetEasing(Core.Animation.EasingPreset.SineOut);
        var k1 = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = curve, Steps = 24, Blend = 0.4 };
        var k2 = new TempoKeyframe(TimeRef.Beat(8), 180);
        a.Chart.Tempo.SetKeyframes([k1, k2]);
        a.T.Selection.SelectKeyframes([new KeyframeRef(a.Chart.TempoProperty, k1), new KeyframeRef(a.Chart.TempoProperty, k2)]);
        await a.C.CopyCommand.ExecuteAsync(null);

        var b = Create(clipboard);
        b.T.Playhead.Ms = 1000; // 拍 2
        await b.C.PasteCommand.ExecuteAsync(null);

        var pasted = b.Chart.Tempo.Keyframes.OrderBy(k => b.Chart.Rulers.ToMs(k.Time)).ToList();
        Assert.AreEqual(curve, pasted[0].Easing);
        Assert.AreEqual(24, pasted[0].Steps);
        Assert.AreEqual(0.4, pasted[0].Blend);
        Assert.AreEqual(Core.Animation.Easing.Hold, pasted[1].Easing);
        var ramp = b.Chart.Tempo.Ramps.Single();
        Assert.AreEqual(2, ramp.StartBeat, 1e-9);
        Assert.AreEqual(6, ramp.EndBeat, 1e-9);
    }

    [TestMethod]
    public async Task CutKeyframes_RemovesThem()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var line = e.Chart.Lines[0];
        var k = new Keyframe<double>(TimeRef.Beat(1), 30);
        line.Properties.Rotation.Add(k);
        e.T.Selection.SelectKeyframes([new KeyframeRef(line.Properties.Rotation, k)]);

        await e.C.CutCommand.ExecuteAsync(null);
        Assert.IsFalse(line.Properties.Rotation.IsAnimated);
        Assert.AreEqual(ClipboardKind.Keyframes, ClipboardPayload.TryParse(clipboard.Text)!.Kind);
        e.S.History.Undo();
        Assert.AreSame(k, line.Properties.Rotation.Keyframes.Single());
    }

    // ================= note =================

    [TestMethod]
    public async Task CopyNotes_HasPriority_PasteOntoActiveLineAtPlayhead()
    {
        var clipboard = new FakeClipboard();
        var a = Create(clipboard);
        var line = a.Chart.Lines[0];
        var n1 = new Note(NoteKind.Tap, TimeRef.Beat(4));
        var n2 = new Note(NoteKind.Hold, TimeRef.Beat(5)) { HoldEnd = TimeRef.Beat(7) };
        line.AddNote(n1);
        line.AddNote(n2);
        a.S.MarkDirty();
        a.T.Selection.SelectLine(line, toggle: false); // 也选了图层, 但 note 优先
        a.Notes.Set([n1, n2]);
        await a.C.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Notes, ClipboardPayload.TryParse(clipboard.Text)!.Kind);

        var b = Create(clipboard);
        var target = AddLine(b, "目标");
        b.T.Selection.SelectLine(target, toggle: false);
        Assert.AreSame(target, b.Editor.ActiveLine);
        b.T.Playhead.Ms = 500; // 拍 1
        await b.C.PasteCommand.ExecuteAsync(null);

        Assert.HasCount(2, target.Notes);
        var hold = target.Notes.Single(n => n.Properties.Kind.InitialValue == NoteKind.Hold);
        Assert.AreEqual(500, b.Chart.Rulers.ToMs(target.Notes.Single(n => n != hold).HitTime), 1e-6);
        Assert.AreEqual(2, b.Chart.Rulers.ToBeat(hold.HitTime), 1e-6);
        Assert.AreEqual(4, b.Chart.Rulers.ToBeat(hold.HoldEnd!.Value), 1e-6);
        CollectionAssert.AreEquivalent(target.Notes.ToList(), b.Notes.Items.ToList(), "粘贴后选中新 note");

        Assert.AreEqual("粘贴 note", b.S.History.UndoDescription);
        b.S.History.Undo();
        Assert.IsEmpty(target.Notes);
    }

    [TestMethod]
    public async Task CutNotes_RemovesThem_OneUndoStep()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var line = e.Chart.Lines[0];
        var n = new Note(NoteKind.Flick, TimeRef.Beat(2));
        line.AddNote(n);
        e.S.MarkDirty();
        e.Notes.Set([n]);

        await e.C.CutCommand.ExecuteAsync(null);
        Assert.IsEmpty(line.Notes);
        Assert.AreEqual(0, e.Notes.Count);
        Assert.AreEqual("剪切 note", e.S.History.UndoDescription);
        e.S.History.Undo();
        Assert.AreSame(n, line.Notes.Single());

        // 剪切的 note 可以粘回来
        e.T.Playhead.Ms = 0;
        await e.C.PasteCommand.ExecuteAsync(null);
        Assert.HasCount(2, line.Notes);
    }

    // ================= 多个图层的关键帧 (同 AE) =================

    private static double CenterY(Env e, TimelineRow row) => row.Top + row.Height / 2 - e.T.ScrollY;

    private static PropertyRow PropRow(Env e, JudgeLine line, string id) =>
        e.T.Rows.OfType<PropertyRow>().First(r => ReferenceEquals(r.Owner, line) && r.NoteOwner is null && r.Id == id);

    /// <summary>A 的旋转 (第 1、2 拍) 和 B 的不透明度 (第 3 拍) 有关键帧; 两条线都展开。</summary>
    private static (Env E, JudgeLine A, JudgeLine B) TwoAnimatedLayers(FakeClipboard clipboard)
    {
        var e = Create(clipboard);
        var a = e.Chart.Lines[0];
        var b = AddLine(e, "B");
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(1), 10));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(2), 20));
        b.Properties.Opacity.Add(new Keyframe<double>(TimeRef.Beat(3), 0.25));
        e.S.MarkDirty();
        e.T.ExpandLine(a);
        e.T.ExpandLine(b);
        return (e, a, b);
    }

    /// <summary>像用户一样: 单击 A 的一个关键帧, Shift+单击其余的 (选中关键帧也选中它们的图层)。</summary>
    private static void ClickSelectAll(Env e, JudgeLine a, JudgeLine b)
    {
        double ya = CenterY(e, PropRow(e, a, "rotation")), yb = CenterY(e, PropRow(e, b, "opacity"));
        var clicks = new[] { (e.T.MsToX(500), ya, InputModifiers.None), (e.T.MsToX(1000), ya, InputModifiers.Shift), (e.T.MsToX(1500), yb, InputModifiers.Shift) };
        foreach (var (x, y, m) in clicks)
        {
            e.T.GraphPointerPressed(x, y, m, PointerButton.Left, 1);
            e.T.GraphPointerReleased(x, y, m);
        }
        Assert.HasCount(3, e.T.Selection.Keyframes);
    }

    [TestMethod]
    public async Task PasteKeyframes_FromTwoLayers_SameLayersSelected_EachPastesBackAtPlayhead_OneUndo()
    {
        var clipboard = new FakeClipboard();
        var (e, a, b) = TwoAnimatedLayers(clipboard);
        ClickSelectAll(e, a, b);
        CollectionAssert.AreEquivalent(new[] { a, b }, e.T.Selection.Lines.ToList(), "选中关键帧也选中了图层");
        await e.C.CopyCommand.ExecuteAsync(null);
        StringAssert.Contains(clipboard.Text, "\"layers\"");

        e.T.Playhead.Ms = 4000; // 第 8 拍
        int undo = e.S.History.UndoCount;
        await e.C.PasteCommand.ExecuteAsync(null);

        Assert.AreEqual(undo + 1, e.S.History.UndoCount, "一步撤销");
        var (ra, ta) = a.Properties.Rotation.Resolve(e.Chart.Rulers);
        CollectionAssert.AreEqual(new[] { 500.0, 1000, 4000, 4500 }, ta.ToArray(), "最早的关键帧落在游标上, 其余保持相对时间");
        Assert.AreEqual(20.0, ra[3].Value);
        var (rb, tb) = b.Properties.Opacity.Resolve(e.Chart.Rulers);
        CollectionAssert.AreEqual(new[] { 1500.0, 5000 }, tb.ToArray(), "B 的关键帧粘回 B (相对 A 最早的关键帧偏移 1000ms)");
        Assert.AreEqual(0.25, rb[1].Value);
        Assert.IsFalse(a.Properties.Opacity.IsAnimated);
        Assert.IsFalse(b.Properties.Rotation.IsAnimated);
        Assert.HasCount(3, e.T.Selection.Keyframes, "粘贴的关键帧选中");
        CollectionAssert.AreEquivalent(new[] { a, b }, e.T.Selection.Lines.ToList());

        e.S.History.Undo();
        Assert.HasCount(2, a.Properties.Rotation.Keyframes);
        Assert.HasCount(1, b.Properties.Opacity.Keyframes);
    }

    [TestMethod]
    public async Task PasteKeyframes_FromTwoLayers_OtherLayersSelected_MappedByStackingOrder()
    {
        var clipboard = new FakeClipboard();
        var (e, a, b) = TwoAnimatedLayers(clipboard);
        var c = AddLine(e, "C");
        var d = AddLine(e, "D");
        ClickSelectAll(e, a, b);
        await e.C.CopyCommand.ExecuteAsync(null);

        // 选中的顺序和叠放顺序相反: 仍按叠放顺序 (从上到下) 对应 A → C, B → D
        e.T.Selection.SelectLine(d, toggle: false);
        e.T.Selection.SelectLine(c, toggle: true);
        e.T.Playhead.Ms = 0;
        await e.C.PasteCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { 10.0, 20 }, c.Properties.Rotation.Keyframes.Select(k => k.Value).ToArray());
        Assert.AreEqual(0.25, d.Properties.Opacity.Keyframes.Single().Value);
        Assert.IsFalse(c.Properties.Opacity.IsAnimated);
        Assert.IsFalse(d.Properties.Rotation.IsAnimated);
        Assert.HasCount(2, a.Properties.Rotation.Keyframes, "来源不变");
    }

    [TestMethod]
    public async Task PasteKeyframes_FromTwoLayers_FewerLayersSelected_ExtraSourcesDropped()
    {
        var clipboard = new FakeClipboard();
        var (e, a, b) = TwoAnimatedLayers(clipboard);
        var c = AddLine(e, "C");
        ClickSelectAll(e, a, b);
        await e.C.CopyCommand.ExecuteAsync(null);

        e.T.Selection.SelectLine(c, toggle: false);
        await e.C.PasteCommand.ExecuteAsync(null);
        Assert.HasCount(2, c.Properties.Rotation.Keyframes, "第一个来源 (A) → C");
        Assert.IsFalse(c.Properties.Opacity.IsAnimated, "B 的关键帧没有对应的图层, 不粘 (不会混进 C)");
    }

    [TestMethod]
    public async Task PasteKeyframes_SelectedPropertyTakesPriority_EvenWithDifferentName()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var a = e.Chart.Lines[0];
        var b = AddLine(e, "B");
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(1), 0.75));
        e.S.MarkDirty();
        e.T.ExpandLine(a);
        e.T.ExpandLine(b);
        e.T.SelectProperty(PropRow(e, a, "rotation"), toggle: false);
        Assert.HasCount(1, e.T.Selection.Keyframes, "单击属性名选中它的关键帧");
        await e.C.CopyCommand.ExecuteAsync(null);

        e.T.SelectProperty(PropRow(e, b, "opacity"), toggle: false);
        e.T.Playhead.Ms = 2000;
        await e.C.PasteCommand.ExecuteAsync(null);

        Assert.AreEqual(0.75, b.Properties.Opacity.Keyframes.Single().Value, "粘到选中的属性");
        Assert.AreEqual(2000, e.Chart.Rulers.ToMs(b.Properties.Opacity.Keyframes.Single().Time), 1e-6);
        Assert.IsFalse(b.Properties.Rotation.IsAnimated);
        Assert.HasCount(1, a.Properties.Rotation.Keyframes);
    }

    [TestMethod]
    public async Task PasteKeyframes_OldPayloadWithoutLayerOrder_StillPastes()
    {
        var clipboard = new FakeClipboard();
        var (e, a, b) = TwoAnimatedLayers(clipboard);
        ClickSelectAll(e, a, b);
        await e.C.CopyCommand.ExecuteAsync(null);
        var json = System.Text.Json.Nodes.JsonNode.Parse(clipboard.Text!)!.AsObject();
        Assert.IsTrue(json.Remove("layers"));
        clipboard.Text = json.ToJsonString();
        var old = ClipboardPayload.TryParse(clipboard.Text);
        Assert.IsNotNull(old);
        CollectionAssert.AreEquivalent(new[] { a.Id, b.Id }, old.KeyframeSourceLayers.ToArray());

        e.T.Playhead.Ms = 4000;
        await e.C.PasteCommand.ExecuteAsync(null);
        Assert.HasCount(4, a.Properties.Rotation.Keyframes);
        Assert.HasCount(2, b.Properties.Opacity.Keyframes);
    }

    // ================= 重复图层的编号 =================

    [TestMethod]
    public void NextDuplicateName_TrailingNumberPlusOne_PerPrefix()
    {
        Assert.AreEqual("25", ClipboardController.NextDuplicateName("24", ["24"]));
        Assert.AreEqual("31", ClipboardController.NextDuplicateName("24", ["24", "25", "30", "x31", "aaaa40"]), "纯数字的名字: 同新建判定线的编号");
        Assert.AreEqual("aaaa1", ClipboardController.NextDuplicateName("aaaa", ["aaaa"]), "没有数字算 0");
        Assert.AreEqual("aaaa2", ClipboardController.NextDuplicateName("aaaa", ["aaaa", "aaaa1"]));
        Assert.AreEqual("aaaa3", ClipboardController.NextDuplicateName("aaaa1", ["aaaa", "aaaa1", "aaaa2", "bbbb9", "aaa7"]), "前缀不同的不算");
        Assert.AreEqual("空对象线 4", ClipboardController.NextDuplicateName("空对象线 3", ["空对象线 1", "空对象线 3", "空对象线"]));
        Assert.AreEqual("008", ClipboardController.NextDuplicateName("007", ["007", "3"]), "前导 0 保持位数");
        Assert.AreEqual("1", ClipboardController.NextDuplicateName("", [""]));
        Assert.AreEqual("99999999999999999999999", ClipboardController.NextDuplicateName("99999999999999999999998", ["99999999999999999999998"]), "很长的数字也行");
    }

    [TestMethod]
    public void Duplicate_RenumbersCopies_DistinctWithinOneCtrlD()
    {
        var e = Create(new FakeClipboard());
        var root = e.Chart.Lines[0];
        root.Name = "24";
        for (int i = 25; i <= 30; i++) AddLine(e, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var a = AddLine(e, "aaaa");
        var nul = AddLine(e, "空对象线 2");

        e.T.Selection.SelectLine(root, toggle: false);
        e.C.DuplicateCommand.Execute(null);
        Assert.AreEqual("31", e.T.Selection.Lines.Single().Name, "\"24\" → 已有 25~30 → 31");

        e.T.Selection.SelectLine(a, toggle: false);
        e.C.DuplicateCommand.Execute(null);
        var a1 = e.T.Selection.Lines.Single();
        Assert.AreEqual("aaaa1", a1.Name);
        e.T.Selection.SelectLine(a, toggle: false);
        e.C.DuplicateCommand.Execute(null);
        Assert.AreEqual("aaaa2", e.T.Selection.Lines.Single().Name, "再重复 aaaa");

        // 一次重复多条: 各自编号, 互不相同
        e.T.Selection.SelectLine(a, toggle: false);
        e.T.Selection.SelectLine(a1, toggle: true);
        e.T.Selection.SelectLine(nul, toggle: true);
        e.C.DuplicateCommand.Execute(null);
        CollectionAssert.AreEquivalent(new[] { "aaaa3", "aaaa4", "空对象线 3" }, e.T.Selection.Lines.Select(l => l.Name).ToArray());
        Assert.AreEqual("aaaa", a.Name, "原来的线不改名");
        Assert.AreEqual("重复图层", e.S.History.UndoDescription);
        e.S.History.Undo();
        Assert.IsFalse(e.Chart.Lines.Any(l => l.Name is "aaaa3" or "aaaa4" or "空对象线 3"), "一步撤销");
    }

    [TestMethod]
    public void Duplicate_Group_RenumbersGroupAndLinesInside()
    {
        var e = Create(new FakeClipboard());
        var group = new LineGroup { Name = "线组 1" };
        e.Chart.Layout.Add(group);
        var x = AddLine(e, "x", group);
        e.T.Selection.SelectNodes([group]);
        e.C.DuplicateCommand.Execute(null);
        var copy = (LineGroup)e.T.Selection.Nodes.Single();
        Assert.AreNotSame(group, copy);
        Assert.AreEqual("线组 2", copy.Name);
        var inner = e.Chart.FindLine(((LineTrack)copy.Children.Single()).LineId)!;
        Assert.AreEqual("x1", inner.Name);
        Assert.AreEqual("x", x.Name);
    }

    // ================= 复制关键帧时还留着 note 的选择 =================

    /// <summary>
    /// 用户报告: 在一条判定线上选中关键帧, Ctrl+C, 选中另一条判定线, Ctrl+V, 结果粘贴出一堆 note。
    /// 原因: 当时复制时 note 优先于关键帧, 而选中关键帧不会取消 note 的选择 (之前在预览、判定线编辑区选的 note 还选着)。
    /// 现在 note 和关键帧同等, 不按修饰键单击关键帧会取消选中 note, 所以只复制、粘贴关键帧。
    /// </summary>
    [TestMethod]
    public async Task CopyKeyframes_WhileOldNotesStillSelected_PastesKeyframesNotNotes()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var a = e.Chart.Lines[0];
        var b = AddLine(e, "B");
        a.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(1)));
        a.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(3)));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 10));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(2000), 20));
        e.S.MarkDirty();

        e.Notes.Set(a.Notes); // 之前 (例如在判定线编辑区里) 选中的 note
        e.T.ExpandLine(a, "rotation");
        double y = RowY(e, a, "rotation");
        e.T.GraphPointerPressed(e.T.MsToX(1000), y, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerReleased(e.T.MsToX(1000), y, InputModifiers.None);
        e.T.GraphPointerPressed(e.T.MsToX(2000), y, InputModifiers.Shift, PointerButton.Left, 1);
        e.T.GraphPointerReleased(e.T.MsToX(2000), y, InputModifiers.Shift);
        Assert.HasCount(2, e.T.Selection.Keyframes);
        CollectionAssert.AreEqual(new[] { a }, e.T.Selection.Lines.ToArray(), "选中关键帧也选中了它的图层");

        await e.C.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Keyframes, ClipboardPayload.TryParse(clipboard.Text)!.Kind);

        e.T.Selection.SelectLine(b, toggle: false);
        e.T.Playhead.Ms = 3000;
        await e.C.PasteCommand.ExecuteAsync(null);
        Assert.IsEmpty(b.Notes, "没有粘贴出 note");
        Assert.HasCount(2, a.Notes);
        CollectionAssert.AreEqual(new[] { 3000.0, 4000.0 },
            b.Properties.Rotation.Keyframes.Select(k => e.Chart.Rulers.ToMs(k.Time)).ToArray(), "关键帧粘到 B 的旋转上, 最早的落在游标上");
        Assert.AreEqual("粘贴关键帧", e.S.History.UndoDescription);
    }

    [TestMethod]
    public async Task MarqueeOverKeyframesAndNoteRow_CopiesBoth_PasteKeepsRelativeTiming()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var a = e.Chart.Lines[0];
        var b = AddLine(e, "B");
        a.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1500)));
        a.Properties.Opacity.Add(new Keyframe<double>(TimeRef.Ms(1000), 1));
        a.Properties.Opacity.Add(new Keyframe<double>(TimeRef.Ms(2000), 0.5));
        e.S.MarkDirty();
        e.T.ToggleExpand(e.T.Rows.OfType<LineRow>().Single(r => r.Line == a)); // 展开: 属性行 + 最下面的 note 行
        var noteRow = e.T.Rows.OfType<NoteRow>().Single(r => r.Line == a);

        // 从不透明度行上方的空白处框到 note 行的底部: 关键帧和 note 都框到了
        double y0 = RowY(e, a, "opacity") - 5, y1 = noteRow.Bottom - e.T.ScrollY - 1;
        e.T.GraphPointerPressed(e.T.MsToX(500), y0, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerMoved(e.T.MsToX(2500), y1, InputModifiers.None);
        e.T.GraphPointerReleased(e.T.MsToX(2500), y1, InputModifiers.None);
        Assert.HasCount(2, e.T.Selection.Keyframes);
        Assert.AreEqual(1, e.Notes.Count, "note 也框到了");

        await e.C.CopyCommand.ExecuteAsync(null);
        var payload = ClipboardPayload.TryParse(clipboard.Text)!;
        Assert.AreEqual(ClipboardKind.Mixed, payload.Kind, "关键帧和 note 一起复制");
        Assert.AreEqual(3, payload.Count);
        e.T.Selection.SelectLine(b, toggle: false);
        Assert.AreSame(b, e.Editor.ActiveLine);
        e.T.Playhead.Ms = 4000;
        await e.C.PasteCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 4000.0, 5000.0 }, b.Properties.Opacity.Keyframes.Select(k => e.Chart.Rulers.ToMs(k.Time)).ToArray(),
            "最早的 (关键帧, 1000ms) 落在游标上");
        Assert.AreEqual(4500, e.Chart.Rulers.ToMs(b.Notes.Single().HitTime), 1e-6, "note 和关键帧的相对时间不变");
        Assert.HasCount(1, a.Notes);
        Assert.AreEqual("粘贴关键帧和 note", e.S.History.UndoDescription);
        Assert.HasCount(2, e.T.Selection.Keyframes, "粘贴后选中新的关键帧和 note");
        CollectionAssert.AreEqual(b.Notes.ToArray(), e.Notes.Items.ToArray());

        e.S.History.Undo(); // 一步撤销
        Assert.IsEmpty(b.Notes);
        Assert.IsEmpty(b.Properties.Opacity.Keyframes);
    }

    [TestMethod]
    public async Task SelectingNewNotes_DropsKeyframeSelection_SoCopyTakesTheNotes()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var a = e.Chart.Lines[0];
        var note = new Note(NoteKind.Tap, TimeRef.Beat(1));
        a.AddNote(note);
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 10));
        e.S.MarkDirty();
        e.T.Selection.SelectKeyframes([new KeyframeRef(a.Properties.Rotation, a.Properties.Rotation.Keyframes[0])]);

        e.Notes.Set([note]); // 然后在预览 / 判定线编辑区里选中 note
        Assert.IsEmpty(e.T.Selection.Keyframes, "之前选的关键帧取消选中");
        await e.C.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Notes, ClipboardPayload.TryParse(clipboard.Text)!.Kind);

        // 选中的 note 自己的属性上的关键帧不受影响 (只选中一个 note 时它的属性显示在时间线上)
        note.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(500), 1));
        e.S.MarkDirty();
        var own = new KeyframeRef(note.Properties.Rotation, note.Properties.Rotation.Keyframes[0]);
        e.T.Selection.SelectKeyframes([own]);
        e.Notes.Set([note]);
        e.Notes.Clear();
        e.Notes.Set([note]);
        CollectionAssert.AreEqual(new[] { own }, e.T.Selection.Keyframes.ToArray());
        await e.C.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Keyframes, ClipboardPayload.TryParse(clipboard.Text)!.Kind, "选中了 note 的关键帧: 复制关键帧");
    }

    [TestMethod]
    public async Task NotesAndKeyframesSelectedTogether_CopyPasteToOtherAndSameLine_KeepsRelativeTiming()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard); // 120 BPM: 1 拍 = 500ms
        var a = e.Chart.Lines[0];
        var b = AddLine(e, "B");
        var note = new Note(NoteKind.Hold, TimeRef.Beat(2)) { HoldEnd = TimeRef.Beat(3) };
        a.AddNote(note);
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(3), 10));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(5), 20));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(9), 30)); // 不选
        e.S.MarkDirty();

        // 单击关键帧, Shift+单击另一个; 然后加选 note (Shift / Ctrl+单击): 关键帧保留, 两者同时选中
        e.T.ExpandLine(a, "rotation");
        double y = RowY(e, a, "rotation");
        e.T.GraphPointerPressed(e.T.MsToX(1500), y, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerReleased(e.T.MsToX(1500), y, InputModifiers.None);
        e.T.GraphPointerPressed(e.T.MsToX(2500), y, InputModifiers.Shift, PointerButton.Left, 1);
        e.T.GraphPointerReleased(e.T.MsToX(2500), y, InputModifiers.Shift);
        e.Notes.Add([note]);
        Assert.HasCount(2, e.T.Selection.Keyframes, "加选 note 不取消选中关键帧");
        Assert.AreEqual(1, e.Notes.Count);

        await e.C.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Mixed, ClipboardPayload.TryParse(clipboard.Text)!.Kind);

        // 粘到另一条线: 最早的 (note, 第 2 拍) 落在游标上, 关键帧在同名属性上, note 在目标线上
        e.T.Selection.SelectLine(b, toggle: false);
        e.T.Playhead.Ms = 2000; // 第 4 拍
        int undo = e.S.History.UndoCount;
        await e.C.PasteCommand.ExecuteAsync(null);
        Assert.AreEqual(undo + 1, e.S.History.UndoCount, "一步撤销");
        var pasted = b.Notes.Single();
        Assert.AreEqual(4, e.Chart.Rulers.ToBeat(pasted.HitTime), 1e-6);
        Assert.AreEqual(5, e.Chart.Rulers.ToBeat(pasted.HoldEnd!.Value), 1e-6);
        CollectionAssert.AreEqual(new[] { 5.0, 7.0 }, b.Properties.Rotation.Keyframes.Select(k => e.Chart.Rulers.ToBeat(k.Time)).ToArray());
        CollectionAssert.AreEqual(new[] { 10.0, 20.0 }, b.Properties.Rotation.Keyframes.Select(k => k.Value).ToArray());
        Assert.HasCount(1, a.Notes, "来源不变");
        Assert.HasCount(3, a.Properties.Rotation.Keyframes);

        // 粘回同一条线 (第 12 拍)
        e.T.Selection.SelectLine(a, toggle: false);
        e.T.Playhead.Ms = 6000;
        await e.C.PasteCommand.ExecuteAsync(null);
        Assert.HasCount(2, a.Notes);
        Assert.AreEqual(12, e.Chart.Rulers.ToBeat(a.Notes.Single(n => n != note).HitTime), 1e-6);
        CollectionAssert.AreEqual(new[] { 3.0, 5.0, 9.0, 13.0, 15.0 },
            a.Properties.Rotation.Keyframes.Select(k => e.Chart.Rulers.ToBeat(k.Time)).ToArray());
        Assert.IsEmpty(b.Notes.Skip(1));
    }

    [TestMethod]
    public async Task CutNotesAndKeyframes_RemovesBoth_OneUndoStep()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var a = e.Chart.Lines[0];
        var note = new Note(NoteKind.Tap, TimeRef.Beat(1));
        a.AddNote(note);
        var k = new Keyframe<double>(TimeRef.Ms(1000), 10);
        a.Properties.Rotation.Add(k);
        e.S.MarkDirty();
        e.T.Selection.SelectKeyframes([new KeyframeRef(a.Properties.Rotation, k)]);
        e.Notes.Add([note]);
        int undo = e.S.History.UndoCount;

        await e.C.CutCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Mixed, ClipboardPayload.TryParse(clipboard.Text)!.Kind);
        Assert.IsEmpty(a.Notes);
        Assert.IsEmpty(a.Properties.Rotation.Keyframes);
        Assert.AreEqual(undo + 1, e.S.History.UndoCount);
        Assert.AreEqual("剪切关键帧和 note", e.S.History.UndoDescription);
        e.S.History.Undo();
        CollectionAssert.AreEqual(new[] { note }, a.Notes.ToArray());
        Assert.AreSame(k, a.Properties.Rotation.Keyframes.Single());
    }

    [TestMethod]
    public void PlainClickOnKeyframe_DropsNotes_ShiftClickKeepsThem()
    {
        var e = Create(new FakeClipboard());
        var a = e.Chart.Lines[0];
        var note = new Note(NoteKind.Tap, TimeRef.Beat(1));
        a.AddNote(note);
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 10));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(2000), 20));
        e.S.MarkDirty();
        e.T.ExpandLine(a, "rotation");
        double y = RowY(e, a, "rotation");

        e.Notes.Set([note]);
        e.T.GraphPointerPressed(e.T.MsToX(1000), y, InputModifiers.Shift, PointerButton.Left, 1);
        e.T.GraphPointerReleased(e.T.MsToX(1000), y, InputModifiers.Shift);
        Assert.HasCount(1, e.T.Selection.Keyframes);
        Assert.AreEqual(1, e.Notes.Count, "Shift+单击关键帧: note 保留");

        y = RowY(e, a, "rotation");
        e.T.GraphPointerPressed(e.T.MsToX(2000), y, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerReleased(e.T.MsToX(2000), y, InputModifiers.None);
        Assert.HasCount(1, e.T.Selection.Keyframes);
        Assert.AreEqual(0, e.Notes.Count, "不按修饰键单击关键帧: 只选它, note 取消选中");

        e.Notes.Add([note]);
        Assert.HasCount(1, e.T.Selection.Keyframes, "加选 note: 关键帧保留");
        var other = new Note(NoteKind.Tap, TimeRef.Beat(2));
        a.AddNote(other);
        e.S.MarkDirty();
        e.Notes.Set([other]);
        Assert.IsEmpty(e.T.Selection.Keyframes, "换成新的 note 选择: 关键帧取消选中");
    }

    [TestMethod]
    public async Task LayersOnly_StillCopiesWholeLayer()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var a = e.Chart.Lines[0];
        a.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(1)));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 10));
        e.S.MarkDirty();
        e.T.Selection.SelectLine(a, toggle: false);
        await e.C.CopyCommand.ExecuteAsync(null);
        var payload = ClipboardPayload.TryParse(clipboard.Text)!;
        Assert.AreEqual(ClipboardKind.Layers, payload.Kind);
        await e.C.PasteCommand.ExecuteAsync(null);
        Assert.HasCount(2, e.Chart.Lines);
        var copy = e.T.Selection.Lines.Single();
        Assert.HasCount(1, copy.Notes);
        Assert.HasCount(1, copy.Properties.Rotation.Keyframes);
    }

    /// <summary>属性行 (行中线) 在视图里的 y。</summary>
    private static double RowY(Env e, JudgeLine line, string propertyId)
    {
        var row = e.T.Rows.OfType<PropertyRow>().Single(r => r.Owner == line && r.NoteOwner is null && r.Id == propertyId);
        return row.Top + row.Height / 2 - e.T.ScrollY;
    }
}
