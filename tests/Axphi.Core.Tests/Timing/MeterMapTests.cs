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
    public void ChangingEarlierMeter_LaterPointsKeepTheirBar()
    {
        var m = new MeterMap();
        // 全是 4/4, 第 16 拍 (第 5 小节开头) 起 3/4
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(16, Sig(3, 4))]);
        Assert.AreEqual((4L, 0.0), m.PositionOf(1));
        m.SetPoints(m.With(0, Sig(5, 4)));
        // 第一个拍号改成 5/4: 3/4 仍在第 5 小节开头, 也就是第 20 拍
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, Sig(5, 4)), new MeterPoint(20, Sig(3, 4)) }, m.Points.ToArray());
        Assert.AreEqual((4L, 0.0), m.PositionOf(1));
        Assert.AreEqual(4, m.StartBarOf(1));
        Assert.IsFalse(m.Bars(0, 30).Any(b => b.IsTruncated));

        m.SetPoints(m.Without(1));
        Assert.HasCount(1, m.Points);
        m.SetPoints(m.Without(0)); // 第 0 拍的恢复成 4/4
        Assert.AreEqual(TimeSignature.Common, m.Points[0].Signature);
    }

    [TestMethod]
    public void ChangingEarlierMeter_MidBarPointsKeepTheirOffset_ChainFollows()
    {
        var m = new MeterMap();
        // 4/4; 第 5 小节的 2.5 拍处 (第 18.5 拍) 起 3/4; 它后面第 3 个小节 (第 8 小节, 第 24.5 拍) 起 2/4
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(18.5, Sig(3, 4)), new MeterPoint(24.5, Sig(2, 4))]);
        Assert.AreEqual((4L, 2.5), m.PositionOf(1));
        Assert.AreEqual((7L, 0.0), m.PositionOf(2));
        m.SetPoints(m.With(0, Sig(5, 4)));
        // 5/4: 第 5 小节从第 20 拍起, 3/4 仍在它的 2.5 拍处 = 第 22.5 拍; 2/4 仍在第 8 小节开头 = 22.5 + 2×3 = 第 28.5 拍
        CollectionAssert.AreEqual(new[] { 0, 22.5, 28.5 }, m.PointBeats.ToArray());
        Assert.AreEqual((4L, 2.5), m.PositionOf(1));
        Assert.AreEqual((7L, 0.0), m.PositionOf(2));
        Assert.AreEqual(new MeterBar(4, 20, Sig(5, 4), 2.5), m.Bar(4));

        // 中间的拍号点改拍号: 前面的不动, 后面的跟着 (6/8 一小节也是 3 拍: 不动; 2/4 一小节 2 拍: 第 8 小节 = 22.5 + 2×2)
        m.SetPoints(m.With(22.5, Sig(6, 8)));
        CollectionAssert.AreEqual(new[] { 0, 22.5, 28.5 }, m.PointBeats.ToArray());
        m.SetPoints(m.With(22.5, Sig(2, 4)));
        CollectionAssert.AreEqual(new[] { 0, 22.5, 26.5 }, m.PointBeats.ToArray());
        Assert.AreEqual(Sig(5, 4), m.Points[0].Signature);
    }

    [TestMethod]
    public void ChangingEarlierMeter_BarTooShort_PointMovesToTheBarEnd()
    {
        var m = new MeterMap();
        // 4/4; 第 5 小节的 3.5 拍处 (第 19.5 拍) 起 2/4
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(19.5, Sig(2, 4))]);
        m.SetPoints(m.With(0, Sig(3, 4)));
        // 3/4 的第 5 小节 (第 12~15 拍) 只有 3 拍, 放不下 3.5 拍处: 退到小节末尾 (第 6 小节开头)
        CollectionAssert.AreEqual(new[] { 0, 15.0 }, m.PointBeats.ToArray());
        Assert.AreEqual(5, m.StartBarOf(1));
        Assert.IsFalse(m.Bar(4).IsTruncated);
    }

    [TestMethod]
    public void DeletingOrAddingEarlierPoint_LaterPointsKeepTheirBar()
    {
        var m = new MeterMap();
        // 第 8 拍 (第 3 小节) 起 3/4, 第 14 拍 (第 5 小节) 起 4/4
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, Sig(3, 4)), new MeterPoint(14, TimeSignature.Common)]);
        var before = m.Points.ToList();

        // 删掉 3/4: 4/4 仍在第 5 小节开头 = 第 16 拍
        m.SetPoints(m.Without(1));
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, TimeSignature.Common), new MeterPoint(16, TimeSignature.Common) }, m.Points.ToArray());
        m.SetPoints(before);

        // 一次删两个 (只剩第 0 拍的)
        m.SetPoints(m.Without([1, 2]));
        Assert.HasCount(1, m.Points);
        m.SetPoints(before);

        // 在第 4 拍 (第 2 小节开头) 加 2/4: 第 2 小节起每小节 2 拍, 3/4 仍在第 3 小节开头 = 第 6 拍, 4/4 在第 5 小节开头 = 6 + 2×3 = 第 12 拍
        m.SetPoints(m.With(4, Sig(2, 4)));
        CollectionAssert.AreEqual(new[] { 0, 4, 6, 12.0 }, m.PointBeats.ToArray());
        m.SetPoints(before);

        // 在第 2 拍 (第 1 小节中间) 加 4/4: 第 1 小节被截短, 后面的小节号都往前挪了 2 拍
        m.SetPoints(m.With(2, TimeSignature.Common));
        CollectionAssert.AreEqual(new[] { 0, 2, 6, 12.0 }, m.PointBeats.ToArray());
        m.SetPoints(before);

        // 在后面的拍号点之后加: 前面的都不动
        m.SetPoints(m.With(30, Sig(7, 8)));
        CollectionAssert.AreEqual(new[] { 0, 8, 14, 30.0 }, m.PointBeats.ToArray());
    }

    [TestMethod]
    public void AddingPointInsideTheSameBar_LaterPointKeepsDistanceFromBarStart()
    {
        var m = new MeterMap();
        // 第 3 小节 (第 8~12 拍) 的 3 拍处 (第 11 拍) 起 3/4
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(11, Sig(3, 4))]);
        // 同一小节的 2 拍处 (第 10 拍) 加 2/4: 第 3 小节到第 10 拍为止, 放不下 3 拍处 → 保持离小节开头 3 拍 = 原地不动
        m.SetPoints(m.With(10, Sig(2, 4)));
        CollectionAssert.AreEqual(new[] { 0, 10, 11.0 }, m.PointBeats.ToArray());

        // 加的点会让后面的点落到它上面: 后面的点回到原来的拍
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(16, Sig(3, 4))]);
        // 第 14 拍 (第 4 小节中间) 加 2/4: 它开始第 5 小节, 3/4 (第 5 小节开头) 会落在它上面 → 留在第 16 拍
        m.SetPoints(m.With(14, Sig(2, 4)));
        CollectionAssert.AreEqual(new[] { 0, 14, 16.0 }, m.PointBeats.ToArray());
        Assert.AreEqual(Sig(3, 4), m.Points[2].Signature);
    }

    [TestMethod]
    public void FollowingPointOnTupletTick_StaysOnTickWhenItCan()
    {
        var chart = new Chart(120);
        var r1 = new RulerId("R1");
        // 第 4~16 拍的三连音尺: 36 格, 一格 1/3 拍
        chart.Rulers.Add(new Ruler { Id = r1, Start = TimeRef.Beat(4), End = TimeRef.Beat(16), DivisionsPerBeat = 3, Beats = 12 });
        // 第 8 拍 (第 3 小节) 起 2/4; 第 19 格 (第 10⅓ 拍 = 第 4 小节的 ⅓ 拍处) 起 3/4
        var tick = new TimeRef(r1, 19);
        chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, Sig(2, 4)), new MeterPoint(tick, Sig(3, 4))]);
        var before = chart.Meters.Points.ToList();
        Assert.AreEqual(3, chart.Meters.PositionOf(2).Bar);
        Assert.AreEqual(1.0 / 3, chart.Meters.PositionOf(2).Offset, 1e-12);

        var undo = new UndoStack();
        // 2/4 改成 3/4: 第 4 小节从第 11 拍起, 新位置第 11⅓ 拍正好是第 22 格 → 仍在刻度上
        undo.Execute(new SetMetersCommand(chart.Meters, chart.Meters.With(8, Sig(3, 4)), "设置拍号"));
        Assert.AreEqual(new TimeRef(r1, 22), chart.Meters.Points[2].Time);
        Assert.AreEqual(11 + 1.0 / 3, chart.Meters.BeatOf(2), 1e-12);

        // 再改成 7/8: 第 4 小节从第 11.5 拍起, 新位置第 11⅚ 拍不是刻度 → 存成 B0 上的拍
        undo.Execute(new SetMetersCommand(chart.Meters, chart.Meters.With(8, Sig(7, 8)), "设置拍号"));
        var p = chart.Meters.Points[2];
        Assert.AreEqual(RulerId.Beat, p.Time.Ruler);
        Assert.AreEqual(11.5 + 1.0 / 3, p.Time.Local, 1e-9);
        Assert.AreEqual(Sig(3, 4), p.Signature);

        // 撤销: 一步一步恢复, 时刻原样 (又回到刻度上)
        undo.Undo();
        Assert.AreEqual(new TimeRef(r1, 22), chart.Meters.Points[2].Time);
        undo.Undo();
        CollectionAssert.AreEqual(before, chart.Meters.Points.ToArray());
        Assert.AreEqual(tick, chart.Meters.Points[2].Time);

        // 跑出连音尺的范围: 存成 B0 上的拍 (2/4 改成 8/4: 第 4 小节从第 16 拍起 → 第 16⅓ 拍)
        chart.Meters.SetPoints(chart.Meters.With(8, Sig(8, 4)));
        Assert.AreEqual(RulerId.Beat, chart.Meters.Points[2].Time.Ruler);
        Assert.AreEqual(16 + 1.0 / 3, chart.Meters.BeatOf(2), 1e-9);
    }

    [TestMethod]
    public void Rearrange_UndoRestoresEveryPointExactly_AndOtherTimesDoNotMove()
    {
        var chart = new Chart(120);
        chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(9.37, Sig(3, 4)), new MeterPoint(TimeRef.Ms(10000), Sig(2, 4))]);
        var before = chart.Meters.Points.ToList();
        double ms = chart.Rulers.ToMs(TimeRef.Beat(10));
        var undo = new UndoStack();
        undo.Execute(new SetMetersCommand(chart.Meters, chart.Meters.With(0, Sig(5, 4)), "设置拍号"));
        Assert.AreEqual(1, undo.UndoCount);
        // 3/4 在第 3 小节的 1.37 拍处 → 5/4 的第 3 小节从第 10 拍起 → 第 11.37 拍; 2/4 (毫秒尺上的, 第 20 拍)
        // 在 3/4 起的第 4 个小节 (第 6 小节) 的 1.63 拍处 → 11.37 + 3×3 + 1.63 = 第 22 拍, 存成 B0 上的拍
        Assert.AreEqual(11.37, chart.Meters.BeatOf(1), 1e-9);
        Assert.AreEqual(22, chart.Meters.BeatOf(2), 1e-9);
        Assert.AreEqual(RulerId.Beat, chart.Meters.Points[2].Time.Ruler);
        Assert.AreEqual(ms, chart.Rulers.ToMs(TimeRef.Beat(10)), "拍号不改变毫秒时间");

        undo.Undo();
        CollectionAssert.AreEqual(before, chart.Meters.Points.ToArray());
        Assert.AreEqual(TimeRef.Ms(10000), chart.Meters.Points[2].Time);
        undo.Redo();
        Assert.AreEqual(22, chart.Meters.BeatOf(2), 1e-9);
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
