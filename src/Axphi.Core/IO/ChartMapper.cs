using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.IO;

/// <summary>运行时模型 ↔ 文件 DTO。</summary>
internal static class ChartMapper
{
    public static ChartDto ToDto(Chart chart) => new()
    {
        FormatVersion = AxpFile.CurrentFormatVersion,
        Info = new ChartInfoDto
        {
            SongName = chart.Info.SongName,
            Difficulty = chart.Info.Difficulty,
            CustomDifficulty = chart.Info.CustomDifficulty,
            Level = chart.Info.Level,
            Composer = chart.Info.Composer,
            Charter = chart.Info.Charter,
            Illustrator = chart.Info.Illustrator,
        },
        IllegalMode = chart.IsIllegalMode,
        EasingDirection = chart.EasingDirection,
        Duration = chart.Duration,
        Tempo = ToDto(chart.Tempo),
        Meters = ToDto(chart.Meters),
        Rulers = ToDto(chart.Rulers),
        NextRulerId = chart.Rulers.NextIdNumber > NextIdNumberOf(chart.Rulers.Rulers) ? chart.Rulers.NextIdNumber : null,
        Lines = chart.Lines.Select(ToDto).ToList(),
        Layout = chart.Layout.Children.Select(ToDto).ToList(),
    };

    internal static TempoDto ToDto(TempoMap tempo) => new()
    {
        InitialBpm = tempo.InitialBpm,
        Keyframes = tempo.Keyframes.Select(ToDto).ToList(),
    };

    /// <summary>BPM 关键帧: 曲线设置只在不是默认值时写出 (定格、16 等分、积分相等的关键帧和旧版本写法一样)。</summary>
    internal static TempoKeyframeDto ToDto(TempoKeyframe k) => new()
    {
        T = k.Time,
        Bpm = k.Bpm,
        Basis = k.Basis == TempoBasis.Beat ? null : k.Basis,
        E = k.Easing is HoldEasing ? null : k.Easing,
        Steps = k.Steps == TempoCurve.DefaultSteps ? null : k.Steps,
        Blend = k.Blend,
    };

    internal static TempoKeyframe FromDto(TempoKeyframeDto k) => new(k.T, k.Bpm)
    {
        Easing = k.E ?? Easing.Hold,
        Basis = k.Basis ?? TempoBasis.Beat,
        Steps = k.Steps ?? TempoCurve.DefaultSteps,
        Blend = k.Blend,
    };

    /// <summary>只有默认的 4/4 时不写出。</summary>
    internal static List<MeterDto>? ToDto(MeterMap meters) =>
        meters.Points.Count == 1 && meters.Points[0].Signature == TimeSignature.Common
            ? null
            : meters.Points.Select(p => new MeterDto { T = p.Time, Num = p.Signature.Numerator, Den = p.Signature.Denominator }).ToList();

    /// <summary>
    /// 读拍号点 (尺子要先读好)。版本 5 之前的文件存的是 B0 的拍, 按当时的规则整理 (见 <see cref="SnapToBarLinesLegacy"/>),
    /// 读出来的小节和旧版本里一样。
    /// </summary>
    internal static void LoadMeters(MeterMap meters, List<MeterDto>? dtos, int formatVersion, RulerGraph? rulers = null)
    {
        if (dtos is null) return;
        var points = new List<MeterPoint>();
        foreach (var m in dtos)
        {
            var time = m.T ?? (m.Beat is { } b ? TimeRef.Beat(b) : (TimeRef?)null);
            if (time is not { } t || !double.IsFinite(t.Local) || !TimeSignature.IsValid(m.Num, m.Den))
                throw new InvalidDataException($"非法的拍号点 {m.Num}/{m.Den} ({(time is { } tt ? tt.ToString() : "没有位置")})。");
            if (rulers is not null && !rulers.Contains(t.Ruler))
                throw new InvalidDataException($"拍号点 {m.Num}/{m.Den} 引用了不存在的尺子 {t.Ruler}。");
            points.Add(new MeterPoint(t, new TimeSignature(m.Num, m.Den)));
        }
        meters.SetPoints(formatVersion < 5 ? SnapToBarLinesLegacy(points) : points);
    }

