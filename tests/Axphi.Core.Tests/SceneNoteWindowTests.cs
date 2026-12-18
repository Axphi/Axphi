using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests;

/// <summary>
/// note 按下落距离开窗 (SceneEvaluator.UseNoteWindow) 不能漏画也不能多画: 和逐个计算再剔除的结果逐帧比较, 必须完全相同
/// (包括顺序)。随机谱面里有负速度、速度 0、Hold、有动画的 note 速度和位置、带表达式的属性、父子线、非法模式下的缩放。
/// </summary>
[TestClass]
public sealed class SceneNoteWindowTests
{
    /// <summary>假的表达式: 值随时间变化, 记下被求了几次 (表达式求值有副作用, 开窗不能少算)。</summary>
    private sealed class FakeBinding(Func<double, object, object> f) : IExpressionBinding
    {
        public int Calls;
        public long Generation => 0;

        public object Apply(double ms, ITimeResolver time, object value)
        {
            Calls++;
            return f(ms, value);
        }
    }

    private static Easing RandomEasing(Random rng) => rng.Next(4) switch
    {
        0 => Easing.Hold,
        1 => new PresetEasing(EasingPreset.BackOut),
        2 => new PresetEasing(EasingPreset.SineInOut),
        _ => Easing.Linear,
    };

