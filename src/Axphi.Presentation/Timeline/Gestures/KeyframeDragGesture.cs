using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>拖动中的一个关键帧: 拖动开始时的样子和现在的样子 (每一步换成新的关键帧对象)。</summary>
internal sealed class DragItem(IAnimatedProperty property, IKeyframe original)
{
    public IAnimatedProperty Property { get; } = property;
    public IKeyframe Original { get; } = original;
    public IKeyframe Current { get; set; } = original;
}

/// <summary>
/// 拖动关键帧 (关键帧区域里按在关键帧上): 选中的关键帧一起移动, 抓着的吸附 (见 <see cref="GroupTimeDrag"/>), 一步撤销。
/// 没拖动就松开: 单击已选中的关键帧 → 只选它 (Shift 时不变)。
/// 拖的有 BPM 关键帧时按设置 (<see cref="TempoDragMode"/>, 见 Tempo 部分); 松开时同一属性同一时刻的关键帧只留一个。
/// </summary>
internal sealed partial class KeyframeDragGesture : TimelineGesture
{
    private readonly List<DragItem> _items;
    private readonly DragItem _anchor;
    private readonly double _anchorMs;
    private bool _started;
    private Transaction? _tx;

    /// <param name="keyframes">一起拖的关键帧 (选中的)。</param>
    /// <param name="grabbed">按下的那一个 (在 <paramref name="keyframes"/> 里)。</param>
    public KeyframeDragGesture(TimelineViewModel timeline, IEnumerable<KeyframeRef> keyframes, KeyframeRef grabbed, double pressX, double pressY)
        : base(timeline, TimelineSurface.Graph, pressX, pressY)
    {
        _items = keyframes.Select(k => new DragItem(k.Property, k.Keyframe)).ToList();
        _anchor = _items.First(d => ReferenceEquals(d.Original, grabbed.Keyframe) && ReferenceEquals(d.Property, grabbed.Property));
        _anchorMs = timeline.Rulers.ToMs(grabbed.Keyframe.Time);
    }

