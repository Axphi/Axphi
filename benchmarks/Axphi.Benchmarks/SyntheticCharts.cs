using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Benchmarks;

public enum ChartVariant
{
    /// <summary>判定线的每个属性都有关键帧, note 没有动画 (最常见的谱)。</summary>
    Plain,

    /// <summary>同上, 另外每个 note 的位置、速度、旋转都有关键帧。</summary>
    AnimatedNotes,

    /// <summary>同 <see cref="Plain"/>, 另外一些判定线属性、少数 note 和几个关键帧带表达式。</summary>
    Expressions,
}

/// <summary>用固定种子生成的合成谱面 (不读任何文件)。</summary>
public static class SyntheticCharts
{
    public const double DurationMs = 180_000;

    public static Chart Build(ChartVariant variant, int lines = 50, int notesPerLine = 100, int keyframesPerProperty = 40, int seed = 12345)
    {
        var rng = new Random(seed);
        var chart = new Chart(150) { Duration = TimeRef.Ms(DurationMs) };
        Easing[] easings =
        [
            Easing.Linear, Easing.Hold, new PresetEasing(EasingPreset.SineInOut), new PresetEasing(EasingPreset.QuadOut),
            new PresetEasing(EasingPreset.CubicIn), new PresetEasing(EasingPreset.BackOut),
        ];
        Easing E() => easings[rng.Next(easings.Length)];

        for (int i = 0; i < lines; i++)
        {
            var line = new JudgeLine { Name = $"L{i}", SpeedMode = i % 7 == 3 ? SpeedMode.Realtime : SpeedMode.Integral };
            chart.AddLine(line);
            // 后 1/5 的线挂到前面的线上
            if (i >= lines * 4 / 5) chart.SetParent(line, chart.Lines[i - lines * 4 / 5].Id);

            var p = line.Properties;
            for (int k = 0; k < keyframesPerProperty; k++)
            {
                double t = DurationMs * k / keyframesPerProperty + rng.NextDouble() * 500;
                p.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(t), new Vec2(rng.NextDouble() * 10 - 5, rng.NextDouble() * 6 - 3), E()));
                p.Anchor.Add(new Keyframe<Vec2>(TimeRef.Ms(t), new Vec2(rng.NextDouble() - 0.5, 0), E()));
                p.Scale.Add(new Keyframe<Vec2>(TimeRef.Ms(t), new Vec2(1 + rng.NextDouble(), 1), E()));
                p.Rotation.Add(new Keyframe<double>(TimeRef.Ms(t), rng.NextDouble() * 360 - 180, E()));
                p.Opacity.Add(new Keyframe<double>(TimeRef.Ms(t), rng.NextDouble(), E()));
                // 速度大多为正, 偶尔为 0 或负
                double speed = rng.Next(12) switch { 0 => 0, 1 => -1.5, _ => 0.5 + rng.NextDouble() * 3 };
                p.Speed.Add(new Keyframe<double>(TimeRef.Ms(t), speed, E()));
            }

            for (int j = 0; j < notesPerLine; j++)
            {
                double hit = 1000 + rng.NextDouble() * (DurationMs - 2000);
                var kind = (NoteKind)rng.Next(4);
                var note = new Note(kind, TimeRef.Ms(hit));
                if (kind == NoteKind.Hold) note.HoldEnd = TimeRef.Ms(hit + 200 + rng.NextDouble() * 1800);
                note.Properties.Position.InitialValue = new Vec2(rng.NextDouble() * 8 - 4, 0);
                if (rng.Next(10) == 0) note.Properties.Speed.InitialValue = 0.5 + rng.NextDouble();
                if (variant == ChartVariant.AnimatedNotes)
                {
                    var np = note.Properties;
                    for (int k = 0; k < 3; k++)
                    {
                        double t = hit - 3000 + k * 1000;
                        np.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(t), new Vec2(rng.NextDouble() * 8 - 4, rng.NextDouble()), E()));
                        np.Speed.Add(new Keyframe<double>(TimeRef.Ms(t), 0.5 + rng.NextDouble(), E()));
                        np.Rotation.Add(new Keyframe<double>(TimeRef.Ms(t), rng.NextDouble() * 30, E()));
                    }
                }
                line.AddNote(note);
            }
        }

        if (variant == ChartVariant.Expressions)
        {
            for (int i = 0; i < lines; i += 5)
            {
                var p = chart.Lines[i].Properties;
                p.Rotation.ExpressionEnabled = true;
                p.Rotation.ExpressionText = "value + Math.sin(sec * 2) * 10";
                p.Position.ExpressionEnabled = true;
                p.Position.ExpressionText = "add(value, vec(0, Math.cos(beat) * 0.2))";
            }
            for (int i = 1; i < lines; i += 10)
            {
                var notes = chart.Lines[i].Notes;
                for (int j = 0; j < notes.Count; j += 25)
                {
                    notes[j].Properties.Position.ExpressionEnabled = true;
                    notes[j].Properties.Position.ExpressionText = "add(value, vec(Math.sin(sec) * 0.5, 0))";
                }
            }
            // 几个关键帧表达式
            for (int i = 2; i < lines; i += 10)
            {
                var opacity = chart.Lines[i].Properties.Opacity;
                var k = opacity.Keyframes[1];
                opacity.Replace(1, k with { ValueExpression = "0.5 + Math.sin(sec) * 0.5" });
            }
        }
        return chart;
    }
}
