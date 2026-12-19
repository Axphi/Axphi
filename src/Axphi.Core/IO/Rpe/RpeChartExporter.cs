using System.Globalization;
using System.IO.Compression;
using System.Text;
using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.IO.Rpe;

public sealed record RpeExportResult(string Json, RpeChart Chart, IReadOnlyList<string> Warnings);

/// <summary>
/// 导出 Re:PhiEdit (RPE 1.6, RPEVersion 160) 谱面或谱面包 (.pez)。
/// <para>关键帧 → 事件: 每段 (相邻两个关键帧) 一个事件; 定格段不写事件 (RPE 在事件之间本来就保持)。
/// 预设缓动 → easingType (RPE 没有 QuintInOut、ExpoInOut, 这两种烘焙); 贝塞尔 → bezier 事件;
/// 导入时生成的截取曲线表达式 → easingType + easingLeft/Right; 其他数学表达式缓动、属性表达式、非零锚点 → 自适应采样成线性事件。
/// 速度事件只写线性 (RPE 1.6 的速度事件没有缓动), 非线性段烘焙。</para>
/// <para>判定线的存在区间 (开始/结束) 用不透明度 -255 表示 (Phira: 负不透明度隐藏判定线和它的 note)。
/// 子线写 rotateWithFather = true (Axphi 的子线完整继承父线变换)。</para>
/// <para>note 自身的动画 (位置、速度、角度、锚点、种类) RPE 无法表示, 按打击时刻的值导出并给出提示。</para>
/// <para><b>翻转</b> (合法模式下判定线缩放 ±1): 不写 scaleX/scaleY 事件 (RPE / Phira 的线缩放不作用于 note), 而是烘焙进去:
/// note 按打击时刻的翻转状态 (父链上翻转的乘积) 镜像 positionX (X 翻转) / 换到线的另一侧 (Y 翻转);
/// 父线翻转时子线相对父线的位置跟着镜像, 子线的角度在父链翻转奇数次时取反 (镜像把逆时针变成顺时针)。
/// 翻转会变化且变化时画面上有 note 时给出提示 (RPE 里 note 的位置和所在侧是固定的)。
/// 非法模式下缩放照旧写成 scaleX/scaleY 事件。</para>
/// </summary>
public static class RpeChartExporter
{
    public const int RpeVersion = 160;

    private const double XTolerance = 0.2;      // RPE 像素
    private const double YTolerance = 0.2;
    private const double RotationTolerance = 0.05;
    private const double AlphaTolerance = 0.5;
    private const double SpeedTolerance = 0.005;
    private const double ScaleTolerance = 0.001;

    public static RpeExportResult Export(Project project)
    {
        var warnings = new RpeWarnings();
        var rpe = ToRpe(project, warnings);
        return new RpeExportResult(RpeJson.Write(rpe), rpe, warnings.Messages);
    }

    /// <summary>按扩展名导出: .json 只写谱面; 其他 (.pez / .zip) 写谱面包。返回提示。</summary>
    public static IReadOnlyList<string> ExportFile(Project project, string path)
    {
        string full = Path.GetFullPath(path);
        string temp = full + ".exporting";
        IReadOnlyList<string> warnings;
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            if (string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            {
                var w = new RpeWarnings();
                var rpe = ToRpe(project, w);
                RpeJson.Write(rpe, fs, Indent(rpe));
                warnings = w.Messages;
            }
            else warnings = ExportPackage(project, fs);
        }
        File.Move(temp, full, overwrite: true);
        return warnings;
    }

    /// <summary>
    /// RPE 的等级文本: "难度 Lv.定数", 难度用自定义文本 (有的话), 如 "IN Lv.14.5"、"SP? Lv.15"。
    /// 自定义文本里已经带 "Lv" (比如从 RPE 导入的 "SP Lv.?") 时就是完整的等级文本, 原样写出。
    /// </summary>
    internal static string LevelText(ChartInfo info)
    {
        if (info.CustomDifficulty is { } custom && custom.Contains("Lv", StringComparison.OrdinalIgnoreCase)) return custom.Trim();
        return $"{info.DifficultyLabel} Lv.{info.Level.ToString("0.##", CultureInfo.InvariantCulture)}";
    }

