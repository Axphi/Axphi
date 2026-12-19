using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.IO.Official;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

[TestClass]
public sealed class NullParentAnalysisTests
{
    public TestContext TestContext { get; set; } = null!;

    // 应用后世界运动允许的误差: 位置 0.002 屏 (世界 16×9), 角度 0.05°; 比较时留一点浮点余量
    private const double PosTolX = 0.002 * 16 * 1.0001, PosTolY = 0.002 * 9 * 1.0001, RotTol = 0.05 * 1.0001;

    private static Keyframe<T> Kf<T>(double beat, T value, Easing? easing = null) where T : struct =>
        new(TimeRef.Beat(beat), value, easing ?? Easing.Linear);

    private static Chart NewChart() => new(120) { Duration = TimeRef.Beat(10) };

    private static JudgeLine AddLine(Chart chart, string name)
    {
        var line = new JudgeLine { Name = name };
        chart.AddLine(line);
        return line;
    }

    private static int PosRotKeys(Chart chart) =>
        chart.Lines.Sum(l => l.Properties.Position.Keyframes.Count + l.Properties.Rotation.Keyframes.Count);

    /// <summary>记录每条线 (按 id) 在每 1/<paramref name="perBeat"/> 拍的世界位置和角度。</summary>
    private static Dictionary<string, (Vec2 P, double R)[]> Snapshot(Chart chart, int perBeat = 64)
    {
        var ev = new SceneEvaluator(chart);
        var result = new Dictionary<string, (Vec2, double)[]>();
        double end = chart.Rulers.ToBeat(chart.Duration);
        int n = (int)(end * perBeat) + 1;
        for (int i = 0; i < chart.Lines.Count; i++)
        {
            var samples = new (Vec2, double)[n];
            for (int k = 0; k < n; k++)
            {
                var w = ev.LineWorldAt(i, chart.Rulers.ToMs(TimeRef.Beat(k / (double)perBeat)));
                samples[k] = (new Vec2(w.M31, w.M32), Math.Atan2(w.M12, w.M11) * 180 / Math.PI);
            }
            result[chart.Lines[i].Id] = samples;
        }
        return result;
    }

    /// <summary>before 里每条线的世界运动在 after 里都保持在容差内, 返回最大误差 (x 屏, y 屏, 角度)。</summary>
    private static (double X, double Y, double R) AssertSameMotion(
        Dictionary<string, (Vec2 P, double R)[]> before, Dictionary<string, (Vec2 P, double R)[]> after,
        double tolX = PosTolX, double tolY = PosTolY, double tolR = RotTol)
    {
        double ex = 0, ey = 0, er = 0;
        foreach (var (id, a) in before)
        {
            Assert.IsTrue(after.TryGetValue(id, out var b), $"线 {id} 不见了");
            for (int k = 0; k < a.Length; k++)
            {
                double dx = Math.Abs(a[k].P.X - b[k].P.X), dy = Math.Abs(a[k].P.Y - b[k].P.Y);
                double dr = Math.Abs(Math.IEEERemainder(a[k].R - b[k].R, 360));
                Assert.IsLessThanOrEqualTo(tolX, dx, $"线 {id} 第 {k} 个采样 x");
                Assert.IsLessThanOrEqualTo(tolY, dy, $"线 {id} 第 {k} 个采样 y");
                Assert.IsLessThanOrEqualTo(tolR, dr, $"线 {id} 第 {k} 个采样角度");
                ex = Math.Max(ex, dx / 16);
                ey = Math.Max(ey, dy / 9);
                er = Math.Max(er, dr);
            }
        }
        return (ex, ey, er);
    }

