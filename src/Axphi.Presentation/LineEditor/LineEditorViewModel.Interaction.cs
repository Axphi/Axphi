using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.LineEditor;

public enum EditorHitPart
{
    None,
    Note,
    /// <summary>选中的 Hold 的尾部手柄 (拖动改长度)。</summary>
    HoldTail,
}

public readonly record struct EditorHit(EditorHitPart Part, EditorNote Note);

/// <summary>
/// 编辑区的指针交互:
/// <list type="bullet">
/// <item>空白处单击: 放置当前种类的 note。横向总是按分割吸附; 时间按住 Shift 时吸附到节拍细分 (同旧版; 打开"吸附"后反过来)。
/// Hold: 单击起点再单击终点, 或按住向上拖出长度。</item>
/// <item>空白处拖动: 框选 (Shift 追加, Ctrl 切换)。</item>
/// <item>点 note 选中 (Ctrl 切换, Shift 追加), 拖动移动选中的 note (横向 + 时间, 按住 Shift 吸附); 选中 Hold 的尾部可拖动改长度。</item>
/// <item>显示波形时, 从波形的中轴 / 边缘手柄上横向拖动: 移动波形 / 调节宽度 (见 Waveform 部分)。</item>
/// <item>Esc 取消拖动 (回滚); 没在拖动时关闭编辑区。Delete / X 删除选中的 note。</item>
/// </list>
/// 横向移动对有位置动画的 note 是整体平移 (初始值和所有关键帧), 看到的落点就是移动的东西。
/// </summary>
public sealed partial class LineEditorViewModel
{
    private const double HitTolerancePx = 7;
    private const double DragThresholdPx = 4;

    private enum DragKind { None, PendingPlace, PlacingHold, PendingMove, Moving, ResizeTail, Marquee, WaveformMove, WaveformResize }

    private sealed class MoveItem(Note note)
    {
        public Note Note { get; } = note;
        public TimeRef Hit { get; } = note.HitTime;
        public TimeRef? End { get; } = note.HoldEnd;
        public Vec2 Initial { get; } = note.Properties.Position.InitialValue;
        public IKeyframe[] Original { get; } = [.. ((IAnimatedProperty)note.Properties.Position).KeyframeList];
        public IKeyframe[] Current { get; set; } = [.. ((IAnimatedProperty)note.Properties.Position).KeyframeList];
    }

    private DragKind _drag;
    private double _pressX, _pressY;
    private Transaction? _tx;
    private List<MoveItem> _moving = [];
    private EditorNote _anchor;
    private Note? _placed;
    private TimeRef _placeStart;
    private double _placeX;
    private bool _marqueeKeep;
    private HashSet<Note> _marqueeBase = new(ReferenceEqualityComparer.Instance);

    /// <summary>鼠标悬停处的放置预览 (吸附后的 x 与时间); null 表示不显示。</summary>
    public (double X, double Ms)? Ghost { get; private set; }

    /// <summary>放置预览旁的标签: 吸附后的拍 (如 "12 + 3/16") 与 x。</summary>
    public string? GhostLabel { get; private set; }

    public (double X0, double Y0, double X1, double Y1)? Marquee { get; private set; }

    /// <summary>两次点击放 Hold (同旧版): 第一次单击定下的起点, 等待第二次单击确定结尾。</summary>
    public (double X, TimeRef Start)? PendingHold { get; private set; }

    /// <summary>待定 Hold 的预览: 横向位置、起止 (毫秒)。</summary>
    public (double X, double StartMs, double EndMs)? GhostHold =>
        PendingHold is var (px, start) && Ghost is var (_, ms) ? (px, Rulers.ToMs(start), Math.Max(ms, Rulers.ToMs(start))) : null;