    /// <summary>
    /// 版本 5 之前的拍号点整理规则: 位置取到最小单位 (1/32 拍); 按拍排序 (同一位置保留后给的); 负位置的丢掉; 第 0 拍没有拍号点时补一个 4/4;
    /// 不在前一个拍号小节线上的点就近吸到小节线 —— 吸到前一个点本身上时代替它。旧程序存出来的文件本来就整理过, 这里只是让手改过的文件也和旧版本读得一样。
    /// </summary>
    internal static List<MeterPoint> SnapToBarLinesLegacy(IEnumerable<MeterPoint> points)
    {
        var sorted = points
            .Where(p => p.Time.Ruler == RulerId.Beat)
            .Select(p => (Beat: MeterMap.RoundToUnit(p.Time.Local), p.Signature))
            .Where(p => p.Beat >= 0)
            .Select((p, i) => (Point: p, Order: i))
            .OrderBy(x => x.Point.Beat).ThenBy(x => x.Order)
            .Select(x => x.Point)
            .ToList();

        var result = new List<(double Beat, TimeSignature Signature)>();
        foreach (var p in sorted)
        {
            if (result.Count == 0)
            {
                result.Add(p.Beat == 0 ? p : (0, TimeSignature.Common));
                if (p.Beat == 0) continue;
            }
            var prev = result[^1];
            double bars = Math.Round((p.Beat - prev.Beat) / prev.Signature.BarBeats);
            if (bars <= 0)
            {
                result[^1] = prev with { Signature = p.Signature };
                continue;
            }
            result.Add((prev.Beat + bars * prev.Signature.BarBeats, p.Signature));
        }
        if (result.Count == 0) result.Add((0, TimeSignature.Common));
        return result.Select(p => new MeterPoint(p.Beat, p.Signature)).ToList();
    }

    /// <summary>只看现有尺子时新尺子的下一个编号: 最大编号 + 1。</summary>
    private static int NextIdNumberOf(IEnumerable<Ruler> rulers) => rulers.Select(r => RulerGraph.IdNumber(r.Id) ?? 0).DefaultIfEmpty(0).Max() + 1;

    internal static List<RulerDto> ToDto(RulerGraph rulers) => rulers.Rulers.Select(r => new RulerDto
    {
        Id = r.Id.Value, Name = r.Name, Domain = r.Domain, Kind = r.IsFree ? RulerKind.Free : null, Start = r.Start, End = r.End,
        Divisions = r.DivisionsPerBeat, Beats = r.Beats, Visible = r.Visible, Snap = r.SnapEnabled,
    }).ToList();

    public static Chart FromDto(ChartDto dto)
    {
        var chart = new Chart(dto.Tempo.InitialBpm);
        var i = dto.Info;
        chart.Info.SongName = i.SongName;
        chart.Info.Difficulty = i.Difficulty;
        chart.Info.CustomDifficulty = i.CustomDifficulty;
        chart.Info.Level = i.Level;
        chart.Info.Composer = i.Composer;
        chart.Info.Charter = i.Charter;
        chart.Info.Illustrator = i.Illustrator;
        chart.IsIllegalMode = dto.IllegalMode;
        chart.EasingDirection = dto.EasingDirection;
        chart.Duration = dto.Duration;

        chart.Tempo.SetKeyframes(dto.Tempo.Keyframes.Select(FromDto), preserveOrder: dto.FormatVersion >= 10);
        LoadRulers(chart.Rulers, dto.Rulers);
        if (dto.NextRulerId is { } next) chart.Rulers.NextIdNumber = next;
        // 拍号点可以在派生尺子上: 尺子读好之后再读
        LoadMeters(chart.Meters, dto.Meters, dto.FormatVersion, chart.Rulers);

        foreach (var l in dto.Lines) chart.AddLine(FromDto(l));

        // 用文件里的布局替换 AddLine 产生的默认布局
        foreach (var node in chart.Layout.Children.ToList()) chart.Layout.Remove(node);
        foreach (var node in dto.Layout) chart.Layout.Add(FromDto(node));
        chart.Normalize();
        // 旧版本 (导入官谱时) 用同一时刻的两个关键帧表示跳变, 合并成双向关键帧
        KeyframeJumps.NormalizeChart(chart);
        // 版本 8 之前默认定义域的公式缓动有特殊求值规则: 换成现在规则下的等价曲线
        if (dto.FormatVersion < 8) UpgradeLegacyEasings(chart);
        return chart;
    }

