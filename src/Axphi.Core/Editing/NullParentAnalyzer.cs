using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>
/// 分析父子关系: 找出一起运动的判定线组, 建议用"空对象线"作为它们的父级 (仿 AE 的空对象)。
/// 官谱把所有运动烘焙成每条线的世界坐标, 导入后同一组线各自带着一模一样的关键帧; 绑到一条运动的空对象线上后,
/// 它们在窗口内的局部动画通常是常值。
/// <para>检测 (一般按判定线原点的世界位置, 用 <see cref="SceneEvaluator"/> 每 1/32 拍采样):</para>
/// <list type="number">
/// <item>两两比较: 距离保持不变 (偏差 ≤ <see cref="NullParentOptions.RigidTolerance"/>) 的连续时间段, 中间不能有跳变。
/// 去掉首尾都不动的部分后, 要够长 (<see cref="NullParentOptions.MinDurationBeats"/>)、动得够多 (平移 / 转角阈值)。</item>
/// <item>按运动量从大到小, 以这样的线对为种子扩展成组: 位置差不变的是平移组; 否则由连线的转角得到组的刚体运动 (旋转组),
/// 其他线在整个窗口里都符合这个运动的加入。窗口两端对齐到最近的关键帧。</item>
/// <item>同心自转时连线没有方向，直接提取拟合后完全相同的旋转段。</item>
/// <item>规划应用后的关键帧 (<see cref="NullParentPlanner"/>), 至少省下 <see cref="NullParentOptions.MinSavedKeyframes"/> 个才列为候选。
/// 同一条线在重叠的时间里只属于一个候选 (先到先得); 不重叠的时间里可以出现在多个候选里, 但只能应用其中一个。</item>
/// </list>
/// <para>只考虑没有父级、位置 / 旋转 / 锚点没有表达式、锚点和缩放没有动画的线。</para>
/// <para>导入官谱时由 <see cref="IO.Official.OfficialChartImporter"/> 调用: 检测和换算用官谱原始事件 (参考谱面, 精确的折线),
/// 关键帧结构用拟合后的谱面, 不在工程里单独提供。</para>
/// </summary>
public static class NullParentAnalyzer
{
    /// <param name="chart">要分析的谱面 (候选的关键帧结构以它为准)。</param>
    /// <param name="reference">
    /// 同样的判定线 (顺序一致) 的精确运动, 例如官谱事件的原始折线; 检测、组的运动和窗口内的局部动画都对它采样。
    /// null 时用 <paramref name="chart"/> 自己。
    /// </param>
    public static IReadOnlyList<NullParentCandidate> Analyze(Chart chart, NullParentOptions? options = null, Chart? reference = null)
    {
        if (reference is not null && reference.Lines.Count != chart.Lines.Count)
            throw new ArgumentException("参考谱面的判定线与谱面不一致。", nameof(reference));
        return new Search(chart, reference ?? chart, options ?? NullParentOptions.Default).Run();
    }

    /// <summary>能否参与分析 (应用时它的动画要能精确换算; 关键帧表达式按关键帧换算不了)。</summary>
    public static bool IsEligible(JudgeLine line)
    {
        var p = line.Properties;
        return line.ParentId is null
               && !p.Position.ExpressionEnabled && !p.Rotation.ExpressionEnabled
               && !p.Anchor.ExpressionEnabled && !p.Scale.ExpressionEnabled
               && !p.Position.HasKeyframeExpressions && !p.Rotation.HasKeyframeExpressions
               && !p.Anchor.IsAnimated
               && !p.Scale.IsAnimated && p.Scale.InitialValue == Vec2.One;
    }

    private sealed class Search(Chart chart, Chart reference, NullParentOptions o)
    {
        /// <summary>每个采样间隔里位置变化超过它才算"在动" (世界单位)。</summary>
        private const double MoveEps = 1e-6;

        /// <summary>扩展成员时允许的偏差 (种子两条线各自的误差会叠加)。</summary>
        private const double ExpandFactor = 1.5;

        /// <summary>检测时最多求值多少次 (线数 × 采样数)。</summary>
        private const long MaxEvaluations = 4_000_000;