    /// <summary>谱面包: info.txt + 谱面 JSON + 音乐 + 曲绘 (有的话)。</summary>
    public static IReadOnlyList<string> ExportPackage(Project project, Stream stream)
    {
        var warnings = new RpeWarnings();
        var rpe = ToRpe(project, warnings);
        var meta = rpe.Meta;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        string chartName = meta.Id + ".json";
        var info = new StringBuilder();
        info.Append("#\n");
        info.Append($"Name: {meta.Name}\n");
        info.Append($"Path: {meta.Id}\n");
        info.Append($"Song: {meta.Song}\n");
        info.Append($"Picture: {meta.Background}\n");
        info.Append($"Chart: {chartName}\n");
        info.Append($"Level: {meta.Level}\n");
        info.Append($"Composer: {meta.Composer}\n");
        info.Append($"Charter: {meta.Charter}\n");
        if (meta.Illustration.Length > 0) info.Append($"Illustrator: {meta.Illustration}\n");
        WriteEntry(zip, "info.txt", Encoding.UTF8.GetBytes(info.ToString()), CompressionLevel.Optimal);
        using (var s = zip.CreateEntry(chartName, CompressionLevel.Optimal).Open())
            RpeJson.Write(rpe, s, Indent(rpe));
        if (project.Audio is { } audio) WriteEntry(zip, meta.Song, audio.Data, CompressionLevel.NoCompression);
        if (project.Illustration is { } ill) WriteEntry(zip, meta.Background, ill.Data, CompressionLevel.NoCompression);
        return warnings.Messages;
    }

    /// <summary>事件不多时按 RPE 自己的习惯缩进; 很大的谱面不缩进 (体积约 1/4)。</summary>
    private static bool Indent(RpeChart rpe) =>
        rpe.Lines.Sum(l => l.Notes.Count + l.EventLayers.Sum(e => (e.MoveX?.Count ?? 0) + (e.MoveY?.Count ?? 0) + (e.Rotate?.Count ?? 0) + (e.Alpha?.Count ?? 0) + (e.Speed?.Count ?? 0))) < 50_000;

    private static void WriteEntry(ZipArchive zip, string name, byte[] data, CompressionLevel level)
    {
        using var s = zip.CreateEntry(name, level).Open();
        s.Write(data);
    }

    // ================= 谱面 =================

    public static RpeChart ToRpe(Project project, RpeWarnings warnings)
    {
        var chart = project.Chart;
        var time = chart.Time;
        var rpe = new RpeChart();

        // BPM: 按实际生效的常值段写 (BPM 曲线是一份份的阶梯, RPE 只看到常值)
        var segments = chart.Tempo.Segments;
        rpe.BpmList.Add((new RpeTime(0, 0, 1), segments[0].Bpm > 0 ? segments[0].Bpm : 120));
        if (!(segments[0].Bpm > 0)) warnings.Add("RPE 不支持 BPM 为 0, 已跳过。");
        foreach (var k in segments.Skip(1))
        {
            if (!(k.Bpm > 0)) { warnings.Add("RPE 不支持 BPM 为 0, 已跳过。"); continue; }
            var t = RpeTime.FromBeats(Math.Max(0, k.Beat));
            if (t.Beats <= 0) rpe.BpmList[0] = (t, k.Bpm);
            else rpe.BpmList.Add((t, k.Bpm));
        }

        // 元信息
        var info = chart.Info;
        string id = StableId(project);
        rpe.Meta = new RpeMeta
        {
            RpeVersion = RpeVersion,
            Offset = -project.Metadata.AudioOffsetMs,
            Name = info.SongName,
            Id = id,
            Song = project.Audio is { } a ? SafeFileName(a.FileName, id + ".ogg") : id + ".ogg",
            Background = project.Illustration is { } ill ? SafeFileName(ill.FileName, id + ".png") : id + ".png",
            Charter = info.Charter,
            Composer = info.Composer,
            Illustration = info.Illustrator,
            Level = LevelText(info),
            Duration = time.ToMs(chart.Duration) / 1000,
        };

        // 线组: 每条线所在线组的路径
        var groupOf = new Dictionary<string, int>();
        rpe.Groups = ["Default"];
        void Walk(LineGroup g, string path)
        {
            foreach (var node in g.Children)
            {
                if (node is LineGroup sub) Walk(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name);
                else if (node is LineTrack track)
                {
                    int gi = 0;
                    if (path.Length > 0)
                    {
                        gi = rpe.Groups.IndexOf(path);
                        if (gi < 0) { rpe.Groups.Add(path); gi = rpe.Groups.Count - 1; }
                    }
                    groupOf[track.LineId] = gi;
                }
            }
        }
        Walk(chart.Layout, "");

        var index = new Dictionary<string, int>();
        for (int i = 0; i < chart.Lines.Count; i++) index[chart.Lines[i].Id] = i;
        var ctx = new Context(chart, warnings);
        foreach (var line in chart.Lines)
        {
            var l = ctx.ConvertLine(line);
            l.Group = groupOf.GetValueOrDefault(line.Id);
            if (line.ParentId is { } pid && index.TryGetValue(pid, out int fi))
            {
                l.Father = fi;
                l.RotateWithFather = true;
            }
            rpe.Lines.Add(l);
        }
        if (chart.Lines.Any(l => l.ParentId is not null))
            warnings.Add("子线导出为 rotateWithFather = true (Axphi 的子线继承父线旋转); 不支持该字段的旧版 RPE 中子线角度会不同。");
        return rpe;
    }

