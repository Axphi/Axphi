using Axphi.Core.Mathematics;
using Axphi.Core.Scene;

namespace Axphi.Core.IO.Official;

/// <summary>
/// 按官谱 (formatVersion 3) 的规则求一条判定线在某一时刻的状态, 换算到 Axphi 的世界坐标 (16×9, 原点居中, +Y 向上)。
/// 导出时用它校验"直接放在线上"的 note 是否与预览一致, 测试里用它回放导出结果。
/// <list type="bullet">
/// <item>事件: [startTime, endTime) 内从 start 线性变到 end; 早于第一个事件取第一个事件的 start, 晚于最后一个取最后一个的 end。</item>
/// <item>floorPosition: 速度事件 (分段常值) 对秒的积分, 从第一个速度事件的开始算起 (不读文件里的 floorPosition)。</item>
/// <item>非 Hold: 打击前显示, 线上方的距离 = (note.floorPosition - 当前 floorPosition) × speed × 0.6 屏高; 距离为负 (已穿过判定线) 时不显示。</item>
/// <item>Hold: 头的距离不乘 speed; 结束前显示, 打击后头停在线上; 身体长度 = 剩余秒数 × speed × 0.6 屏高。</item>
/// <item>notesBelow 的 note 在线的另一侧 (局部 Y 取反)。</item>
/// </list>
/// </summary>
public sealed class OfficialLineEvaluator
{
    /// <summary>官谱 positionX 1 对应的世界单位 (0.05625 屏宽)。</summary>
    public const double PositionXUnit = 0.05625 * SceneMetrics.Width;

    private readonly double[] _moveT;
    private readonly OfficialMoveEvent[] _move;
    private readonly double[] _rotT;
    private readonly OfficialValueEvent[] _rot;
    private readonly double[] _alphaT;
    private readonly OfficialValueEvent[] _alpha;
    private readonly double[] _speedT;
    private readonly OfficialSpeedEvent[] _speed;
    private readonly double[] _speedFp;

    public OfficialLineEvaluator(OfficialJudgeLine line)
    {
        Line = line;
        SecondsPerT = line.Bpm > 0 ? 1.875 / line.Bpm : 0;
        _move = [.. line.JudgeLineMoveEvents.OrderBy(e => e.StartTime)];
        _moveT = [.. _move.Select(e => e.StartTime)];
        _rot = [.. line.JudgeLineRotateEvents.OrderBy(e => e.StartTime)];
        _rotT = [.. _rot.Select(e => e.StartTime)];
        _alpha = [.. line.JudgeLineDisappearEvents.OrderBy(e => e.StartTime)];
        _alphaT = [.. _alpha.Select(e => e.StartTime)];
        _speed = [.. line.SpeedEvents.OrderBy(e => e.StartTime)];
        _speedT = [.. _speed.Select(e => e.StartTime)];
        _speedFp = new double[_speed.Length];
        for (int i = 1; i < _speed.Length; i++)
            _speedFp[i] = _speedFp[i - 1] + _speed[i - 1].Value * (_speed[i].StartTime - _speed[i - 1].StartTime) * SecondsPerT;
    }

    public OfficialJudgeLine Line { get; }

    /// <summary>1T 的秒数 (1.875 / bpm)。</summary>
    public double SecondsPerT { get; }

    /// <summary>判定线原点的世界坐标。</summary>
    public Vec2 Position(double t)
    {
        int i = Find(_moveT, t);
        if (i < 0) return _move.Length == 0 ? Vec2.Zero : ToWorld(_move[0].Start, _move[0].Start2);
        var e = _move[i];
        double p = Progress(e.StartTime, e.EndTime, t);
        return ToWorld(e.Start + (e.End - e.Start) * p, e.Start2 + (e.End2 - e.Start2) * p);
    }

    /// <summary>旋转角度 (逆时针为正)。</summary>
    public double Rotation(double t) => EvalValue(_rotT, _rot, t);

    public double Alpha(double t) => EvalValue(_alphaT, _alpha, t);

    /// <summary>当前 floorPosition。</summary>
    public double FloorPosition(double t)
    {
        if (_speed.Length == 0) return 0;
        int i = Math.Max(0, Find(_speedT, t));
        return _speedFp[i] + _speed[i].Value * (t - _speed[i].StartTime) * SecondsPerT;
    }

    public double Speed(double t)
    {
        if (_speed.Length == 0) return 0;
        return _speed[Math.Max(0, Find(_speedT, t))].Value;
    }

    /// <summary>判定线局部 → 世界。</summary>
    public Affine2 World(double t) => Affine2.Rotation(Rotation(t)) * Affine2.Translation(Position(t));

    /// <summary>
    /// note 在 <paramref name="t"/> 时是否显示, 以及头 (Hold 的判定头) 和尾的世界坐标。
    /// </summary>
    public bool TryEvaluateNote(OfficialNote note, bool above, double t, out Vec2 head, out Vec2 tail)
    {
        head = tail = default;
        bool hold = note.Type == 3;
        double end = hold ? note.Time + note.HoldTime : note.Time;
        if (t >= end) return false;
        double side = above ? 1 : -1;
        double fpNow = FloorPosition(t);
        double headDist, tailDist;
        if (hold)
        {
            double length = note.Speed * note.HoldTime * SecondsPerT;
            if (t < note.Time)
            {
                headDist = note.FloorPosition - fpNow;
                tailDist = headDist + length;
            }
            else
            {
                headDist = 0;
                tailDist = note.Speed * (end - t) * SecondsPerT;
            }
        }
        else
        {
            headDist = tailDist = (note.FloorPosition - fpNow) * note.Speed;
        }
        if (t < note.Time && headDist < -1e-3) return false;

        var world = World(t);
        double x = note.PositionX * PositionXUnit;
        head = world.Transform(new Vec2(x, side * headDist * SceneMetrics.FlowPerSecond));
        tail = world.Transform(new Vec2(x, side * tailDist * SceneMetrics.FlowPerSecond));
        return true;
    }

    /// <summary>屏幕比例 → 世界坐标。</summary>
    public static Vec2 ToWorld(double fx, double fy) => new((fx - 0.5) * SceneMetrics.Width, (fy - 0.5) * SceneMetrics.Height);

    private static double EvalValue(double[] starts, OfficialValueEvent[] events, double t)
    {
        int i = Find(starts, t);
        if (i < 0) return events.Length == 0 ? 0 : events[0].Start;
        var e = events[i];
        return e.Start + (e.End - e.Start) * Progress(e.StartTime, e.EndTime, t);
    }

    private static double Progress(double start, double end, double t) =>
        end > start ? Math.Clamp((t - start) / (end - start), 0, 1) : 1;

    /// <summary>最后一个开始时间 ≤ t 的事件; 没有返回 -1。</summary>
    private static int Find(double[] starts, double t)
    {
        int lo = 0, hi = starts.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (starts[mid] <= t) lo = mid + 1; else hi = mid;
        }
        return lo - 1;
    }
}
