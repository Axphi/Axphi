using System.Numerics;
using System.Runtime.InteropServices;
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
    private readonly List<int> _candidates = [];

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

    /// <summary>
    /// 按下落距离开窗 (见 <see cref="NoteWindow"/>): 关掉时每个没结束的 note 都算一遍再剔除 (测试拿它对比开窗的结果)。
    /// 两种方式画出来的 note 完全相同。
    /// </summary>
    internal bool UseNoteWindow { get; set; } = true;

    private void EvaluateNotes(int lineIndex, double ms, bool illegal)
    {
        var prep = _lines[lineIndex];
        var line = Chart.Lines[lineIndex];
        var world = _world[lineIndex];
        double lineSpeed = line.Properties.Speed.Evaluate(ms, Time);
        bool integral = line.SpeedMode == SpeedMode.Integral;
        double fNow = integral ? prep.Integrator.Integral(ms, Time) : 0;

        // 已经结束的 note (非 Hold 过了打击时间、Hold 过了结束时间) 不再显示; 按结束时间二分跳过
        int start = LowerBound(prep.EndMs, ms);
        var window = UseNoteWindow ? WindowOf(lineIndex) : null;
        if (window is null || !window.TryRange(world, _cullScale, integral, lineSpeed, integral ? fNow : Time.ToBeat(TimeRef.Ms(ms)), out double lo, out double hi))
        {
            for (int k = start; k < prep.Order.Length; k++) AddNote(lineIndex, k, ms, illegal, lineSpeed, fNow, world);
            return;
        }

        // 开窗: 键在 [lo, hi] 里的普通 note, 加上不能开窗的 note; 按原来的顺序 (消失时间) 求值, 画出来的顺序与不开窗时相同
        var candidates = _candidates;
        candidates.Clear();
        for (int i = LowerBound(window.Keys, lo), end = UpperBound(window.Keys, hi); i < end; i++)
            if (window.Order[i] >= start) candidates.Add(window.Order[i]);
        candidates.Sort();
        var always = window.Always;
        int a = LowerBound(always, start), c = 0;
        while (a < always.Length || c < candidates.Count)
        {
            int k = c >= candidates.Count || a < always.Length && always[a] < candidates[c] ? always[a++] : candidates[c++];
            AddNote(lineIndex, k, ms, illegal, lineSpeed, fNow, world);
        }
    }

    /// <summary>求按消失时间排第 <paramref name="k"/> 的 note; 在剔除范围内就加进本帧。</summary>
    private void AddNote(int lineIndex, int k, double ms, bool illegal, double lineSpeed, double fNow, Affine2 world)
    {
        var prep = _lines[lineIndex];
        int ni = prep.Order[k];
        if (ms >= prep.HoldEndMs[ni]) return;
        var g = NoteGeometryAt(lineIndex, ni, ms, illegal, lineSpeed, fNow);

        // 粗略剔除: 头和尾都远在画面外
        if (OutOfView(world.Transform(g.Natural)) && OutOfView(world.Transform(g.Natural + new Vec2(0, g.Tail - g.Head)))) return;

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
            Anchor = ToVector(g.Pivot),
            Opacity = (float)g.Opacity,
            HoldLength = (float)g.HoldLength,
            Kind = g.Kind,
            Flags = flags,
        });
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
        double Dist(TimeRef target)
        {
            double beat = Time.ToBeat(target);
            return integral
                ? SceneMetrics.FlowPerSecond * noteSpeed * (prep.Integrator.IntegralAtBeat(beat, Time) - fNow)
                : SceneMetrics.FlowPerBeat * lineSpeed * noteSpeed * (beat - Time.ToBeat(TimeRef.Ms(ms)));
        }

        bool holding = hold && ms >= hit;
        double head = holding ? 0 : Dist(note.HitTime);
        double tail = hold ? Dist(note.HoldEnd!.Value) : head;
        bool below = lineSpeed * noteSpeed < 0 || (lineSpeed * noteSpeed == 0 && head < 0);
        if (hold && !integral && (ForceFixedHoldTails || line.HoldTail == HoldTailMode.Fixed))
        {
            // 实时模式, Hold 尾部不变: 从打击开始按官谱规则 (尾部在结束时刻的积分位置上), note 速度取打击时刻的值。
            // 打击前长度 = 打击到结束的线速积分 (不变); 按住期间剩下 = 当前到结束的线速积分, 按线的当前速度消耗。
            // 身体朝向按整段长度的正负 (为 0 时按打击时刻的流速)
            double k = SceneMetrics.FlowPerSecond * np.Speed.Evaluate(hit, Time);
            double fEnd = prep.Integrator.IntegralAtBeat(Time.ToBeat(note.HoldEnd!.Value), Time);
            double total = k * (fEnd - prep.Integrator.IntegralAtBeat(Time.ToBeat(note.HitTime), Time));
            tail = holding ? k * (fEnd - prep.Integrator.Integral(ms, Time)) : head + total;
            below = total < 0 || total == 0 && line.Properties.Speed.Evaluate(hit, Time) * k < 0;
        }

        var pos = np.Position.Evaluate(ms, Time);
        var natural = new Vec2(pos.X, pos.Y + head);
        var local = NoteTransform(note, pos, natural, ms, illegal, out var pivot);
        if (below) local = Affine2.Scale(1, -1) * local;

        return new NoteState
        {
            Local = local,
            LineWorld = Affine2.Identity,
            Natural = natural,
            Pivot = pivot,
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

    /// <summary>
    /// note 局部 → 判定线局部 (不含 Below 的上下翻转): 平移到自然位置, 再绕锚点 (按锚点模式取) 缩放、旋转。
    /// note 局部原点 (贴图中心, Hold 为头) 就落在这个变换的平移部分; 上下翻转不动原点。
    /// </summary>
    /// <param name="pos">位置偏移 (落点模式的锚点按它的 X)。</param>
    /// <param name="natural">自然位置 = 位置偏移 + (0, 下落距离)。</param>
    private Affine2 NoteTransform(Note note, Vec2 pos, Vec2 natural, double ms, bool illegal, out Vec2 pivot)
    {
        var np = note.Properties;
        var anchor = np.Anchor.Evaluate(ms, Time);
        pivot = note.AnchorMode switch
        {
            NoteAnchorMode.LandingPoint => new Vec2(pos.X, 0) + anchor,
            NoteAnchorMode.LineCenter => anchor,
            _ => natural + anchor,
        };
        var scale = illegal ? np.Scale.Evaluate(ms, Time) : Vec2.One;
        return Affine2.Translation(natural) * Affine2.ScaleRotateAround(pivot, scale, np.Rotation.Evaluate(ms, Time));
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
        var p = LineWorldAt(h.Line, at, illegal, 0).Transform(HeadOnLine(note, at, illegal));
        _effectBuffer.Add(new HitEffectVisual
        {
            X = (float)p.X,
            Y = (float)p.Y,
            Progress = (float)Math.Clamp((now - at) / SceneMetrics.HitEffectMs, 0, 1),
            Seed = HashCode.Combine(note.Id, k),
        });
    }

    /// <summary>
    /// 打击 (或按住) 时 note 头所在的位置 (判定线局部坐标): 下落距离为 0, 自然位置 = 位置偏移,
    /// 再按锚点模式绕锚点缩放、旋转 (与预览里画的 note 相同)。
    /// 打击特效放在这里: 非 Hold 是打击时刻, Hold 是按住期间每次判定的时刻 (头一直在线上, 跟着位置、角度动)。
    /// </summary>
    private Vec2 HeadOnLine(Note note, double ms, bool illegal)
    {
        var pos = note.Properties.Position.Evaluate(ms, Time);
        var m = NoteTransform(note, pos, pos, ms, illegal, out _);
        return new Vec2(m.M31, m.M32);
    }

    // ================= 准备 =================

    /// <summary>
    /// 与时间无关的准备工作。每条线的打击时间、结束时间、是否 Hold、是否假 note 每次都重新求;
    /// 一条线 (同一个对象, note 列表没变) 的这些和上次完全相同时沿用它按消失时间的排序 (note 的速度、位置也没变时还沿用开窗表),
    /// 所有线都相同 (而且顺序没变) 时多押、打击特效、连击这些全谱的结果也沿用 (拖动判定线的关键帧时就是这样)。
    /// </summary>
    private void Prepare()
    {
        if (_prepared) return;
        var lines = Chart.Lines;
        var indexOf = new Dictionary<string, int>(lines.Count);
        for (int i = 0; i < lines.Count; i++) indexOf[lines[i].Id] = i;
        var previous = _lines;
        var byLine = new Dictionary<JudgeLine, LinePrep>(previous.Length, ReferenceEqualityComparer.Instance);
        foreach (var old in previous) byLine[old.Line] = old;

        var prep = new LinePrep[lines.Count];
        bool sameGlobal = previous.Length == lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            int n = line.Notes.Count;
            var old = byLine.GetValueOrDefault(line);
            var p = new LinePrep
            {
                Line = line,
                ParentIndex = line.ParentId is { } pid && indexOf.TryGetValue(pid, out int pi) ? pi : -1,
                // 积分器自己按速度属性和尺子的版本判断要不要重建, 沿用的结果与新建的相同
                Integrator = old?.Integrator ?? new SpeedIntegrator(line.Properties.Speed),
                HitMs = new double[n],
                HoldEndMs = new double[n],
                IsHold = new bool[n],
                IsFake = new bool[n],
                NoteSpeed = new double[n],
                NotePosition = new Vec2[n],
                Moving = new bool[n],
            };
            for (int j = 0; j < n; j++)
            {
                var note = line.Notes[j];
                double hit = Time.ToMs(note.HitTime);
                p.HitMs[j] = hit;
                p.IsHold[j] = note.HoldEnd is not null && note.JudgedKind(Time) == NoteKind.Hold;
                p.HoldEndMs[j] = p.IsHold[j] ? Math.Max(hit, Time.ToMs(note.HoldEnd!.Value)) : hit;
                p.IsFake[j] = note.Properties.IsFake.Evaluate(hit, Time);
                var np = note.Properties;
                p.NoteSpeed[j] = np.Speed.InitialValue;
                p.NotePosition[j] = np.Position.InitialValue;
                p.Moving[j] = np.Speed.IsAnimated || np.Position.IsAnimated;
            }
            bool same = old is not null && old.NotesRevision == line.NotesRevision && SameTiming(old, p);
            p.NotesRevision = line.NotesRevision;
            if (same)
            {
                p.Order = old!.Order;
                p.EndMs = old.EndMs;
                // 开窗表还能用: 开窗用到的 note 速度、位置也没变 (表达式的变化由 WindowOf 按 ExpressionEpoch 判断)
                if (old.Window is not null && SameMotion(old, p)) p.Window = old.Window;
            }
            else
            {
                // 按"消失时间"排序 (稳定: 同一时刻按 note 下标), 求值时二分跳过已结束的
                var byEnd = new (double EndMs, int Note)[n];
                for (int j = 0; j < n; j++) byEnd[j] = (p.HoldEndMs[j], j);
                Array.Sort(byEnd);
                p.Order = new int[n];
                p.EndMs = new double[n];
                for (int k = 0; k < n; k++) (p.EndMs[k], p.Order[k]) = byEnd[k];
            }
            // 先看 sameGlobal (短路): 线比上次多时 (例如撤销删除判定线, 插回前面) previous 没有第 i 项
            sameGlobal = sameGlobal && same && ReferenceEquals(previous[i], old);
            prep[i] = p;
        }

        if (sameGlobal)
        {
            for (int i = 0; i < prep.Length; i++) prep[i].IsMultiHit = previous[i].IsMultiHit;
        }
        else
        {
            PrepareGlobal(prep);
        }
        _lines = prep;
        _prepared = true;
    }

    /// <summary>两次准备之间一条线的打击时间、结束时间 (按位比较)、是否 Hold、是否假 note 都没变。</summary>
    private static bool SameTiming(LinePrep a, LinePrep b) =>
        MemoryMarshal.Cast<double, long>(a.HitMs.AsSpan()).SequenceEqual(MemoryMarshal.Cast<double, long>(b.HitMs.AsSpan()))
        && MemoryMarshal.Cast<double, long>(a.HoldEndMs.AsSpan()).SequenceEqual(MemoryMarshal.Cast<double, long>(b.HoldEndMs.AsSpan()))
        && a.IsHold.AsSpan().SequenceEqual(b.IsHold)
        && a.IsFake.AsSpan().SequenceEqual(b.IsFake);

    /// <summary>两次准备之间一条线的 note 速度、位置的初始值 (按位比较)、有没有动画都没变。</summary>
    private static bool SameMotion(LinePrep a, LinePrep b) =>
        MemoryMarshal.Cast<double, long>(a.NoteSpeed.AsSpan()).SequenceEqual(MemoryMarshal.Cast<double, long>(b.NoteSpeed.AsSpan()))
        && MemoryMarshal.Cast<Vec2, long>(a.NotePosition.AsSpan()).SequenceEqual(MemoryMarshal.Cast<Vec2, long>(b.NotePosition.AsSpan()))
        && a.Moving.AsSpan().SequenceEqual(b.Moving);

    /// <summary>全谱的部分: 多押、打击特效用的 note 表 (按打击时间)、连击用的判定时间。</summary>
    private void PrepareGlobal(LinePrep[] prep)
    {
        int total = 0;
        foreach (var p in prep) total += p.HitMs.Length;
        var hits = new List<HitRef>(total);
        var holds = new List<HitRef>();
        var keys = new long[total];
        int keyCount = 0;
        for (int i = 0; i < prep.Length; i++)
        {
            var p = prep[i];
            for (int j = 0; j < p.HitMs.Length; j++)
            {
                if (p.IsFake[j]) continue;
                var r = new HitRef(i, j, p.HitMs[j], p.HoldEndMs[j]);
                (p.IsHold[j] ? holds : hits).Add(r);
                keys[keyCount++] = MultiHitKey(p.HitMs[j]);
            }
        }
        // 多押: 同一时刻 (MultiHitKey 相同) 有不止一个真 note
        Array.Sort(keys, 0, keyCount);
        var sorted = keys.AsSpan(0, keyCount);
        foreach (var p in prep)
        {
            p.IsMultiHit = new bool[p.HitMs.Length];
            for (int j = 0; j < p.HitMs.Length; j++)
            {
                if (p.IsFake[j]) continue;
                long key = MultiHitKey(p.HitMs[j]);
                int at = sorted.BinarySearch(key);
                p.IsMultiHit[j] = at >= 0 && (at > 0 && sorted[at - 1] == key || at + 1 < sorted.Length && sorted[at + 1] == key);
            }
        }

        hits.Sort((a, b) => a.HitMs.CompareTo(b.HitMs));
        // 游戏里 Hold 按到尾部才结算 (计入连击), 其他 note 在打击时刻
        var judge = new double[hits.Count + holds.Count];
        for (int k = 0; k < hits.Count; k++) judge[k] = hits[k].HitMs;
        for (int k = 0; k < holds.Count; k++) judge[hits.Count + k] = holds[k].EndMs;
        Array.Sort(judge);
        _judgeMs = judge;
        _hits = [.. hits];
        _holds = [.. holds];
    }

    /// <summary>0.5ms 内算同时。</summary>
    private static long MultiHitKey(double hitMs) => (long)Math.Round(hitMs * 2);

    // ================= note 开窗 =================

    /// <summary>可以开窗的 note 的速度下限 (绝对值; 更慢的 note 窗口太宽, 照旧逐个算)。</summary>
    private const double MinWindowSpeed = 0.25;

    /// <summary>
    /// 这条线的开窗表; 线速或尺子变了就重建。建表要求每个 note 的 F(打击), 和逐个算一帧差不多贵,
    /// 所以准备之后第一次求值不建 (拖动时每一步只求一帧), 第二次才建 (播放、拖游标时连续求很多帧)。
    /// </summary>
    private NoteWindow? WindowOf(int lineIndex)
    {
        var prep = _lines[lineIndex];
        var line = Chart.Lines[lineIndex];
        if (prep.Window is { } w && w.SpeedRevision == line.Properties.Speed.Revision && w.TimeVersion == Time.Version
            && w.ExpressionEpoch == ExpressionEpoch.Current && w.SpeedMode == line.SpeedMode)
            return w;
        if (++prep.Evaluations < 2) return null;
        return prep.Window = BuildWindow(lineIndex);
    }

    private NoteWindow BuildWindow(int lineIndex)
    {
        var prep = _lines[lineIndex];
        var line = Chart.Lines[lineIndex];
        var speed = line.Properties.Speed;
        var window = new NoteWindow
        {
            SpeedRevision = speed.Revision,
            TimeVersion = Time.Version,
            ExpressionEpoch = ExpressionEpoch.Current,
            SpeedMode = line.SpeedMode,
        };
        // 线速带表达式时积分可能在求值中途变化 (例如表达式超时被停用), 不开窗
        bool lineOk = !speed.ExpressionEnabled && !speed.HasKeyframeExpressions;
        bool integral = line.SpeedMode == SpeedMode.Integral;
        var keys = new List<double>();
        var order = new List<int>();
        var always = new List<int>();
        for (int k = 0; k < prep.Order.Length; k++)
        {
            int ni = prep.Order[k];
            if (lineOk && !prep.IsHold[ni] && IsWindowable(line.Notes[ni], out double noteSpeed, out var pos))
            {
                double beat = Time.ToBeat(line.Notes[ni].HitTime);
                double key = integral ? prep.Integrator.IntegralAtBeat(beat, Time) : beat;
                if (double.IsFinite(key))
                {
                    keys.Add(key);
                    order.Add(k);
                    window.SpeedMin = Math.Min(window.SpeedMin, Math.Abs(noteSpeed));
                    window.XMax = Math.Max(window.XMax, Math.Abs(pos.X));
                    window.YMax = Math.Max(window.YMax, Math.Abs(pos.Y));
                    continue;
                }
            }
            always.Add(k);
        }
        window.Keys = [.. keys];
        window.Order = [.. order];
        Array.Sort(window.Keys, window.Order);
        window.Always = [.. always];
        return window;
    }

    /// <summary>
    /// 能按下落距离开窗的 note: 位置、速度是常量, 而且所有属性都没有表达式
    /// (表达式求值有副作用: 记录运行错误、超时停用; 不能因为开窗就不算)。
    /// </summary>
    private static bool IsWindowable(Note note, out double speed, out Vec2 position)
    {
        var p = note.Properties;
        speed = p.Speed.InitialValue;
        position = p.Position.InitialValue;
        if (p.Speed.IsAnimated || p.Position.IsAnimated) return false;
        if (!(Math.Abs(speed) >= MinWindowSpeed) || !(Math.Abs(position.X) <= SceneMetrics.Width) || !(Math.Abs(position.Y) <= SceneMetrics.Height))
            return false;
        var props = PropertyCatalog.Note;
        for (int i = 0; i < props.Count; i++)
        {
            var prop = props[i].Get(note);
            if (prop is IExpressionTarget { ExpressionEnabled: true } || prop is IKeyframeExpressionTarget { HasKeyframeExpressions: true }) return false;
        }
        return true;
    }

    /// <summary>
    /// 一条线上按下落距离开窗的 note (位置、速度是常量、没有表达式的非 Hold, 见 <see cref="IsWindowable"/>)。
    /// <para>这种 note 的头离线的距离 (判定线局部 Y) 是 head = 流速 × note 速度 × (F(打击) − F(现在)) (积分模式),
    /// 或 流速 × 线速 × note 速度 × (打击 − 现在) (实时模式)。判定线的世界变换把局部点 p 送到 p.X·r1 + p.Y·r2 + t,
    /// 所以 |世界坐标| ≥ |p.Y|·|r2| − |p.X|·|r1| − |t|; 在剔除范围里 (|世界坐标| ≤ 范围的半对角线) 就要求
    /// |head| ≤ (半对角线 + max|X|·|r1| + |t|) / |r2| + max|Y|。换成键 (积分模式 F(打击), 实时模式打击时刻) 的范围,
    /// 二分找出范围里的 note, 其余的一定在剔除范围外 (原来也会被剔除)。窗口再放宽一点, 抵消舍入误差。</para>
    /// </summary>
    private sealed class NoteWindow
    {
        /// <summary>键, 升序。</summary>
        public double[] Keys = [];
        /// <summary>与 <see cref="Keys"/> 对应: note 在 <see cref="LinePrep.Order"/> 里的位置。</summary>
        public int[] Order = [];
        /// <summary>不能开窗的 note 在 <see cref="LinePrep.Order"/> 里的位置, 升序 (照旧逐个算)。</summary>
        public int[] Always = [];
        public double SpeedMin = double.PositiveInfinity, XMax, YMax;
        /// <summary>建表时的线速版本、尺子版本、表达式计数、流速模式 (变了就重建)。</summary>
        public long SpeedRevision, TimeVersion, ExpressionEpoch;
        public SpeedMode SpeedMode;

        /// <summary>这一帧可能在剔除范围里的键的范围; 算不出有限的范围 (线速为 0、变换退化等) 时返回 false, 全部逐个算。</summary>
        public bool TryRange(Affine2 world, double cullScale, bool integral, double lineSpeed, double now, out double lo, out double hi)
        {
            lo = hi = 0;
            if (Keys.Length == 0) return false;
            double r1 = Math.Sqrt(world.M11 * world.M11 + world.M12 * world.M12);
            double r2 = Math.Sqrt(world.M21 * world.M21 + world.M22 * world.M22);
            double t = Math.Sqrt(world.M31 * world.M31 + world.M32 * world.M32);
            double reach = cullScale * Math.Sqrt(SceneMetrics.Width * SceneMetrics.Width + SceneMetrics.Height * SceneMetrics.Height) / 2;
            double headMax = (reach + XMax * r1 + t) / r2 + YMax;
            double rate = integral
                ? SceneMetrics.FlowPerSecond * SpeedMin
                : SceneMetrics.FlowPerBeat * Math.Abs(lineSpeed) * SpeedMin;
            double delta = headMax / rate;
            if (!double.IsFinite(delta) || !double.IsFinite(now)) return false;
            delta = delta * (1 + 1e-6) + 1e-6;
            lo = now - delta;
            hi = now + delta;
            return true;
        }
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

    /// <summary>第一个 ≥ v 的下标。</summary>
    private static int LowerBound(int[] a, int v)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (a[mid] < v) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>第一个 &gt; v 的下标。</summary>
    private static int UpperBound(double[] a, double v)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (a[mid] <= v) lo = mid + 1; else hi = mid;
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
        public JudgeLine Line = null!;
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
        /// <summary>按下落距离开窗的表 (用到时才建, 见 <see cref="WindowOf"/>)。</summary>
        public NoteWindow? Window;
        /// <summary>准备之后求过几次 note (建开窗表之前)。</summary>
        public int Evaluations;
        public long NotesRevision;
        /// <summary>note 速度、位置的初始值, 速度或位置有没有关键帧 (判断开窗表还能不能用)。</summary>
        public double[] NoteSpeed = [];
        public Vec2[] NotePosition = [];
        public bool[] Moving = [];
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
    /// <summary>锚点 (缩放、旋转绕它进行; 判定线局部坐标), 按 note 的锚点模式取 (见 <see cref="NoteAnchorMode"/>)。</summary>
    public Vec2 Pivot { get; init; }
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