    private static string StableId(Project project)
    {
        // 16 位数字 (RPE 的谱面 id 形式), 由曲名决定, 重复导出不变
        ulong h = 1469598103934665603;
        foreach (char c in project.Chart.Info.SongName) h = (h ^ c) * 1099511628211;
        return (h % 10_000_000_000_000_000UL).ToString("D16", CultureInfo.InvariantCulture);
    }

    private static string SafeFileName(string name, string fallback)
    {
        name = Path.GetFileName(name);
        return string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? fallback : name;
    }

    private sealed class Context(Chart chart, RpeWarnings warnings)
    {
        private readonly ITimeResolver _time = chart.Time;
        private readonly bool _legal = !chart.IsIllegalMode;
        private Scene.SceneEvaluator? _ev;
        private double MsToBeat(double ms) => chart.Tempo.MsToBeat(ms);
        private double EndMs => Math.Max(_time.ToMs(chart.Duration), 1000);

        public RpeLine ConvertLine(JudgeLine line)
        {
            var p = line.Properties;
            var l = new RpeLine { Name = line.Name.Length > 0 ? line.Name : "Untitled" };
            var layer = new RpeEventLayer();
            l.EventLayers.Add(layer);

            // 翻转 (合法模式): 父链 (不含自己) 的翻转作用在本线的位置和角度上, 本线和父链的翻转一起作用在 note 上
            var parents = _legal ? Ancestors(line) : [];
            bool flipping = _legal && parents.Append(line).Any(a => !SignScale.IsConstant(a.Properties.Scale)
                || SignScale.Snap(a.Properties.Scale.InitialValue) != Vec2.One);
            bool parentConst = parents.All(a => SignScale.IsConstant(a.Properties.Scale));
            var flipBreaks = flipping ? parents.Append(line).SelectMany(a => Times(a.Properties.Scale)).ToList() : [];
            Vec2 ParentFlip(double ms) => FlipOf(parents, ms);
            Vec2 OwnScale(double ms) => _legal ? SignScale.Snap(p.Scale.Evaluate(ms, _time)) : Vec2.One;

            // 位置: 锚点非零时 RPE 判定线中心 = 位置 + 锚点 - R(角度)·锚点, 采样
            bool anchored = p.Anchor.IsAnimated || p.Anchor.HasActiveExpression || p.Anchor.InitialValue != Vec2.Zero;
            Curve x, y;
            if (anchored)
            {
                warnings.Add("判定线锚点不为 0: 位置按采样导出。");
                var breaks = Times(p.Position).Concat(Times(p.Anchor)).Concat(Times(p.Rotation)).Concat(flipBreaks).ToList();
                Vec2 Center(double ms)
                {
                    var pos = p.Position.Evaluate(ms, _time);
                    var anchor = p.Anchor.Evaluate(ms, _time);
                    var s = OwnScale(ms);
                    var rotated = Affine2.Rotation(p.Rotation.Evaluate(ms, _time)).TransformVector(new Vec2(anchor.X * s.X, anchor.Y * s.Y));
                    var c = pos + anchor - rotated;
                    if (!flipping) return c;
                    var pf = ParentFlip(ms);
                    return new Vec2(c.X * pf.X, c.Y * pf.Y);
                }
                x = Curve.Sample(ms => Center(ms).X / RpeUnits.XScale, 0, EndMs, breaks, XTolerance, MsToBeat, BeatGrid());
                y = Curve.Sample(ms => Center(ms).Y / RpeUnits.YScale, 0, EndMs, breaks, YTolerance, MsToBeat, BeatGrid());
            }
            else if (flipping && !parentConst)
            {
                // 父线的翻转在变: 相对父线的位置跟着镜像, 采样
                var breaks = Times(p.Position).Concat(flipBreaks).ToList();
                x = Curve.Sample(ms => ParentFlip(ms).X * p.Position.Evaluate(ms, _time).X / RpeUnits.XScale, 0, EndMs, breaks, XTolerance, MsToBeat, BeatGrid());
                y = Curve.Sample(ms => ParentFlip(ms).Y * p.Position.Evaluate(ms, _time).Y / RpeUnits.YScale, 0, EndMs, breaks, YTolerance, MsToBeat, BeatGrid());
            }
            else
            {
                var pf = flipping ? ParentFlip(0) : Vec2.One;
                x = FromProperty(p.Position, v => pf.X * v.X / RpeUnits.XScale, XTolerance);
                y = FromProperty(p.Position, v => pf.Y * v.Y / RpeUnits.YScale, YTolerance);
            }
            layer.MoveX = ToEvents(x, XTolerance, linearOnly: false);
            layer.MoveY = ToEvents(y, YTolerance, linearOnly: false);

            // 角度: 父链翻转奇数次 (行列式为 -1) 时取反
            Curve rotation;
            if (flipping && !parentConst)
                rotation = Curve.Sample(ms => { var pf = ParentFlip(ms); return -pf.X * pf.Y * p.Rotation.Evaluate(ms, _time); },
                    0, EndMs, Times(p.Rotation).Concat(flipBreaks), RotationTolerance, MsToBeat, BeatGrid());
            else
            {
                var pf = flipping ? ParentFlip(0) : Vec2.One;
                double det = pf.X * pf.Y;
                rotation = FromProperty(p.Rotation, v => -det * v, RotationTolerance);
            }
            layer.Rotate = ToEvents(rotation, RotationTolerance, linearOnly: false);

            // 不透明度 + 存在区间
            var opacity = FromProperty(p.Opacity, v => Math.Clamp(v, 0, 1) * 255, AlphaTolerance);
            if (line.Start is not null || line.End is not null)
            {
                var active = ActiveCurve(line);
                opacity = Curve.Merge([opacity, active], 1, v => [v[1] >= 0.5 ? v[0] : -255], [AlphaTolerance], MsToBeat)[0];
            }
            layer.Alpha = ToEvents(opacity, AlphaTolerance, linearOnly: false);

            // 速度
            if (line.SpeedMode == SpeedMode.Realtime && (p.Speed.IsAnimated || p.Speed.HasActiveExpression))
                warnings.Add("RPE 只有积分式流速: 实时模式且速度有动画的判定线, note 距离会与 Axphi 不同。");
            var speed = FromProperty(p.Speed, v => v / RpeUnits.SpeedScale, SpeedTolerance);
            layer.Speed = ToEvents(speed.ConvertSpeed(chart.Tempo, false, SpeedTolerance), SpeedTolerance, linearOnly: true);

            // 缩放 (非法)
            if (chart.IsIllegalMode && (p.Scale.IsAnimated || p.Scale.HasActiveExpression || p.Scale.InitialValue != Vec2.One))
            {
                l.ScaleX = ToEvents(FromProperty(p.Scale, v => v.X, ScaleTolerance), ScaleTolerance, linearOnly: false);
                l.ScaleY = ToEvents(FromProperty(p.Scale, v => v.Y, ScaleTolerance), ScaleTolerance, linearOnly: false);
            }

            Vec2 NoteFlip(double ms)
            {
                if (!flipping) return Vec2.One;
                var own = OwnScale(ms);
                var pf = ParentFlip(ms);
                return new Vec2(own.X * pf.X, own.Y * pf.Y);
            }
            if (flipping) WarnFlipsWithVisibleNotes(line, parents);
            foreach (var n in line.Notes.Select(n => ConvertNote(n, NoteFlip(_time.ToMs(n.HitTime)))).OrderBy(n => n.StartTime.Beats)) l.Notes.Add(n);
            return l;
        }

