using System.Numerics;
using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Scene;

/// <summary>
/// 求某一时刻的场景: 判定线的世界变换 (含父子继承)、可见 note 的位置与形态、打击特效。
/// <para>与时间无关的准备工作 (note 打击时间排序、多押判定、速度积分表) 在谱面修改后第一次求值时重建,
/// 修改谱面后必须调用 <see cref="Invalidate"/>。</para>
/// <para>判定线变换: 绕锚点缩放、旋转, 再平移到位置, 再乘父线的世界变换。不透明度不继承。
/// note 在所属判定线的局部坐标里: 自然位置 = 位置偏移 + (0, 距离), 距离由流速决定:
/// 实时模式 = 当前线速 × 当前 note 速 × 剩余时间; 积分模式 = 线速对时间的积分 × 当前 note 速。</para>
/// <para>Hold 的长度 (官谱规则: 尾部固定在结束时刻的积分位置上): 积分模式 = 积分的差 (打击前不变, 按住期间按线的当前速度消耗)。
/// 实时模式看判定线的 <see cref="JudgeLine.HoldTail"/>:
/// 不变 = 从打击开始套用官谱规则: 长度 = 打击时刻的 note 速度 × 线速从打击到结束的积分, 打击前不随流速变化;
/// 按住期间剩下 = 线速从当前到结束的积分 × 打击时刻的 note 速度, 按线的当前速度消耗, 结束时正好消耗完 (与官谱导出一致);
/// 变化 = 当前流速 × 剩余时间, 跟着当前流速伸缩。</para>
/// <para>非法模式关闭时忽略非法属性 (note 缩放、note 不透明度), 判定线缩放按正负号取 ±1 (翻转, 见 <see cref="SignScale"/>),
/// 预览即导出效果。</para>
/// </summary>
public sealed class SceneEvaluator(Chart chart)
{
    private const double HoldEffectBeats = 0.5;

    private bool _prepared;
    private LinePrep[] _lines = [];
    private HitRef[] _hits = [];       // 非 Hold 的真 note, 按打击时间排序
    private HitRef[] _holds = [];      // Hold 真 note
    private double[] _judgeMs = [];    // 真 note 的判定时间 (Hold 取尾), 升序; 用于 HUD 的连击与分数

    // 每次求值复用的缓冲
    private Affine2[] _world = [];
    private byte[] _worldState = [];
    private readonly List<NoteVisual> _noteBuffer = [];
    private readonly List<HitEffectVisual> _effectBuffer = [];

    public Chart Chart { get; } = chart;

    /// <summary>
    /// 所有实时线的 Hold 尾部都按"不变"求值, 不管线上的设置 (导出官谱用: 官谱表达不了"变化")。
    /// </summary>
    public bool ForceFixedHoldTails { get; init; }

    /// <summary>
    /// 保留的范围是画面的几倍 (宽、高各乘这个数, 画面居中; 默认 <see cref="SceneMetrics.DefaultCullScale"/>):
    /// 中心在范围外的 note (Hold 要头尾都在外面) 不计算、不画。夹到 <see cref="SceneMetrics.MinCullScale"/>~<see cref="SceneMetrics.MaxCullScale"/>;
    /// 改了以后已经求出的帧不会变, 帧缓存要清掉 (见 Presentation 的 FrameCache)。
    /// </summary>
    public double CullScale
    {
        get => _cullScale;
        set => _cullScale = double.IsFinite(value)
            ? Math.Clamp(value, SceneMetrics.MinCullScale, SceneMetrics.MaxCullScale)
            : SceneMetrics.DefaultCullScale;
    }

    private double _cullScale = SceneMetrics.DefaultCullScale;

    private ITimeResolver Time => Chart.Rulers;

    /// <summary>谱面 (判定线、note、关键帧、BPM) 改了。</summary>
    public void Invalidate() => _prepared = false;

    public SceneFrame Evaluate(double ms)
    {
        Prepare();
        bool illegal = Chart.IsIllegalMode;
        int lineCount = Chart.Lines.Count;
        if (_world.Length != lineCount)
        {
            _world = new Affine2[lineCount];
            _worldState = new byte[lineCount];
        }
        Array.Clear(_worldState);

        var lines = new LineVisual[lineCount];
        for (int i = 0; i < lineCount; i++)
        {
            var line = Chart.Lines[i];
            lines[i] = new LineVisual
            {
                LineIndex = i,
                World = ToMatrix(WorldOf(i, ms, illegal)),
                Anchor = ToVector(line.Properties.Anchor.Evaluate(ms, Time)),
                Opacity = (float)Math.Clamp(line.Properties.Opacity.Evaluate(ms, Time), 0, 1),
                IsActive = line.IsActiveAt(ms, Time),
            };
        }

        _noteBuffer.Clear();
        for (int i = 0; i < lineCount; i++)
            if (lines[i].IsActive) EvaluateNotes(i, ms, illegal);
        // 绘制顺序: Hold 在最下, 然后 Tap、Flick、Drag
        _noteBuffer.Sort(static (a, b) => DrawOrder(a).CompareTo(DrawOrder(b)));

        _effectBuffer.Clear();
        CollectHitEffects(ms, illegal);

        return new SceneFrame(ms, lines, [.. _noteBuffer], [.. _effectBuffer], JudgedCount(ms), _judgeMs.Length);
    }

