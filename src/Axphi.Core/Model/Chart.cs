using Axphi.Core.Animation;
using Axphi.Core.Timing;

namespace Axphi.Core.Model;

/// <summary>谱面元信息。</summary>
public sealed class ChartInfo
{
    public string SongName { get; set; } = string.Empty;
    public Difficulty Difficulty { get; set; } = Difficulty.IN;

    /// <summary>自定义难度文本 (如 "SP?"、"XX"); 非空时覆盖 <see cref="Difficulty"/> 的显示。</summary>
    public string? CustomDifficulty { get; set; }

    /// <summary>显示的难度: 自定义文本优先, 否则内置难度名。</summary>
    public string DifficultyLabel => string.IsNullOrWhiteSpace(CustomDifficulty) ? Difficulty.ToString() : CustomDifficulty;

    /// <summary>
    /// 解析输入的难度文本: 内置难度名 (EZ / HD / IN / AT / SP / Legacy, 不区分大小写) → 内置难度, 清掉自定义;
    /// 其他文本 → 自定义 (内置难度保持 <paramref name="current"/>, 清掉自定义时回到它); 空白 → 清掉自定义。
    /// </summary>
    public static (Difficulty Difficulty, string? Custom) ParseDifficultyLabel(string? text, Difficulty current)
    {
        string t = text?.Trim() ?? string.Empty;
        if (t.Length == 0) return (current, null);
        // 不用 Enum.TryParse: 它也接受 "2" 这样的数字
        foreach (var d in Enum.GetValues<Difficulty>())
            if (string.Equals(d.ToString(), t, StringComparison.OrdinalIgnoreCase)) return (d, null);
        return (current, t);
    }

    /// <summary>定数。</summary>
    public double Level { get; set; }

    public string Composer { get; set; } = string.Empty;
    public string Charter { get; set; } = string.Empty;
    public string Illustrator { get; set; } = string.Empty;
}

/// <summary>谱面: 时间系统 + 判定线 + 轨道布局。</summary>
public sealed class Chart
{
    private readonly List<JudgeLine> _lines = [];

    public Chart(double initialBpm = 120)
    {
        Tempo = new TempoMap(initialBpm);
        Rulers = new RulerGraph(Tempo);
        Meters = new MeterMap(Rulers);
        TempoProperty = new TempoProperty(Tempo, Rulers);
    }

    public ChartInfo Info { get; } = new();

    /// <summary>非法模式 (跟着工程走)。关闭时只是隐藏非法属性, 不删数据。</summary>
    public bool IsIllegalMode { get; set; }

    public TempoMap Tempo { get; }

    public RulerGraph Rulers { get; }

    /// <summary>拍号表 (挂在 B0 上, 拍号点可以在任何尺子上): 只决定小节怎么分组, 不影响毫秒时间。</summary>
    public MeterMap Meters { get; }

    /// <summary>BPM 作为可动画属性的视图 (时间线的 BPM 图层)。</summary>
    public TempoProperty TempoProperty { get; }

    /// <summary>时间解析入口。</summary>
    public ITimeResolver Time => Rulers;

    /// <summary>关键帧缓动作用的方向 (默认向后, 即作用于到下一个关键帧的那一段)。</summary>
    public Axphi.Core.Animation.EasingDirection EasingDirection
    {
        get => Rulers.EasingDirection;
        set => Rulers.EasingDirection = value;
    }

    /// <summary>合成总长度。</summary>
    public TimeRef Duration { get; set; } = TimeRef.Ms(120_000);

    /// <summary>判定线, 按创建顺序。显示顺序见 <see cref="Layout"/>。</summary>
    public IReadOnlyList<JudgeLine> Lines => _lines;

    /// <summary>轨道头的树形布局 (线组)。根节点本身不显示。</summary>
    public LineGroup Layout { get; } = new() { Name = "<root>" };

    public JudgeLine? FindLine(string id) => _lines.Find(l => l.Id == id);

    /// <summary>
    /// 添加判定线, 并放进布局 (默认放在根的末尾)。
    /// 撤销删除时传回原来的 <paramref name="track"/> 节点, 保证撤销历史里对它的引用仍然有效。
    /// </summary>
    public void AddLine(JudgeLine line, LineGroup? group = null, int? indexInGroup = null, int? lineIndex = null, LineTrack? track = null)
    {
        if (FindLine(line.Id) is not null) throw new InvalidOperationException($"判定线 {line.Id} 已存在。");
        if (track is not null && track.LineId != line.Id) throw new ArgumentException("轨道节点与判定线不匹配。", nameof(track));
        _lines.Insert(Math.Clamp(lineIndex ?? _lines.Count, 0, _lines.Count), line);
        var g = group ?? Layout;
        g.Insert(Math.Clamp(indexInGroup ?? g.Children.Count, 0, g.Children.Count), track ?? new LineTrack(line.Id));
    }