        /// <summary>父链 (从父线到根, 不含自己)。</summary>
        private List<JudgeLine> Ancestors(JudgeLine line)
        {
            var list = new List<JudgeLine>();
            for (var pid = line.ParentId; pid is not null && list.Count < 64; pid = list[^1].ParentId)
            {
                if (chart.FindLine(pid) is not { } parent || parent == line || list.Contains(parent)) break;
                list.Add(parent);
            }
            return list;
        }

        /// <summary>几条线的翻转 (按正负号取 ±1 的缩放) 逐分量相乘。</summary>
        private Vec2 FlipOf(List<JudgeLine> lines, double ms)
        {
            double fx = 1, fy = 1;
            foreach (var a in lines)
            {
                var s = SignScale.Snap(a.Properties.Scale.Evaluate(ms, _time));
                fx *= s.X;
                fy *= s.Y;
            }
            return new Vec2(fx, fy);
        }

        /// <summary>
        /// 翻转状态 (本线和父链) 变化的时刻有 note 在画面上: RPE 里 note 的位置和所在侧固定, 按打击时刻导出, 给出提示。
        /// 变化时刻: 缩放关键帧处 (左右极限), 以及关键帧之间插值穿过 0 的地方 (采样后二分)。
        /// </summary>
        private void WarnFlipsWithVisibleNotes(JudgeLine line, List<JudgeLine> parents)
        {
            if (line.Notes.Count == 0) return;
            var chain = parents.Prepend(line).ToList();
            Vec2 State(double ms) => FlipOf(chain, ms);
            var probes = new SortedSet<double> { 0, EndMs };
            var keyTimes = chain.SelectMany(a => Times(a.Properties.Scale)).Where(double.IsFinite).Distinct().Order().ToList();
            foreach (double t in keyTimes)
            {
                probes.Add(Math.Max(0, t - 1e-3));
                probes.Add(t);
            }
            for (int k = 0; k + 1 < keyTimes.Count; k++)
                for (int q = 1; q < 8; q++) probes.Add(keyTimes[k] + (keyTimes[k + 1] - keyTimes[k]) * q / 8);
            if (chain.Any(a => a.Properties.Scale.HasActiveExpression))
                for (double t = 0; t < EndMs; t += 50) probes.Add(t);

            var changes = new List<double>();
            double prev = double.NaN;
            Vec2 prevState = default;
            foreach (double t in probes)
            {
                var st = State(t);
                if (!double.IsNaN(prev) && st != prevState)
                {
                    double lo = prev, hi = t;
                    for (int k = 0; k < 30 && hi - lo > 1e-3; k++)
                    {
                        double mid = (lo + hi) / 2;
                        if (State(mid) == prevState) lo = mid; else hi = mid;
                    }
                    changes.Add(hi);
                }
                prev = t;
                prevState = st;
            }
            if (changes.Count == 0) return;

            _ev ??= new Scene.SceneEvaluator(chart);
            int li = -1;
            for (int i = 0; i < chart.Lines.Count; i++)
                if (ReferenceEquals(chart.Lines[i], line)) li = i;
            if (li < 0) return;
            int count = 0;
            for (int j = 0; j < line.Notes.Count; j++)
            {
                foreach (double t in changes)
                {
                    if (Visible(li, j, t - 1e-3) || Visible(li, j, t))
                    {
                        count++;
                        break;
                    }
                }
            }
            if (count > 0) warnings.Add("判定线翻转时画面上有 note: RPE 里 note 的位置和所在侧是固定的, 按打击时刻的翻转状态导出", count);
        }