        private readonly ITimeResolver _time = chart.Rulers;
        private readonly SceneEvaluator _eval = new(reference);
        private readonly List<int> _lines = [];       // 参与分析的线 (谱面下标)
        private double[] _ms = [];                    // 采样时刻
        private double _beat0, _samplesPerBeat;
        private Vec2[][] _pos = [];                   // [线][采样] 世界位置
        private bool[][] _jump = [];                  // [线][间隔] 采样 k 到 k+1 之间位置有跳变
        private bool[][] _move = [];                  // [线][间隔] 采样 k 到 k+1 之间在动
        private readonly Dictionary<int, List<(double From, double To)>> _claims = [];
        private readonly HashSet<string> _tried = [];

        private readonly record struct Seed(int A, int B, int S, int E, int Score);

        public IReadOnlyList<NullParentCandidate> Run()
        {
            for (int i = 0; i < chart.Lines.Count; i++)
            {
                var line = chart.Lines[i];
                if (IsEligible(line) && (line.Properties.Position.IsAnimated || line.Properties.Rotation.IsAnimated)) _lines.Add(i);
            }
            if (_lines.Count < 2) return [];

            Report("采样判定线", 0);
            if (!Sample()) return [];

            Report("比较判定线", 0.3);
            var seeds = FindSeeds();
            seeds.Sort((x, y) => x.Score != y.Score ? y.Score.CompareTo(x.Score) : x.S.CompareTo(y.S));

            var planner = new NullParentPlanner(chart, reference, _eval, o);
            var result = new List<NullParentCandidate>();
            for (int i = 0; i < seeds.Count; i++)
            {
                o.CancellationToken.ThrowIfCancellationRequested();
                if (i % 8 == 0) Report($"规划候选 {i + 1} / {seeds.Count}", 0.5 + 0.5 * i / seeds.Count);
                if (TryBuild(seeds[i], planner) is { } c) result.Add(c);
            }
            Report("分析完成", 1);
            // 已选的平移和公转优先。同心旋转不需要再对原谱的折线做一次拟合。
            foreach (var spin in planner.SharedRotations(_lines))
            {
                if (spin.LineIds.Any(id => result.Any(c => c.StartMs < spin.EndMs && spin.StartMs < c.EndMs && c.LineIds.Contains(id)))) continue;
                result.Add(spin);
            }
            return result.OrderBy(c => c.StartMs).ThenBy(c => chart.Lines.ToList().FindIndex(l => l.Id == c.LineIds[0])).ToList();
        }

        private void Report(string stage, double fraction) => o.Progress?.Report(new ImportProgress(stage, fraction));

        // ================= 采样 =================

        private bool Sample()
        {
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            foreach (int i in _lines)
            {
                var p = chart.Lines[i].Properties;
                foreach (var t in p.Position.Resolve(_time).Times.Concat(p.Rotation.Resolve(_time).Times))
                {
                    min = Math.Min(min, t);
                    max = Math.Max(max, t);
                }
            }
            // 只看谱面时长以内 (官谱常把最后一个事件延伸到 1e9 T 之类的哨兵时间, 导入的关键帧也会落在那里)
            min = Math.Max(min, Math.Min(0, _time.ToMs(chart.Duration)));
            max = Math.Min(max, _time.ToMs(chart.Duration));
            if (!(max > min) || !double.IsFinite(min) || !double.IsFinite(max)) return false;

            double b0 = _time.ToBeat(TimeRef.Ms(min)), b1 = _time.ToBeat(TimeRef.Ms(max));
            double spb = Math.Max(1, o.SamplesPerBeat);
            long count;
            while (true)
            {
                count = (long)(Math.Ceiling(b1 * spb) - Math.Floor(b0 * spb)) + 1;
                if (count * _lines.Count <= MaxEvaluations || spb <= 1) break;
                spb /= 2;
            }
            if (count < 2 || count > int.MaxValue / 4) return false;
            _samplesPerBeat = spb;
            _beat0 = Math.Floor(b0 * spb) / spb;
            _ms = new double[count];
            for (int k = 0; k < count; k++) _ms[k] = _time.ToMs(TimeRef.Beat(_beat0 + k / spb));

            int n = _ms.Length;
            _pos = new Vec2[_lines.Count][];
            _jump = new bool[_lines.Count][];
            _move = new bool[_lines.Count][];
            for (int e = 0; e < _lines.Count; e++)
            {
                o.CancellationToken.ThrowIfCancellationRequested();
                Report("采样判定线", 0.3 * e / _lines.Count);
                var pos = _pos[e] = new Vec2[n];
                for (int k = 0; k < n; k++)
                {
                    var w = _eval.LineWorldAt(_lines[e], _ms[k]);
                    pos[k] = new Vec2(w.M31, w.M32);
                }
                var move = _move[e] = new bool[n - 1];
                for (int k = 0; k + 1 < n; k++) move[k] = (pos[k + 1] - pos[k]).Length > MoveEps;
                var p = chart.Lines[_lines[e]].Properties;
                _jump[e] = MarkJumps(JumpTimes(p.Position), n);
            }
            return true;
        }