    /// <summary>判定线在任意时刻的世界变换 (不使用本帧缓存, 给打击特效、命中测试等用)。</summary>
    public Affine2 LineWorldAt(int lineIndex, double ms)
    {
        Prepare();
        return LineWorldAt(lineIndex, ms, Chart.IsIllegalMode, 0);
    }

    private static int DrawOrder(in NoteVisual n) => (n.Flags & NoteVisualFlags.Hold) != 0 ? 0 : n.Kind switch
    {
        NoteKind.Tap => 1,
        NoteKind.Flick => 2,
        NoteKind.Drag => 3,
        _ => 1,
    };

    // ================= 判定线 =================

    private Affine2 WorldOf(int i, double ms, bool illegal)
    {
        if (_worldState[i] == 2) return _world[i];
        if (_worldState[i] == 1) return Affine2.Identity; // 环 (不应出现, Chart 已禁止)
        _worldState[i] = 1;
        var m = LocalOf(Chart.Lines[i], ms, illegal);
        if (_lines[i].ParentIndex is int p and >= 0) m *= WorldOf(p, ms, illegal);
        _world[i] = m;
        _worldState[i] = 2;
        return m;
    }

    private Affine2 LineWorldAt(int i, double ms, bool illegal, int depth)
    {
        var m = LocalOf(Chart.Lines[i], ms, illegal);
        if (depth < 64 && _lines[i].ParentIndex is int p and >= 0) m *= LineWorldAt(p, ms, illegal, depth + 1);
        return m;
    }

    private Affine2 LocalOf(JudgeLine line, double ms, bool illegal) => LocalTransform(line, ms, Time, illegal);

    /// <summary>
    /// 判定线自身的局部变换 (不含父线): 绕锚点缩放、旋转, 再平移到位置。
    /// <paramref name="illegal"/> 为 false 时缩放按正负号取 ±1 (翻转)。
    /// </summary>
    public static Affine2 LocalTransform(JudgeLine line, double ms, ITimeResolver time, bool illegal)
    {
        var p = line.Properties;
        var scale = p.Scale.Evaluate(ms, time);
        if (!illegal) scale = SignScale.Snap(scale); // 合法模式: 只能翻转 (表达式的结果也按正负号取)
        return Affine2.ScaleRotateAround(p.Anchor.Evaluate(ms, time), scale, p.Rotation.Evaluate(ms, time))
             * Affine2.Translation(p.Position.Evaluate(ms, time));
    }

    // ================= note =================

    private void EvaluateNotes(int lineIndex, double ms, bool illegal)
    {
        var prep = _lines[lineIndex];
        var line = Chart.Lines[lineIndex];
        var world = _world[lineIndex];
        double lineSpeed = line.Properties.Speed.Evaluate(ms, Time);
        double fNow = line.SpeedMode == SpeedMode.Integral ? prep.Integrator.Integral(ms, Time) : 0;

        // 已经结束的 note (非 Hold 过了打击时间、Hold 过了结束时间) 不再显示; 按结束时间二分跳过
        int start = LowerBound(prep.EndMs, ms);
        for (int k = start; k < prep.Order.Length; k++)
        {
            int ni = prep.Order[k];
            if (ms >= prep.HoldEndMs[ni]) continue;
            var g = NoteGeometryAt(lineIndex, ni, ms, illegal, lineSpeed, fNow);

            // 粗略剔除: 头和尾都远在画面外
            if (OutOfView(world.Transform(g.Natural)) && OutOfView(world.Transform(g.Natural + new Vec2(0, g.Tail - g.Head)))) continue;

            var flags = NoteVisualFlags.None;
            if (prep.IsFake[ni]) flags |= NoteVisualFlags.Fake;
            if (prep.IsMultiHit[ni]) flags |= NoteVisualFlags.MultiHit;
            if (g.IsHold) flags |= NoteVisualFlags.Hold;
            if (g.Holding) flags |= NoteVisualFlags.Holding;
            if (g.Below) flags |= NoteVisualFlags.Below;

            _noteBuffer.Add(new NoteVisual
            {
                LineIndex = lineIndex,
                NoteIndex = ni,
                Local = ToMatrix(g.Local),
                Opacity = (float)g.Opacity,
                HoldLength = (float)g.HoldLength,
                Kind = g.Kind,
                Flags = flags,
            });
        }
    }