        private bool Visible(int line, int note, double ms)
        {
            if (!_ev!.TryEvaluateNote(line, note, ms, out var st)) return false;
            var p = st.LineWorld.Transform(st.Natural);
            return Math.Abs(p.X) <= Scene.SceneMetrics.Width / 2 + 1 && Math.Abs(p.Y) <= Scene.SceneMetrics.Height / 2 + 1;
        }

        private double BeatGrid() => Math.Max(10, 60000 / Math.Max(1, chart.Tempo.InitialBpm));

        private IEnumerable<double> Times<T>(AnimatedProperty<T> prop) where T : struct =>
            prop.Resolve(_time).Times;

        private Curve ActiveCurve(JudgeLine line)
        {
            var segs = new List<Segment>();
            if (line.Start is { } s)
            {
                var t = Point(s);
                segs.Add(new Segment(t, t, 0, 1, LinearSeg.Instance));
            }
            if (line.End is { } e)
            {
                var t = Point(e);
                segs.Add(new Segment(t, t, 1, 0, LinearSeg.Instance));
            }
            return new Curve(segs.OrderBy(x => x.T0.Ms).ToList(), 1);
        }

        private CurveTime Point(TimeRef t) => new(_time.ToBeat(t), _time.ToMs(t));

        /// <summary>属性 → 曲线 (按 <paramref name="map"/> 换成 RPE 单位)。有生效的表达式时整条采样。</summary>
        private Curve FromProperty<T>(AnimatedProperty<T> prop, Func<T, double> map, double tolerance) where T : struct
        {
            if (prop.HasActiveExpression)
            {
                warnings.Add("属性表达式无法表示, 已采样成线性事件。");
                return Curve.Sample(ms => map(prop.Evaluate(ms, _time)), 0, EndMs, prop.Resolve(_time).Times, tolerance, MsToBeat, BeatGrid());
            }
            if (prop.KeyframeExpressionBinding is not null && prop.HasKeyframeExpressions)
            {
                warnings.Add("关键帧表达式无法表示, 带表达式的段已采样成线性事件。");
                return FromKeyframeExpressions(prop, map, tolerance);
            }
            // 两端值相同的公式缓动 (幅度 k): 前后值相同的段也会动, RPE 的事件 (起止值 + 归一化缓动) 表示不了, 这些段采样
            if (prop.Keyframes.Any(k => k.Easing is MathEasing { HasFlatEnds: true }))
                return FromKeyframeExpressions(prop, map, tolerance);
            var (kfs, times) = prop.Resolve(_time);
            int n = kfs.Count;
            var ct = new List<CurveTime>(n);
            var values = new List<double>(n);
            var easings = new List<Easing>(n);
            bool fromPrevious = _time.EasingDirection == EasingDirection.FromPrevious;
            for (int i = 0; i < n; i++)
            {
                var t = new CurveTime(_time.ToBeat(kfs[i].Time), times[i]);
                // 双向关键帧: 同一时刻先到进入值, 再从离开值出发 (RPE 事件首尾不相接即跳变)
                if (kfs[i].InValue is { } inValue)
                {
                    ct.Add(t);
                    values.Add(map(inValue));
                    easings.Add(Easing.Linear);
                }
                ct.Add(t);
                values.Add(map(kfs[i].Value));
                easings.Add(Interpolation.IsDiscrete<T>() ? Easing.Hold : fromPrevious ? (i + 1 < n ? kfs[i + 1].Easing : Easing.Hold) : kfs[i].Easing);
            }
            return Curve.FromKeyframes(ct, values, easings, map(prop.InitialValue));
        }