    /// <summary>
    /// 把谱面里 (判定线、note 的属性和 BPM 关键帧) 按旧规则求值的公式缓动换成等价曲线 (见 <see cref="MathEasing.UpgradeLegacy"/>)。
    /// 返回换了几个关键帧。
    /// </summary>
    public static int UpgradeLegacyEasings(Chart chart)
    {
        int n = 0;
        void Do(IAnimatedProperty p)
        {
            foreach (var k in p.KeyframeList.ToList())
                if (k.Easing is MathEasing m && MathEasing.UpgradeLegacy(m) is { } up)
                {
                    p.ReplaceKeyframe(k, k.WithEasing(up));
                    n++;
                }
        }
        foreach (var line in chart.Lines)
        {
            foreach (var d in PropertyCatalog.Line) Do(d.Get(line));
            foreach (var note in line.Notes)
                foreach (var d in PropertyCatalog.Note) Do(d.Get(note));
        }
        var tempo = chart.Tempo;
        for (int i = 0; i < tempo.Keyframes.Count; i++)
            if (tempo.Keyframes[i].Easing is MathEasing m && MathEasing.UpgradeLegacy(m) is { } up)
            {
                tempo.ReplaceKeyframe(i, tempo.Keyframes[i] with { Easing = up });
                n++;
            }
        return n;
    }

    /// <summary>按依赖顺序添加尺子 (文件里的顺序不保证依赖在前)。</summary>
    internal static void LoadRulers(RulerGraph graph, List<RulerDto> rulers)
    {
        var pending = new List<Ruler>();
        foreach (var r in rulers)
        {
            var ruler = new Ruler
            {
                Id = new RulerId(r.Id), Name = r.Name, Domain = r.Domain, Kind = r.Kind ?? RulerKind.Divided, Start = r.Start, End = r.End,
                DivisionsPerBeat = r.Divisions, Beats = r.Beats, Visible = r.Visible, SnapEnabled = r.Snap,
            };
            if (ruler.IsRoot) graph.Replace(ruler);
            else pending.Add(ruler);
        }

        while (pending.Count > 0)
        {
            int added = 0;
            foreach (var r in pending.ToList())
            {
                if (!graph.Contains(r.Start.Ruler) || !graph.Contains(r.End.Ruler)) continue;
                graph.Add(r);
                pending.Remove(r);
                added++;
            }
            if (added == 0)
                throw new InvalidDataException($"尺子 {string.Join("、", pending.Select(r => r.Id))} 引用了不存在的尺子或存在循环依赖。");
        }
    }

    internal static LineDto ToDto(JudgeLine line) => new()
    {
        Id = line.Id,
        Name = line.Name,
        Parent = line.ParentId,
        Start = line.Start,
        End = line.End,
        SpeedMode = line.SpeedMode,
        HoldTail = line.HoldTail,
        Props = new LinePropsDto
        {
            Anchor = ToDto(line.Properties.Anchor),
            Position = ToDto(line.Properties.Position),
            Scale = ToDto(line.Properties.Scale),
            Rotation = ToDto(line.Properties.Rotation),
            Opacity = ToDto(line.Properties.Opacity),
            Speed = ToDto(line.Properties.Speed),
        },
        Notes = line.Notes.Select(ToDto).ToList(),
    };

    internal static JudgeLine FromDto(LineDto dto)
    {
        var line = new JudgeLine
        {
            Id = dto.Id, Name = dto.Name, ParentId = dto.Parent, Start = dto.Start, End = dto.End, SpeedMode = dto.SpeedMode,
            HoldTail = dto.HoldTail,
        };
        var p = line.Properties;
        Load(p.Anchor, dto.Props.Anchor);
        Load(p.Position, dto.Props.Position);
        Load(p.Scale, dto.Props.Scale);
        Load(p.Rotation, dto.Props.Rotation);
        Load(p.Opacity, dto.Props.Opacity);
        Load(p.Speed, dto.Props.Speed);
        foreach (var n in dto.Notes) line.AddNote(FromDto(n));
        return line;
    }

