using Axphi.Core.Animation;
using Axphi.Core.IO.Official;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>时间窗口: 空对象线只在这段时间里运动。</summary>
internal readonly record struct PlanWindow(double StartMs, double EndMs, TimeRef Start, TimeRef End);

/// <summary>规划结果的摘要 (给候选列表显示)。</summary>
internal sealed record PlanInfo(Vec2 Center, bool FixedCenter, double RotationDegrees, double TranslationDistance,
    double MaxDeviation, int KeyframesBefore, int KeyframesAfter);

/// <summary>
/// 为一组一起运动的判定线规划空对象线, 并把组内各线的动画换算到空对象线的局部坐标里 (不修改谱面)。
/// <para>空对象线 (锚点 0): 平移组放在组的中心, 窗口内随组平移; 旋转组放在旋转中心 (窗口内最不动的点), 带旋转动画。
/// 窗口外保持不动 (第一个关键帧之前、最后一个之后本来就保持)。它的动画优先直接复制组内某条线的关键帧 (缓动精确),
/// 复制不了时对采样拟合 (<see cref="SampledCurveFitter"/>)。</para>
/// <para>组内的线: 局部变换 = 空对象线世界变换的逆 ∘ 原世界变换。空对象线不动时这是仿射变换, 关键帧值直接换算 (精确);
/// 只有跨过窗口的那一段 (窗口前最后一个关键帧到窗口后第一个关键帧) 重新采样拟合。
/// 窗口内相对位置几乎不变时 (容差的一半内) 直接取常值。</para>
/// <para>世界运动 (组的刚体运动、重新拟合区间里的采样) 取自参考谱面 <paramref name="reference"/> (导入时是官谱事件的原始折线),
/// 关键帧结构 (复制、换算、计数) 取自 <paramref name="chart"/>。</para>
/// </summary>
/// <param name="eval">参考谱面的求值器。</param>
internal sealed class NullParentPlanner(Chart chart, Chart reference, SceneEvaluator eval, NullParentOptions options)
{
    /// <summary>拟合的时间单位: 每拍多少个 (与官谱 T 一致, 采样间隔 1)。</summary>
    public const double TicksPerBeat = 32;

    /// <summary>拟合时只用允许误差的这个比例 (留余量给采样之间)。</summary>
    private const double FitMargin = 0.8;

    /// <summary>同一时刻的判断 (毫秒)。</summary>
    private const double TimeEps = 1e-6;

    /// <summary>关键帧值相等的判断 (世界单位 / 度)。</summary>
    private const double ValueEps = 1e-9;

    private readonly ITimeResolver _time = chart.Rulers;

    private double TolX => options.PositionTolerance * SceneMetrics.Width * FitMargin;
    private double TolY => options.PositionTolerance * SceneMetrics.Height * FitMargin;

    /// <summary>父级会旋转时, 局部误差也会被转到别的方向: 两个分量都用较小者的 1/√2。</summary>
    private double TolIso => Math.Min(TolX, TolY) / Math.Sqrt(2);

    private double TolRot => options.RotationTolerance * FitMargin;

    /// <summary>局部动画取常值时允许的画面误差 (只在采样点上检查, 留一点余量)。</summary>
    private const double ConstMargin = 0.95;

    private double ConstTolX => options.PositionTolerance * SceneMetrics.Width * ConstMargin;
    private double ConstTolY => options.PositionTolerance * SceneMetrics.Height * ConstMargin;
    private double ConstTolRot => options.RotationTolerance * ConstMargin;

    /// <summary>
    /// 空对象线自己的拟合误差会原样转嫁到组内各线的局部动画上, 用更小的容差, 让它们的局部动画仍能取常值。
    /// (空对象线不可见, 它自己的误差不影响画面。)
    /// </summary>
    private const double NullFitRatio = 0.25;

    /// <summary>
    /// 重新拟合的区间最多多少 T。区间的一端是窗口外最近的关键帧, 可能远在哨兵时间 (1e9 T) 上; 太长时放弃这个候选。
    /// </summary>
    private const double MaxRefitSpanT = 32 * 4096;

    public (NullParentPlan Plan, PlanInfo Info)? Plan(IReadOnlyList<int> members, RigidGroupKind kind, PlanWindow w)
    {
        // 省不下 MinSavedKeyframes 个关键帧的规划没有用, 关键帧数超过这个上限就提前放弃
        int before = members.Sum(i => chart.Lines[i].Properties.Position.Keyframes.Count + chart.Lines[i].Properties.Rotation.Keyframes.Count);
        int limit = before - options.MinSavedKeyframes;
        if (kind == RigidGroupKind.Translation) return PlanCore(members, kind, w, memberRotation: false, limit);
        // 旋转组: 空对象线的转角可以取组内某条线自己的旋转 (缓动精确, 各线的局部旋转常是常值),
        // 也可以由位置求出 (公转; 线的自转与公转有偏差时, 局部旋转带上这点偏差, 位置保持常值)。两种都试, 取关键帧少的
        var byMember = PlanCore(members, kind, w, memberRotation: true, limit);
        var byOrbit = PlanCore(members, kind, w, memberRotation: false,
            byMember is { } bm ? Math.Min(limit, bm.Info.KeyframesAfter - 1) : limit);
        return byOrbit ?? byMember;
    }