        /// <summary>
        /// 关键帧里有表达式 (或两端值相同的公式缓动) 的属性 → 曲线: 两端都是常量的段照常精确转写 (缓动不变), 一端带表达式的段
        /// (以及第一个关键帧之前 / 最后一个之后, 那一端带表达式时) 和缓动是两端值相同的公式 (幅度 k, 见 <see cref="MathEasing.Mix"/>) 的段
        /// 自适应采样成线性段; 关键帧处的跳变照常保留。
        /// </summary>
        private Curve FromKeyframeExpressions<T>(AnimatedProperty<T> prop, Func<T, double> map, double tolerance) where T : struct
        {
            var (kfs, times) = prop.Resolve(_time);
            int n = kfs.Count;
            bool fromPrevious = _time.EasingDirection == EasingDirection.FromPrevious;
            double F(double ms) => map(prop.EvaluateKeyframes(ms, _time));
            CurveTime At(int i) => new(_time.ToBeat(kfs[i].Time), times[i]);
            var segs = new List<Segment>();
            double current = double.NaN; // 已写出部分的结束值

            void Append(IEnumerable<Segment> piece)
            {
                foreach (var seg in piece)
                {
                    // 与前面不相接: 在这一时刻跳变
                    if (!double.IsNaN(current) && seg.V0 != current)
                        segs.Add(new Segment(seg.T0, seg.T0, current, seg.V0, LinearSeg.Instance));
                    segs.Add(seg);
                    current = seg.V1;
                }
            }

            void JumpTo(CurveTime t, double value)
            {
                if (double.IsNaN(current)) current = value;
                else if (value != current)
                {
                    segs.Add(new Segment(t, t, current, value, LinearSeg.Instance));
                    current = value;
                }
            }

            IEnumerable<Segment> Baked(double from, double to) =>
                Curve.Sample(F, from, to, [], tolerance, MsToBeat, BeatGrid()).Segments;

            // 第一个关键帧之前: 进入值 (带表达式时随时间变)
            if (kfs[0].ValueInExpression is not null && times[0] > 0) Append(Baked(0, times[0]));
            else current = map(kfs[0].ValueIn);

            for (int i = 0; i + 1 < n; i++)
            {
                double a = times[i], b = times[i + 1];
                if (!(b > a)) continue;
                var easing = fromPrevious ? kfs[i + 1].Easing : kfs[i].Easing;
                bool sampled = kfs[i].ValueExpression is not null
                               || (easing is not HoldEasing && kfs[i + 1].ValueInExpression is not null)
                               || easing is MathEasing { HasFlatEnds: true };
                if (sampled)
                {
                    Append(Baked(a, b));
                    continue;
                }
                double v0 = map(kfs[i].Value), v1 = map(kfs[i + 1].ValueIn);
                JumpTo(At(i), v0);
                Append([easing is HoldEasing || v0 == v1
                    ? new Segment(At(i), At(i + 1), v0, v0, LinearSeg.Instance)
                    : new Segment(At(i), At(i + 1), v0, v1, SegEase.From(easing))]);
            }

            // 最后一个关键帧之后: 离开值
            if (kfs[n - 1].ValueExpression is not null && EndMs > times[n - 1]) Append(Baked(times[n - 1], EndMs));
            else JumpTo(At(n - 1), map(kfs[n - 1].Value));
            return segs.Count == 0 ? Curve.Const(current) : new Curve(segs, segs[0].V0);
        }