    public override bool FollowsPointer => _started;

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!PastThresholdX(x)) return;
            _started = true;
            _tx = T.Session.BeginInteractiveEdit("移动关键帧");
            BeginTempoDrag();
            SnapTargets = T.CollectSnapTargets(
                excludeKeyframes: _items.Select(d => d.Original).ToHashSet<IKeyframe>(ReferenceEqualityComparer.Instance));
        }
        DragTo(x, T.Snapper.ShouldSnap(mods));
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started)
        {
            // 拖的是 BPM 关键帧 (冻结网格): 按新的 BPM 重新排布, 抓着的关键帧留在指针下
            EndTempoDrag();
            ResolveCollisions();
            _tx?.Commit();
            return;
        }
        if (mods.HasFlag(InputModifiers.Shift)) return;
        // 单击已选中的关键帧 (没有拖动): 只选它
        var selection = T.Selection;
        if (T.HitTestKeyframe(x, y) is { } h && selection.Keyframes.Count > 1)
        {
            selection.KeyframeSet.Clear();
            selection.KeyframeSet.Add(h);
            selection.PropertySet.Clear();
            if ((T.RowAtY(y) as PropertyRow)?.Owner is { } owner) selection.SelectOwnerLayers([owner], []);
            selection.DropNotesForNewKeyframes();
            selection.NotifyChanged();
        }
    }

    public override void Cancel()
    {
        _tx?.Rollback(); // 选中的关键帧跟着换回原来的 (见 SelectionService)
        CancelTempoDrag();
    }

    protected override void OnFinished() => ResetTempoDrag();

    /// <summary>
    /// 拖到 <paramref name="x"/>。拖的有 BPM 关键帧时按设置 (<see cref="TempoDragMode"/>):
    /// 冻结网格时 <see cref="TimelineViewModel.Rulers"/> 是拖动开始时的网格, 指针位置、吸附、整体平移都按画出来的网格算, 落点存成拍
    /// (例如放在第 4 小节线上就是第 4 小节的那一拍); 实时 A 按当前画出来的网格; 实时 B 解出"放上去以后画在指针下"的位置 (<see cref="SolveAnchorUnderPointer"/>)。
    /// </summary>
    private void DragTo(double x, bool snap)
    {
        _pointerCorrection = 0;
        var items = _items.Select(d => d.Original.Time).ToList();
        int grabbed = _items.IndexOf(_anchor);
        RulerGraph rulers;
        TimeRef[] placed;
        if (_tempoDrag && _tempoDragMode == TempoDragMode.KeyframeFollowsPointer)
        {
            // 实时 B 按拖动开始时的映射试放, 其他一起拖的关键帧也按它平移 (和试放一致)
            rulers = _dragStartRulers!;
            placed = GroupTimeDrag.ShiftAll(items, grabbed, SolveAnchorUnderPointer(x - _grabPx, snap), rulers);
        }
        else
        {
            // 按当前的网格: 抓着的 (普通关键帧设置为谁近吸谁时离吸附点最近的) 吸附, 其余等量平移 (见 GroupTimeDrag)。
            // 实时 A 的网格会移动, 按关键帧和指针的像素距离; 其他情况按按下以来指针移动的时间
            rulers = T.Rulers;
            bool live = _tempoDrag && _tempoDragMode != TempoDragMode.FrozenGrid;
            double ms = live ? T.XToMs(x - _grabPx) : _anchorMs + T.XToMs(x) - PressTimeMs;
            placed = T.PlaceGroup(items, grabbed, ms, snap, SnapTargets, _tempoDrag ? GroupDragSnap.Grabbed : null);
        }
        var targets = _items.Select((d, i) => (Item: d, Time: CoerceDragTime(d.Property, placed[i], rulers))).ToList();
        KeepTempoKeyframesReachable(targets, rulers);
        if (targets.Any(k => k.Item.Property is not TempoProperty && !T.CanPlaceAnimation(k.Time))) return;
        MoveItems(targets);
        AfterTempoDragMove(x);
    }

    /// <summary>把拖动的关键帧移到新时刻 (同一个拖动事务里合并成一步)。</summary>
    private void MoveItems(List<(DragItem Item, TimeRef Time)> targets)
    {
        var changes = new List<KeyframeChange>();
        foreach (var (d, t) in targets)
        {
            if (t == d.Current.Time) continue;
            var nk = d.Current.WithTime(t);
            changes.Add(new KeyframeChange(d.Property, d.Current, nk));
            d.Current = nk;
        }
        if (changes.Count > 0) T.Session.Execute(new KeyframesCommand("移动关键帧", changes, "kf-drag"));
    }

    /// <summary>
    /// 拖动结束时, 同一属性在同一时刻只能有一个关键帧: 拖过去的关键帧覆盖原来在那里的 (同 AE);
    /// 拖动的关键帧彼此落到同一时刻时 (例如跨过 BPM 为 0 的冻结段) 保留拖动锚点那个, 否则保留后面的。
    /// 在拖动的事务里执行, 撤销时一起恢复。
    /// </summary>
    private void ResolveCollisions()
    {
        var removed = new List<KeyframeChange>();
        foreach (var group in _items.GroupBy(d => d.Property, ReferenceEqualityComparer.Instance))
        {
            var prop = (IAnimatedProperty)group.Key!;
            var dragged = group.ToList();
            var (kfs, times) = prop.ResolveSorted(T.Rulers);
            for (int i = 0; i < kfs.Count;)
            {
                int j = i;
                while (j + 1 < kfs.Count && Math.Abs(times[j + 1] - times[i]) <= KeyframeJumps.SameTimeEps) j++;
                if (j > i)
                {
                    var same = Enumerable.Range(i, j - i + 1).Select(k => kfs[k]).ToList();
                    var keep = dragged.FirstOrDefault(d => ReferenceEquals(d, _anchor) && same.Contains(d.Current, ReferenceEqualityComparer.Instance))?.Current
                               ?? same.LastOrDefault(k => dragged.Any(d => ReferenceEquals(d.Current, k)))
                               ?? same[^1];
                    foreach (var k in same)
                        if (!ReferenceEquals(k, keep)) removed.Add(new KeyframeChange(prop, k, null));
                }
                i = j + 1;
            }
        }
        if (removed.Count == 0) return;
        T.Session.Execute(new KeyframesCommand("覆盖同一时刻的关键帧", removed));
    }
}