    /// <param name="maxAfter">应用后关键帧数的上限, 超过时返回 null。</param>
    private (NullParentPlan Plan, PlanInfo Info)? PlanCore(IReadOnlyList<int> members, RigidGroupKind kind, PlanWindow w, bool memberRotation, int maxAfter)
    {
        if (!(w.EndMs > w.StartMs) || members.Count < 2) return null;
        // 窗口内部的跳变 (整组一起跳): 跳变处取左右两个采样
        var jumps = new List<(double Ms, TimeRef Time)>();
        foreach (int i in members)
        {
            var lp = chart.Lines[i].Properties;
            jumps.AddRange(JumpTimes(lp.Position, _time));
            if (kind == RigidGroupKind.Rotation) jumps.AddRange(JumpTimes(lp.Rotation, _time));
        }
        var g = Grid(w.StartMs, w.Start, w.EndMs, w.End, jumps);
        int n = g.Length, m = members.Count;
        if (n < 2) return null;

        // 组内各线在窗口里的世界位置 (最后一个采样取左极限: 窗口结束时可能正好跳变)
        var pos = new Vec2[m][];
        for (int j = 0; j < m; j++)
        {
            pos[j] = new Vec2[n];
            for (int k = 0; k < n; k++) pos[j][k] = WorldPos(members[j], g[k].EvalMs);
        }
        var centroid = new Vec2[n];
        for (int k = 0; k < n; k++)
        {
            var s = Vec2.Zero;
            for (int j = 0; j < m; j++) s += pos[j][k];
            centroid[k] = s / m;
        }

        // 组的刚体运动: 转角 phi (度, 相对窗口开始) + 中心
        var phi = new double[n];
        if (kind == RigidGroupKind.Rotation)
        {
            double spread = 0;
            for (int j = 0; j < m; j++) spread += (pos[j][0] - centroid[0]).Length;
            if (spread / m < options.MinRadius / 2) return null; // 线挤在一起, 转角不可靠
            for (int k = 1; k < n; k++)
                phi[k] = Unwrap(KabschAngle(pos, centroid, k), phi[k - 1]);
        }

        // ---- 空对象线的旋转 ----
        List<Seg<double>> nullRot = [];
        int rotSource = -1;
        if (kind == RigidGroupKind.Rotation)
        {
            // 组内某条线自己的旋转作为组的转角: 取最接近位置运动的那条线
            double best = options.RigidTolerance * 2;
            for (int j = 0; j < m && memberRotation; j++)
            {
                var rot = chart.Lines[members[j]].Properties.Rotation;
                double r0 = rot.Evaluate(w.StartMs, _time);
                var cand = new double[n];
                for (int k = 0; k < n; k++) cand[k] = rot.Evaluate(g[k].EvalMs, _time) - r0;
                double dev = MaxDeviation(pos, centroid, cand);
                if (dev <= best) { best = dev; rotSource = j; phi = cand; }
            }
            if (memberRotation && rotSource < 0) return null;
            if (rotSource >= 0)
            {
                var rot = chart.Lines[members[rotSource]].Properties.Rotation;
                double r0 = rot.Evaluate(w.StartMs, _time);
                nullRot = ClipCopy(rot, w, v => v - r0, static v => (v, 0), static (x, _) => x, TolRot * NullFitRatio, 1);
            }
            else
            {
                nullRot = FitScalar(g, phi, TolRot * NullFitRatio);
            }
        }
        double maxDev = MaxDeviation(pos, centroid, phi);

        // ---- 空对象线的位置 ----
        List<Seg<Vec2>> nullPos = [];
        Vec2 nullPosInitial;
        bool fixedCenter = false;
        var center = new Vec2[n];
        if (kind == RigidGroupKind.Translation)
        {
            var c0 = centroid[0];
            nullPosInitial = c0;
            for (int k = 0; k < n; k++) center[k] = centroid[k];
            // 优先复制组内某条线 (锚点为 0, 位置即世界位置) 的位置关键帧
            int src = -1;
            double best = options.RigidTolerance;
            for (int j = 0; j < m; j++)
            {
                var line = chart.Lines[members[j]];
                var p = line.Properties.Position;
                if (line.Properties.Anchor.InitialValue != Vec2.Zero) continue;
                double dev = 0;
                for (int k = 0; k < n; k++)
                    dev = Math.Max(dev, (pos[j][k] - pos[j][0] - (centroid[k] - centroid[0])).Length);
                if (dev <= best) { best = dev; src = j; }
            }
            if (src >= 0)
            {
                var p = chart.Lines[members[src]].Properties.Position;
                var p0 = p.Evaluate(w.StartMs, _time);
                nullPos = ClipCopy(p, w, v => v - p0 + c0, static v => (v.X, v.Y), static (x, y) => new Vec2(x, y),
                    TolX * NullFitRatio, TolY * NullFitRatio);
            }
            else
            {
                nullPos = FitVector(g, centroid, TolX * NullFitRatio, TolY * NullFitRatio);
            }
        }
        else
        {
            // 旋转中心: 组的刚体运动下最不动的点 Q (窗口开始时的世界坐标), 最小二乘
            var q = SolvePivot(centroid, phi) ?? centroid[0];
            var sum = Vec2.Zero;
            for (int k = 0; k < n; k++)
            {
                center[k] = (q - centroid[0]).Rotate(phi[k]) + centroid[k];
                sum += center[k];
            }
            // 中心的晃动在导入的拟合误差量级内时当作不动 (组内各线的局部动画会补上), 取平均位置
            var mean = sum / n;
            double move = center.Max(c => (c - mean).Length);
            fixedCenter = move <= options.RigidTolerance / 2;
            nullPosInitial = fixedCenter ? mean : q;
            if (!fixedCenter) nullPos = FitVector(g, center, TolX * NullFitRatio, TolY * NullFitRatio);
        }

        // 临时属性: 求空对象线在任意时刻的位姿
        var np = new AnimatedProperty<Vec2>(Vec2.Zero) { InitialValue = nullPosInitial };
        var nr = new AnimatedProperty<double>(0);
        np.SetAll(FromSegments(nullPos));
        nr.SetAll(FromSegments(nullRot));
        Pose PoseAt(double ms) => new(np.Evaluate(ms, _time), nr.Evaluate(ms, _time));
        bool rotates = nr.IsAnimated;
        var nullJumps = JumpTimes(np, _time).Concat(JumpTimes(nr, _time)).ToList();

        // ---- 组内各线 ----
        int before = 0, after = np.Keyframes.Count + nr.Keyframes.Count;
        var plans = new List<MemberPlan>(m);
        for (int j = 0; j < m; j++)
        {
            var line = chart.Lines[members[j]];
            var p = line.Properties;
            var rp = reference.Lines[members[j]].Properties;
            var anchor = p.Anchor.InitialValue;
            before += p.Position.Keyframes.Count + p.Rotation.Keyframes.Count;

            if (Rewrite(p.Position, rp.Position, w, nullJumps,
                (v, ms) => { var pose = PoseAt(ms); return (anchor + v - pose.Position).Rotate(-pose.Rotation) - anchor; },
                static v => (v.X, v.Y), static (x, y) => new Vec2(x, y),
                rotates ? TolIso : TolX, rotates ? TolIso : TolY, scalar: false, rotates ? Math.Min(TolX, TolY) : 0,
                (d, ms) =>
                {
                    // 局部偏差转回世界方向, 按各分量的允许误差判断
                    var e = new Vec2(d.X, d.Y).Rotate(PoseAt(ms).Rotation);
                    return Math.Abs(e.X) <= ConstTolX && Math.Abs(e.Y) <= ConstTolY;
                }) is not var (posInit, posKeys))
                return null;
            double rotInit;
            List<Keyframe<double>> rotKeys;
            if (rotates)
            {
                if (Rewrite(p.Rotation, rp.Rotation, w, nullJumps, (v, ms) => v - PoseAt(ms).Rotation,
                        static v => (v, 0), static (x, _) => x, TolRot, 1, scalar: true, 0,
                        (d, _) => Math.Abs(d.X) <= ConstTolRot) is not var (ri, rk))
                    return null;
                (rotInit, rotKeys) = (ri, rk);
            }
            else
            {
                // 空对象线不转: 局部旋转就是原来的旋转
                rotInit = p.Rotation.InitialValue;
                rotKeys = [.. p.Rotation.Keyframes];
            }
            after += posKeys.Count + rotKeys.Count;
            // 后面的线至少保留窗口外的关键帧, 这里粗略地只看已经算过的
            if (after > maxAfter) return null;
            plans.Add(new MemberPlan
            {
                LineId = line.Id,
                PositionInitial = posInit,
                PositionKeys = posKeys,
                RotationInitial = rotInit,
                RotationKeys = rotKeys,
            });
        }

        double translation = 0;
        for (int k = 0; k < n; k++) translation = Math.Max(translation, (center[k] - center[0]).Length);
        var plan = new NullParentPlan
        {
            PositionInitial = nullPosInitial,
            PositionKeys = [.. np.Keyframes],
            RotationInitial = 0,
            RotationKeys = [.. nr.Keyframes],
            Members = plans,
        };
        var info = new PlanInfo(nullPosInitial, fixedCenter, phi[^1], translation, maxDev, before, after);
        return (plan, info);
    }

