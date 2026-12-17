using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.IO;

[TestClass]
public sealed class ClipboardPayloadTests
{
    private static readonly RulerId R1 = new("R1");

    /// <summary>120 BPM; 一条父线 (带 note、关键帧) 和一条子线放在线组里, 外加一条不复制的线。</summary>
    private static (Chart Chart, JudgeLine Parent, JudgeLine Child, JudgeLine Outside, LineGroup Group) Build()
    {
        var chart = new Chart(120);
        chart.Rulers.Add(new Ruler { Id = R1, Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3 });

        var outside = new JudgeLine { Name = "外面" };
        chart.AddLine(outside);

        var group = new LineGroup { Name = "组", IsExpanded = false };
        chart.Layout.Add(group);
        var parent = new JudgeLine { Name = "父", Start = TimeRef.Beat(1), ParentId = outside.Id };
        parent.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Beat(2), new Vec2(1, 2), new PresetEasing(EasingPreset.CubicOut)));
        parent.Properties.Rotation.Add(new Keyframe<double>(new TimeRef(R1, 3), 90));
        var note = new Note(NoteKind.Hold, TimeRef.Beat(4)) { HoldEnd = TimeRef.Beat(5) };
        note.Properties.Kind.Add(new Keyframe<NoteKind>(TimeRef.Beat(3), NoteKind.Flick, Easing.Hold));
        parent.AddNote(note);
        chart.AddLine(parent, group);
        var child = new JudgeLine { Name = "子", ParentId = parent.Id };
        chart.AddLine(child, group);
        return (chart, parent, child, outside, group);
    }

    [TestMethod]
    public void Serialize_StartsWithFormatHeader()
    {
        var (chart, parent, _, _, _) = Build();
        string text = ClipboardPayload.FromLayers(chart, [chart.Layout.FindTrack(parent.Id)!]).Serialize();
        StringAssert.StartsWith(text, "{\"format\":\"axphi-clipboard\",\"version\":1,");
        Assert.IsTrue(ClipboardPayload.LooksLikePayload(text));
    }

    [TestMethod]
    public void TryParse_RejectsForeignOrNewerData()
    {
        Assert.IsNull(ClipboardPayload.TryParse(null));
        Assert.IsNull(ClipboardPayload.TryParse("hello"));
        Assert.IsNull(ClipboardPayload.TryParse("{\"foo\":1}"));
        Assert.IsNull(ClipboardPayload.TryParse("{\"format\":\"axphi-clipboard\",\"version\":99,\"kind\":\"Notes\",\"notes\":[]}"));
        Assert.IsNull(ClipboardPayload.TryParse("{\"format\":\"axphi-clipboard\",\"version\":1,\"kind\":\"Notes\",\"notes\":[{\"hit\":\"bad\"}]}"));
        Assert.IsNull(ClipboardPayload.TryParse("{\"format\":\"axphi-clipboard\",\"version\":1,\"kind\":\"Notes\"}"));
    }

    [TestMethod]
    public void Keyframes_SplitKeyframe_InValueRoundTrips()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        var rot = line.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(0), 0));
        rot.Add(new Keyframe<double>(TimeRef.Beat(1), -5) { InValue = 10 });
        var sources = rot.Keyframes.Select(k => new KeyframeSource(KeyframeOwnerKind.Line, line.Id, null, "rotation", rot, k));
        var text = ClipboardPayload.FromKeyframes(chart, sources).Serialize();
        var track = ClipboardPayload.TryParse(text)!.GetKeyframeTracks().Single();
        Assert.IsNull(track.Keyframes[0].InValue);
        Assert.AreEqual(10.0, track.Keyframes[1].InValue);
        Assert.AreEqual(-5.0, track.Keyframes[1].Value);
    }

    [TestMethod]
    public void Keyframes_RecordSourceLayersInStackingOrder_OldDataFallsBackToTrackOrder()
    {
        var chart = new Chart(120);
        var top = new JudgeLine();
        var bottom = new JudgeLine();
        chart.AddLine(top);
        chart.AddLine(bottom);
        var kb = new Keyframe<double>(TimeRef.Beat(0), 1);
        var kt = new Keyframe<double>(TimeRef.Beat(1), 2);
        bottom.Properties.Opacity.Add(kb);
        top.Properties.Rotation.Add(kt);
        // 先列出下面那条线的关键帧: 记下的仍是叠放顺序 (从上到下)
        var payload = ClipboardPayload.FromKeyframes(chart,
        [
            new KeyframeSource(KeyframeOwnerKind.Line, bottom.Id, null, "opacity", bottom.Properties.Opacity, kb),
            new KeyframeSource(KeyframeOwnerKind.Line, top.Id, null, "rotation", top.Properties.Rotation, kt),
        ]);
        var parsed = ClipboardPayload.TryParse(payload.Serialize())!;
        CollectionAssert.AreEqual(new[] { top.Id, bottom.Id }, parsed.KeyframeSourceLayers.ToArray());

        // 旧数据没有 layers: 按关键帧分组出现的顺序, 仍能读
        var json = System.Text.Json.Nodes.JsonNode.Parse(payload.Serialize())!.AsObject();
        Assert.IsTrue(json.Remove("layers"));
        var old = ClipboardPayload.TryParse(json.ToJsonString())!;
        CollectionAssert.AreEqual(new[] { bottom.Id, top.Id }, old.KeyframeSourceLayers.ToArray());
        Assert.HasCount(2, old.GetKeyframeTracks());
    }

    [TestMethod]
    public void Layers_RoundTrip_NewIds_GroupKept_ParentsRemapped()
    {
        var (chart, parent, child, _, group) = Build();
        var text = ClipboardPayload.FromLayers(chart, [group]).Serialize();
        var payload = ClipboardPayload.TryParse(text)!;
        Assert.AreEqual(ClipboardKind.Layers, payload.Kind);
        Assert.AreEqual(2, payload.Count);

        var nodes = payload.InstantiateLayers(chart);
        var g = (ClipGroupNode)nodes.Single();
        Assert.AreEqual("组", g.Name);
        Assert.IsFalse(g.IsExpanded);
        var p = ((ClipLineNode)g.Children[0]).Line;
        var c = ((ClipLineNode)g.Children[1]).Line;

        Assert.AreNotEqual(parent.Id, p.Id);
        Assert.AreNotEqual(child.Id, c.Id);
        Assert.AreEqual(p.Id, c.ParentId, "复制的线之间的父子关系换成新 Id");
        Assert.IsNull(p.ParentId, "指向复制范围外的父级被丢掉");
        Assert.AreEqual("父", p.Name);
        Assert.AreEqual(TimeRef.Beat(1), p.Start);
        Assert.AreNotEqual(parent.Notes[0].Id, p.Notes[0].Id);
        Assert.AreEqual(TimeRef.Beat(5), p.Notes[0].HoldEnd);
        Assert.AreEqual(NoteKind.Flick, p.Notes[0].Properties.Kind.Keyframes[0].Value);
        var kf = p.Properties.Position.Keyframes.Single();
        Assert.AreEqual(new Vec2(1, 2), kf.Value);
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicOut), kf.Easing);
        Assert.AreEqual(new TimeRef(R1, 3), p.Properties.Rotation.Keyframes[0].Time, "同一工程里尺子相同, 保留尺子引用");

        // 每次实例化都是新对象、新 Id
        var again = (ClipGroupNode)payload.InstantiateLayers(chart).Single();
        Assert.AreNotEqual(p.Id, ((ClipLineNode)again.Children[0]).Line.Id);
    }

    [TestMethod]
    public void Layers_KeepExternalParents_WhenRequestedAndPresent()
    {
        var (chart, parent, _, outside, _) = Build();
        var payload = ClipboardPayload.FromLayers(chart, [chart.Layout.FindTrack(parent.Id)!]);
        var line = ((ClipLineNode)payload.InstantiateLayers(chart, keepExternalParents: true).Single()).Line;
        Assert.AreEqual(outside.Id, line.ParentId);

        var other = new Chart(120);
        line = ((ClipLineNode)payload.InstantiateLayers(other, keepExternalParents: true).Single()).Line;
        Assert.IsNull(line.ParentId);
    }

    [TestMethod]
    public void Layers_IntoProjectWithoutRuler_ConvertsDerivedTimesToBeats()
    {
        var (chart, parent, _, _, _) = Build();
        var text = ClipboardPayload.FromLayers(chart, [chart.Layout.FindTrack(parent.Id)!]).Serialize();

        var other = new Chart(60);
        var line = ((ClipLineNode)ClipboardPayload.TryParse(text)!.InstantiateLayers(other).Single()).Line;
        // R1: 4..8 拍分 3 份 (每份 4/3 拍), 第 3 格 = 第 8 拍
        Assert.AreEqual(TimeRef.Beat(8), line.Properties.Rotation.Keyframes[0].Time);
        Assert.AreEqual(TimeRef.Beat(2), line.Properties.Position.Keyframes[0].Time, "B0 原样保留");

        // 目标工程里有同名但定义不同的尺子, 也要换掉
        other.Rulers.Add(new Ruler { Id = R1, Start = TimeRef.Beat(0), End = TimeRef.Beat(1), DivisionsPerBeat = 3 });
        line = ((ClipLineNode)ClipboardPayload.TryParse(text)!.InstantiateLayers(other).Single()).Line;
        Assert.AreEqual(TimeRef.Beat(8), line.Properties.Rotation.Keyframes[0].Time);
    }

    [TestMethod]
    public void Keyframes_RelativeToEarliest_BeatOrMs()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        var a = new Keyframe<double>(TimeRef.Beat(2), 10, new BezierEasing(0.1, 0.2, 0.3, 0.4)); // 1000ms
        var b = new Keyframe<double>(TimeRef.Ms(1500), 20);                                     // 拍 3
        line.Properties.Rotation.Add(a);
        line.Properties.Rotation.Add(b);
        var bpm = new TempoKeyframe(TimeRef.Beat(4), 240);
        chart.Tempo.AddKeyframe(bpm);

        var payload = ClipboardPayload.TryParse(ClipboardPayload.FromKeyframes(chart,
        [
            new(KeyframeOwnerKind.Line, line.Id, null, "rotation", line.Properties.Rotation, b),
            new(KeyframeOwnerKind.Line, line.Id, null, "rotation", line.Properties.Rotation, a),
            new(KeyframeOwnerKind.Chart, null, null, "bpm", chart.TempoProperty, bpm),
        ]).Serialize())!;
        Assert.AreEqual(ClipboardKind.Keyframes, payload.Kind);
        Assert.AreEqual(3, payload.Count);

        var tracks = payload.GetKeyframeTracks();
        var rot = tracks.Single(t => t.PropertyId == "rotation");
        Assert.AreEqual(KeyframeOwnerKind.Line, rot.Owner);
        Assert.AreEqual(line.Id, rot.LineId);
        Assert.AreEqual(typeof(double), rot.ValueType);
        Assert.HasCount(2, rot.Keyframes);

        var k0 = rot.Keyframes[0];
        Assert.AreEqual(0, k0.DeltaMs);
        Assert.IsTrue(k0.UseBeat);
        Assert.AreEqual(10.0, k0.Value);
        Assert.AreEqual(new BezierEasing(0.1, 0.2, 0.3, 0.4), k0.Easing);
        var k1 = rot.Keyframes[1];
        Assert.AreEqual(500, k1.DeltaMs, 1e-9);
        Assert.AreEqual(1, k1.DeltaBeat, 1e-9);
        Assert.IsFalse(k1.UseBeat);
        Assert.AreEqual(Easing.Linear, k1.Easing);

        var tempo = tracks.Single(t => t.Owner == KeyframeOwnerKind.Chart).Keyframes.Single();
        Assert.AreEqual(2, tempo.DeltaBeat, 1e-9);
        Assert.IsTrue(tempo.UseBeat);
        Assert.AreEqual(240.0, tempo.Value);

        // 放到 60 BPM 的工程里拍 1 (1000ms): 按拍的到拍 1, 按毫秒的到 1500ms
        Assert.AreEqual(TimeRef.Beat(1), k0.Place(1000, 1));
        Assert.AreEqual(TimeRef.Ms(1500), k1.Place(1000, 1));
    }

    [TestMethod]
    public void Notes_RelativeToEarliestHit_PlacedAtAnchor()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        var late = new Note(NoteKind.Tap, TimeRef.Ms(3000)) { Name = "晚" };
        var hold = new Note(NoteKind.Hold, TimeRef.Beat(4)) { HoldEnd = TimeRef.Beat(6) }; // 2000ms
        hold.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Beat(3), new Vec2(1, 0)));
        line.AddNote(late);
        line.AddNote(hold);

        var payload = ClipboardPayload.TryParse(ClipboardPayload.FromNotes(chart, [late, hold]).Serialize())!;
        Assert.AreEqual(ClipboardKind.Notes, payload.Kind);
        Assert.AreEqual(2, payload.Count);

        var target = new Chart(60); // 1 拍 = 1000ms
        var notes = payload.InstantiateNotes(target.Rulers, TimeRef.Beat(10));
        Assert.HasCount(2, notes);
        var h = notes[0];
        Assert.AreEqual(TimeRef.Beat(10), h.HitTime);
        Assert.AreEqual(TimeRef.Beat(12), h.HoldEnd);
        Assert.AreEqual(TimeRef.Beat(9), h.Properties.Position.Keyframes[0].Time);
        Assert.AreNotEqual(hold.Id, h.Id);
        var l = notes[1];
        Assert.AreEqual("晚", l.Name);
        Assert.AreEqual(TimeRef.Ms(11000), l.HitTime, "毫秒时间按毫秒偏移: 拍 10 = 10000ms, 再加 1000ms");
    }

    [TestMethod]
    public void KeyframesAndNotes_Mixed_RelativeToEarliestOfBoth()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        var k = new Keyframe<double>(TimeRef.Beat(3), 10);  // 1500ms
        line.Properties.Rotation.Add(k);
        var note = new Note(NoteKind.Tap, TimeRef.Beat(2)); // 1000ms, 最早
        line.AddNote(note);

        Assert.AreEqual(ClipboardKind.Keyframes, ClipboardPayload.FromItems(chart,
            [new(KeyframeOwnerKind.Line, line.Id, null, "rotation", line.Properties.Rotation, k)], []).Kind, "只有关键帧");
        Assert.AreEqual(ClipboardKind.Notes, ClipboardPayload.FromItems(chart, [], [note]).Kind, "只有 note");

        var payload = ClipboardPayload.TryParse(ClipboardPayload.FromItems(chart,
            [new(KeyframeOwnerKind.Line, line.Id, null, "rotation", line.Properties.Rotation, k)], [note]).Serialize())!;
        Assert.AreEqual(ClipboardKind.Mixed, payload.Kind);
        Assert.AreEqual(2, payload.Count);
        Assert.IsTrue(payload.HasKeyframes);
        Assert.IsTrue(payload.HasNotes);
        CollectionAssert.AreEqual(new[] { line.Id }, payload.KeyframeSourceLayers.ToArray());
        var kf = payload.GetKeyframeTracks().Single().Keyframes.Single();
        Assert.AreEqual(1, kf.DeltaBeat, 1e-9, "关键帧相对最早的 note");
        Assert.AreEqual(500, kf.DeltaMs, 1e-9);

        var target = new Chart(60);
        var n = payload.InstantiateNotes(target.Rulers, TimeRef.Beat(10)).Single();
        Assert.AreEqual(TimeRef.Beat(10), n.HitTime, "最早的落在锚点上");
        Assert.AreEqual(TimeRef.Beat(11), kf.Place(10000, 10));
    }
}