        /// <summary>跳变落在哪些采样间隔里 (ms[k] &lt; t ≤ ms[k+1])。</summary>
        private bool[] MarkJumps(IEnumerable<double> times, int n)
        {
            var jump = new bool[n - 1];
            foreach (var t in times)
            {
                int k = Array.BinarySearch(_ms, t);
                k = k >= 0 ? k - 1 : ~k - 1;
                if (k >= 0 && k < n - 1) jump[k] = true;
            }
            return jump;
        }

        private IEnumerable<double> JumpTimes<T>(AnimatedProperty<T> property) where T : struct =>
            NullParentPlanner.JumpTimes(property, _time).Select(j => j.Ms);

        private double BeatOf(int k) => _beat0 + k / _samplesPerBeat;

        // ================= 线对 =================

        /// <summary>两两比较, 找出距离保持不变、而且在动的时间段, 作为种子。</summary>
        private List<Seed> FindSeeds()
        {
            var seeds = new List<Seed>();
            int n = _ms.Length, count = _lines.Count;
            var dist = new double[n];
            for (int a = 0; a < count; a++)
            {
                o.CancellationToken.ThrowIfCancellationRequested();
                Report("比较判定线", 0.3 + 0.2 * a / count);
                for (int b = a + 1; b < count; b++)
                {
                    var pa = _pos[a];
                    var pb = _pos[b];
                    for (int k = 0; k < n; k++) dist[k] = (pb[k] - pa[k]).Length;
                    int s = 0;
                    double lo = dist[0], hi = dist[0];
                    for (int k = 1; k <= n; k++)
                    {
                        // 只有一条线跳变就断开; 两条同时跳 (整组一起跳) 时看距离是否保持
                        bool brk = k == n || _jump[a][k - 1] != _jump[b][k - 1];
                        if (!brk)
                        {
                            double nlo = Math.Min(lo, dist[k]), nhi = Math.Max(hi, dist[k]);
                            if (nhi - nlo > o.RigidTolerance) brk = true;
                            else { lo = nlo; hi = nhi; }
                        }
                        if (!brk) continue;
                        if (CheckRun(a, b, s, k - 1) is { } seed) seeds.Add(seed);
                        s = k;
                        if (k < n) lo = hi = dist[k];
                    }
                }
            }
            return seeds;
        }

        /// <summary>一段距离不变的时间 [s, e] (采样下标): 去掉首尾都不动的部分, 检查时长和运动量。</summary>
        private Seed? CheckRun(int a, int b, int s, int e)
        {
            if (e <= s) return null;
            int first = -1, last = -1, score = 0;
            for (int k = s; k < e; k++)
            {
                if (!_move[a][k] && !_move[b][k]) continue;
                if (first < 0) first = k;
                last = k;
                score++;
            }
            if (first < 0) return null;
            int s2 = first, e2 = last + 1;
            if (BeatOf(e2) - BeatOf(s2) < o.MinDurationBeats) return null;
            if (!MovesEnough([a, b], s2, e2, out _)) return null;
            return new Seed(a, b, s2, e2, score);
        }