    /// <summary>多条线在同一位置自转时，转角由各线的旋转关键帧给出。直接复制共同段，保留窗口外的原有缓动。</summary>
    public IEnumerable<NullParentCandidate> SharedRotations(IEnumerable<int> indices)
    {
        var groups = new Dictionary<(TimeRef A, TimeRef B, Easing Curve, double Angle, Vec2 Pivot), List<JudgeLine>>();
        foreach (int i in indices)
        {
            options.CancellationToken.ThrowIfCancellationRequested();
            var line = chart.Lines[i];
            var p = line.Properties;
            var rotation = ToSegments(p.Rotation);
            var position = ToSegments(p.Position);
            // 公式可能在两端相同时仍有运动，不能靠端点判定常量。
            if (position.Any(k => k.Easing is MathEasing) || rotation.Any(k => k.Easing is MathEasing)) continue;
            int first = 0;
            for (int j = 1; j < rotation.Count; j++)
            {
                var a = rotation[j - 1];
                var b = rotation[j];
                double delta = b.Value - a.Value;
                if (a.Easing is HoldEasing || Math.Abs(delta) < options.MinRotation || b.Ms <= a.Ms ||
                    b.Ms > _time.ToMs(chart.Duration) || _time.ToBeat(b.Time) - _time.ToBeat(a.Time) < options.MinDurationBeats) continue;

                // 覆盖这段旋转的位置段必须恒定，才能在窗口两侧分别用固定的逆变换。
                while (first + 1 < position.Count && position[first + 1].Ms <= a.Ms) first++;
                var point = position.Count == 0 ? p.Position.InitialValue : position[first].Value;
                bool stationary = true;
                for (int k = first + 1; k < position.Count && position[k - 1].Ms < b.Ms; k++)
                    if (position[k].Value != point) { stationary = false; break; }
                if (!stationary) continue;
                var key = (a.Time, b.Time, a.Easing, delta, point + p.Anchor.InitialValue);
                if (!groups.TryGetValue(key, out var members)) groups[key] = members = [];
                members.Add(line);
            }
        }

        foreach (var (key, lines) in groups)
        {
            if (lines.Count < 2) continue;
            var (a, b, curve, angle, pivot) = key;
            double end = _time.ToMs(b);
            var members = new List<MemberPlan>();
            int before = 0, after = 2;
            foreach (var line in lines)
            {
                var p = line.Properties;
                var pos = ToSegments(p.Position);
                for (int i = 0; i < pos.Count; i++)
                {
                    var v = pos[i].Value - pivot;
                    if (pos[i].Ms >= end) v = (v + p.Anchor.InitialValue).Rotate(-angle) - p.Anchor.InitialValue;
                    pos[i] = pos[i] with { Value = v };
                }
                var rot = ToSegments(p.Rotation);
                for (int i = 0; i < rot.Count; i++)
                    if (rot[i].Ms >= end) rot[i] = rot[i] with { Value = rot[i].Value - angle };
                SimplifyFitted(rot, static v => (v, 0), false, false);
                var local = new MemberPlan
                {
                    LineId = line.Id,
                    PositionInitial = p.Position.InitialValue - pivot, PositionKeys = FromSegments(pos),
                    RotationInitial = rot[0].Value, RotationKeys = rot.Count == 1 ? [] : FromSegments(rot),
                };
                members.Add(local);
                before += p.Position.Keyframes.Count + p.Rotation.Keyframes.Count;
                after += local.PositionKeys.Count + local.RotationKeys.Count;
            }
            if (before - after < options.MinSavedKeyframes) continue;
            var parent = FromSegments([new Seg<double>(a, _time.ToMs(a), 0, curve), new(b, end, angle, Easing.Linear)]);
            yield return new NullParentCandidate(new NullParentPlan { PositionInitial = pivot, RotationKeys = parent, Members = members })
            {
                Kind = RigidGroupKind.Rotation, Center = pivot, FixedCenter = true, RotationDegrees = angle,
                LineIds = lines.Select(l => l.Id).ToArray(), LineNames = lines.Select(l => l.Name).ToArray(),
                Start = a, End = b, StartMs = _time.ToMs(a), EndMs = end, StartBeat = _time.ToBeat(a), EndBeat = _time.ToBeat(b),
                KeyframesBefore = before, KeyframesAfter = after,
            };
        }
    }