    /// <summary>删除判定线。它的子线会解除父级 (变换不再继承)。</summary>
    public bool RemoveLine(string id)
    {
        var line = FindLine(id);
        if (line is null) return false;
        _lines.Remove(line);
        if (Layout.FindTrack(id) is { } track) track.Parent?.Remove(track);
        foreach (var l in _lines)
            if (l.ParentId == id) l.ParentId = null;
        return true;
    }

    /// <summary>设置父判定线, 拒绝形成环。</summary>
    public void SetParent(JudgeLine line, string? parentId)
    {
        if (parentId is not null)
        {
            if (FindLine(parentId) is null) throw new InvalidOperationException($"父判定线 {parentId} 不存在。");
            for (string? p = parentId; p is not null; p = FindLine(p)?.ParentId)
                if (p == line.Id) throw new InvalidOperationException("设置父级会形成循环。");
        }
        line.ParentId = parentId;
    }

    /// <summary>
    /// 修复布局与判定线列表的不一致 (读文件后调用): 删掉指向不存在判定线或重复的轨道,
    /// 把布局里缺失的判定线补到根末尾; 清掉悬空或成环的父级。
    /// </summary>
    public void Normalize()
    {
        var ids = _lines.Select(l => l.Id).ToHashSet();
        var seen = new HashSet<string>();
        foreach (var track in Layout.Descendants().OfType<LineTrack>().ToList())
            if (!ids.Contains(track.LineId) || !seen.Add(track.LineId))
                track.Parent!.Remove(track);
        foreach (var line in _lines)
            if (!seen.Contains(line.Id)) Layout.Add(new LineTrack(line.Id));

        foreach (var line in _lines)
        {
            if (line.ParentId is null) continue;
            var visited = new HashSet<string> { line.Id };
            for (string? p = line.ParentId; p is not null; p = FindLine(p)?.ParentId)
            {
                if (!ids.Contains(p) || !visited.Add(p)) { line.ParentId = null; break; }
            }
        }
    }

    /// <summary>
    /// 枚举谱面里所有 <see cref="TimeRef"/> 所引用的尺子, 用于判断尺子能否删除。
    /// </summary>
    public IEnumerable<RulerId> ReferencedRulers()
    {
        yield return Duration.Ruler;
        foreach (var k in Tempo.Keyframes) yield return k.Time.Ruler;
        foreach (var m in Meters.Points) yield return m.Time.Ruler;
        foreach (var line in _lines)
        {
            if (line.Start is { } s) yield return s.Ruler;
            if (line.End is { } e) yield return e.Ruler;
            foreach (var r in PropertyRulers(line.Properties)) yield return r;
            foreach (var note in line.Notes)
            {
                yield return note.HitTime.Ruler;
                if (note.HoldEnd is { } h) yield return h.Ruler;
                foreach (var r in PropertyRulers(note.Properties)) yield return r;
            }
        }
    }

    private static IEnumerable<RulerId> PropertyRulers(LineProperties p) =>
        p.Anchor.Keyframes.Select(k => k.Time.Ruler)
            .Concat(p.Position.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Scale.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Rotation.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Opacity.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Speed.Keyframes.Select(k => k.Time.Ruler));

    private static IEnumerable<RulerId> PropertyRulers(NoteProperties p) =>
        p.Kind.Keyframes.Select(k => k.Time.Ruler)
            .Concat(p.Anchor.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Position.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Scale.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Rotation.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Opacity.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.Speed.Keyframes.Select(k => k.Time.Ruler))
            .Concat(p.IsFake.Keyframes.Select(k => k.Time.Ruler));

    /// <summary>删除尺子: 既不能被其他尺子引用, 也不能被谱面里的任何时间引用。</summary>
    public bool TryRemoveRuler(RulerId id, out string? reason)
    {
        if (ReferencedRulers().Contains(id))
        {
            reason = $"尺子 {id} 仍被关键帧、note 或拍号点使用。";
            return false;
        }
        if (!Rulers.TryRemove(id, out var by))
        {
            reason = by.Count > 0 ? $"尺子 {id} 被 {string.Join("、", by)} 引用。" : $"尺子 {id} 不能删除。";
            return false;
        }
        reason = null;
        return true;
    }
}