        /// <summary>组在 [s, e] 里平移得够远, 或者 (两条线相距够远时) 连线转得够多。</summary>
        private bool MovesEnough(IReadOnlyList<int> group, int s, int e, out double rotation)
        {
            rotation = 0;
            double trans = 0;
            foreach (int g in group)
                for (int k = s; k <= e; k++) trans = Math.Max(trans, (_pos[g][k] - _pos[g][s]).Length);
            if (group.Count >= 2)
            {
                var pa = _pos[group[0]];
                var pb = _pos[group[1]];
                double minR = double.PositiveInfinity;
                for (int k = s; k <= e; k++) minR = Math.Min(minR, (pb[k] - pa[k]).Length);
                if (minR >= o.MinRadius)
                {
                    double a0 = Angle(pb[s] - pa[s]), prev = 0, lo = 0, hi = 0;
                    for (int k = s; k <= e; k++)
                    {
                        prev = NullParentPlanner.Unwrap(Angle(pb[k] - pa[k]) - a0, prev);
                        lo = Math.Min(lo, prev);
                        hi = Math.Max(hi, prev);
                    }
                    rotation = hi - lo;
                }
            }
            return trans >= o.MinTranslation || rotation >= o.MinRotation;
        }

        private static double Angle(Vec2 v) => Math.Atan2(v.Y, v.X) * (180 / Math.PI);

        // ================= 成组 =================

        private bool Claimed(int e, double from, double to) =>
            _claims.TryGetValue(e, out var list) && list.Any(c => c.From < to && from < c.To);

        private NullParentCandidate? TryBuild(Seed seed, NullParentPlanner planner)
        {
            int s = seed.S, e = seed.E;
            double from = _ms[s], to = _ms[e];
            if (Claimed(seed.A, from, to) || Claimed(seed.B, from, to)) return null;

            var pa = _pos[seed.A];
            var pb = _pos[seed.B];
            double transDev = 0;
            for (int k = s; k <= e; k++) transDev = Math.Max(transDev, (pb[k] - pa[k] - (pb[s] - pa[s])).Length);
            var kind = transDev <= o.RigidTolerance ? RigidGroupKind.Translation : RigidGroupKind.Rotation;

            // 种子线对的刚体运动: 采样 k 时把窗口开始时的点 x 映到 R(φₖ)(x − Mₛ) + Mₖ (M 为两线中点)
            int len = e - s + 1;
            var phi = new double[len];
            var mid = new Vec2[len];
            double a0 = Angle(pb[s] - pa[s]);
            for (int k = 0; k < len; k++)
            {
                mid[k] = (pa[s + k] + pb[s + k]) / 2;
                if (kind == RigidGroupKind.Rotation && k > 0) phi[k] = NullParentPlanner.Unwrap(Angle(pb[s + k] - pa[s + k]) - a0, phi[k - 1]);
            }
            if (kind == RigidGroupKind.Rotation)
            {
                double minR = double.PositiveInfinity;
                for (int k = s; k <= e; k++) minR = Math.Min(minR, (pb[k] - pa[k]).Length);
                if (minR < o.MinRadius) return null;
            }

            var members = new List<int> { seed.A, seed.B };
            for (int c = 0; c < _lines.Count; c++)
            {
                if (c == seed.A || c == seed.B || Claimed(c, from, to)) continue;
                if (!SameJumps(_jump[c], _jump[seed.A], s, e)) continue;
                var pc = _pos[c];
                var q = pc[s] - mid[0];
                double dev = 0, moved = 0;
                for (int k = 0; k < len && dev <= o.RigidTolerance * ExpandFactor; k++)
                {
                    dev = Math.Max(dev, (q.Rotate(phi[k]) + mid[k] - pc[s + k]).Length);
                    moved = Math.Max(moved, (pc[s + k] - pc[s]).Length);
                }
                if (dev > o.RigidTolerance * ExpandFactor) continue;
                // 不动的线 (例如正好在旋转中心) 不拉进来, 除非它自己也跟着转
                if (moved < o.MinTranslation / 2 && !RotatesWith(c, s, phi)) continue;
                members.Add(c);
            }
            members.Sort();

            // 不同的种子常常扩展成同一个组 (例如一组里的每一对), 只规划一次
            if (!_tried.Add($"{string.Join(",", members)}@{s}-{e}")) return null;

            var window = SnapWindow(members, s, e);
            if (window is not { } w || !(w.EndMs > w.StartMs)) return null;

            // 便宜的预筛: 窗口内的关键帧太少, 不可能省下多少
            int inside = 0;
            foreach (int c in members)
            {
                var p = chart.Lines[_lines[c]].Properties;
                inside += p.Position.Resolve(_time).Times.Count(t => t > w.StartMs && t < w.EndMs)
                          + p.Rotation.Resolve(_time).Times.Count(t => t > w.StartMs && t < w.EndMs);
            }
            if (inside < o.MinSavedKeyframes) return null;

            var lineIndices = members.Select(c => _lines[c]).ToList();
            var planned = planner.Plan(lineIndices, kind, w);
            if (planned is not var (plan, info)) return null;
            if (info.KeyframesBefore - info.KeyframesAfter < o.MinSavedKeyframes) return null;

            foreach (int c in members)
            {
                if (!_claims.TryGetValue(c, out var list)) _claims[c] = list = [];
                list.Add((w.StartMs, w.EndMs));
            }
            return new NullParentCandidate(plan)
            {
                Kind = kind,
                LineIds = lineIndices.Select(i => chart.Lines[i].Id).ToList(),
                LineNames = lineIndices.Select(i => chart.Lines[i].Name).ToList(),
                Start = w.Start,
                End = w.End,
                StartMs = w.StartMs,
                EndMs = w.EndMs,
                StartBeat = _time.ToBeat(w.Start),
                EndBeat = _time.ToBeat(w.End),
                Center = info.Center,
                FixedCenter = info.FixedCenter,
                RotationDegrees = kind == RigidGroupKind.Rotation ? info.RotationDegrees : 0,
                TranslationDistance = info.TranslationDistance,
                MaxDeviation = info.MaxDeviation,
                KeyframesBefore = info.KeyframesBefore,
                KeyframesAfter = info.KeyframesAfter,
            };
        }

