using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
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
        var notes = new NoteSelection(s);
        var editor = new LineEditorViewModel(s, t.Playhead, t, notes);
        return new Env(s, t, notes, editor, new ClipboardController(s, t, notes, editor, clipboard));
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
        a.T.SelectLine(parent, toggle: false);
        a.T.SelectLine(child, toggle: true);

        await a.C.CopyCommand.ExecuteAsync(null);
        Assert.IsTrue(ClipboardPayload.LooksLikePayload(clipboard.Text));

        var b = Create(clipboard);
        var first = b.Chart.Lines[0];
        var last = AddLine(b, "最后");
        b.T.SelectLine(first, toggle: false);
        await b.C.PasteCommand.ExecuteAsync(null);

        Assert.HasCount(4, b.Chart.Lines);
        var order = b.Chart.Layout.Children.OfType<LineTrack>().Select(t => b.Chart.FindLine(t.LineId)!.Name).ToList();
        CollectionAssert.AreEqual(new[] { "判定线 1", "父", "子", "最后" }, order, "插在选中项之后");
        var p = b.Chart.Lines.Single(l => l.Name == "父");
        var c = b.Chart.Lines.Single(l => l.Name == "子");
        Assert.AreNotEqual(parent.Id, p.Id);
        Assert.IsNull(p.ParentId, "复制范围外的父级丢掉");
        Assert.AreEqual(p.Id, c.ParentId);
        Assert.HasCount(1, p.Notes);
        Assert.AreNotEqual(parent.Notes[0].Id, p.Notes[0].Id);
        CollectionAssert.AreEquivalent(new[] { p, c }, b.T.SelectedLines.ToList(), "粘贴后选中新图层");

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
        a.T.SelectNodes([group]);
        await a.C.CopyCommand.ExecuteAsync(null);

        var b = Create(clipboard);
        await b.C.PasteCommand.ExecuteAsync(null);
        var g = b.Chart.Layout.Children.OfType<LineGroup>().Single();
        Assert.AreEqual("组", g.Name);
        CollectionAssert.AreEqual(new[] { "甲", "乙" },
            g.Children.OfType<LineTrack>().Select(t => b.Chart.FindLine(t.LineId)!.Name).ToList());
        Assert.AreSame(g, b.T.SelectedNodes.Single());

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
        e.T.SelectLine(line, toggle: false);

        Assert.IsTrue(e.C.DuplicateCommand.CanExecute(null));
        e.C.DuplicateCommand.Execute(null);

        Assert.AreEqual("别的东西", clipboard.Text);
        Assert.HasCount(4, e.Chart.Lines);
        var copy = e.T.SelectedLines.Single();
        Assert.AreNotSame(line, copy);
        Assert.AreEqual("子", copy.Name);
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
        e.T.SelectLine(e.Chart.Lines[0], toggle: false);
        Assert.IsTrue(e.C.DuplicateCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task CutLayers_RemovesThem_OneUndoStep()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var line = AddLine(e, "剪我");
        e.T.SelectLine(line, toggle: false);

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
        e.T.SelectLine(line, toggle: false);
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
        a.T.SelectKeyframes([new KeyframeRef(src.Properties.Rotation, k0), new KeyframeRef(src.Properties.Rotation, k1)]);
        await a.C.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Keyframes, ClipboardPayload.TryParse(clipboard.Text)!.Kind);

        var b = Create(clipboard, bpm: 60); // 1 拍 = 1000ms
        var dst = b.Chart.Lines[0];
        var existing = new Keyframe<double>(TimeRef.Beat(3), 99);
        var other = new Keyframe<double>(TimeRef.Beat(10), 5);
        dst.Properties.Rotation.Add(existing);
        dst.Properties.Rotation.Add(other);
        b.T.SelectLine(dst, toggle: false);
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
        Assert.HasCount(2, b.T.SelectedKeyframes);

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
        e.T.SelectKeyframes([new KeyframeRef(line.Properties.Position, k)]);
        await e.C.CopyCommand.ExecuteAsync(null);

        e.T.ClearLayerSelection();
        e.T.ClearKeyframeSelection();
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
        e.T.SelectKeyframes([new KeyframeRef(a.Properties.Opacity, k)]);
        await e.C.CopyCommand.ExecuteAsync(null);

        e.T.ClearKeyframeSelection();
        e.T.SelectLine(b, toggle: false);
        e.T.SelectLine(c, toggle: true);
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
        a.T.SelectKeyframes([new KeyframeRef(a.Chart.TempoProperty, k)]);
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
    public async Task CutKeyframes_RemovesThem()
    {
        var clipboard = new FakeClipboard();
        var e = Create(clipboard);
        var line = e.Chart.Lines[0];
        var k = new Keyframe<double>(TimeRef.Beat(1), 30);
        line.Properties.Rotation.Add(k);
        e.T.SelectKeyframes([new KeyframeRef(line.Properties.Rotation, k)]);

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
        a.T.SelectLine(line, toggle: false); // 也选了图层, 但 note 优先
        a.Notes.Set([n1, n2]);
        await a.C.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual(ClipboardKind.Notes, ClipboardPayload.TryParse(clipboard.Text)!.Kind);

        var b = Create(clipboard);
        var target = AddLine(b, "目标");
        b.T.SelectLine(target, toggle: false);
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
}