    private readonly record struct Pose(Vec2 Position, double Rotation);

    private Vec2 WorldPos(int lineIndex, double ms)
    {
        var w = eval.LineWorldAt(lineIndex, ms);
        return new Vec2(w.M31, w.M32);
    }

    /// <summary>组内各线按转角 <paramref name="phi"/> 绕中心刚体运动时, 与实际位置的最大偏差。</summary>
    private static double MaxDeviation(Vec2[][] pos, Vec2[] centroid, double[] phi)
    {
        double max = 0;
        for (int j = 0; j < pos.Length; j++)
        {
            var q = pos[j][0] - centroid[0];
            for (int k = 0; k < phi.Length; k++)
                max = Math.Max(max, (q.Rotate(phi[k]) + centroid[k] - pos[j][k]).Length);
        }
        return max;
    }

    /// <summary>二维 Kabsch: 第 k 个采样相对第 0 个的最佳转角 (度, -180..180)。</summary>
    internal static double KabschAngle(Vec2[][] pos, Vec2[] centroid, int k)
    {
        double dot = 0, cross = 0;
        for (int j = 0; j < pos.Length; j++)
        {
            var q = pos[j][0] - centroid[0];
            var p = pos[j][k] - centroid[k];
            dot += q.X * p.X + q.Y * p.Y;
            cross += q.X * p.Y - q.Y * p.X;
        }
        return Math.Atan2(cross, dot) * (180 / Math.PI);
    }

    /// <summary>把角度展开到离 <paramref name="previous"/> 最近的那一圈。</summary>
    internal static double Unwrap(double angle, double previous) => previous + Math.IEEERemainder(angle - previous, 360);

    /// <summary>
    /// 刚体运动 x ↦ R(φₖ)(x − G₀) + Gₖ 下最不动的点: 最小化 Σ|R(φₖ)(Q − G₀) + Gₖ − X|², 未知数 Q (窗口开始时的位置) 和 X (不动点)。
    /// 转角变化太小 (方程病态) 时返回 null。
    /// </summary>
    private static Vec2? SolvePivot(Vec2[] centroid, double[] phi)
    {
        if (phi.Max() - phi.Min() < 1) return null;
        var ata = new double[4, 4];
        var atb = new double[4];
        var g0 = centroid[0];
        for (int k = 0; k < phi.Length; k++)
        {
            double r = phi[k] * (Math.PI / 180), c = Math.Cos(r), s = Math.Sin(r);
            var rhs = g0.Rotate(phi[k]) - centroid[k];
            Accumulate([c, -s, -1, 0], rhs.X);
            Accumulate([s, c, 0, -1], rhs.Y);
        }
        var x = Solve4(ata, atb);
        return x is null ? null : new Vec2(x[0], x[1]);

        void Accumulate(double[] row, double b)
        {
            for (int i = 0; i < 4; i++)
            {
                atb[i] += row[i] * b;
                for (int j = 0; j < 4; j++) ata[i, j] += row[i] * row[j];
            }
        }
    }

