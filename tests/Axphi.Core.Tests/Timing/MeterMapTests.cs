using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

[TestClass]
public sealed class MeterMapTests
{
    private static TimeSignature Sig(int p, int q) => new(p, q);

    [TestMethod]
    public void TimeSignature_LengthsInQuarterBeats()
    {
        Assert.AreEqual(4, Sig(4, 4).BarBeats);
        Assert.AreEqual(3, Sig(6, 8).BarBeats);
        Assert.AreEqual(0.5, Sig(6, 8).PulseBeats);
        Assert.AreEqual(3.5, Sig(7, 8).BarBeats);
        Assert.AreEqual(8, Sig(2, 1).BarBeats);
        Assert.AreEqual(128, Sig(4, 4).BarUnits);
        Assert.AreEqual(4, Sig(1, 32).BarUnits);
    }

    [TestMethod]
    public void TimeSignature_Validation_AndParsing()
    {
        Assert.IsFalse(TimeSignature.IsValid(3, 3));
        Assert.IsFalse(TimeSignature.IsValid(0, 4));
        Assert.IsFalse(TimeSignature.IsValid(4, 64));
        Assert.ThrowsExactly<ArgumentException>(() => new TimeSignature(5, 6));

        Assert.IsTrue(TimeSignature.TryParse(" 7 / 8 ", out var s));
        Assert.AreEqual(Sig(7, 8), s);
        Assert.IsTrue(TimeSignature.TryParse("6／8", out s));
        Assert.AreEqual(Sig(6, 8), s);
        Assert.IsFalse(TimeSignature.TryParse("3/5", out _));
        Assert.IsFalse(TimeSignature.TryParse("abc", out _));
        Assert.IsFalse(TimeSignature.TryParse("-3/4", out _));
        Assert.AreEqual("12/8", Sig(12, 8).ToString());
    }

    [TestMethod]
    public void Default_IsFourFourFromZero()
    {
        var m = new MeterMap();
        Assert.HasCount(1, m.Points);
        Assert.AreEqual(new MeterPoint(0, TimeSignature.Common), m.Points[0]);
        Assert.IsFalse(m.HasChanges);
        Assert.AreEqual(new MeterBar(2, 8, TimeSignature.Common), m.BarAt(9.5));
        Assert.AreEqual(new MeterBar(-1, -4, TimeSignature.Common), m.BarAt(-0.5)); // 第 0 拍之前沿用第一个拍号
    }