    // 三条线沿同一条路径平移 (含缓动、停顿和 Hold 跳变), 另有一条独立运动的线
    private static (Chart Chart, JudgeLine[] Group, JudgeLine Other) TranslationChart()
    {
        var chart = NewChart();
        Vec2[] path = [new(0, 0), new(3, 1), new(3, 1), new(-2, -1), new(1, 2), new(0, 0)];
        Easing[] easings = [new PresetEasing(EasingPreset.QuadOut), Easing.Linear, new PresetEasing(EasingPreset.SineInOut),
                            Easing.Hold, Easing.Linear, Easing.Linear];
        Vec2[] offsets = [new(-4, 0), new(0, 2), new(4, -1)];
        var group = new JudgeLine[offsets.Length];
        for (int i = 0; i < offsets.Length; i++)
        {
            var line = group[i] = AddLine(chart, $"组 {i}");
            line.Properties.Position.InitialValue = offsets[i];
            for (int k = 0; k < path.Length; k++)
                line.Properties.Position.Add(Kf(1 + k, path[k] + offsets[i], easings[k]));
            line.Properties.Rotation.InitialValue = 10 * i;
            line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(2 + i)));
        }
        var other = AddLine(chart, "独立");
        other.Properties.Position.Add(Kf(0, new Vec2(0, -3)));
        other.Properties.Position.Add(Kf(3, new Vec2(2, -3.5), new PresetEasing(EasingPreset.CubicIn)));
        other.Properties.Position.Add(Kf(8, new Vec2(5, -2)));
        return (chart, group, other);
    }

    [TestMethod]
    public void TranslationGroup_DetectApplyUndo()
    {
        var (chart, group, other) = TranslationChart();
        var groupIds = group.Select(l => l.Id).ToHashSet();

        var candidates = NullParentAnalyzer.Analyze(chart);
        Assert.HasCount(1, candidates);
        var c = candidates[0];
        Assert.AreEqual(RigidGroupKind.Translation, c.Kind);
        Assert.IsTrue(groupIds.SetEquals(c.LineIds));
        Assert.AreEqual(1, c.StartBeat, 1e-9);
        Assert.AreEqual(6, c.EndBeat, 1e-9);
        Assert.AreEqual(18, c.KeyframesBefore);
        Assert.IsGreaterThanOrEqualTo(10, c.SavedKeyframes);
        Assert.AreEqual(0, c.RotationDegrees, 1e-9);

        // 分析不改动谱面
        Assert.HasCount(4, chart.Lines);
        Assert.IsTrue(group.All(l => l.ParentId is null && l.Properties.Position.Keyframes.Count == 6));

        var before = Snapshot(chart);
        int keysBefore = PosRotKeys(chart);
        var oldKeys = group.Select(l => l.Properties.Position.Keyframes.ToList()).ToList();

        var stack = new UndoStack();
        var cmd = new ApplyNullParentsCommand(chart, candidates);
        stack.Execute(cmd);

        // 空对象线: 普通判定线, 透明, 没有音符, 只在窗口里动
        Assert.HasCount(5, chart.Lines);
        var nullLine = chart.Lines.Single(l => l.Name.StartsWith(ApplyNullParentsCommand.NullLineNamePrefix));
        Assert.AreEqual("空对象线 1", nullLine.Name);
        Assert.AreSame(nullLine, cmd.NullLines.Single());
        Assert.AreEqual(0, nullLine.Properties.Opacity.InitialValue);
        Assert.IsFalse(nullLine.Properties.Opacity.IsAnimated);
        Assert.IsEmpty(nullLine.Notes);
        Assert.IsNull(nullLine.ParentId);
        Assert.IsFalse(nullLine.Properties.Rotation.IsAnimated);
        var times = nullLine.Properties.Position.Resolve(chart.Time).Times;
        Assert.IsNotEmpty(times);
        Assert.IsTrue(times.All(t => t >= c.StartMs - 1e-6 && t <= c.EndMs + 1e-6));

        foreach (var line in group)
        {
            Assert.AreEqual(nullLine.Id, line.ParentId);
            Assert.HasCount(1, line.Notes);
        }
        Assert.IsNull(other.ParentId);

        var after = Snapshot(chart);
        AssertSameMotion(before, after);
        Assert.AreEqual(keysBefore - c.SavedKeyframes, PosRotKeys(chart));

        // 一步撤销回到原样
        Assert.IsTrue(stack.CanUndo);
        stack.Undo();
        Assert.HasCount(4, chart.Lines);
        Assert.IsNull(chart.FindLine(nullLine.Id));
        for (int i = 0; i < group.Length; i++)
        {
            Assert.IsNull(group[i].ParentId);
            CollectionAssert.AreEqual(oldKeys[i], group[i].Properties.Position.Keyframes.ToList());
        }
        Assert.IsFalse(stack.CanUndo);
        AssertSameMotion(before, Snapshot(chart), 1e-12, 1e-12, 1e-12);

        stack.Redo();
        Assert.HasCount(5, chart.Lines);
        Assert.AreEqual(nullLine.Id, group[0].ParentId);
        AssertSameMotion(before, Snapshot(chart));
    }

    [TestMethod]
    public void TranslationGroup_ExportBakesParentChain()
    {
        var (chart, group, _) = TranslationChart();
        var options = new OfficialExportOptions { BpmMultiplier = 1 };
        var exportedBefore = OfficialChartExporter.Export(chart, options).Chart;

        var candidates = NullParentAnalyzer.Analyze(chart);
        var cmd = new ApplyNullParentsCommand(chart, candidates);
        cmd.Execute();
        var nullLine = cmd.NullLines.Single();

        var exported = OfficialChartExporter.Export(chart, options).Chart;
        Assert.HasCount(chart.Lines.Count, exported.JudgeLineList);
        int nullIndex = chart.Lines.ToList().IndexOf(nullLine);
        var n = exported.JudgeLineList[nullIndex];
        Assert.IsEmpty(n.NotesAbove);
        Assert.IsEmpty(n.NotesBelow);
        Assert.IsTrue(n.JudgeLineDisappearEvents.All(e => e.Start == 0 && e.End == 0));

        // 组里的线导出后 (父级链烘焙进世界坐标) 和应用前导出的运动一致
        for (int i = 0; i < 4; i++)
        {
            var a = exportedBefore.JudgeLineList[i];
            var b = exported.JudgeLineList[chart.Lines.ToList().IndexOf(chart.Lines.First(l => l.Name == (i < 3 ? $"组 {i}" : "独立")))];
            Assert.HasCount(a.NotesAbove.Count, b.NotesAbove);
            for (double t = 0; t <= 320; t += 0.5)
            {
                var (ax, ay) = Move(a.JudgeLineMoveEvents, t);
                var (bx, by) = Move(b.JudgeLineMoveEvents, t);
                Assert.AreEqual(ax, bx, 0.004, $"线 {i} T{t} x");
                Assert.AreEqual(ay, by, 0.004, $"线 {i} T{t} y");
                Assert.AreEqual(Value(a.JudgeLineRotateEvents, t), Value(b.JudgeLineRotateEvents, t), 0.1, $"线 {i} T{t} 角度");
            }
        }
    }

    private static (double X, double Y) Move(List<OfficialMoveEvent> events, double t)
    {
        var e = events.Last(e => e.StartTime <= t);
        double u = e.EndTime > e.StartTime ? Math.Clamp((t - e.StartTime) / (e.EndTime - e.StartTime), 0, 1) : 0;
        return (e.Start + (e.End - e.Start) * u, e.Start2 + (e.End2 - e.Start2) * u);
    }

    private static double Value(List<OfficialValueEvent> events, double t)
    {
        var e = events.Last(e => e.StartTime <= t);
        double u = e.EndTime > e.StartTime ? Math.Clamp((t - e.StartTime) / (e.EndTime - e.StartTime), 0, 1) : 0;
        return e.Start + (e.End - e.Start) * u;
    }

    // 三条线绕不在任何线上的点 (2, 1) 公转并自转 (位置按 1/16 拍采样成折线, 像导入的官谱那样)
    private static (Chart Chart, JudgeLine[] Group) RotationChart()
    {
        var chart = NewChart();
        var center = new Vec2(2, 1);
        Vec2[] arms = [new(3, 0), new(-1.5, 2.6), new(-1.5, -2.6)];
        // 公转角: 第 1~5 拍 0 → 180 (线性), 第 5~7 拍 180 → 90 (缓出)
        var phiProp = new AnimatedProperty<double>();
        phiProp.Add(Kf(1, 0.0));
        phiProp.Add(Kf(5, 180.0, new PresetEasing(EasingPreset.QuadOut)));
        phiProp.Add(Kf(7, 90.0));
        var group = new JudgeLine[arms.Length];
        for (int i = 0; i < arms.Length; i++)
        {
            var line = group[i] = AddLine(chart, $"转 {i}");
            line.Properties.Position.InitialValue = center + arms[i];
            for (int k = 0; k <= 6 * 16; k++)
            {
                double beat = 1 + k / 16.0;
                double phi = phiProp.Evaluate(chart.Rulers.ToMs(TimeRef.Beat(beat)), chart.Time);
                line.Properties.Position.Add(Kf(beat, center + arms[i].Rotate(phi)));
            }
            double theta0 = 30 + 40 * i;
            line.Properties.Rotation.InitialValue = theta0;
            line.Properties.Rotation.Add(Kf(1, theta0));
            line.Properties.Rotation.Add(Kf(5, theta0 + 180, new PresetEasing(EasingPreset.QuadOut)));
            line.Properties.Rotation.Add(Kf(7, theta0 + 90));
        }
        return (chart, group);
    }

    [TestMethod]
    public void RotationGroup_NullAtPivotWithRotation()
    {
        var (chart, group) = RotationChart();
        var candidates = NullParentAnalyzer.Analyze(chart);
        Assert.HasCount(1, candidates);
        var c = candidates[0];
        Assert.AreEqual(RigidGroupKind.Rotation, c.Kind);
        Assert.IsTrue(group.Select(l => l.Id).ToHashSet().SetEquals(c.LineIds));
        Assert.IsTrue(c.FixedCenter);
        Assert.AreEqual(2, c.Center.X, 0.05);
        Assert.AreEqual(1, c.Center.Y, 0.05);
        Assert.AreEqual(90, c.RotationDegrees, 0.5);
        Assert.IsGreaterThan(200, c.SavedKeyframes);

        var before = Snapshot(chart);
        var cmd = new ApplyNullParentsCommand(chart, candidates);
        cmd.Execute();
        var nullLine = cmd.NullLines.Single();
        Assert.AreEqual(0, nullLine.Properties.Opacity.InitialValue);
        // 中心固定: 空对象线不平移, 只转
        Assert.IsFalse(nullLine.Properties.Position.IsAnimated);
        Assert.AreEqual(2, nullLine.Properties.Position.InitialValue.X, 0.05);
        Assert.AreEqual(1, nullLine.Properties.Position.InitialValue.Y, 0.05);
        Assert.IsTrue(nullLine.Properties.Rotation.IsAnimated);
        Assert.IsLessThanOrEqualTo(4, nullLine.Properties.Rotation.Keyframes.Count);
        foreach (var line in group)
        {
            Assert.AreEqual(nullLine.Id, line.ParentId);
            Assert.IsLessThanOrEqualTo(4, line.Properties.Position.Keyframes.Count);
            Assert.IsLessThanOrEqualTo(2, line.Properties.Rotation.Keyframes.Count);
        }
        AssertSameMotion(before, Snapshot(chart));

        cmd.Undo();
        AssertSameMotion(before, Snapshot(chart), 1e-12, 1e-12, 1e-12);
        Assert.IsTrue(group.All(l => l.ParentId is null && l.Properties.Position.Keyframes.Count == 97));
    }

    [TestMethod]
    public void SharedSpin_ExtractsCommonTurnWithoutChangingEarlierOrLaterMotion()
    {
        var chart = NewChart();
        var center = new Vec2(3, -2);
        foreach (int offset in new[] { 0, 60, -60, 90 })
        {
            var p = AddLine(chart, offset.ToString()).Properties;
            p.Position.SetAll([Kf(0, new Vec2(offset, 0)), Kf(2, center), Kf(8, center), Kf(10, new Vec2(0, offset))]);
            p.Rotation.SetAll([Kf(0, offset * 2d), Kf(3, (double)offset),
                Kf(4, (double)offset, new PresetEasing(EasingPreset.CubicIn)), Kf(8, offset + (offset == 90 ? -120d : 120d))]);
        }
        var before = Snapshot(chart);
        var group = NullParentAnalyzer.Analyze(chart).Single(g => g.StartBeat == 4 && g.EndBeat == 8);
        Assert.HasCount(3, group.LineIds);
        Assert.AreEqual(center, group.Center);
        var cmd = new ApplyNullParentsCommand(chart, [group]);
        cmd.Execute();
        AssertSameMotion(before, Snapshot(chart));
        cmd.Undo();
        AssertSameMotion(before, Snapshot(chart));
    }

    [TestMethod]
    public void IndependentOrStaticLines_NoCandidate()
    {
        var chart = NewChart();
        AddLine(chart, "静止 1").Properties.Position.InitialValue = new Vec2(-3, 0);
        AddLine(chart, "静止 2").Properties.Position.InitialValue = new Vec2(3, 0);
        var a = AddLine(chart, "A");
        a.Properties.Position.Add(Kf(0, new Vec2(-5, 2)));
        a.Properties.Position.Add(Kf(4, new Vec2(5, 2), new PresetEasing(EasingPreset.SineInOut)));
        a.Properties.Position.Add(Kf(8, new Vec2(0, -2)));
        var b = AddLine(chart, "B");
        b.Properties.Position.Add(Kf(0, new Vec2(4, -3)));
        b.Properties.Position.Add(Kf(2, new Vec2(-4, 0)));
        b.Properties.Position.Add(Kf(6, new Vec2(1, 3), new PresetEasing(EasingPreset.CubicOut)));
        b.Properties.Rotation.Add(Kf(0, 0.0));
        b.Properties.Rotation.Add(Kf(8, 360.0));

        Assert.IsEmpty(NullParentAnalyzer.Analyze(chart));
    }

    [TestMethod]
    public void BriefCoincidence_NoCandidate()
    {
        // 两条线只在第 2 ~ 2.25 拍 (短于 0.5 拍) 速度相同
        var chart = NewChart();
        var a = AddLine(chart, "A");
        a.Properties.Position.Add(Kf(0, new Vec2(-8, 0)));
        a.Properties.Position.Add(Kf(8, new Vec2(8, 0)));
        var b = AddLine(chart, "B");
        b.Properties.Position.Add(Kf(0, new Vec2(-6, 2)));
        b.Properties.Position.Add(Kf(2, new Vec2(1, 2)));
        b.Properties.Position.Add(Kf(2.25, new Vec2(1.5, 2)));
        b.Properties.Position.Add(Kf(3, new Vec2(-3, 2)));
        b.Properties.Position.Add(Kf(8, new Vec2(0, 2)));

        Assert.IsEmpty(NullParentAnalyzer.Analyze(chart));
    }

    [TestMethod]
    public void IneligibleLines_AreSkipped()
    {
        var (chart, group, _) = TranslationChart();
        // 已有父级 / 锚点有动画 / 有表达式的线不参与分析
        var parent = AddLine(chart, "父");
        chart.SetParent(group[0], parent.Id);
        group[1].Properties.Anchor.Add(Kf(0, new Vec2(0.1, 0)));
        group[2].Properties.Position.ExpressionEnabled = true;

        Assert.IsFalse(NullParentAnalyzer.IsEligible(group[0]));
        Assert.IsFalse(NullParentAnalyzer.IsEligible(group[1]));
        Assert.IsFalse(NullParentAnalyzer.IsEligible(group[2]));
        Assert.IsTrue(NullParentAnalyzer.IsEligible(parent));
        Assert.IsEmpty(NullParentAnalyzer.Analyze(chart));
    }

    [TestMethod]
    public void TwoCandidates_NamesAreUniqueAndConflictsRejected()
    {
        var (chart, _, _) = TranslationChart();
        AddLine(chart, "空对象线 1");     // 名字已被占用, 新建的应该跳过
        var candidates = NullParentAnalyzer.Analyze(chart);
        Assert.HasCount(1, candidates);
        Assert.IsFalse(candidates[0].ConflictsWith(candidates[0]));   // 自己和自己不算冲突
        Assert.ThrowsExactly<InvalidOperationException>(() => new ApplyNullParentsCommand(chart, [candidates[0], candidates[0]]));

        var cmd = new ApplyNullParentsCommand(chart, candidates);
        cmd.Execute();
        Assert.AreEqual("空对象线 2", cmd.NullLines.Single().Name);
        // 应用之后组里的线已经有父级, 同一个候选不能再应用
        Assert.ThrowsExactly<InvalidOperationException>(() => new ApplyNullParentsCommand(chart, candidates));
    }

    [TestMethod]
    public void RealChart_WorldMotionPreserved()
    {
        // 实际谱面 (不在仓库里, 找不到就跳过)
        string[] paths =
        [
            @"D:\claude\workspace\axphi\scratch\easing_study\charts\316-AT.json",
            @"D:\claude\workspace\axphi\scratch\easing_study\charts\local-SATELLITE-AT.json",
        ];
        var path = paths.FirstOrDefault(File.Exists);
        if (path is null) Assert.Inconclusive("找不到实际谱面");

        var (project, _) = OfficialChartImporter.ImportFile(path);
        var chart = project.Chart;
        var candidates = NullParentAnalyzer.Analyze(chart, new NullParentOptions { CancellationToken = TestContext.CancellationToken });
        Assert.IsNotEmpty(candidates);
        var chosen = new List<NullParentCandidate>();
        foreach (var c in candidates.OrderByDescending(c => c.SavedKeyframes))
            if (!chosen.Any(x => x.ConflictsWith(c))) chosen.Add(c);

        var before = Snapshot(chart, 16);
        int keys = PosRotKeys(chart);
        var cmd = new ApplyNullParentsCommand(chart, chosen);
        cmd.Execute();
        var err = AssertSameMotion(before, Snapshot(chart, 16));
        Assert.AreEqual(keys - chosen.Sum(c => c.SavedKeyframes), PosRotKeys(chart));
        TestContext.WriteLine($"{Path.GetFileName(path)}: {candidates.Count} 个候选, 应用 {chosen.Count} 个, 关键帧 {keys} → {PosRotKeys(chart)}, 最大误差 {err}");
    }
}