    internal static NoteDto ToDto(Note note) => new()
    {
        Id = note.Id,
        Name = string.IsNullOrEmpty(note.Name) ? null : note.Name,
        Hit = note.HitTime,
        HoldEnd = note.HoldEnd,
        AnchorMode = note.AnchorMode,
        Props = new NotePropsDto
        {
            Kind = ToDto(note.Properties.Kind),
            Anchor = ToDto(note.Properties.Anchor),
            Position = ToDto(note.Properties.Position),
            Scale = ToDto(note.Properties.Scale),
            Rotation = ToDto(note.Properties.Rotation),
            Opacity = ToDto(note.Properties.Opacity),
            Speed = ToDto(note.Properties.Speed),
            IsFake = ToDto(note.Properties.IsFake),
        },
    };

    internal static Note FromDto(NoteDto dto)
    {
        var note = new Note
        {
            Id = dto.Id, Name = dto.Name ?? string.Empty, HitTime = dto.Hit, HoldEnd = dto.HoldEnd, AnchorMode = dto.AnchorMode,
        };
        var p = note.Properties;
        Load(p.Kind, dto.Props.Kind);
        Load(p.Anchor, dto.Props.Anchor);
        Load(p.Position, dto.Props.Position);
        Load(p.Scale, dto.Props.Scale);
        Load(p.Rotation, dto.Props.Rotation);
        Load(p.Opacity, dto.Props.Opacity);
        Load(p.Speed, dto.Props.Speed);
        Load(p.IsFake, dto.Props.IsFake);
        return note;
    }

    internal static LayoutNodeDto ToDto(TrackNode node) => node switch
    {
        LineTrack t => new LayoutNodeDto { Line = t.LineId },
        LineGroup g => new LayoutNodeDto
        {
            Group = g.Id, Name = g.Name, Expanded = g.IsExpanded, Children = g.Children.Select(ToDto).ToList(),
        },
        _ => throw new NotSupportedException(),
    };

    private static TrackNode FromDto(LayoutNodeDto dto)
    {
        if (dto.Line is { } lineId) return new LineTrack(lineId);
        var g = new LineGroup { Id = dto.Group ?? Guid.NewGuid().ToString("N"), Name = dto.Name ?? string.Empty, IsExpanded = dto.Expanded ?? true };
        foreach (var c in dto.Children ?? []) g.Add(FromDto(c));
        return g;
    }

    /// <summary>未修改过的属性 (无关键帧、无表达式、值为默认) 不写出, 让文件更小。</summary>
    private static PropertyDto<T>? ToDto<T>(AnimatedProperty<T> p) where T : struct
    {
        bool untouched = !p.IsAnimated && string.IsNullOrEmpty(p.ExpressionText) && !p.ExpressionEnabled;
        if (untouched && EqualityComparer<T>.Default.Equals(p.InitialValue, p.DefaultValue)) return null;
        return new PropertyDto<T>
        {
            Init = p.InitialValue,
            Kf = p.IsAnimated
                ? p.Keyframes.Select(k => new KeyframeDto<T>
                {
                    T = k.Time, V = k.Value, In = k.InValue, E = k.Easing is LinearEasing ? null : k.Easing,
                    Expr = k.ValueExpression, InExpr = k.IsSplit ? k.InValueExpression : null,
                }).ToList()
                : null,
            Expr = string.IsNullOrEmpty(p.ExpressionText) ? null : p.ExpressionText,
            ExprOn = p.ExpressionEnabled,
        };
    }

    private static void Load<T>(AnimatedProperty<T> p, PropertyDto<T>? dto) where T : struct
    {
        if (dto is null) return;
        p.InitialValue = dto.Init;
        p.ExpressionText = dto.Expr ?? string.Empty;
        p.ExpressionEnabled = dto.ExprOn;
        if (dto.Kf is { } kfs)
            p.SetAll(kfs.Select(k => FromDto(k)));
    }

    /// <summary>关键帧 DTO → 关键帧。离散类型没有双向和表达式; 进入值的表达式只在双向关键帧上保留。</summary>
    internal static Keyframe<T> FromDto<T>(KeyframeDto<T> k) where T : struct
    {
        var kf = new Keyframe<T>(k.T, k.V, k.E ?? Easing.Linear);
        if (Interpolation.IsDiscrete<T>()) return kf;
        return kf with
        {
            InValue = k.In,
            ValueExpression = KeyframeExpressions.Normalize(k.Expr),
            InValueExpression = k.In is null ? null : KeyframeExpressions.Normalize(k.InExpr),
        };
    }
}