    [TestMethod]
    public void Normalize_KeepsPointsWherePlaced_AndAddsDefaultAtZero()
    {
        var m = new MeterMap();
        // 不再吸到小节线: 17.2 拍、23 拍原样保留
        var points = m.Normalize([new MeterPoint(17.2, Sig(3, 4)), new MeterPoint(23, Sig(7, 8))]);
        CollectionAssert.AreEqual(new[]
        {
            new MeterPoint(0, TimeSignature.Common), new MeterPoint(17.2, Sig(3, 4)), new MeterPoint(23, Sig(7, 8)),
        }, points.ToArray());

        // 第 0 拍的改基础拍号; 负位置丢掉; 同位置保留后给的
        points = m.Normalize([new MeterPoint(-4, Sig(2, 4)), new MeterPoint(0, Sig(3, 4)), new MeterPoint(1, Sig(5, 4)),
            new MeterPoint(10, Sig(2, 4)), new MeterPoint(10, Sig(6, 8))]);
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, Sig(3, 4)), new MeterPoint(1, Sig(5, 4)), new MeterPoint(10, Sig(6, 8)) },
            points.ToArray());

        // 没挂在尺子上的拍号表只能放在 B0 上
        Assert.ThrowsExactly<InvalidOperationException>(() => m.Normalize([new MeterPoint(TimeRef.Ms(100), Sig(3, 4))]));
    }

    [TestMethod]
    public void TruncatedBar_NumberingStartLengthAndBarAt()
    {
        var m = new MeterMap();
        // 4/4; 第 18.5 拍 (第 5 小节的第 3.5 拍) 起 3/4
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(18.5, Sig(3, 4))]);
        var bars = m.Bars(0, 25).ToList();
        CollectionAssert.AreEqual(new double[] { 0, 4, 8, 12, 16, 18.5, 21.5, 24.5 }, bars.Select(b => b.Start).ToArray());
        CollectionAssert.AreEqual(new long[] { 0, 1, 2, 3, 4, 5, 6, 7 }, bars.Select(b => b.Index).ToArray());

        // 第 5 小节 (下标 4) 只有 2.5 拍
        var fifth = m.Bar(4);
        Assert.AreEqual(new MeterBar(4, 16, TimeSignature.Common, 2.5), fifth);
        Assert.IsTrue(fifth.IsTruncated);
        Assert.AreEqual(18.5, fifth.End);
        Assert.AreEqual(2.5, fifth.Pulses);
        Assert.IsFalse(m.Bar(3).IsTruncated);
        Assert.IsFalse(m.Bar(5).IsTruncated);
        Assert.AreEqual(new MeterBar(5, 18.5, Sig(3, 4)), m.Bar(5));

        // 截短的小节里
        Assert.AreEqual(4, m.BarAt(16).Index);
        Assert.AreEqual(4, m.BarAt(18.49).Index);
        Assert.AreEqual(5, m.BarAt(18.5).Index);
        Assert.AreEqual(Sig(3, 4), m.SignatureAt(18.5));
        Assert.AreEqual(TimeSignature.Common, m.SignatureAt(18.4));
        Assert.AreEqual(18.5, m.NearestBarLine(18));
        Assert.AreEqual(16, m.NearestBarLine(17.2));
        Assert.AreEqual(1, m.IndexOfPointAt(18.5));
        Assert.AreEqual(5, m.StartBarOf(1));
        Assert.AreEqual(18.5, m.BeatOf(1));
    }

    [TestMethod]
    public void PointExactlyOnBarLine_IsNotTruncated_SliversIgnored()
    {
        var m = new MeterMap();
        m.SetPoints([new MeterPoint(0, Sig(3, 4)), new MeterPoint(6, Sig(6, 8)), new MeterPoint(12 + 1e-9, TimeSignature.Common)]);
        Assert.IsFalse(m.Bars(0, 30).Any(b => b.IsTruncated));
        CollectionAssert.AreEqual(new long[] { 0, 2, 4 }, Enumerable.Range(0, 3).Select(m.StartBarOf).ToArray());

        // 同一个拍号接着截短: 小节从拍号点重新数起
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(5, TimeSignature.Common)]);
        CollectionAssert.AreEqual(new double[] { 0, 4, 5, 9 }, m.Bars(0, 9).Select(b => b.Start).ToArray());
        Assert.AreEqual(1, m.Bar(1).Length);
    }

    [TestMethod]
    public void PointOnTupletTick_ResolvesThroughRuler_AndFollowsIt()
    {
        var chart = new Chart(120);
        var r1 = new RulerId("R1");
        // 第 2 小节 (第 4~8 拍) 的三连音尺: 12 格, 一格 1/3 拍
        chart.Rulers.Add(new Ruler { Id = r1, Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3, Beats = 4 });
        chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(new TimeRef(r1, 5), Sig(5, 8))]);
        double at = 4 + 5.0 / 3;
        Assert.AreEqual(at, chart.Meters.BeatOf(1), 1e-12);
        var bar = chart.Meters.Bar(1);
        Assert.AreEqual(4, bar.Start);
        Assert.AreEqual(5.0 / 3, bar.Length, 1e-12);
        Assert.IsTrue(bar.IsTruncated);
        Assert.AreEqual(new TimeRef(r1, 5), chart.Meters.Points[1].Time);
        Assert.AreEqual(2, chart.Meters.BarAt(at + 2.4).Index); // 5/8 一小节 2.5 拍
        Assert.AreEqual(at + 2.5, chart.Meters.Bar(3).Start, 1e-12);
        Assert.Contains(r1, chart.ReferencedRulers().ToList());

        // 改尺子 (等分数变了对不上): 拍号点留在原位, 改挂到 B0 上; 撤销恢复
        var undo = new UndoStack();
        undo.Execute(new EditRulerCommand(chart, chart.Rulers.Find(r1)! with { DivisionsPerBeat = 4 }, "改等分"));
        Assert.AreEqual(at, chart.Meters.BeatOf(1), 1e-9);
        Assert.AreEqual(RulerId.Beat, chart.Meters.Points[1].Time.Ruler);
        undo.Undo();
        Assert.AreEqual(new TimeRef(r1, 5), chart.Meters.Points[1].Time);
        Assert.AreEqual(at, chart.Meters.BeatOf(1), 1e-12);
    }

    [TestMethod]
    public void PointAtFreeTime_AndOnMilliseconds_FollowsTempo()
    {
        var chart = new Chart(120);
        // 自由位置 (不在任何刻度上): 第 9.37 拍
        chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(9.37, Sig(3, 4)), new MeterPoint(TimeRef.Ms(10000), Sig(2, 4))]);
        Assert.AreEqual(9.37, chart.Meters.BeatOf(1));
        Assert.AreEqual(2, chart.Meters.Bar(2).Index);
        Assert.AreEqual(8, chart.Meters.Bar(2).Start);
        Assert.AreEqual(1.37, chart.Meters.Bar(2).Length, 1e-12, "第 3 小节只有 1.37 拍");
        // 毫秒尺上的拍号点: 10000ms = 第 20 拍; BPM 变了跟着毫秒走
        Assert.AreEqual(20, chart.Meters.BeatOf(2), 1e-9);
        long v = chart.Meters.Version;
        chart.Tempo.InitialBpm = 60;
        Assert.AreEqual(10, chart.Meters.BeatOf(2), 1e-9);
        Assert.AreEqual(Sig(2, 4), chart.Meters.SignatureAt(10.5));
        Assert.AreEqual(v, chart.Meters.Version, "BPM 变化不算拍号表的修改");
        // BPM 变得更慢, 毫秒尺上的点跑到自由位置的点前面: 按拍重新排序
        chart.Tempo.InitialBpm = 30;
        CollectionAssert.AreEqual(new[] { 0, 5, 9.37 }, chart.Meters.PointBeats.Select(b => Math.Round(b, 9)).ToArray());
    }

    [TestMethod]
    public void Bars_CountAcrossChanges()
    {
        var m = new MeterMap();
        m.SetPoints([new MeterPoint(0, Sig(3, 4)), new MeterPoint(6, Sig(6, 8)), new MeterPoint(12, TimeSignature.Common)]);
        // 3/4: 第 0、1 小节 (0, 3); 6/8: 第 2、3 小节 (6, 9); 4/4: 第 4 小节起 (12, 16, ...)
        var bars = m.Bars(0, 17).ToList();
        CollectionAssert.AreEqual(new double[] { 0, 3, 6, 9, 12, 16 }, bars.Select(b => b.Start).ToArray());
        CollectionAssert.AreEqual(new long[] { 0, 1, 2, 3, 4, 5 }, bars.Select(b => b.Index).ToArray());
        Assert.AreEqual(Sig(6, 8), m.BarAt(11.9).Signature);
        Assert.AreEqual(3, m.BarAt(11.9).Index);
        Assert.AreEqual(4, m.BarAt(12).Index);
        Assert.AreEqual(new MeterBar(5, 16, TimeSignature.Common), m.Bar(5));
        Assert.AreEqual(9, m.Bar(3).Start);

        Assert.AreEqual(9, m.NearestBarLine(10.4));
        Assert.AreEqual(12, m.NearestBarLine(10.6));
        Assert.AreEqual(2, m.IndexOfPointAt(12));
        Assert.AreEqual(-1, m.IndexOfPointAt(13));
    }

    [TestMethod]
    public void ChangingEarlierMeter_KeepsLaterPointsInPlace_TruncatingTheBarBefore()
    {
        var m = new MeterMap();
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(16, Sig(3, 4))]);
        m.SetPoints(m.With(0, Sig(5, 4)));
        // 16 拍不在 5/4 的小节线上: 拍号点不动, 第 4 小节 (第 15 拍起) 只有 1 拍
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, Sig(5, 4)), new MeterPoint(16, Sig(3, 4)) }, m.Points.ToArray());
        Assert.AreEqual(new MeterBar(3, 15, Sig(5, 4), 1), m.Bar(3));
        Assert.AreEqual(4, m.BarAt(16).Index);

        m.SetPoints(m.Without(1));
        Assert.HasCount(1, m.Points);
        m.SetPoints(m.Without(0)); // 第 0 拍的恢复成 4/4
        Assert.AreEqual(TimeSignature.Common, m.Points[0].Signature);
    }

    [TestMethod]
    public void SetMetersCommand_IsUndoable_AndDoesNotChangeTime()
    {
        var chart = new Chart(120);
        double before = chart.Rulers.ToMs(TimeRef.Beat(10));
        var undo = new UndoStack();
        var cmd = new SetMetersCommand(chart.Meters, chart.Meters.With(8, Sig(7, 8)), "设置拍号");
        Assert.IsTrue(cmd.ChangesAnything);
        long v = chart.Meters.Version;
        undo.Execute(cmd);
        Assert.AreEqual(Sig(7, 8), chart.Meters.SignatureAt(9));
        Assert.IsGreaterThan(v, chart.Meters.Version);
        Assert.AreEqual(before, chart.Rulers.ToMs(TimeRef.Beat(10)));

        undo.Undo();
        Assert.IsFalse(chart.Meters.HasChanges);
        undo.Redo();
        Assert.AreEqual(Sig(7, 8), chart.Meters.SignatureAt(9));

        Assert.IsFalse(new SetMetersCommand(chart.Meters, chart.Meters.Points, "无变化").ChangesAnything);
    }

    [TestMethod]
    public void SetMetersCommand_DragStepsMergeIntoOneUndo()
    {
        var chart = new Chart(120);
        chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, Sig(3, 4))]);
        var undo = new UndoStack();
        var tx = undo.BeginTransaction("移动拍号点");
        foreach (double b in new[] { 8.25, 9.5, 10.75 })
            undo.Execute(new SetMetersCommand(chart.Meters, [chart.Meters.Points[0], new MeterPoint(b, Sig(3, 4))], "移动拍号点"));
        tx.Commit();
        Assert.AreEqual(1, undo.UndoCount);
        Assert.AreEqual(10.75, chart.Meters.BeatOf(1));
        undo.Undo();
        Assert.AreEqual(8, chart.Meters.BeatOf(1));
    }

    [TestMethod]
    public void AddRulersCommand_AddsAndRemoves()
    {
        var chart = new Chart(120);
        var undo = new UndoStack();
        var r1 = new Ruler { Id = new RulerId("R1"), Start = TimeRef.Beat(0), End = TimeRef.Beat(4), DivisionsPerBeat = 3, Beats = 4 };
        var r2 = new Ruler { Id = new RulerId("R2"), Start = TimeRef.Beat(4), End = TimeRef.Beat(7), DivisionsPerBeat = 3, Beats = 6 };
        undo.Execute(new AddRulersCommand(chart.Rulers, [r1, r2], "变成三连音"));
        Assert.IsTrue(chart.Rulers.Contains(r2.Id));
        Assert.AreEqual(1000.0 / 3, chart.Rulers.ToMs(new TimeRef(r1.Id, 2)), 1e-9);
        undo.Undo();
        Assert.IsFalse(chart.Rulers.Contains(r1.Id));
        Assert.IsFalse(chart.Rulers.Contains(r2.Id));

        undo.Redo();
        undo.Execute(new RemoveRulerCommand(chart.Rulers, r2));
        Assert.IsFalse(chart.Rulers.Contains(r2.Id));
        undo.Undo();
        Assert.IsTrue(chart.Rulers.Contains(r2.Id));
    }
}
