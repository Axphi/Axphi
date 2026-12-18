using System.Numerics;
using Axphi.Core.Animation;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Preview;

public enum PreviewHitKind
{
    None,
    Note,
    Line,
}

public readonly record struct PreviewHit(PreviewHitKind Kind, int LineIndex, int NoteIndex);

/// <summary>
/// 预览区的指针交互: 点击选中 note / 判定线 (Ctrl 切换, Shift 追加), 拖动移动它们 (改"位置", 规则同时间线:
/// 没有关键帧改初始值, 有关键帧改游标处的关键帧), 空白处拖动框选 note, Esc 取消拖动。
/// 命中测试直接用当前帧的求值结果 (与画面完全一致)。
/// </summary>
public sealed partial class PreviewViewModel
{
    private const double HitTolerancePx = 7;
    private const double DragThresholdPx = 3;

    private enum DragKind { None, Pending, Moving, Marquee }

    private sealed record DragItem(AnimatedProperty<Vec2> Property, string Name, Vec2 Start, Matrix3x2 WorldToLocal);

    private DragKind _drag;
    private double _pressX, _pressY;
    private List<DragItem> _dragItems = [];
    private Transaction? _tx;
    private HashSet<Note> _marqueeBase = new(ReferenceEqualityComparer.Instance);

    /// <summary>按着 Ctrl / Shift 框选: 加选 (同时选中的关键帧保留)。</summary>
    private bool _marqueeAdditive;
    private int _selectionVersion;
    private (int Version, IReadOnlySet<int> Lines, IReadOnlySet<(int, int)> Notes)? _selectionKeys;

    /// <summary>框选矩形 (视图坐标)。</summary>
    public (double X0, double Y0, double X1, double Y1)? Marquee { get; private set; }

    public bool IsInteracting => _drag != DragKind.None;

    // ================= 命中测试 =================

    public PreviewHit HitTest(double x, double y)
    {
        var frame = Frame;
        var w = ScreenToWorld(x, y);
        var p = new Vector2((float)w.X, (float)w.Y);
        double tol = HitTolerancePx / PixelsPerUnit;

        for (int i = frame.Notes.Length - 1; i >= 0; i--)
        {
            ref readonly var n = ref frame.Notes[i];
            var world = frame.NoteWorld(n);
            if (!Matrix3x2.Invert(world, out var inv)) continue;
            var l = Vector2.Transform(p, inv);
            double lt = tol / Math.Max(1e-6, Math.Sqrt(world.M11 * world.M11 + world.M12 * world.M12));
            if (Math.Abs(l.X) > SceneMetrics.NoteWidth / 2 + lt) continue;
            bool hit = (n.Flags & NoteVisualFlags.Hold) != 0
                ? l.Y >= -lt && l.Y <= Math.Max(n.HoldLength, 2 * SceneMetrics.HoldCapHeight) + lt
                : Math.Abs(l.Y) <= Math.Max(SceneMetrics.NoteHalfHeight(n.Kind), lt);
            if (hit) return new(PreviewHitKind.Note, n.LineIndex, n.NoteIndex);
        }

        var selected = SelectionKeys().Lines;
        for (int i = frame.Lines.Length - 1; i >= 0; i--)
        {
            ref readonly var line = ref frame.Lines[i];
            if (!line.IsActive || (line.Opacity <= 0.01f && !selected.Contains(i))) continue;
            if (!Matrix3x2.Invert(line.World, out var inv)) continue;
            var l = Vector2.Transform(p, inv);
            double lt = tol / Math.Max(1e-6, Math.Sqrt(line.World.M21 * line.World.M21 + line.World.M22 * line.World.M22));
            if (Math.Abs(l.Y) <= SceneMetrics.LineThickness / 2 + lt && Math.Abs(l.X) <= SceneMetrics.LineLength / 2)
                return new(PreviewHitKind.Line, i, -1);
        }
        return new(PreviewHitKind.None, -1, -1);
    }

    // ================= 指针 =================

    public void PointerPressed(double x, double y, InputModifiers mods, PointerButton button)
    {
        if (button != PointerButton.Left) return;
        _pressX = x;
        _pressY = y;
        bool toggle = mods.HasFlag(InputModifiers.Ctrl), add = mods.HasFlag(InputModifiers.Shift);
        var hit = HitTest(x, y);
        var lines = Session.Chart.Lines;

        switch (hit.Kind)
        {
            case PreviewHitKind.Note:
            {
                var note = lines[hit.LineIndex].Notes[hit.NoteIndex];
                if (toggle)
                {
                    Notes.Toggle(note);
                    return;
                }
                if (!Notes.Contains(note))
                {
                    if (add) Notes.Add([note]);
                    else Notes.Set([note]);
                }
                Selection.ClearLayers();
                BeginDrag(Notes.WithLines().Select(x => NoteItem(x.Line, x.Note)));
                return;
            }
            case PreviewHitKind.Line:
            {
                var line = lines[hit.LineIndex];
                if (toggle)
                {
                    Selection.SelectLine(line, toggle: true);
                    return;
                }
                if (!Selection.IsLineSelected(line)) Selection.SelectLine(line, toggle: add);
                Notes.Clear();
                BeginDrag(Selection.Lines.Select(LineItem));
                return;
            }
            default:
                _marqueeBase = toggle || add ? [.. Notes.Items] : new(ReferenceEqualityComparer.Instance);
                _marqueeAdditive = toggle || add;
                if (!toggle && !add)
                {
                    Notes.Clear();
                    Selection.ClearLayers();
                }
                _drag = DragKind.Marquee;
                Marquee = (x, y, x, y);
                return;
        }
    }