    /// <summary>
    /// 单个 note 在 <paramref name="ms"/> 时的几何 (双精度, 不剔除画面外的 note)。
    /// 判定线不在存在区间内、或 note 已经结束 (非 Hold 过了打击时间, Hold 过了结束时间) 时返回 false。
    /// 导出官谱等需要逐个 note 采样的地方用它, 与预览共用同一套计算。
    /// </summary>
    public bool TryEvaluateNote(int lineIndex, int noteIndex, double ms, out NoteState state)
    {
        Prepare();
        var line = Chart.Lines[lineIndex];
        var prep = _lines[lineIndex];
        if (!line.IsActiveAt(ms, Time) || ms >= prep.HoldEndMs[noteIndex])
        {
            state = default;
            return false;
        }
        bool illegal = Chart.IsIllegalMode;
        double lineSpeed = line.Properties.Speed.Evaluate(ms, Time);
        double fNow = line.SpeedMode == SpeedMode.Integral ? prep.Integrator.Integral(ms, Time) : 0;
        state = NoteGeometryAt(lineIndex, noteIndex, ms, illegal, lineSpeed, fNow) with { LineWorld = LineWorldAt(lineIndex, ms, illegal, 0) };
        return true;
    }

    /// <summary>note 的打击时间、结束时间 (非 Hold 等于打击时间)、是否 Hold、是否假 note。</summary>
    public (double HitMs, double EndMs, bool IsHold, bool IsFake) NoteTiming(int lineIndex, int noteIndex)
    {
        Prepare();
        var p = _lines[lineIndex];
        return (p.HitMs[noteIndex], p.HoldEndMs[noteIndex], p.IsHold[noteIndex], p.IsFake[noteIndex]);
    }

    /// <summary>判定线的速度积分 F(ms) (积分模式下 note 距离 = F(打击) - F(当前))。</summary>
    public double SpeedIntegral(int lineIndex, double ms)
    {
        Prepare();
        return _lines[lineIndex].Integrator.Integral(ms, Time);
    }

    private NoteState NoteGeometryAt(int lineIndex, int ni, double ms, bool illegal, double lineSpeed, double fNow)
    {
        var prep = _lines[lineIndex];
        var line = Chart.Lines[lineIndex];
        var note = line.Notes[ni];
        bool integral = line.SpeedMode == SpeedMode.Integral;
        double hit = prep.HitMs[ni];
        bool hold = prep.IsHold[ni];
        double end = hold ? prep.HoldEndMs[ni] : hit;

        var np = note.Properties;
        double noteSpeed = np.Speed.Evaluate(ms, Time);
        double Dist(double target) => integral
            ? SceneMetrics.FlowPerSecond * noteSpeed * (prep.Integrator.Integral(target, Time) - fNow)
            : SceneMetrics.FlowPerSecond * lineSpeed * noteSpeed * (target - ms) / 1000.0;

        bool holding = hold && ms >= hit;
        double head = holding ? 0 : Dist(hit);
        double tail = hold ? Dist(end) : head;
        bool below = lineSpeed * noteSpeed < 0 || (lineSpeed * noteSpeed == 0 && head < 0);
        if (hold && !integral && (ForceFixedHoldTails || line.HoldTail == HoldTailMode.Fixed))
        {
            // 实时模式, Hold 尾部不变: 从打击开始按官谱规则 (尾部在结束时刻的积分位置上), note 速度取打击时刻的值。
            // 打击前长度 = 打击到结束的线速积分 (不变); 按住期间剩下 = 当前到结束的线速积分, 按线的当前速度消耗。
            // 身体朝向按整段长度的正负 (为 0 时按打击时刻的流速)
            double k = SceneMetrics.FlowPerSecond * np.Speed.Evaluate(hit, Time);
            double fEnd = prep.Integrator.Integral(end, Time);
            double total = k * (fEnd - prep.Integrator.Integral(hit, Time));
            tail = holding ? k * (fEnd - prep.Integrator.Integral(ms, Time)) : head + total;
            below = total < 0 || total == 0 && line.Properties.Speed.Evaluate(hit, Time) * k < 0;
        }

        var pos = np.Position.Evaluate(ms, Time);
        var natural = new Vec2(pos.X, pos.Y + head);

        var anchor = np.Anchor.Evaluate(ms, Time);
        var pivot = note.AnchorMode switch
        {
            NoteAnchorMode.LandingPoint => new Vec2(pos.X, 0) + anchor,
            NoteAnchorMode.LineCenter => anchor,
            _ => natural + anchor,
        };
        var scale = illegal ? np.Scale.Evaluate(ms, Time) : Vec2.One;
        var local = Affine2.Translation(natural) * Affine2.ScaleRotateAround(pivot, scale, np.Rotation.Evaluate(ms, Time));
        if (below) local = Affine2.Scale(1, -1) * local;

        return new NoteState
        {
            Local = local,
            LineWorld = Affine2.Identity,
            Natural = natural,
            Head = head,
            Tail = tail,
            HoldLength = hold ? Math.Max(0, below ? head - tail : tail - head) : 0,
            Opacity = illegal ? Math.Clamp(np.Opacity.Evaluate(ms, Time), 0, 1) : 1,
            Kind = np.Kind.Evaluate(ms, Time),
            IsHold = hold,
            Holding = holding,
            Below = below,
        };
    }