    /// <summary>编辑区工具条下方的操作提示。</summary>
    public string PlacementHint => PendingHold is not null
        ? "Hold: 单击结束位置完成放置 · 可滚动时间 · Esc 取消"
        : ActiveWaveformHandle == WaveformHandle.Axis
        ? "波形中轴: 左右拖动移动波形 · 单击仍然放置 note · Esc 取消拖动"
        : ActiveWaveformHandle == WaveformHandle.Edge
        ? "波形边缘: 左右拖动调节波形宽度 · 单击仍然放置 note · Esc 取消拖动"
        : PlacementKind == NoteKind.Hold
            ? "Hold: 先单击起点, 再单击终点 (也可按住向上拖出长度) · 拖动 note 移动 · " + SnapHint + " · Delete 删除 · Esc 关闭"
            : "单击空白处放置当前种类 · 拖动空白处框选 · 拖动 note 移动 · " + SnapHint + " · Delete 删除 · Esc 关闭";

    private string SnapHint => Snapper.Enabled ? "Shift 不吸附" : "Shift 吸附";

    /// <summary>修饰键单独按下/松开 (指针没动): 让放置预览和进行中的拖动按新的吸附状态更新。</summary>
    public void ModifiersChanged(InputModifiers mods)
    {
        if (_drag == DragKind.None)
        {
            if (!double.IsNaN(_hoverX)) UpdateGhost(_hoverX, _hoverY, Snapper.ShouldSnap(mods));
        }
        else if (_drag is DragKind.Moving or DragKind.ResizeTail or DragKind.PlacingHold)
        {
            PointerMoved(_lastX, _lastY, mods);
        }
    }

    /// <summary>取消待定的 Hold。返回是否有待定的。</summary>
    public bool CancelPendingHold()
    {
        if (PendingHold is null) return false;
        PendingHold = null;
        OnPropertyChanged(nameof(PlacementHint));
        Invalidate();
        return true;
    }

    private double _hoverX = double.NaN, _hoverY;
    private bool _hoverSnap;
    private double _lastX, _lastY;

    public bool IsInteracting => _drag != DragKind.None;

    [RelayCommand] private void PlaceTap() => SetPlacementKind(NoteKind.Tap);
    [RelayCommand] private void PlaceHold() => SetPlacementKind(NoteKind.Hold);
    [RelayCommand] private void PlaceDrag() => SetPlacementKind(NoteKind.Drag);
    [RelayCommand] private void PlaceFlick() => SetPlacementKind(NoteKind.Flick);

    // ================= 命中测试 =================

    public EditorHit HitTest(double x, double y)
    {
        var notes = Notes;
        double hw = NoteScreenWidth / 2;
        for (int i = notes.Count - 1; i >= 0; i--)
        {
            var n = notes[i];
            double headY = MsToY(n.HitMs);
            if (n.IsHold && n.XMoves)
            {
                // 横向移动的 Hold: 按画出来的形状 (每个高度上身体在那一刻的 X; 头在打击时的 X)
                double tailY = MsToY(n.EndMs);
                if (y < tailY - HitTolerancePx || y > headY + HitTolerancePx) continue;
                if (Selection.Contains(n.Note) && Math.Abs(y - tailY) <= HitTolerancePx && Math.Abs(x - XToScreen(XAt(n, n.EndMs))) <= hw)
                    return new(EditorHitPart.HoldTail, n);
                double bodyX = XToScreen(XAt(n, YToMs(y)));
                if (Math.Abs(x - bodyX) <= hw || (Math.Abs(y - headY) <= HitTolerancePx && Math.Abs(x - XToScreen(n.X)) <= hw))
                    return new(EditorHitPart.Note, n);
                continue;
            }
            double cx = XToScreen(n.X);
            if (Math.Abs(x - cx) > hw) continue;
            if (n.IsHold)
            {
                double tailY = MsToY(n.EndMs);
                if (Selection.Contains(n.Note) && Math.Abs(y - tailY) <= HitTolerancePx) return new(EditorHitPart.HoldTail, n);
                if (y >= tailY - HitTolerancePx && y <= headY + HitTolerancePx) return new(EditorHitPart.Note, n);
            }
            else if (Math.Abs(y - headY) <= HitTolerancePx)
            {
                return new(EditorHitPart.Note, n);
            }
        }
        return new(EditorHitPart.None, default);
    }

    // ================= 指针 =================