    /// <summary>4×4 线性方程组 (列主元高斯消元), 奇异时返回 null。</summary>
    private static double[]? Solve4(double[,] a, double[] b)
    {
        const int N = 4;
        var m = (double[,])a.Clone();
        var v = (double[])b.Clone();
        double scale = 0;
        for (int i = 0; i < N; i++) scale = Math.Max(scale, Math.Abs(m[i, i]));
        for (int col = 0; col < N; col++)
        {
            int piv = col;
            for (int r = col + 1; r < N; r++)
                if (Math.Abs(m[r, col]) > Math.Abs(m[piv, col])) piv = r;
            if (Math.Abs(m[piv, col]) <= 1e-9 * Math.Max(scale, 1)) return null;
            if (piv != col)
            {
                for (int c = 0; c < N; c++) (m[col, c], m[piv, c]) = (m[piv, c], m[col, c]);
                (v[col], v[piv]) = (v[piv], v[col]);
            }
            for (int r = col + 1; r < N; r++)
            {
                double f = m[r, col] / m[col, col];
                for (int c = col; c < N; c++) m[r, c] -= f * m[col, c];
                v[r] -= f * v[col];
            }
        }
        var x = new double[N];
        for (int i = N - 1; i >= 0; i--)
        {
            double s = v[i];
            for (int c = i + 1; c < N; c++) s -= m[i, c] * x[c];
            x[i] = s / m[i, i];
        }
        return x;
    }

    // ================= 关键帧 (统一按"缓动作用于到下一个关键帧"处理) =================

    /// <summary>
    /// 一个关键帧, 缓动作用于到下一个关键帧的那一段 (与谱面的缓动方向无关)。
    /// 双向关键帧展开成同一时刻的两个 (进入值, 离开值), 换回关键帧时再合并。
    /// </summary>
    private readonly record struct Seg<T>(TimeRef Time, double Ms, T Value, Easing Easing) where T : struct;

    private List<Seg<T>> ToSegments<T>(AnimatedProperty<T> property) where T : struct
    {
        var (keys, times) = property.Resolve(_time);
        bool fromPrevious = _time.EasingDirection == EasingDirection.FromPrevious;
        var list = new List<Seg<T>>(keys.Count);
        for (int i = 0; i < keys.Count; i++)
        {
            var easing = fromPrevious ? (i + 1 < keys.Count ? keys[i + 1].Easing : Easing.Linear) : keys[i].Easing;
            if (keys[i].InValue is { } inValue) list.Add(new Seg<T>(keys[i].Time, times[i], inValue, Easing.Linear));
            list.Add(new Seg<T>(keys[i].Time, times[i], keys[i].Value, easing));
        }
        return list;
    }

    private List<Keyframe<T>> FromSegments<T>(List<Seg<T>> segs) where T : struct
    {
        bool fromPrevious = _time.EasingDirection == EasingDirection.FromPrevious;
        var list = new List<Keyframe<T>>(segs.Count);
        var ms = new List<double>(segs.Count);
        for (int i = 0; i < segs.Count; i++)
        {
            var easing = fromPrevious ? (i > 0 ? segs[i - 1].Easing : Easing.Linear) : segs[i].Easing;
            list.Add(new Keyframe<T>(segs[i].Time, segs[i].Value, easing));
            ms.Add(double.IsNaN(segs[i].Ms) ? _time.ToMs(segs[i].Time) : segs[i].Ms);
        }
        // 同一时刻的两个 (跳变) 合并成双向关键帧
        return KeyframeJumps.MergeSameTime(list, ms, _time.EasingDirection);
    }

