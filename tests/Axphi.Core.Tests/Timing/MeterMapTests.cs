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
    public void Normalize_SnapsToPreviousBarLines_AndAddsDefaultAtZero()
    {
        var points = MeterMap.Normalize([new MeterPoint(17.2, Sig(3, 4)), new MeterPoint(23, Sig(7, 8))]);
        // 17.2 → 4/4 最近的小节线 16; 23 → 3/4 (从 16 起) 最近的小节线 22
        CollectionAssert.AreEqual(new[]
        {
            new MeterPoint(0, TimeSignature.Common), new MeterPoint(16, Sig(3, 4)), new MeterPoint(22, Sig(7, 8)),
        }, points.ToArray());

        // 吸到前一个点本身上: 代替它; 负位置丢掉; 同位置保留后给的
        points = MeterMap.Normalize([new MeterPoint(-4, Sig(2, 4)), new MeterPoint(0, Sig(3, 4)), new MeterPoint(1, Sig(5, 4)),
            new MeterPoint(10, Sig(2, 4)), new MeterPoint(10, Sig(6, 8))]);
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, Sig(5, 4)), new MeterPoint(10, Sig(6, 8)) }, points.ToArray());
    }

    [TestMethod]
    public void BarLines_AlwaysOnUnitGrid()
    {
        var m = new MeterMap();
        m.SetPoints([new MeterPoint(0, Sig(7, 32)), new MeterPoint(0.875 * 3, Sig(5, 16)), new MeterPoint(10, Sig(3, 2))]);
        foreach (var bar in m.Bars(-3, 40))
        {
            double units = bar.Start * MeterMap.UnitsPerBeat;
            Assert.AreEqual(Math.Round(units), units, 1e-9, $"第 {bar.Index} 小节在 {bar.Start}");
        }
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
    public void ChangingEarlierMeter_KeepsLaterPointsNearTheirBeats()
    {
        var m = new MeterMap();
        m.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(16, Sig(3, 4))]);
        m.SetPoints(m.With(0, Sig(5, 4)));
        // 16 拍不在 5/4 的小节线上: 就近吸到 15
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, Sig(5, 4)), new MeterPoint(15, Sig(3, 4)) }, m.Points.ToArray());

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