    public void PointerPressed(double x, double y, InputModifiers mods)
    {
        if (ActiveLine is null) return;
        if (Timeline.Playback.IsPlaying) Timeline.Playback.Pause();
        _pressX = x;
        _pressY = y;
        _lastX = x;
        _lastY = y;
        _waveformPress = WaveformHandle.None;
        bool toggle = mods.HasFlag(InputModifiers.Ctrl), add = mods.HasFlag(InputModifiers.Shift);
        bool snap = Snapper.ShouldSnap(mods);
        if (PendingHold is var (hx, hStart))
        {
            // 第二次单击: 确定结尾 (不早于最短长度)
            var end = SnapTime(YToMs(y), snap);
            end = TimePlacement.ClampHoldEnd(hStart, end, Rulers, Snapper.BeatDivision);
            if (!Timeline.CanPlaceAnimation(hStart, end)) return;
            var hold = CreateNote(NoteKind.Hold, hx, hStart, end);
            PendingHold = null;
            OnPropertyChanged(nameof(PlacementHint));
            Session.Execute(new AddNotesCommand([(ActiveLine, hold)], "添加 Hold"));
            Selection.Set([hold]);
            UpdateGhost(x, y, snap);
            return;
        }
        Ghost = null;
        GhostLabel = null;
        var hit = HitTest(x, y);

        switch (hit.Part)
        {
            case EditorHitPart.HoldTail:
                _anchor = hit.Note;
                _moving = [new MoveItem(hit.Note.Note)];
                _drag = DragKind.ResizeTail;
                return;
            case EditorHitPart.Note:
                var note = hit.Note.Note;
                if (toggle)
                {
                    Selection.Toggle(note);
                    return;
                }
                if (!Selection.Contains(note))
                {
                    if (add) Selection.Add([note]);
                    else Selection.Set([note]);
                }
                _anchor = hit.Note;
                var inLine = ActiveLine.Notes.Where(Selection.Contains).ToList();
                _moving = inLine.Select(n => new MoveItem(n)).ToList();
                _drag = DragKind.PendingMove;
                return;
        }

        if (toggle)
        {
            StartMarquee(x, y, keep: true);
            return;
        }
        // 放置 (Shift+单击: 时间吸附, 同旧版); 拖动则框选 (Shift 追加); 从波形手柄上横向拖动则调节波形
        PrepareWaveformPress(x, y);
        _marqueeKeep = add;
        _placeX = SnapX(ScreenToX(x), snap: true);
        _placeStart = SnapTime(YToMs(y), snap);
        _drag = DragKind.PendingPlace;
    }

    public void PointerMoved(double x, double y, InputModifiers mods)
    {
        _lastX = x;
        _lastY = y;
        bool snap = Snapper.ShouldSnap(mods);
        bool moved = Math.Abs(x - _pressX) > DragThresholdPx || Math.Abs(y - _pressY) > DragThresholdPx;
        switch (_drag)
        {
            case DragKind.None:
                SetWaveformHover(PendingHold is null && HitTest(x, y).Part == EditorHitPart.None ? WaveformHitTest(x, y) : WaveformHandle.None);
                UpdateGhost(x, y, snap);
                break;
            case DragKind.PendingPlace when moved:
                if (TryStartWaveformDrag(x, y))
                {
                    DragWaveform(x);
                    break;
                }
                if (PlacementKind == NoteKind.Hold && Math.Abs(y - _pressY) >= Math.Abs(x - _pressX))
                {
                    if (!Timeline.CanPlaceAnimation(_placeStart)) { EndInteraction(); break; }
                    _tx = Session.BeginInteractiveEdit("添加 Hold");
                    _placed = CreateNote(NoteKind.Hold, _placeX, _placeStart, MinimumEnd(_placeStart));
                    Session.Execute(new AddNotesCommand([(ActiveLine!, _placed)], "添加 Hold"));
                    Selection.Set([_placed]);
                    _drag = DragKind.PlacingHold;
                    goto case DragKind.PlacingHold;
                }
                StartMarquee(_pressX, _pressY, keep: _marqueeKeep);
                goto case DragKind.Marquee;
            case DragKind.PlacingHold:
                SetHoldEnd(_placed!, _placeStart, SnapTime(YToMs(y), snap), "添加 Hold");
                break;
            case DragKind.PendingMove when moved:
                _tx = Session.BeginInteractiveEdit("移动 note");
                _drag = DragKind.Moving;
                goto case DragKind.Moving;
            case DragKind.Moving:
                MoveSelected(x, y, snap);
                break;
            case DragKind.ResizeTail:
                _tx ??= Session.BeginInteractiveEdit("修改 Hold 长度");
                SetHoldEnd(_moving[0].Note, _moving[0].Hit, SnapTime(YToMs(y), snap), "修改 Hold 长度");
                break;
            case DragKind.Marquee:
                Marquee = (_pressX, _pressY, x, y);
                UpdateMarquee();
                Invalidate();
                break;
            case DragKind.WaveformMove or DragKind.WaveformResize:
                DragWaveform(x);
                break;
        }
    }