    private bool OutOfView(Vec2 p) =>
        Math.Abs(p.X) > SceneMetrics.Width / 2 * _cullScale || Math.Abs(p.Y) > SceneMetrics.Height / 2 * _cullScale || !double.IsFinite(p.X + p.Y);

    // ================= 打击特效 =================

    private void CollectHitEffects(double ms, bool illegal)
    {
        double from = ms - SceneMetrics.HitEffectMs;
        // 非 Hold: 打击时间在 (from, ms] 内
        int i = UpperBound(_hits, from);
        for (; i < _hits.Length && _hits[i].HitMs <= ms; i++)
            AddEffect(_hits[i], _hits[i].HitMs, 0, ms, illegal);

        // Hold: 从头到尾每半拍一次
        foreach (var h in _holds)
        {
            if (h.HitMs > ms || h.EndMs <= from) continue;
            double b0 = Chart.Rulers.ToLocal(RulerId.Beat, h.HitMs);
            double bFrom = Chart.Rulers.ToLocal(RulerId.Beat, Math.Max(from, h.HitMs));
            int k0 = Math.Max(0, (int)Math.Floor((bFrom - b0) / HoldEffectBeats));
            for (int k = k0; k < k0 + 64; k++)
            {
                double t = k == 0 ? h.HitMs : Time.ToMs(TimeRef.Beat(b0 + k * HoldEffectBeats));
                if (t > ms || t >= h.EndMs && k > 0) break;
                if (t > from) AddEffect(h, t, k, ms, illegal);
            }
        }
    }

    private void AddEffect(in HitRef h, double at, int k, double now, bool illegal)
    {
        var line = Chart.Lines[h.Line];
        if (!line.IsActiveAt(at, Time)) return;
        var note = line.Notes[h.Note];
        var pos = note.Properties.Position.Evaluate(at, Time);
        var p = LineWorldAt(h.Line, at, illegal, 0).Transform(new Vec2(pos.X, pos.Y));
        _effectBuffer.Add(new HitEffectVisual
        {
            X = (float)p.X,
            Y = (float)p.Y,
            Progress = (float)Math.Clamp((now - at) / SceneMetrics.HitEffectMs, 0, 1),
            Seed = HashCode.Combine(note.Id, k),
        });
    }

    // ================= 准备 =================