        /// <summary>曲线 → RPE 事件 (语义相同: 事件之间保持前一个事件的结束值)。</summary>
        private List<RpeEvent> ToEvents(Curve curve, double tolerance, bool linearOnly)
        {
            var events = new List<RpeEvent>();
            var segs = curve.Segments;
            if (segs.Count == 0)
            {
                events.Add(Constant(new CurveTime(0, 0), new CurveTime(1, _time.ToMs(TimeRef.Beat(1))), curve.Constant));
                return events;
            }

            double? held = null; // RPE 此刻保持的值
            for (int i = 0; i < segs.Count; i++)
            {
                var s = segs[i];
                if (s.IsInstant)
                {
                    // 第一段就是跳变: 跳变之前的值要先写出来
                    if (held is null && s.T0.Beat > 0)
                    {
                        events.Add(Constant(new CurveTime(0, 0), s.T0, s.V0));
                        held = s.V0;
                    }
                    if (held == s.V1) continue;
                    bool superseded = i + 1 < segs.Count && segs[i + 1].T0.Ms <= s.T0.Ms;
                    if (superseded) continue; // 同一时刻还有下一段, 由它的起始值决定
                    var next = i + 1 < segs.Count ? segs[i + 1].T0 : (CurveTime?)null;
                    var end = Beat(s.T0.Beat + 1);
                    if (next is { } nx && nx.Beat < end.Beat) end = nx;
                    events.Add(Constant(s.T0, end, s.V1));
                    held = s.V1;
                    continue;
                }
                if (s.IsConstant)
                {
                    if (held == s.V0) continue;
                    events.Add(Constant(s.T0, s.T1, s.V0));
                    held = s.V0;
                    continue;
                }

                var e = TryEvent(s, linearOnly);
                if (e is not null) events.Add(e);
                else foreach (var b in Curve.BakeSegment(s, tolerance, MsToBeat)) events.Add(Linear(b));
                held = s.V1;
            }
            if (events.Count == 0) events.Add(Constant(segs[0].T0, segs[0].T1.Ms > segs[0].T0.Ms ? segs[0].T1 : Beat(segs[0].T0.Beat + 1), segs[0].V0));
            return events;
        }

        private CurveTime Beat(double beat) => new(beat, chart.Tempo.BeatToMs(beat));

        private static RpeEvent Constant(CurveTime a, CurveTime b, double v) => new()
        {
            StartTime = RpeTime.FromBeats(a.Beat), EndTime = RpeTime.FromBeats(b.Beat), Start = v, End = v, EasingType = 1,
        };

        private static RpeEvent Linear(Segment s) => new()
        {
            StartTime = RpeTime.FromBeats(s.T0.Beat), EndTime = RpeTime.FromBeats(s.T1.Beat), Start = s.V0, End = s.V1, EasingType = 1,
        };