    public void PointerReleased(InputModifiers mods)
    {
        switch (_drag)
        {
            case DragKind.PendingPlace when PlacementKind == NoteKind.Hold:
                // 单击放 Hold: 先定起点, 再单击确定结尾
                if (!Timeline.CanPlaceAnimation(_placeStart)) break;
                PendingHold = (_placeX, _placeStart);
                OnPropertyChanged(nameof(PlacementHint));
                break;
            case DragKind.PendingPlace:
                PlaceAt(_placeX, _placeStart);
                break;
            case DragKind.PendingMove when !mods.HasFlag(InputModifiers.Shift) && Selection.Count > 1:
                Selection.Set([_anchor.Note]); // 单击多选中的一个: 只选它
                break;
            case DragKind.PlacingHold or DragKind.Moving or DragKind.ResizeTail:
                _tx?.Commit();
                break;
        }
        EndInteraction();
    }

    public void PointerExited()
    {
        _hoverX = double.NaN;
        SetWaveformHover(WaveformHandle.None);
        if (Ghost is null) return;
        Ghost = null;
        GhostLabel = null;
        Invalidate();
    }

    public void CancelInteraction()
    {
        if (_drag is DragKind.WaveformMove or DragKind.WaveformResize) RestoreWaveformDrag();
        _tx?.Rollback();
        EndInteraction();
    }

    /// <summary>Esc: 拖动中取消拖动, 否则关闭编辑区。返回是否处理了。</summary>
    public bool Escape()
    {
        if (CancelPendingHold()) return true;
        if (IsInteracting)
        {
            CancelInteraction();
            return true;
        }
        if (Layout == CenterLayout.Preview) return false;
        Layout = CenterLayout.Preview;
        return true;
    }

    /// <summary>
    /// 退出判定线编辑模式 (窗口任何地方按 Esc): 取消进行中的拖动和未完成的 Hold, 回到只有预览的布局。
    /// 已经不在编辑模式时返回 false。
    /// </summary>
    public bool ExitEditMode()
    {
        if (!IsVisible) return false;
        CancelPendingHold();
        if (IsInteracting) CancelInteraction();
        Layout = CenterLayout.Preview;
        return true;
    }

    /// <summary>
    /// 删除选中的 note (编辑区获得焦点时 Delete / X), 同时选中的关键帧一起删 (一步撤销), 和主窗口的删除一样
    /// (见 <see cref="TimelineViewModel.DeleteSelectedItems"/>)。
    /// </summary>
    [RelayCommand]
    private void DeleteSelected()
    {
        if (IsInteracting) return;
        Timeline.DeleteSelectedItems();
    }

    /// <summary>
    /// 拍 → "12" / "12 + 3/16" / "3/16" (第 0 拍内): 分母是节拍细分 <paramref name="division"/> (不约分, 和网格对应);
    /// 不在细分上或 <paramref name="division"/> ≤ 0 (不吸附) 时退回通用格式。
    /// </summary>
    public static string FormatBeat(double beat, int division)
    {
        if (!double.IsFinite(beat)) return "-";
        if (division > 0)
        {
            double k = Math.Round(beat * division);
            if (Math.Abs(k / division - beat) < 1e-6)
            {
                long whole = (long)Math.Floor(k / division);
                long num = (long)k - whole * division;
                if (num == 0) return whole.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return whole == 0 ? $"{num}/{division}" : $"{whole} + {num}/{division}";
            }
        }
        return TimeFormat.Beat(beat);
    }