    /// <summary>
    /// 截取属性在窗口内的一段 (值经过 <paramref name="map"/>): 窗口内的关键帧原样复制 (缓动精确);
    /// 窗口端点不在关键帧上时, 被截断的那一段 (原来某个缓动的一部分) 对采样拟合。
    /// 结果在窗口两端连续 (开始处取右极限, 结束处取左极限), 第一个关键帧在窗口开始, 最后一个在窗口结束。
    /// </summary>
    private List<Seg<T>> ClipCopy<T>(AnimatedProperty<T> property, PlanWindow w, Func<T, T> map,
        Func<T, (double X, double Y)> split, Func<double, double, T> join, double tolX, double tolY) where T : struct
    {
        var segs = ToSegments(property);
        int first = segs.FindLastIndex(x => Math.Abs(x.Ms - w.StartMs) <= TimeEps);
        if (first < 0) first = segs.FindIndex(x => x.Ms > w.StartMs);
        int last = segs.FindIndex(x => Math.Abs(x.Ms - w.EndMs) <= TimeEps);
        if (last < 0) last = segs.FindLastIndex(x => x.Ms < w.EndMs);
        bool startOnKey = first >= 0 && Math.Abs(segs[first].Ms - w.StartMs) <= TimeEps;
        bool endOnKey = last >= 0 && Math.Abs(segs[last].Ms - w.EndMs) <= TimeEps;
        if (first < 0 || last < 0 || segs[first].Ms >= w.EndMs - TimeEps && !startOnKey || last < first)
            return FitPart(w.StartMs, w.Start, w.EndMs, w.End); // 整个窗口在一段缓动的中间

        var list = new List<Seg<T>>();
        if (!startOnKey)
        {
            var part = FitPart(w.StartMs, w.Start, segs[first].Ms, segs[first].Time);
            list.AddRange(part.Take(part.Count - 1));
        }
        for (int i = first; i <= last; i++) list.Add(segs[i] with { Value = map(segs[i].Value) });
        if (endOnKey)
        {
            // 结束处是常值缓动的跳变时取跳变之前的值: 空对象线不在窗口端点跳
            if (list.Count >= 2 && list[^2].Easing is HoldEasing) list[^1] = list[^1] with { Value = list[^2].Value };
        }
        else
        {
            var part = FitPart(segs[last].Ms, segs[last].Time, w.EndMs, w.End);
            list[^1] = list[^1] with { Easing = part[0].Easing };
            list.AddRange(part.Skip(1));
        }
        list[^1] = list[^1] with { Easing = Easing.Linear };
        return list;

        // [a, b] 在原来的一段缓动之内 (没有跳变): 采样拟合
        List<Seg<T>> FitPart(double aMs, TimeRef aRef, double bMs, TimeRef bRef)
        {
            var g = Grid(aMs, aRef, bMs, bRef, []);
            var v = g.Select(x => split(map(property.Evaluate(x.EvalMs, _time)))).ToArray();
            var keys = SampledCurveFitter.Fit(g.Select(x => x.T).ToArray(), v.Select(x => x.X).ToArray(), v.Select(x => x.Y).ToArray(), tolX, tolY);
            return ToSegs(keys, g, v, join);
        }
    }

    // ================= 采样与拟合 =================

    /// <summary>一个采样: T (= 拍 × 32), 毫秒, 对应的时间引用; <see cref="Left"/> 为 true 时取左极限 (跳变之前的值)。</summary>
    private readonly record struct Sample(double T, double Ms, TimeRef Time, bool Left)
    {
        public double EvalMs => Left ? Ms - TimeEps : Ms;
    }

    /// <summary>
    /// 属性跳变的时刻: 同一时刻的两个关键帧值不同, 或常值缓动的一段到下一个关键帧时值变了。
    /// </summary>
    internal static IEnumerable<(double Ms, TimeRef Time)> JumpTimes<T>(AnimatedProperty<T> property, ITimeResolver time) where T : struct
    {
        var (keys, times) = property.Resolve(time);
        bool fromPrevious = time.EasingDirection == EasingDirection.FromPrevious;
        for (int i = 0; i < keys.Count; i++)
        {
            // 双向关键帧本身就是跳变
            if (keys[i].InValue is { } inValue && !EqualityComparer<T>.Default.Equals(inValue, keys[i].Value))
                yield return (times[i], keys[i].Time);
            if (i + 1 >= keys.Count || EqualityComparer<T>.Default.Equals(keys[i].Value, keys[i + 1].ValueIn)) continue;
            var easing = fromPrevious ? keys[i + 1].Easing : keys[i].Easing;
            if (times[i + 1] - times[i] <= TimeEps || easing is HoldEasing) yield return (times[i + 1], keys[i + 1].Time);
        }
    }

    /// <summary>
    /// [a, b] 上的采样: a (右极限), 中间每 1 T 一个 (T = 1/32 拍), b (左极限); (a, b) 内的每个跳变取左右两个采样,
    /// 拟合器据此在跳变处断开 (见 <see cref="SampledCurveFitter"/>)。
    /// </summary>
    private Sample[] Grid(double aMs, TimeRef aRef, double bMs, TimeRef bRef, IEnumerable<(double Ms, TimeRef Time)> jumps)
    {
        double aT = _time.ToBeat(aRef) * TicksPerBeat, bT = _time.ToBeat(bRef) * TicksPerBeat;
        var cuts = jumps.Where(j => j.Ms > aMs + TimeEps && j.Ms < bMs - TimeEps)
            .Select(j => (T: _time.ToBeat(j.Time) * TicksPerBeat, j.Ms, j.Time))
            .Where(j => j.T > aT && j.T < bT)
            .DistinctBy(j => j.T)
            .OrderBy(j => j.T)
            .ToList();
        var list = new List<Sample> { new(aT, aMs, aRef, false) };
        int c = 0;
        for (double gT = Math.Floor(aT) + 1; ; gT++)
        {
            bool done = gT >= bT - 1e-6;
            // 先放进这个格点之前的跳变
            while (c < cuts.Count && (done || cuts[c].T <= gT + 1e-6))
            {
                var (t, ms, tr) = cuts[c++];
                if (ms <= list[^1].Ms && !list[^1].Left) continue;
                list.Add(new Sample(t, ms, tr, true));
                list.Add(new Sample(t, ms, tr, false));
            }
            if (done) break;
            if (gT <= aT + 1e-6 || Math.Abs(gT - list[^1].T) <= 1e-6) continue;
            double gms = _time.ToMs(TimeRef.Beat(gT / TicksPerBeat));
            if (!(gms > list[^1].Ms) || !(gms < bMs)) continue;
            list.Add(new Sample(gT, gms, TimeRef.Beat(gT / TicksPerBeat), false));
        }
        if (bT > list[^1].T + 1e-9 && bMs > list[^1].Ms) list.Add(new Sample(bT, bMs, bRef, true));
        return [.. list];
    }