        private RpeEvent? TryEvent(Segment s, bool linearOnly)
        {
            var e = Linear(s);
            switch (s.Ease)
            {
                case LinearSeg:
                    return e;
                case PresetSeg p when !linearOnly && RpeEasings.ToEasingType(p.Preset) is int type:
                    e.EasingType = type;
                    if (!p.IsFull) { e.EasingLeft = p.L; e.EasingRight = p.R; }
                    return e;
                case BezierSeg b when !linearOnly:
                    e.Bezier = true;
                    e.BezierPoints = [b.X1, b.Y1, b.X2, b.Y2];
                    return e;
                default:
                    if (!linearOnly) warnings.Add("RPE 没有对应的缓动 (QuintInOut、ExpoInOut 或数学表达式), 已采样成线性事件。");
                    else warnings.Add("RPE 1.6 的速度事件只能是线性, 带缓动的速度段已采样成线性事件。");
                    return null;
            }
        }

        /// <param name="flip">打击时刻的翻转 (±1, ±1): X 为 -1 时 positionX 取反, Y 为 -1 时换到线的另一侧。</param>
        private RpeNote ConvertNote(Note note, Vec2 flip)
        {
            var np = note.Properties;
            double hit = _time.ToMs(note.HitTime);
            var kind = note.JudgedKind(_time);
            double speed = np.Speed.Evaluate(hit, _time);
            var pos = np.Position.Evaluate(hit, _time);
            double side = speed < 0 ? -1 : 1;
            double absSpeed = Math.Abs(speed);

            if (np.Kind.IsAnimated) warnings.Add("note 的种类动画无法表示, 按打击时刻的种类导出。");
            bool moving = np.Position.IsAnimated || np.Speed.IsAnimated || np.Rotation.IsAnimated || np.Anchor.IsAnimated
                          || np.Position.HasActiveExpression || np.Speed.HasActiveExpression || np.Rotation.HasActiveExpression
                          || np.Rotation.InitialValue != 0;
            if (moving)
            {
                warnings.Add("note 自身的位置/速度/角度动画 (或旋转) 无法表示, 按打击时刻的值导出。");
            }
            if (np.IsFake.IsAnimated) warnings.Add("note 的假 note 动画无法表示, 按打击时刻导出。");

            var r = new RpeNote
            {
                Type = kind switch { NoteKind.Hold => 2, NoteKind.Flick => 3, NoteKind.Drag => 4, _ => 1 },
                Above = side * flip.Y > 0 ? 1 : 2,
                StartTime = RpeTime.FromBeats(_time.ToBeat(note.HitTime)),
                PositionX = flip.X * pos.X / RpeUnits.XScale,
                YOffset = pos.Y / RpeUnits.YScale / side / (absSpeed > 1e-9 ? absSpeed : 1),
                Speed = absSpeed,
                IsFake = np.IsFake.Evaluate(hit, _time),
            };
            r.EndTime = kind == NoteKind.Hold && note.HoldEnd is { } end
                ? RpeTime.FromBeats(Math.Max(_time.ToBeat(end), _time.ToBeat(note.HitTime)))
                : r.StartTime;
            if (chart.IsIllegalMode)
            {
                r.Size = np.Scale.Evaluate(hit, _time).X;
                if (np.Scale.IsAnimated) warnings.Add("note 的缩放动画无法表示, 按打击时刻的值导出 (size)。");
                ConvertOpacity(note, hit, r);
            }
            return r;
        }

        /// <summary>note 不透明度: 常值 → alpha; "先隐藏后出现" 的两帧定格 (导入 visibleTime 时生成的形式) → visibleTime。</summary>
        private void ConvertOpacity(Note note, double hit, RpeNote r)
        {
            var op = note.Properties.Opacity;
            if (!op.IsAnimated)
            {
                r.Alpha = Math.Clamp(op.InitialValue, 0, 1) * 255;
                return;
            }
            var (kfs, times) = op.Resolve(_time);
            if (kfs.Count == 2 && times[0] == times[1] && kfs[0].Value == 0 && times[0] < hit)
            {
                r.Alpha = Math.Clamp(kfs[1].Value, 0, 1) * 255;
                r.VisibleTime = (hit - times[0]) / 1000;
                return;
            }
            r.Alpha = Math.Clamp(op.Evaluate(hit, _time), 0, 1) * 255;
            warnings.Add("note 的不透明度动画无法表示, 按打击时刻的值导出。");
        }
    }
}