    /// <summary>放置预览 (指针下吸附后的位置; 有待定 Hold 时横向锁定在起点)。</summary>
    private void UpdateGhost(double x, double y, bool snap)
    {
        _hoverX = x;
        _hoverY = y;
        _hoverSnap = snap;
        if (ActiveLine is null || (PendingHold is null && HitTest(x, y).Part != EditorHitPart.None))
        {
            Ghost = null;
            GhostLabel = null;
        }
        else
        {
            double gx = PendingHold?.X ?? SnapX(ScreenToX(x), snap: true); // 放置时横向总是按分割吸附 (同旧版)
            var time = SnapTime(YToMs(y), snap);
            if (!Timeline.CanPlaceAnimation(time, notify: false))
            {
                Ghost = null;
                GhostLabel = null;
                Invalidate();
                return;
            }
            Ghost = (gx, Rulers.ToMs(time));
            // x 是 note 位置的 X (沿线方向), 按设置里的坐标写法显示 (像素单位时 ×120; 沿线方向不随 Y 翻转变号)
            double shownX = Preferences.Coordinates.ToDisplay(CoordinateKind.Vector, 0, gx);
            GhostLabel = $"{FormatBeat(Rulers.ToBeat(time), snap ? Snapper.BeatDivision : 0)}  x {TimeFormat.Number(shownX)}";
        }
        Invalidate();
    }

    /// <summary>时间或视图变了 (滚轮、播放), 指针没动: 重新计算放置预览。</summary>
    private void RefreshGhost()
    {
        if (_drag == DragKind.None && !double.IsNaN(_hoverX) && Ghost is not null) UpdateGhost(_hoverX, _hoverY, _hoverSnap);
    }

    private void EndInteraction()
    {
        bool waveform = _drag is DragKind.WaveformMove or DragKind.WaveformResize;
        _tx = null;
        _drag = DragKind.None;
        _waveformPress = WaveformHandle.None;
        if (waveform) OnPropertyChanged(nameof(ActiveWaveformHandle));
        _moving = [];
        _placed = null;
        Marquee = null;
        Invalidate();
    }

    // ================= 编辑 =================

    private void PlaceAt(double x, TimeRef time)
    {
        if (ActiveLine is not { } line) return;
        if (!Timeline.CanPlaceAnimation(time)) return;
        var note = CreateNote(PlacementKind, x, time, PlacementKind == NoteKind.Hold ? MinimumEnd(time) : null);
        Session.Execute(new AddNotesCommand([(line, note)], "添加 " + ValueFormat.KindName(PlacementKind)));
        Selection.Set([note]);
    }

    private static Note CreateNote(NoteKind kind, double x, TimeRef time, TimeRef? end)
    {
        var note = new Note(kind, time) { HoldEnd = end };
        note.Properties.Position.InitialValue = new Vec2(x, 0);
        return note;
    }

    /// <summary>Hold 的最短长度: 一个节拍细分。</summary>
    private TimeRef MinimumEnd(TimeRef start) => TimePlacement.MinimumHoldEnd(start, Rulers, Snapper.BeatDivision);

    private void SetHoldEnd(Note note, TimeRef hit, TimeRef end, string description)
    {
        end = TimePlacement.ClampHoldEnd(hit, end, Rulers, Snapper.BeatDivision);
        if (note.HoldEnd == end || !Timeline.CanPlaceAnimation(end)) return;
        Session.Execute(new SetNoteTimesCommand([(note, note.HitTime, end)], description));
    }