    private void Prepare()
    {
        if (_prepared) return;
        var lines = Chart.Lines;
        var indexOf = new Dictionary<string, int>(lines.Count);
        for (int i = 0; i < lines.Count; i++) indexOf[lines[i].Id] = i;

        var prep = new LinePrep[lines.Count];
        var hits = new List<HitRef>();
        var holds = new List<HitRef>();
        var hitCount = new Dictionary<long, int>();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            int n = line.Notes.Count;
            var p = new LinePrep
            {
                ParentIndex = line.ParentId is { } pid && indexOf.TryGetValue(pid, out int pi) ? pi : -1,
                Integrator = new SpeedIntegrator(line.Properties.Speed),
                HitMs = new double[n],
                HoldEndMs = new double[n],
                IsHold = new bool[n],
                IsFake = new bool[n],
                IsMultiHit = new bool[n],
            };
            for (int j = 0; j < n; j++)
            {
                var note = line.Notes[j];
                double hit = Time.ToMs(note.HitTime);
                p.HitMs[j] = hit;
                p.IsHold[j] = note.HoldEnd is not null && note.JudgedKind(Time) == NoteKind.Hold;
                p.HoldEndMs[j] = p.IsHold[j] ? Math.Max(hit, Time.ToMs(note.HoldEnd!.Value)) : hit;
                p.IsFake[j] = note.Properties.IsFake.Evaluate(hit, Time);
                if (p.IsFake[j]) continue;
                var r = new HitRef(i, j, hit, p.HoldEndMs[j]);
                (p.IsHold[j] ? holds : hits).Add(r);
                long key = (long)Math.Round(hit * 2); // 0.5ms 内算同时
                hitCount[key] = hitCount.GetValueOrDefault(key) + 1;
            }
            // 按"消失时间"排序, 求值时二分跳过已结束的
            p.Order = Enumerable.Range(0, n).OrderBy(j => p.HoldEndMs[j]).ToArray();
            p.EndMs = p.Order.Select(j => p.HoldEndMs[j]).ToArray();
            prep[i] = p;
        }
        for (int i = 0; i < prep.Length; i++)
            for (int j = 0; j < prep[i].HitMs.Length; j++)
                prep[i].IsMultiHit[j] = !prep[i].IsFake[j] && hitCount.GetValueOrDefault((long)Math.Round(prep[i].HitMs[j] * 2)) > 1;

        hits.Sort((a, b) => a.HitMs.CompareTo(b.HitMs));
        // 游戏里 Hold 按到尾部才结算 (计入连击), 其他 note 在打击时刻
        var judge = new double[hits.Count + holds.Count];
        for (int k = 0; k < hits.Count; k++) judge[k] = hits[k].HitMs;
        for (int k = 0; k < holds.Count; k++) judge[hits.Count + k] = holds[k].EndMs;
        Array.Sort(judge);
        _judgeMs = judge;
        _lines = prep;
        _hits = [.. hits];
        _holds = [.. holds];
        _prepared = true;
    }

    /// <summary>到 <paramref name="ms"/> 为止 (含) 已判定的真 note 数。</summary>
    public int JudgedCount(double ms)
    {
        Prepare();
        int lo = 0, hi = _judgeMs.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_judgeMs[mid] <= ms) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>真 note 总数。</summary>
    public int TotalNoteCount
    {
        get
        {
            Prepare();
            return _judgeMs.Length;
        }
    }

    /// <summary>第一个 ≥ v 的下标。</summary>
    private static int LowerBound(double[] a, double v)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (a[mid] < v) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>第一个打击时间 > v 的下标。</summary>
    private static int UpperBound(HitRef[] a, double v)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (a[mid].HitMs <= v) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private static Matrix3x2 ToMatrix(Affine2 m) =>
        new((float)m.M11, (float)m.M12, (float)m.M21, (float)m.M22, (float)m.M31, (float)m.M32);

    private static Vector2 ToVector(Vec2 v) => new((float)v.X, (float)v.Y);

    private readonly record struct HitRef(int Line, int Note, double HitMs, double EndMs);

    private sealed class LinePrep
    {
        public int ParentIndex;
        public SpeedIntegrator Integrator = null!;
        public double[] HitMs = [];
        public double[] HoldEndMs = [];
        public bool[] IsHold = [];
        public bool[] IsFake = [];
        public bool[] IsMultiHit = [];
        /// <summary>note 下标, 按消失时间 (HoldEndMs) 升序。</summary>
        public int[] Order = [];
        public double[] EndMs = [];
    }
}

/// <summary>单个 note 在某一时刻的几何 (双精度), 见 <see cref="SceneEvaluator.TryEvaluateNote"/>。</summary>
public readonly record struct NoteState
{
    /// <summary>note 局部坐标 → 所属判定线局部坐标 (含 Below 时的上下翻转)。</summary>
    public Affine2 Local { get; init; }
    /// <summary>所属判定线局部 → 世界。</summary>
    public Affine2 LineWorld { get; init; }
    /// <summary>判定线局部坐标里的自然位置 (位置偏移 + 下落距离)。</summary>
    public Vec2 Natural { get; init; }
    /// <summary>头的下落距离 (判定线局部 Y, 正 = 线的上方)。</summary>
    public double Head { get; init; }
    /// <summary>尾的下落距离 (非 Hold 等于头)。</summary>
    public double Tail { get; init; }
    public double HoldLength { get; init; }
    public double Opacity { get; init; }
    public NoteKind Kind { get; init; }
    public bool IsHold { get; init; }
    public bool Holding { get; init; }
    public bool Below { get; init; }

    /// <summary>note 局部 → 世界。</summary>
    public Affine2 World => Local * LineWorld;
}