    private List<Seg<double>> FitScalar(Sample[] g, double[] values, double tol)
    {
        var keys = SampledCurveFitter.Fit(g.Select(x => x.T).ToArray(), values, null, tol, 1);
        return ToSegs(keys, g, values.Select(v => (v, 0.0)).ToArray(), static (x, _) => x);
    }

    private List<Seg<Vec2>> FitVector(Sample[] g, Vec2[] values, double tolX, double tolY)
    {
        var keys = SampledCurveFitter.Fit(g.Select(x => x.T).ToArray(), values.Select(v => v.X).ToArray(), values.Select(v => v.Y).ToArray(), tolX, tolY);
        return ToSegs(keys, g, values.Select(v => (v.X, v.Y)).ToArray(), static (x, y) => new Vec2(x, y));
    }

    /// <summary>拟合结果 → 关键帧, 保证首尾正好在采样区间的两端 (拟合器会裁掉首尾不变的部分)。</summary>
    private static List<Seg<T>> ToSegs<T>(List<FitKey> keys, Sample[] g, (double X, double Y)[] samples, Func<double, double, T> join) where T : struct
    {
        var list = new List<Seg<T>>(keys.Count + 2);
        if (keys.Count == 0 || keys[0].Time > g[0].T)
            list.Add(new Seg<T>(g[0].Time, g[0].Ms, join(samples[0].X, samples[0].Y), Easing.Linear));
        foreach (var k in keys)
        {
            // 拟合出的关键帧都在采样时刻上
            int i = Array.FindIndex(g, x => x.T == k.Time);
            var (tr, ms) = i >= 0 ? (g[i].Time, g[i].Ms) : (TimeRef.Beat(k.Time / TicksPerBeat), double.NaN);
            list.Add(new Seg<T>(tr, ms, join(k.X, k.Y), k.Easing));
        }
        if (keys.Count == 0 || keys[^1].Time < g[^1].T)
        {
            list[^1] = list[^1] with { Easing = Easing.Linear };
            list.Add(new Seg<T>(g[^1].Time, g[^1].Ms, join(samples[^1].X, samples[^1].Y), Easing.Linear));
        }
        return list;
    }

    // ================= 换算一条线的一个属性 =================