    private static (Chart Chart, List<FakeBinding> Bindings) BuildChart(int seed)
    {
        var rng = new Random(seed);
        var chart = new Chart(130) { IsIllegalMode = rng.Next(2) == 0 };
        var bindings = new List<FakeBinding>();
        double[] lineSpeeds = [-2, -0.5, 0, 0.3, 1, 1, 2, 3];
        double[] noteSpeeds = [1, 1, 1, 0.5, 2, -1, 0, 0.1, 0.3, 5];
        int lineCount = 3 + rng.Next(5);
        for (int i = 0; i < lineCount; i++)
        {
            var line = new JudgeLine
            {
                Name = $"L{i}",
                SpeedMode = rng.Next(2) == 0 ? SpeedMode.Integral : SpeedMode.Realtime,
                HoldTail = rng.Next(2) == 0 ? HoldTailMode.Fixed : HoldTailMode.Varying,
            };
            if (rng.Next(4) == 0) line.Start = TimeRef.Ms(rng.Next(3000));
            if (rng.Next(4) == 0) line.End = TimeRef.Ms(15000 + rng.Next(5000));
            chart.AddLine(line);
            if (i > 0 && rng.Next(3) == 0) chart.SetParent(line, chart.Lines[rng.Next(i)].Id);

            var p = line.Properties;
            for (int k = 0; k < 6; k++)
            {
                var t = TimeRef.Ms(k * 4000 + rng.Next(2000));
                p.Speed.Add(new Keyframe<double>(t, lineSpeeds[rng.Next(lineSpeeds.Length)], RandomEasing(rng)));
                p.Position.Add(new Keyframe<Vec2>(t, new Vec2(rng.NextDouble() * 16 - 8, rng.NextDouble() * 9 - 4.5), RandomEasing(rng)));
                p.Rotation.Add(new Keyframe<double>(t, rng.NextDouble() * 720 - 360, RandomEasing(rng)));
                double sx = rng.Next(6) switch { 0 => 0, 1 => -1, 2 => 0.3, 3 => 2.5, _ => 1 };
                double sy = rng.Next(6) switch { 0 => 0, 1 => -1, 2 => 0.4, 3 => 3, _ => 1 };
                p.Scale.Add(new Keyframe<Vec2>(t, new Vec2(sx, sy), RandomEasing(rng)));
            }

            int notes = 40 + rng.Next(80);
            for (int j = 0; j < notes; j++)
            {
                double hit = rng.NextDouble() * 20000;
                var note = new Note((NoteKind)rng.Next(4), TimeRef.Ms(hit));
                if (note.Properties.Kind.InitialValue == NoteKind.Hold) note.HoldEnd = TimeRef.Ms(hit + rng.Next(3000));
                var np = note.Properties;
                np.Speed.InitialValue = noteSpeeds[rng.Next(noteSpeeds.Length)];
                double y = rng.Next(5) switch { 0 => rng.NextDouble() * 6 - 3, 1 => rng.NextDouble() * 40 - 20, _ => 0 };
                np.Position.InitialValue = new Vec2(rng.NextDouble() * 40 - 20, y);
                np.Rotation.InitialValue = rng.NextDouble() * 90;
                switch (rng.Next(12))
                {
                    case 0:
                        np.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(hit - 2000), new Vec2(-5, 2), RandomEasing(rng)));
                        np.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(hit), new Vec2(5, 0), RandomEasing(rng)));
                        break;
                    case 1:
                        np.Speed.Add(new Keyframe<double>(TimeRef.Ms(hit - 3000), 4, RandomEasing(rng)));
                        np.Speed.Add(new Keyframe<double>(TimeRef.Ms(hit - 500), -1, RandomEasing(rng)));
                        break;
                    case 2:
                    {
                        // 不影响剔除的属性带表达式: 也要照样求值
                        var b = new FakeBinding((ms, v) => (double)v + ms / 100);
                        bindings.Add(b);
                        np.Rotation.ExpressionEnabled = true;
                        np.Rotation.ExpressionText = "x";
                        np.Rotation.ExpressionBinding = b;
                        break;
                    }
                    case 3:
                    {
                        var b = new FakeBinding((ms, v) => (Vec2)v + new Vec2(Math.Sin(ms / 300) * 6, Math.Cos(ms / 500) * 3));
                        bindings.Add(b);
                        np.Position.ExpressionEnabled = true;
                        np.Position.ExpressionText = "x";
                        np.Position.ExpressionBinding = b;
                        break;
                    }
                    case 4:
                        np.Kind.Add(new Keyframe<NoteKind>(TimeRef.Ms(hit - 1000), NoteKind.Drag, Easing.Hold));
                        break;
                }
                line.AddNote(note);
            }
        }
        return (chart, bindings);
    }

    private static void AssertSameFrame(SceneFrame expected, SceneFrame actual, string context)
    {
        Assert.HasCount(expected.Notes.Length, actual.Notes, $"note 数, {context}");
        for (int i = 0; i < expected.Notes.Length; i++)
        {
            var e = expected.Notes[i];
            var a = actual.Notes[i];
            Assert.AreEqual((e.LineIndex, e.NoteIndex), (a.LineIndex, a.NoteIndex), $"第 {i} 个 note, {context}");
            Assert.AreEqual(e.Local, a.Local, context);
            Assert.AreEqual(e.Opacity, a.Opacity, context);
            Assert.AreEqual(e.HoldLength, a.HoldLength, context);
            Assert.AreEqual(e.Kind, a.Kind, context);
            Assert.AreEqual(e.Flags, a.Flags, context);
        }
        Assert.HasCount(expected.Effects.Length, actual.Effects, context);
        for (int i = 0; i < expected.Effects.Length; i++)
            Assert.AreEqual(expected.Effects[i], actual.Effects[i], context);
        Assert.AreEqual(expected.JudgedNotes, actual.JudgedNotes, context);
    }

    /// <summary>两个求值器分别开窗、不开窗, 在同一组时刻求值并比较; 同时比较表达式被求值的次数。</summary>
    private static void CompareAt(SceneEvaluator windowed, SceneEvaluator full, List<FakeBinding> bindings, IEnumerable<double> times, string context)
    {
        foreach (double t in times)
        {
            int before = bindings.Sum(b => b.Calls);
            var a = windowed.Evaluate(t);
            int windowedCalls = bindings.Sum(b => b.Calls) - before;
            before = bindings.Sum(b => b.Calls);
            var e = full.Evaluate(t);
            int fullCalls = bindings.Sum(b => b.Calls) - before;
            AssertSameFrame(e, a, $"{context}, t = {t}");
            Assert.AreEqual(fullCalls, windowedCalls, $"表达式求值次数, {context}, t = {t}");
        }
    }

    private static List<double> Times(int seed)
    {
        var rng = new Random(seed * 7 + 1);
        var times = new List<double>();
        for (double t = -500; t < 22000; t += 97.3) times.Add(t);
        for (int i = 0; i < 150; i++) times.Add(rng.NextDouble() * 23000 - 1000);
        return times;
    }

    [TestMethod]
    public void WindowedNotes_MatchFullEvaluation_RandomCharts()
    {
        double[] cullScales = [SceneMetrics.MinCullScale, SceneMetrics.DefaultCullScale, 10];
        for (int seed = 1; seed <= 16; seed++)
        {
            var (chart, bindings) = BuildChart(seed);
            double cull = cullScales[seed % cullScales.Length];
            var windowed = new SceneEvaluator(chart) { CullScale = cull };
            var full = new SceneEvaluator(chart) { CullScale = cull, UseNoteWindow = false };
            CompareAt(windowed, full, bindings, Times(seed), $"seed {seed}");
        }
    }

    [TestMethod]
    public void WindowedNotes_StillMatchAfterEdits()
    {
        for (int seed = 30; seed < 34; seed++)
        {
            var (chart, bindings) = BuildChart(seed);
            var windowed = new SceneEvaluator(chart);
            var full = new SceneEvaluator(chart) { UseNoteWindow = false };
            var times = Times(seed).Take(120).ToList();
            CompareAt(windowed, full, bindings, times, $"seed {seed}");

            void Edit(string what, Action edit)
            {
                edit();
                windowed.Invalidate();
                full.Invalidate();
                CompareAt(windowed, full, bindings, times, $"seed {seed}, {what}");
            }

            var line = chart.Lines[0];
            var note = line.Notes.First(n => n.HoldEnd is null && !n.Properties.Speed.IsAnimated && !n.Properties.Position.IsAnimated);
            // 判定线 (非速度) 的关键帧: 开窗表沿用
            Edit("线位置关键帧", () => line.Properties.Position.Replace(0, line.Properties.Position.Keyframes[0] with { Value = new Vec2(3, -2) }));
            // note 的速度、位置初始值变了: 开窗表要重建
            Edit("note 速度", () => note.Properties.Speed.InitialValue = 0.4);
            Edit("note 位置", () => note.Properties.Position.InitialValue = new Vec2(1, 8));
            Edit("note 速度为 0", () => note.Properties.Speed.InitialValue = 0);
            Edit("note 时间", () => note.HitTime = TimeRef.Ms(5000));
            // 线速、流速模式
            Edit("线速关键帧", () => line.Properties.Speed.Replace(1, line.Properties.Speed.Keyframes[1] with { Value = -3 }));
            Edit("流速模式", () => line.SpeedMode = line.SpeedMode == SpeedMode.Integral ? SpeedMode.Realtime : SpeedMode.Integral);
            // 加表达式 (没有经过 Invalidate 也要生效: 开窗表按表达式计数重建)
            var b = new FakeBinding((ms, v) => (Vec2)v + new Vec2(0, Math.Sin(ms / 200) * 4));
            bindings.Add(b);
            Edit("note 位置表达式", () =>
            {
                note.Properties.Position.ExpressionEnabled = true;
                note.Properties.Position.ExpressionText = "x";
                note.Properties.Position.ExpressionBinding = b;
            });
            // 加、删 note
            Edit("加 note", () => line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(8000))));
            Edit("删 note", () => line.RemoveNote(line.Notes[0]));
            // BPM
            Edit("BPM", () => chart.Tempo.InitialBpm = 170);
        }
    }

    [TestMethod]
    public void WindowTable_RebuiltWhenNoteSpeedOrPositionChanges()
    {
        // 线转 90°: 线的局部 Y 对应画面的 X (剔除范围 ±24), 范围的半对角线约 27.5
        var chart = new Chart(120);
        var line = new JudgeLine { Name = "L" };
        line.Properties.Rotation.InitialValue = 90;
        chart.AddLine(line);
        // 头离线 30 (在范围外), 往回挪 9 之后是 21 (在范围里)
        var far = new Note(NoteKind.Tap, TimeRef.Ms(30 / SceneMetrics.FlowPerSecond * 1000));
        var slow = new Note(NoteKind.Tap, TimeRef.Ms(10_000));
        line.AddNote(far);
        line.AddNote(slow);
        var windowed = new SceneEvaluator(chart);
        var full = new SceneEvaluator(chart) { UseNoteWindow = false };
        var times = new List<double> { 0, 0, 0 };
        CompareAt(windowed, full, [], times, "开始");
        Assert.IsEmpty(windowed.Evaluate(0).Notes);

        far.Properties.Position.InitialValue = new Vec2(0, -9);
        windowed.Invalidate();
        full.Invalidate();
        CompareAt(windowed, full, [], times, "位置");
        Assert.HasCount(1, windowed.Evaluate(0).Notes);

        slow.Properties.Speed.InitialValue = 0;
        windowed.Invalidate();
        full.Invalidate();
        CompareAt(windowed, full, [], times, "速度为 0");
        Assert.HasCount(2, windowed.Evaluate(0).Notes);
    }
}
