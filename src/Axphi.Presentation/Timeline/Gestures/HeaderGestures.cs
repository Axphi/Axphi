using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 在轨道头上上下拖动选中的图层 (判定线、线组) 改顺序 / 放进线组: 拖动中显示放置位置 (<see cref="Drop"/>), 松开时移动。
/// 和时间无关: 播放时时间轴照常跟着游标滚动。
/// </summary>
internal sealed class RowDragGesture(TimelineViewModel timeline, double pressX, double pressY)
    : TimelineGesture(timeline, TimelineSurface.Header, pressX, pressY)
{
    /// <summary>上下移动超过这么多像素才算开始拖动。</summary>
    private const double Threshold = 4;

    private bool _started;

    /// <summary>放置位置 (null 表示还没开始拖或位置无效)。</summary>
    public DropTarget? Drop { get; private set; }

    public override bool PausesPlaybackFollow => false;

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!(Math.Abs(y - PressY) > Threshold)) return;
            _started = true;
        }
        Drop = T.ComputeDrop(y);
        T.Invalidate();
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started && Drop is { } drop) T.MoveSelectedTo(drop);
    }
}

/// <summary>
/// 拖动判定线行的父级关联器 (螺旋图标) 到另一条判定线上: 设为父级。拖的是选中的线之一时所有选中的线都设为这个父级 (同 AE);
/// 按住 Shift 时与设置相反。
/// </summary>
internal sealed class PickWhipGesture : TimelineGesture
{
    private readonly LineRow _child;

    public PickWhipGesture(TimelineViewModel timeline, LineRow child, double pressX, double pressY)
        : base(timeline, TimelineSurface.Header, pressX, pressY)
    {
        _child = child;
        Whip = (child.Top + child.Height / 2, pressX, pressY);
    }

    /// <summary>起点行中心 (内容坐标 y) 与当前指针 (视图坐标)。</summary>
    public (double FromY, double X, double Y) Whip { get; private set; }

    public override void Move(double x, double y, InputModifiers mods)
    {
        Whip = Whip with { X = x, Y = y };
        T.Invalidate();
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (T.LineAtY(y) is { } parent && !ReferenceEquals(parent, _child.Line))
            T.SetParents(T.ParentTargets(_child.Line), parent, mods.HasFlag(InputModifiers.Shift));
    }
}

/// <summary>
/// 按下判定线行的父级下拉: 在同一行上松开时弹出父级菜单 (同右键菜单, 松开时再弹)。不算正在交互 (只是一次单击)。
/// </summary>
internal sealed class ParentMenuPressGesture(TimelineViewModel timeline, LineRow row, double pressX, double pressY)
    : TimelineGesture(timeline, TimelineSurface.Header, pressX, pressY)
{
    public override bool IsInteraction => false;

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (ReferenceEquals(T.RowAtY(y), row)) T.RequestParentMenu(row);
    }
}

/// <summary>
/// 左右拖动属性行轨道头上的数值 (一个分量; <paramref name="inValue"/>: 游标处双向关键帧的进入值): 按显示的数加减, 一步撤销;
/// Shift ×10, Ctrl ×0.1。合法模式的缩放只有 ±100%: 拖到按下处左边是 -100%, 右边是 100%。
/// 没拖动就松开: 合法模式的缩放翻转这个分量, 其他的弹出输入框。
/// </summary>
internal sealed class ValueScrubGesture(TimelineViewModel timeline, PropertyRow row, int component, bool inValue, double pressX, double pressY)
    : TimelineGesture(timeline, TimelineSurface.Header, pressX, pressY)
{
    private object? _start;
    private bool _started;
    private Transaction? _tx;

    public override bool IsHeaderScrub => true;

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!PastThresholdX(x)) return;
            if (inValue)
            {
                // 进入值: 从游标处双向关键帧的进入值开始拖 (中途游标被移走等情况下不再拖动)
                if (T.SplitKeyframeAtPlayhead(row)?.BoxedInValue is not { } start) return;
                _start = start;
            }
            else _start = T.EditBaseValue(row); // 关键帧表达式: 改存的常量
            _started = true;
            _tx = T.Session.BeginInteractiveEdit("修改" + row.Name + (inValue ? "进入值" : ""));
        }
        object scrubbed;
        if (T.IsSignScale(row))
        {
            scrubbed = ValueFormat.WithComponent(_start!, component, x < PressX ? -1 : 1);
        }
        else
        {
            // 按显示的数加减 (百分比、坐标写法换算后的数): 向右拖总是让显示的数变大, 例如 Y 向下的写法里向右拖 = 往下移
            double step = ScrubStep() * (mods.HasFlag(InputModifiers.Shift) ? 10 : mods.HasFlag(InputModifiers.Ctrl) ? 0.1 : 1);
            var display = T.DisplayOf(row);
            double start = display.ToDisplay(ValueFormat.Component(_start!, component), component);
            double shown = start + (x - PressX) * step;
            // 显示的数取整 (百分比到 0.01%), 免得出现 24.500000001% 或换算后的零碎小数; 没有换算时保持原样
            if (!display.Axis(component).IsIdentity) shown = Math.Round(shown, display.Unit == ValueUnit.Percent ? 2 : 4);
            scrubbed = ValueFormat.WithComponent(_start!, component, display.FromDisplay(shown, component));
        }
        if (inValue) T.SetInValueAtPlayhead(row, scrubbed, "scrub");
        else T.SetValue(row, scrubbed, "scrub");
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started)
        {
            _tx?.Commit();
            return;
        }
        if (T.IsSignScale(row)) T.ToggleSignAtPlayhead(row, component, inValue);
        else if (!inValue) T.RequestValueEdit(row, component);
        else if (T.SplitKeyframeAtPlayhead(row) is not null) T.RequestInValueEdit(row, component);
    }

    public override void Cancel() => _tx?.Rollback();

    /// <summary>拖动数值时每像素变化的显示值 (百分比的属性每像素 1%, 角度 1°, 像素单位的坐标 1 像素)。</summary>
    private double ScrubStep() => row.Id switch
    {
        TimelineViewModel.BpmRowId => 0.5,
        _ when ValueFormat.UnitOf(row.Property) == ValueUnit.Percent => 1,
        "rotation" => 1,
        _ => T.Coordinates.ScrubStep(T.CoordinateKindOf(row), 0.02),
    };
}