    /// <summary>
    /// 把属性换算到空对象线的局部坐标。<paramref name="toLocal"/> (值, 毫秒) 用该时刻空对象线的位姿换算。
    /// <para>重新拟合的区间 [a, b]: a = 窗口开始前 (含) 最后一个关键帧, b = 窗口结束后 (含) 第一个关键帧 (没有就是窗口端点)。
    /// 区间外空对象线不动, 关键帧值直接换算; 区间内对 <paramref name="source"/> (参考谱面里同一个属性) 采样拟合,
    /// 两端取 <paramref name="property"/> 的关键帧值, 与区间外的关键帧相接。</para>
    /// </summary>
    private (T Initial, List<Keyframe<T>> Keys)? Rewrite<T>(AnimatedProperty<T> property, AnimatedProperty<T> source, PlanWindow w,
        IReadOnlyList<(double Ms, TimeRef Time)> nullJumps, Func<T, double, T> toLocal,
        Func<T, (double X, double Y)> split, Func<double, double, T> join, double tolX, double tolY, bool scalar, double relaxedTol,
        Func<(double X, double Y), double, bool> errorOk) where T : struct
    {
        var segs = ToSegments(property);
        int ia = segs.FindLastIndex(s => s.Ms <= w.StartMs + TimeEps);
        int ib = segs.FindIndex(s => s.Ms >= w.EndMs - TimeEps);
        double aMs = ia >= 0 ? segs[ia].Ms : w.StartMs, bMs = ib >= 0 ? segs[ib].Ms : w.EndMs;
        var aRef = ia >= 0 ? segs[ia].Time : w.Start;
        var bRef = ib >= 0 ? segs[ib].Time : w.End;
        if ((_time.ToBeat(bRef) - _time.ToBeat(aRef)) * TicksPerBeat > MaxRefitSpanT) return null;

        // 区间前的关键帧 (同一时刻 a 的最后一个由拟合结果的第一个代替), 区间后的关键帧 (b 处全部保留)
        var pre = new List<Seg<T>>();
        if (ia >= 0)
            for (int i = 0; i < ia; i++) pre.Add(segs[i] with { Value = toLocal(segs[i].Value, segs[i].Ms) });
        var post = new List<Seg<T>>();
        if (ib >= 0)
        {
            // b 处若有多个关键帧, 第一个之前的那些 (时间 < b 的不可能有) 都在区间内
            int first = ib;
            for (int i = first; i < segs.Count; i++) post.Add(segs[i] with { Value = toLocal(segs[i].Value, segs[i].Ms) });
        }

        // 区间内采样: a 处取右极限 (a 处最后一个关键帧), b 处取左极限
        var g = Grid(aMs, aRef, bMs, bRef, JumpTimes(property, _time).Concat(nullJumps));
        int n = g.Length;
        var samples = new (double X, double Y)[n];
        for (int k = 0; k < n; k++)
        {
            T v;
            if (k == 0 && ia >= 0) v = segs[ia].Value;
            else if (k == n - 1 && ib >= 0) v = ib > 0 && segs[ib - 1].Easing is HoldEasing ? segs[ib - 1].Value : segs[ib].Value;
            else v = source.Evaluate(g[k].EvalMs, _time);
            samples[k] = split(toLocal(v, k == n - 1 ? g[k].Ms : g[k].EvalMs));
        }

        List<Seg<T>> fitted;
        double minX = samples.Min(s => s.X), maxX = samples.Max(s => s.X);
        double minY = samples.Min(s => s.Y), maxY = samples.Max(s => s.Y);
        if (n < 2)
        {
            fitted = [new Seg<T>(aRef, aMs, join(samples[0].X, samples[0].Y), Easing.Linear)];
        }
        else if (IsNearlyConstant(samples, g, (minX + maxX) / 2, (minY + maxY) / 2, errorOk))
        {
            // 几乎不变 (取中值时画面误差在容差内): 取常值, 两端相邻的关键帧也对齐到这个值
            var mid = join((minX + maxX) / 2, scalar ? 0 : (minY + maxY) / 2);
            fitted = [new Seg<T>(aRef, aMs, mid, Easing.Linear), new Seg<T>(bRef, bMs, mid, Easing.Linear)];
            // b 处不跳变时, b 处的关键帧也对齐到常值 (跳变时保留: 拟合结果的最后一个就是跳变前的值)
            if (post.Count > 0 && Same(samples[^1], split(post[0].Value))) post[0] = post[0] with { Value = mid };
        }
        else
        {
            var ts = g.Select(x => x.T).ToArray();
            var xs = samples.Select(s => s.X).ToArray();
            var ys = scalar ? null : samples.Select(s => s.Y).ToArray();
            fitted = null!;
            // 父级在转时, 保守的容差 (各分量 1/√2) 常常太严: 先用宽一些的容差拟合, 逐个采样核对画面误差, 不行再用保守的
            if (relaxedTol > Math.Max(tolX, tolY))
            {
                var trial = ToSegs(SampledCurveFitter.Fit(ts, xs, ys, relaxedTol, scalar ? 1 : relaxedTol), g, samples, join);
                if (WithinTolerance(trial, g, samples, split, errorOk)) fitted = trial;
            }
            fitted ??= ToSegs(SampledCurveFitter.Fit(ts, xs, ys, tolX, tolY), g, samples, join);
        }
        SimplifyFitted(fitted, split, keepFirst: pre.Count > 0, keepLast: post.Count > 0);

        // 拼接: 拟合结果的最后一个 (b 处的左极限) 与 b 处第一个关键帧相同时去掉
        var result = new List<Seg<T>>(pre.Count + fitted.Count + post.Count);
        result.AddRange(pre);
        for (int i = 0; i < fitted.Count; i++)
        {
            if (i == fitted.Count - 1 && post.Count > 0 && Same(split(fitted[i].Value), split(post[0].Value))) break;
            result.Add(fitted[i]);
        }
        result.AddRange(post);

        if (result.Count == 0) return (toLocal(property.InitialValue, w.StartMs), []);
        var v0 = split(result[0].Value);
        if (result.All(s => Same(split(s.Value), v0))) return (result[0].Value, []);
        return (result[0].Value, FromSegments(result));
    }

    /// <summary>拟合结果在每个采样点上的画面误差是否都在容差内。</summary>
    private bool WithinTolerance<T>(List<Seg<T>> segs, Sample[] g, (double X, double Y)[] samples,
        Func<T, (double X, double Y)> split, Func<(double X, double Y), double, bool> ok) where T : struct
    {
        var tmp = new AnimatedProperty<T>();
        tmp.SetAll(FromSegments(segs));
        for (int k = 0; k < g.Length; k++)
        {
            var v = split(tmp.Evaluate(g[k].EvalMs, _time));
            if (!ok((v.X - samples[k].X, v.Y - samples[k].Y), g[k].EvalMs)) return false;
        }
        return true;
    }

    private static bool IsNearlyConstant((double X, double Y)[] samples, Sample[] g, double midX, double midY,
        Func<(double X, double Y), double, bool> ok)
    {
        for (int k = 0; k < samples.Length; k++)
            if (!ok((samples[k].X - midX, samples[k].Y - midY), g[k].EvalMs)) return false;
        return true;
    }

    /// <summary>去掉拟合结果里多余的关键帧: 连续三个以上值相同的去掉中间的; 不与其他关键帧相接的一端, 值相同的也去掉。</summary>
    private static void SimplifyFitted<T>(List<Seg<T>> list, Func<T, (double X, double Y)> split, bool keepFirst, bool keepLast) where T : struct
    {
        for (int i = 1; i + 1 < list.Count;)
        {
            if (Same(split(list[i - 1].Value), split(list[i].Value)) && Same(split(list[i].Value), split(list[i + 1].Value))) list.RemoveAt(i);
            else i++;
        }
        if (!keepFirst)
            while (list.Count >= 2 && Same(split(list[0].Value), split(list[1].Value))) list.RemoveAt(0);
        if (!keepLast)
        {
            while (list.Count >= 2 && Same(split(list[^2].Value), split(list[^1].Value))) list.RemoveAt(list.Count - 1);
            if (list.Count > 0) list[^1] = list[^1] with { Easing = Easing.Linear };
        }
    }

    private static bool Same((double X, double Y) a, (double X, double Y) b) =>
        Math.Abs(a.X - b.X) <= ValueEps && Math.Abs(a.Y - b.Y) <= ValueEps;
}