    public void PointerMoved(double x, double y, InputModifiers mods)
    {
        switch (_drag)
        {
            case DragKind.Pending when Math.Abs(x - _pressX) > DragThresholdPx || Math.Abs(y - _pressY) > DragThresholdPx:
                _drag = DragKind.Moving;
                _tx = Session.BeginInteractiveEdit("移动");
                goto case DragKind.Moving;
            case DragKind.Moving:
                MoveTo(x, y, constrain: mods.HasFlag(InputModifiers.Shift));
                break;
            case DragKind.Marquee:
                Marquee = (_pressX, _pressY, x, y);
                UpdateMarquee();
                Invalidate();
                break;
        }
    }

    public void PointerReleased()
    {
        if (_drag == DragKind.Moving) _tx?.Commit();
        EndInteraction();
    }

    /// <summary>取消拖动 (Esc、失去捕获): 回滚。</summary>
    public void CancelInteraction()
    {
        _tx?.Rollback();
        EndInteraction();
    }

    private void EndInteraction()
    {
        _tx = null;
        _drag = DragKind.None;
        _dragItems = [];
        Marquee = null;
        Invalidate();
    }

    private void BeginDrag(IEnumerable<DragItem?> items)
    {
        _dragItems = items.OfType<DragItem>().ToList();
        _drag = _dragItems.Count > 0 ? DragKind.Pending : DragKind.None;
    }

    private DragItem? NoteItem(JudgeLine line, Note note)
    {
        int li = IndexOfLine(line);
        if (li < 0 || !Matrix3x2.Invert(Frame.Lines[li].World, out var inv)) return null;
        var prop = note.Properties.Position;
        return new DragItem(prop, "位置", (Vec2)Timeline.EditBaseValue(prop), inv); // 关键帧表达式: 拖的是存的常量
    }

    private DragItem? LineItem(JudgeLine line)
    {
        // 判定线的位置在父线的坐标系里
        var inv = Matrix3x2.Identity;
        if (line.ParentId is { } pid && Session.Chart.FindLine(pid) is { } parent)
        {
            int pi = IndexOfLine(parent);
            if (pi < 0 || !Matrix3x2.Invert(Frame.Lines[pi].World, out inv)) return null;
        }
        var prop = line.Properties.Position;
        return new DragItem(prop, "位置", (Vec2)Timeline.EditBaseValue(prop), inv); // 关键帧表达式: 拖的是存的常量
    }

    private int IndexOfLine(JudgeLine line)
    {
        var lines = Session.Chart.Lines;
        for (int i = 0; i < lines.Count; i++)
            if (ReferenceEquals(lines[i], line)) return i;
        return -1;
    }

    private void MoveTo(double x, double y, bool constrain)
    {
        var d = ScreenToWorld(x, y) - ScreenToWorld(_pressX, _pressY);
        if (constrain) d = Math.Abs(d.X) >= Math.Abs(d.Y) ? new Vec2(d.X, 0) : new Vec2(0, d.Y);
        var dw = new Vector2((float)d.X, (float)d.Y);
        foreach (var item in _dragItems)
        {
            var dl = Vector2.TransformNormal(dw, item.WorldToLocal);
            var value = new Vec2(Math.Round(item.Start.X + dl.X, 4), Math.Round(item.Start.Y + dl.Y, 4));
            Timeline.SetValueAtPlayhead(item.Property, item.Name, value, "preview-drag");
        }
    }

    private void UpdateMarquee()
    {
        if (Marquee is not var (x0, y0, x1, y1)) return;
        var a = ScreenToWorld(Math.Min(x0, x1), Math.Max(y0, y1));
        var b = ScreenToWorld(Math.Max(x0, x1), Math.Min(y0, y1));
        var frame = Frame;
        var lines = Session.Chart.Lines;
        var picked = new List<Note>(_marqueeBase);
        foreach (ref readonly var n in frame.Notes.AsSpan())
        {
            var c = Vector2.Transform(Vector2.Zero, frame.NoteWorld(n));
            if (c.X >= a.X && c.X <= b.X && c.Y >= a.Y && c.Y <= b.Y) picked.Add(lines[n.LineIndex].Notes[n.NoteIndex]);
        }
        Notes.Set(picked, additive: _marqueeAdditive);
    }

    // ================= 选中的绘制信息 =================

    /// <summary>选中的判定线下标和 note (线下标, note 下标), 给渲染器画轮廓。</summary>
    public (IReadOnlySet<int> Lines, IReadOnlySet<(int, int)> Notes) SelectionKeys()
    {
        if (_selectionKeys is { } k && k.Version == _selectionVersion) return (k.Lines, k.Notes);
        var lines = new HashSet<int>();
        foreach (var line in Selection.Lines)
            if (IndexOfLine(line) is var i and >= 0) lines.Add(i);
        var notes = new HashSet<(int, int)>();
        foreach (var n in Notes.Items)
            if (Notes.Locate(n) is { } loc) notes.Add((loc.LineIndex, loc.NoteIndex));
        _selectionKeys = (_selectionVersion, lines, notes);
        return (lines, notes);
    }

    private void OnSelectionChanged()
    {
        _selectionVersion++;
        Invalidate();
    }
}