        /// <summary>两条线在 [s, e] 里的位置跳变是否发生在同样的采样间隔 (整组一起跳)。</summary>
        private static bool SameJumps(bool[] x, bool[] y, int s, int e)
        {
            for (int k = s; k < e; k++)
                if (x[k] != y[k]) return false;
            return true;
        }

        /// <summary>线自己的旋转是否跟着组的转角走 (1° 内)。</summary>
        private bool RotatesWith(int c, int s, double[] phi)
        {
            var rot = reference.Lines[_lines[c]].Properties.Rotation;
            double r0 = rot.Evaluate(_ms[s], _time);
            bool any = false;
            for (int k = 0; k < phi.Length; k++)
            {
                double d = rot.Evaluate(_ms[s + k], _time) - r0;
                if (Math.Abs(Math.IEEERemainder(d - phi[k], 360)) > 1) return false;
                any |= Math.Abs(phi[k]) > 1;
            }
            return any;
        }

        /// <summary>
        /// 窗口两端对齐到关键帧: 开始 = 第一个"在动"的采样间隔里最早的关键帧, 结束 = 最后一个在动的间隔里最晚的关键帧;
        /// 找不到关键帧时用采样时刻。
        /// </summary>
        private PlanWindow? SnapWindow(List<int> members, int s, int e)
        {
            var keys = new List<(double Ms, TimeRef Time)>();
            foreach (int c in members)
            {
                var p = chart.Lines[_lines[c]].Properties;
                AddKeys(p.Position);
                AddKeys(p.Rotation);
            }
            const double eps = 1e-6;
            (double Ms, TimeRef Time)? start = null, end = null;
            foreach (var k in keys)
            {
                if (k.Ms >= _ms[s] - eps && k.Ms <= _ms[s + 1] + eps && (start is null || k.Ms < start.Value.Ms)) start = k;
                if (k.Ms >= _ms[e - 1] - eps && k.Ms <= _ms[e] + eps && (end is null || k.Ms > end.Value.Ms)) end = k;
            }
            var ws = start ?? (_ms[s], TimeRef.Beat(BeatOf(s)));
            var we = end ?? (_ms[e], TimeRef.Beat(BeatOf(e)));
            if (!(we.Ms > ws.Ms)) return null;
            return new PlanWindow(ws.Ms, we.Ms, ws.Time, we.Time);

            void AddKeys<T>(AnimatedProperty<T> property) where T : struct
            {
                var (ks, times) = property.Resolve(_time);
                for (int i = 0; i < ks.Count; i++) keys.Add((times[i], ks[i].Time));
            }
        }
    }
}