    private void MoveSelected(double x, double y, bool snap)
    {
        int grabbed = _moving.FindIndex(m => ReferenceEquals(m.Note, _anchor.Note));
        if (grabbed < 0) return;

        // 时间: 拖动的 note 吸附 (编辑区里总是吸到最近的刻度, 见 SnapTime), 其余等量平移 (见 GroupTimeDrag; 只吸附抓着的那个)
        double targetMs = _anchor.HitMs + (YToMs(y) - YToMs(_pressY));
        if (!Timeline.CanPlaceAnimation(TimeRef.Ms(targetMs))) return;
        var items = _moving.Select(m => m.Hit).Concat(_moving.Where(m => m.End is not null).Select(m => m.End!.Value)).ToList();
        var placed = GroupTimeDrag.Place(Snapper, Rulers, items, grabbed, targetMs, snap, GroupDragSnap.Grabbed,
            new GroupTimeDrag.SnapOptions(1, ThresholdPx: double.PositiveInfinity));
        var times = new List<(Note Note, TimeRef Hit, TimeRef? End)>(_moving.Count);
        for (int i = 0, end = _moving.Count; i < _moving.Count; i++)
            times.Add((_moving[i].Note, placed[i], _moving[i].End is null ? null : placed[end++]));
        if (times.Any(t => !Timeline.CanPlaceAnimation(t.Hit, t.End))) return;
        if (times.Any(t => t.Note.HitTime != t.Hit || t.Note.HoldEnd != t.End))
            Session.Execute(new SetNoteTimesCommand(times));

        // 横向: 拖动的 note 吸附, 其余等量平移
        double dx = SnapX(_anchor.X + ScreenToX(x) - ScreenToX(_pressX), snap) - _anchor.X;
        foreach (var m in _moving) ShiftX(m, dx);
    }

    /// <summary>把 note 的位置 (初始值和所有关键帧) 整体平移到原值 + dx。</summary>
    private void ShiftX(MoveItem m, double dx)
    {
        var prop = m.Note.Properties.Position;
        var init = new Vec2(Math.Round(m.Initial.X + dx, 6), m.Initial.Y);
        if (prop.InitialValue != init)
            Session.Execute(new SetValueCommand<Vec2>("移动 note", prop, "init", v => prop.InitialValue = v, prop.InitialValue, init));

        if (m.Original.Length == 0) return;
        var changes = new List<KeyframeChange>();
        for (int i = 0; i < m.Original.Length; i++)
        {
            var v = (Vec2)m.Original[i].BoxedValue;
            var target = new Vec2(Math.Round(v.X + dx, 6), v.Y);
            if ((Vec2)m.Current[i].BoxedValue == target) continue;
            var nk = m.Current[i].WithValue(target);
            if (m.Original[i].BoxedInValue is Vec2 vin) nk = nk.WithInValue(new Vec2(Math.Round(vin.X + dx, 6), vin.Y));
            changes.Add(new KeyframeChange(prop, m.Current[i], nk));
            m.Current[i] = nk;
        }
        if (changes.Count > 0) Session.Execute(new KeyframesCommand("移动 note", changes, "line-editor-move"));
    }

    // ================= 框选 =================

    private void StartMarquee(double x, double y, bool keep)
    {
        _marqueeKeep = keep;
        _marqueeBase = keep ? [.. Selection.Items] : new(ReferenceEqualityComparer.Instance);
        if (!keep) Selection.Clear();
        _drag = DragKind.Marquee;
        Marquee = (x, y, x, y);
    }

    private void UpdateMarquee()
    {
        if (Marquee is not var (x0, y0, x1, y1)) return;
        double left = Math.Min(x0, x1), right = Math.Max(x0, x1), top = Math.Min(y0, y1), bottom = Math.Max(y0, y1);
        var picked = new List<Note>(_marqueeBase);
        foreach (var n in Notes)
        {
            double cx = XToScreen(n.X), headY = MsToY(n.HitMs), tailY = MsToY(n.EndMs);
            if (cx >= left && cx <= right && headY >= top && tailY <= bottom) picked.Add(n.Note);
            else if (cx >= left && cx <= right && headY >= top && headY <= bottom) picked.Add(n.Note);
        }
        Selection.Set(picked, additive: _marqueeKeep);
    }
}
