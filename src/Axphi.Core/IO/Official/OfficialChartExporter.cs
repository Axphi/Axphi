using System.Text.Json;
using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.IO.Official;

/// <summary>
/// 导出官谱 (Phigros 官方 JSON, formatVersion 3)。
/// <para><b>时间</b>: 所有判定线共用一个导出 BPM (谱面初始 BPM × 自动选择的倍数, 让 note 时间落在整数 T 上)。
/// 谱面时间先经过尺子和 BPM 图 (含变速、冻结) 解析成毫秒, 再线性换算成 T, 变速通过动画采样和流速事件烘焙。</para>
/// <para><b>判定线</b>: 每条 Axphi 判定线导出为一条官谱判定线 (下标一致), 逐刻 (1/32 拍) 采样世界变换 (含父线),
/// 再压成线性事件 (见 <see cref="LinearEventFitter"/>); 关键帧和存在区间的端点额外采样左右极限, 跳变不会被抹平。
/// 不透明度在存在区间外为 0。速度事件由速度积分逐刻求差分得到, 所以 floorPosition 在每个采样点上精确。</para>
/// <para><b>note</b>: 能直接放在线上的 note (没有自己的运动、速度倍率恒定、官谱回放与预览一致) 写进 notesAbove / notesBelow
/// (速度倍率为负 → notesBelow)。其余 note (自身动画、实时模式下线速变化、存在区间截断、Hold 速度倍率不为 1 等)
/// 放到透明的"载体线"上: 载体线的变换就是 note 在预览里的变换, note 以速度 0 停在载体线上。</para>
/// <para><b>载体线优化</b>: (1) 运动完全相同的载体合并 (例如实时模式下同一时刻的多押);
/// (2) 显示时间不重叠的载体按区间调度轮流使用同一条线: 空闲时载体线停在画面外,
/// 每段之间用 1 刻的高速速度事件把 floorPosition 抬高 <see cref="LevelGap"/>, 后面的 note 因此远在画面外, 直到轮到它们。</para>
/// <para><b>假 note</b>: 官谱没有假 note, 按 <see cref="OfficialExportOptions.FakeNotes"/> 当作真 note 导出或丢弃。</para>
/// <para><b>翻转</b> (合法模式下判定线缩放 ±1, 见 <see cref="SignScale"/>; 非法模式下始终为 ±1 的缩放同样处理):
/// 父子链上的世界变换 = 翻转 S × 旋转 R(Θ), 其中 S 是链上各线翻转的乘积, Θ 从根往下累加, 子线自己的角度在父线翻转了奇数次时取反
/// (镜像把逆时针变成顺时针)。官谱线的角度取 Θ, 翻转落到 note 上: X 翻转 → positionX 取反, Y 翻转 → notesAbove / notesBelow 互换,
/// 静态的翻转因此是精确的。官谱 note 的 positionX 和所在的侧是固定的, 所以按打击时刻的翻转状态放置;
/// 翻转会变化时不走"无需校验"的捷径, 逐刻校验, note 在画面上时线翻转了就校验不过, 改用载体线 (载体线的变换就是 note 在预览里的变换, 也是精确的)。
/// 载体线上的 Hold 按打击时刻的身体朝向放在线的上方或下方, 之后身体朝向翻转时载体线转 180° 补偿, 所以也精确。</para>
/// <para><b>Hold 长度</b> (官谱规则): 尾部固定在结束时刻的 floorPosition 上, 打击前长度 = 打击到结束这段时间对线速的积分,
/// 按住期间剩下的部分按线的当前速度消耗。载体线上的 Hold: 载体线打击前速度为 0, 打击后的 floorPosition 按预览里剩下的长度逐刻烘焙
/// (实时模式下就是线速 × 打击时刻的 note 速度), 所以按住期间与预览一致。
/// 实时模式一律按"Hold 尾部 = 不变"求值 (见 <see cref="SceneEvaluator.ForceFixedHoldTails"/>); 设为"变化"的线上与预览不同的 Hold 分两级提示:
/// 画面上看得出来的, 和露在画面里的部分一样、只有整条长度 (贴图拉伸) 不同的。</para>
/// </summary>
public static class OfficialChartExporter
{
    /// <summary>第一个事件的开始时间 (同官方谱面)。</summary>
    public const double EventStart = -999999;

    /// <summary>最后一个事件的结束时间 (同官方谱面)。</summary>
    public const double EventEnd = 1000000000;

    /// <summary>载体线空闲时停放的位置 (屏幕比例, 远在画面外)。</summary>
    public const double ParkX = -100, ParkY = -100;

    /// <summary>载体线相邻两段之间抬高的 floorPosition (× 0.6 屏高 = 远在画面外)。</summary>
    public const double LevelGap = 100;

    public static OfficialExportResult Export(Project project, OfficialExportOptions? options = null,
        IProgress<OfficialExportProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Export(project.Chart, (options ?? new OfficialExportOptions()) with { AudioOffsetMs = project.Metadata.AudioOffsetMs },
            progress, cancellationToken);

    public static OfficialExportResult Export(Chart chart, OfficialExportOptions? options = null,
        IProgress<OfficialExportProgress>? progress = null, CancellationToken cancellationToken = default) =>
        new Job(chart, options ?? new OfficialExportOptions(), progress, cancellationToken).Run();

    public static void Write(OfficialChart chart, Stream stream) =>
        JsonSerializer.Serialize(stream, chart, OfficialJsonContext.Default.OfficialChart);

    public static string ToJson(OfficialChart chart) =>
        JsonSerializer.Serialize(chart, OfficialJsonContext.Default.OfficialChart);

    // ================================================================

    private readonly record struct SampleAt(double T, double Ms);

    /// <summary>需要载体线的 note。</summary>
    private sealed class CarrierNote
    {
        public int Line;
        public int Note;
        /// <summary>true: 载体 = 判定线变换 + 沿线法向的下落 (不含横向位置, 同一时刻的多押可共用); false: 载体 = note 的完整变换。</summary>
        public bool OffsetForm;
        public double LocalX;
        public int Type;
        public double HitT;
        public double HoldT;
        public double HitMs;
        public double EndMs;
        public bool IsHold;
        /// <summary>打击时刻 Hold 身体的长度 (floorPosition 单位)。</summary>
        public double BodyLength;
        public bool Below;
        public double StartT;
        public double EndT => HitT + HoldT;
    }

    /// <summary>一组共用同一段运动的载体 note。</summary>
    private sealed class CarrierGroup
    {
        public required List<CarrierNote> Notes;
        public required double StartT;
        public required double EndT;
        public required double HitT;
        public required bool IsHold;
        public required double BodyLength;
        public required double[] T;
        public required double[] X;
        public required double[] Y;
        public required double[] R;
        /// <summary>Hold 身体在各采样时刻的长度 (floorPosition 单位, 非 Hold 为 0)。</summary>
        public required double[] Len;
        public required bool[] Shown;
    }

    private sealed class Job(Chart chart, OfficialExportOptions o, IProgress<OfficialExportProgress>? progress, CancellationToken ct)
    {
        /// <summary>左极限采样的偏移 (毫秒)。</summary>
        private const double Eps = 1e-4;

        /// <summary>判断"在画面内"时画面四周放宽的距离 (世界单位, 约半个 note 宽再多一点)。</summary>
        private const double ScreenMargin = 1.5;

        /// <summary>寻找 note 何时出现时的粗扫步长 (刻)。</summary>
        private const int CoarseTicks = 8;

        /// <summary>
        /// 导出用的求值器: Hold 尾部一律按"不变" (官谱能表达的样子), 预览的"变化"在这里烘焙掉。
        /// </summary>
        private readonly SceneEvaluator _ev = new(chart) { ForceFixedHoldTails = true };
        private readonly ITimeResolver _time = chart.Rulers;
        private readonly bool _illegal = chart.IsIllegalMode;
        private readonly Dictionary<string, int> _warnings = new();
        private int[][] _chains = [];
        private bool[] _rigid = [];
        /// <summary>链上的翻转恒定 (各线缩放没有关键帧和表达式)。</summary>
        private bool[] _flipConst = [];
        private double _bpm;
        private int _mult;
        private double _msPerT;
        private double _secPerT;
        /// <summary>采样步长 (T): 原 BPM 下的 1/32 拍。</summary>
        private double _step;
        private double _endT;
        private OfficialJudgeLine[] _main = [];
        private OfficialLineEvaluator[] _mainEval = [];
        private double[] _minSpeed = [];
        private long _done, _total = 1;
        private string _message = "";
        private double _lastReported = -1;

        public OfficialExportResult Run()
        {
            var lines = chart.Lines;
            Report("准备导出官谱...", force: true);
            BuildChains();
            var notes = CollectExportedNotes(out int omitted);
            ChooseTimebase(notes);
            var (visibleHolds, stretchedHolds) = WarnVaryingHoldTails(notes);
            _total = lines.Count * 2L + notes.Count * 2L + 4;

            // 1. 判定线本身
            _main = new OfficialJudgeLine[lines.Count];
            _mainEval = new OfficialLineEvaluator[lines.Count];
            _minSpeed = new double[lines.Count];
            for (int i = 0; i < lines.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                Report($"烘焙判定线 {i + 1}/{lines.Count}...", force: true);
                _main[i] = BakeMainLine(i);
                _mainEval[i] = new OfficialLineEvaluator(_main[i]);
                Advance(2);
            }

            // 2. note 分类: 直接放在线上 / 需要载体
            var carriers = new List<CarrierNote>();
            int inline = 0;
            for (int k = 0; k < notes.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                if (k % 64 == 0) Report($"分析 note {k + 1}/{notes.Count}...");
                var (i, j) = notes[k];
                int type = NoteType(lines[i].Notes[j], _ev.NoteTiming(i, j).IsHold);
                if (TryInline(i, j, type)) inline++;
                else carriers.Add(CreateCarrier(i, j, type));
                Advance();
            }
            foreach (var l in _main)
            {
                l.NotesAbove.Sort((a, b) => a.Time.CompareTo(b.Time));
                l.NotesBelow.Sort((a, b) => a.Time.CompareTo(b.Time));
            }

            // 3. 载体分组 + 4. 区间调度
            Report("烘焙载体线...", force: true);
            var groups = BuildGroups(carriers);
            var schedule = Schedule(groups);

            // 5. 组装
            Report("生成载体线...", force: true);
            var result = new OfficialChart
            {
                FormatVersion = 3,
                Offset = Math.Round(-o.AudioOffsetMs / 1000.0, 6),
            };
            result.JudgeLineList.AddRange(_main);
            foreach (var seq in schedule)
            {
                ct.ThrowIfCancellationRequested();
                result.JudgeLineList.Add(BuildCarrierLine(seq));
            }
            Advance(4);

            int events = result.JudgeLineList.Sum(l => l.SpeedEvents.Count + l.JudgeLineMoveEvents.Count
                + l.JudgeLineRotateEvents.Count + l.JudgeLineDisappearEvents.Count);
            var stats = new OfficialExportStats
            {
                Bpm = _bpm,
                BpmMultiplier = _mult,
                SourceLines = lines.Count,
                InlineNotes = inline,
                CarriedNotes = carriers.Count,
                OmittedNotes = omitted,
                BakedHoldTails = visibleHolds + stretchedHolds,
                VisiblyDifferentHoldTails = visibleHolds,
                StretchOnlyHoldTails = stretchedHolds,
                CarriersBeforeOptimization = carriers.Count,
                CarriersAfterGrouping = groups.Count,
                CarrierLines = schedule.Count,
                TotalLines = result.JudgeLineList.Count,
                EventCount = events,
            };
            Report("官谱导出完成", force: true, fraction: 1);
            var warnings = _warnings.Select(kv => kv.Value > 1 ? $"{kv.Key} ({kv.Value} 处)" : kv.Key).ToList();
            return new OfficialExportResult(result, warnings, stats);
        }

        // ================= 准备 =================

        private void BuildChains()
        {
            var lines = chart.Lines;
            var index = new Dictionary<string, int>();
            for (int i = 0; i < lines.Count; i++) index[lines[i].Id] = i;
            _chains = new int[lines.Count][];
            _rigid = new bool[lines.Count];
            _flipConst = new bool[lines.Count];
            for (int i = 0; i < lines.Count; i++)
            {
                var chain = new List<int> { i };
                for (string? p = lines[i].ParentId; p is not null && chain.Count < 64; p = lines[index[p]].ParentId)
                {
                    if (!index.TryGetValue(p, out int pi) || chain.Contains(pi)) break;
                    chain.Add(pi);
                }
                _chains[i] = [.. chain];
                // 合法模式下缩放只能翻转 (±1), 变换仍是刚体 (含镜像); 非法模式下缩放始终为 ±1 时也是
                _rigid[i] = !_illegal || chain.All(c => SignScale.IsSignOnly(lines[c].Properties.Scale));
                _flipConst[i] = chain.All(c => IsStatic(lines[c].Properties.Scale));
                if (!_rigid[i]) Warn("判定线缩放无法导出, 只保留位置和旋转");
            }
        }

        /// <summary>要导出的 note (按 <see cref="FakeNoteMode"/> 过滤假 note)。</summary>
        private List<(int Line, int Note)> CollectExportedNotes(out int omitted)
        {
            omitted = 0;
            var list = new List<(int, int)>();
            for (int i = 0; i < chart.Lines.Count; i++)
            {
                for (int j = 0; j < chart.Lines[i].Notes.Count; j++)
                {
                    var (hit, end, _, fake) = _ev.NoteTiming(i, j);
                    if (!double.IsFinite(hit) || !double.IsFinite(end))
                    {
                        Warn("打击时间在无限冻结之后的 note 已丢弃");
                        omitted++;
                        continue;
                    }
                    if (fake)
                    {
                        if (o.FakeNotes == FakeNoteMode.Omit)
                        {
                            Warn("官谱没有假 note, 已丢弃假 note");
                            omitted++;
                            continue;
                        }
                        Warn("官谱没有假 note, 假 note 按真 note 导出 (会被判定)");
                    }
                    list.Add((i, j));
                }
            }
            return list;
        }

        private void ChooseTimebase(List<(int Line, int Note)> notes)
        {
            double bpm = o.Bpm ?? chart.Tempo.InitialBpm;
            if (!(bpm > 0)) bpm = chart.Tempo.Segments.Select(s => s.Bpm).FirstOrDefault(b => b > 0, 120);
            var times = new List<double>();
            foreach (var (i, j) in notes)
            {
                var (hit, end, hold, _) = _ev.NoteTiming(i, j);
                times.Add(hit);
                if (hold) times.Add(end);
            }
            int mult = o.BpmMultiplier ?? 0;
            if (mult <= 0)
            {
                int[] candidates = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32];
                double bestErr = double.PositiveInfinity;
                foreach (int m in candidates)
                {
                    double msPerT = 1875.0 / (bpm * m);
                    double err = times.Count == 0 ? 0 : times.Max(t => Math.Abs(t - Math.Round(t / msPerT) * msPerT));
                    if (err < bestErr - 1e-9) { bestErr = err; mult = m; }
                    if (err <= o.MaxNoteTimeErrorMs) { mult = m; break; }
                }
                if (bestErr > o.MaxNoteTimeErrorMs) Warn($"部分 note 时间无法对齐官谱刻度, 最大误差 {bestErr:0.##} 毫秒");
            }
            _mult = mult;
            _bpm = bpm * mult;
            _msPerT = 1875.0 / _bpm;
            _secPerT = 1.875 / _bpm;
            _step = mult;

            double endMs = o.EndMs ?? Math.Max(_time.ToMs(chart.Duration), times.Count == 0 ? 0 : times.Max());
            if (!double.IsFinite(endMs) || endMs < 0) endMs = 0;
            _endT = Math.Ceiling(ToT(endMs) / _step + 1) * _step;
        }

        /// <summary>
        /// "Hold 尾部 = 变化"的实时线: 按"不变"导出后与预览不同的 Hold, 分两级提示 (各列出判定线):
        /// <list type="number">
        /// <item>画面上看得出来: 某一时刻露在画面里的部分 (位置、长短、朝向) 不同。</item>
        /// <item>只有贴图拉伸不同: 露在画面里的部分始终一样, 但有一部分在画面里时整条 Hold 的长度不同
        /// (Hold 的身体是拉伸的贴图, 整条长度不同, 露出来的那段贴图拉伸的程度就不同; 多见于伸出画面边缘的 Hold)。</item>
        /// </list>
        /// 只在完全不在画面里时才不同的 Hold 不算。返回两级的个数。
        /// </summary>
        private (int Visible, int StretchOnly) WarnVaryingHoldTails(List<(int Line, int Note)> notes)
        {
            if (!chart.Lines.Any(l => l.HasVaryingHoldTails)) return (0, 0);
            var live = new SceneEvaluator(chart);
            var visibleLines = new SortedSet<int>();
            var stretchLines = new SortedSet<int>();
            int visible = 0, stretch = 0;
            double coarse = CoarseTicks * _step;
            foreach (var (i, j) in notes)
            {
                if (!chart.Lines[i].HasVaryingHoldTails) continue;
                var (_, endMs, isHold, _) = _ev.NoteTiming(i, j);
                if (!isHold) continue;
                ct.ThrowIfCancellationRequested();
                double endT = ToT(endMs);
                bool stretched = false, seen = false;
                for (double T = LineStartT(i); T < endT && !seen; T += coarse)
                {
                    double ms = ToMs(T);
                    if (!live.TryEvaluateNote(i, j, ms, out var a) || !_ev.TryEvaluateNote(i, j, ms, out var b)) continue;
                    var va = VisiblePart(a);
                    var vb = VisiblePart(b);
                    if (va is null && vb is null) continue; // 都不在画面里
                    if (va is null || vb is null || a.Below != b.Below
                        || (va.Value.From - vb.Value.From).Length > o.InlineTolerance || (va.Value.To - vb.Value.To).Length > o.InlineTolerance)
                        seen = true;
                    else if (Math.Abs(a.HoldLength - b.HoldLength) > o.InlineTolerance)
                        stretched = true;
                }
                if (seen)
                {
                    visible++;
                    visibleLines.Add(i);
                }
                else if (stretched)
                {
                    stretch++;
                    stretchLines.Add(i);
                }
            }
            const string prefix = "的 Hold 尾部设为\"变化\" (长度跟着流速变), 官谱表达不了, 已按\"不变\"导出";
            if (visible > 0)
                _warnings[$"判定线 {LineList(visibleLines)} {prefix}: {visible} 个 Hold 画面上看得出来不同 (露在画面里的部分位置或长短不一样)"] = 1;
            if (stretch > 0)
                _warnings[$"判定线 {LineList(stretchLines)} {prefix}: {stretch} 个 Hold 只有贴图拉伸不同 (露在画面里的部分一样, 但整条 Hold 的长度不同, 贴图拉伸得不一样)"] = 1;
            return (visible, stretch);
        }

        private string LineList(IEnumerable<int> lines)
        {
            var names = lines.Select(i => string.IsNullOrEmpty(chart.Lines[i].Name) ? $"#{i + 1}" : chart.Lines[i].Name).ToList();
            return names.Count <= 5 ? string.Join("、", names) : string.Join("、", names.Take(5)) + $" 等 {names.Count} 条";
        }

        /// <summary>Hold (头到尾的线段) 露在画面里的部分的两端 (世界坐标); 完全不在画面里返回 null。</summary>
        private static (Vec2 From, Vec2 To)? VisiblePart(in NoteState st)
        {
            var m = st.World;
            var p0 = m.Transform(Vec2.Zero);
            var p1 = m.Transform(new Vec2(0, st.HoldLength));
            // Liang–Barsky: 线段与 (放宽 ScreenMargin 的) 画面矩形求交
            double hw = SceneMetrics.Width / 2 + ScreenMargin, hh = SceneMetrics.Height / 2 + ScreenMargin;
            double u0 = 0, u1 = 1;
            var d = p1 - p0;
            bool Clip(double p, double q)
            {
                if (p == 0) return q >= 0;
                double u = q / p;
                if (p < 0) { if (u > u1) return false; if (u > u0) u0 = u; }
                else { if (u < u0) return false; if (u < u1) u1 = u; }
                return true;
            }
            if (!(Clip(-d.X, p0.X + hw) && Clip(d.X, hw - p0.X) && Clip(-d.Y, p0.Y + hh) && Clip(d.Y, hh - p0.Y))) return null;
            if (!double.IsFinite(u0 + u1)) return null;
            return (p0 + d * u0, p0 + d * u1);
        }

        // ================= 判定线 =================

        private OfficialJudgeLine BakeMainLine(int i)
        {
            var line = chart.Lines[i];
            var bps = new List<double>();
            AddChainKeyframes(bps, i);
            AddKeyframes(bps, line.Properties.Opacity);
            AddLifetime(bps, line);
            foreach (var segment in chart.Tempo.Segments) bps.Add(segment.Ms);
            var times = SampleTimes(0, _endT, bps);

            int n = times.Count;
            var t = new List<double>(n);
            var x = new List<double>(n);
            var y = new List<double>(n);
            var r = new List<double>(n);
            var a = new List<double>(n);
            double prevRot = double.NaN;
            foreach (var s in times)
            {
                var w = _ev.LineWorldAt(i, s.Ms);
                t.Add(s.T);
                x.Add(ScreenX(w.M31));
                y.Add(ScreenY(w.M32));
                r.Add(_rigid[i] ? ChainRotation(i, s.Ms) : Unwrap(AxisAngle(w), ref prevRot));
                a.Add(line.IsActiveAt(s.Ms, _time) ? Math.Clamp(line.Properties.Opacity.Evaluate(s.Ms, _time), 0, 1) : 0);
            }

            // 速度: floorPosition 逐刻精确, 再压成分段常值
            var speedBps = new List<double>();
            AddKeyframes(speedBps, line.Properties.Speed);
            foreach (var s in chart.Tempo.Segments) speedBps.Add(s.Ms);
            var st = SampleTimes(0, _endT, speedBps);
            var ft = new List<double>(st.Count);
            var fp = new List<double>(st.Count);
            double f0 = _ev.SpeedIntegral(i, 0);
            foreach (var s in st)
            {
                if (ft.Count > 0 && s.T <= ft[^1]) continue; // 积分连续, 不需要左极限
                ft.Add(s.T);
                fp.Add(_ev.SpeedIntegral(i, ToMs(s.T)) - f0);
            }
            var speed = SpeedEventsFromFloor(ft, fp, line.Properties.Speed.Evaluate(ToMs(_endT), _time) * chart.Tempo.BpmAtMs(ToMs(_endT)) / SpeedIntegrator.ReferenceBpm);
            _minSpeed[i] = speed.Count == 0 ? 0 : speed.Min(e => e.Value);

            return new OfficialJudgeLine
            {
                Bpm = _bpm,
                SpeedEvents = speed,
                JudgeLineMoveEvents = MoveEvents(t, x, y),
                JudgeLineRotateEvents = ValueEvents(t, r, o.RotationTolerance, 5),
                JudgeLineDisappearEvents = ValueEvents(t, a, o.AlphaTolerance, 5),
            };
        }

        /// <summary>官谱线的角度 Θ (见 <see cref="ChainFrame"/>)。</summary>
        private double ChainRotation(int i, double ms) => ChainFrame(i, ms).Theta;

        /// <summary>
        /// 刚体链的世界变换分解成 翻转 (Fx, Fy) × 旋转 Θ: 从根往下, Θ += 父链翻转的行列式 × 本线角度, 翻转逐分量相乘。
        /// (镜像 S 与旋转的交换: R(θ)·S = S·R(det(S)·θ)。) 没有翻转时 Θ 就是链上角度之和。
        /// </summary>
        private (double Fx, double Fy, double Theta) ChainFrame(int i, double ms)
        {
            double fx = 1, fy = 1, theta = 0;
            var chain = _chains[i];
            for (int k = chain.Length - 1; k >= 0; k--)
            {
                var p = chart.Lines[chain[k]].Properties;
                theta += fx * fy * p.Rotation.Evaluate(ms, _time);
                var s = SignScale.Snap(p.Scale.Evaluate(ms, _time));
                fx *= s.X;
                fy *= s.Y;
            }
            return (fx, fy, theta);
        }

        // ================= note: 直接放在线上 =================

        private bool TryInline(int i, int j, int type)
        {
            var line = chart.Lines[i];
            var note = line.Notes[j];
            var np = note.Properties;
            var (hitMs, endMs, isHold, _) = _ev.NoteTiming(i, j);
            if (!IsStatic(np.Kind) && np.Kind.Keyframes.Select(k => k.Value).Append(np.Kind.InitialValue).Distinct().Count() > 1)
                Warn("note 种类动画无法导出, 按打击时刻的种类");
            if (_illegal && !IsStaticValue(np.Scale, Vec2.One)) Warn("note 缩放无法导出");
            if (_illegal && !IsStaticValue(np.Opacity, 1.0)) Warn("note 不透明度无法导出");

            if (!_rigid[i]) return false;
            if (!IsStatic(np.Position) || Math.Abs(np.Position.InitialValue.Y) > 1e-9) return false;
            if (!IsStatic(np.Rotation) || Math.Abs(Math.IEEERemainder(np.Rotation.InitialValue, 360)) > 1e-9) return false;
            if (!IsStatic(np.Speed)) return false;
            if (_illegal && !IsStaticValue(np.Scale, Vec2.One)) return false;
            double ns = np.Speed.InitialValue;
            if (isHold && Math.Abs(Math.Abs(ns) - 1) > 1e-9) return false; // 官谱 Hold 头的下落不乘 speed

            double hitT = Math.Round(ToT(hitMs));
            double holdT = isHold ? Math.Max(1, Math.Round(ToT(endMs)) - hitT) : 0;
            // 翻转按打击时刻: X 翻转 → positionX 取反, Y 翻转 → 换到线的另一侧
            var (fx, fy, _) = ChainFrame(i, hitMs);
            bool above = ns >= 0 == fy > 0;
            var official = new OfficialNote
            {
                Type = type,
                Time = hitT,
                HoldTime = holdT,
                PositionX = Math.Round(fx * np.Position.InitialValue.X / OfficialLineEvaluator.PositionXUnit, 6),
                // Hold 的长度由线速的积分决定, speed 不起作用; 同官方谱面写打击时刻的线速
                Speed = isHold ? line.Properties.Speed.Evaluate(hitMs, _time) * chart.Tempo.BpmAtMs(hitMs) / SpeedIntegrator.ReferenceBpm : Math.Abs(ns),
                FloorPosition = _mainEval[i].FloorPosition(hitT),
            };

            bool trivial = line.Start is null && line.End is null && _minSpeed[i] >= 0 && _flipConst[i]
                && (line.SpeedMode == SpeedMode.Integral || IsStatic(line.Properties.Speed));
            if (!trivial && !VerifyInline(i, j, official, above, hitMs, endMs, isHold)) return false;

            (above ? _main[i].NotesAbove : _main[i].NotesBelow).Add(official);
            return true;
        }

        /// <summary>官谱回放与预览逐刻对比 (只比较任一方在画面内的时刻)。</summary>
        private bool VerifyInline(int i, int j, OfficialNote n, bool above, double hitMs, double endMs, bool isHold)
        {
            var off = _mainEval[i];
            double endT = n.Time + n.HoldTime;
            double hitLo = Math.Min(hitMs, ToMs(n.Time)) - 0.5, hitHi = Math.Max(hitMs, ToMs(n.Time)) + 0.5;
            double endLo = Math.Min(endMs, ToMs(endT)) - 0.5;

            bool EitherOn(double T)
            {
                double ms = ToMs(T);
                bool ax = _ev.TryEvaluateNote(i, j, ms, out var st) && OnScreen(st, isHold);
                bool of = off.TryEvaluateNote(n, above, T, out var h, out var tl) && (OnScreen(h) || isHold && OnScreen(tl));
                return ax || of;
            }

            // 粗扫用逐线缓存的变换和速度积分 (这类 note 没有自己的动画, 位置可以直接算), 找到后再逐刻细找
            var cache = Cache(i);
            var np = chart.Lines[i].Notes[j].Properties;
            double ns = np.Speed.InitialValue, x = np.Position.InitialValue.X;
            bool integral = chart.Lines[i].SpeedMode == SpeedMode.Integral;
            double fHit = _ev.SpeedIntegral(i, hitMs), fEnd = _ev.SpeedIntegral(i, endMs);
            bool AxOnCoarse(int k)
            {
                double ms = cache.Ms[k];
                if (!cache.Active[k] || ms >= endMs) return false;
                double Dist(double target, double fTarget) => integral
                    ? SceneMetrics.FlowPerSecond * ns * (fTarget - cache.F[k])
                    : SceneMetrics.FlowPerBeat * cache.Speed[k] * ns * (chart.Tempo.MsToBeat(target) - chart.Tempo.MsToBeat(ms));
                double head = isHold && ms >= hitMs ? 0 : Dist(hitMs, fHit);
                var w = cache.World[k];
                if (OnScreen(w.Transform(new Vec2(x, head)))) return true;
                if (!isHold) return false;
                // 尾部在结束时刻的积分位置上 (积分模式, 以及实时模式的"不变" — 同 _ev): 打击前 = 头 + 整段积分, 按住期间 = 剩下的积分
                double tail = ms >= hitMs
                    ? SceneMetrics.FlowPerSecond * ns * (fEnd - cache.F[k])
                    : head + SceneMetrics.FlowPerSecond * ns * (fEnd - fHit);
                for (int q = 1; q <= 4; q++)
                    if (OnScreen(w.Transform(new Vec2(x, head + (tail - head) * q / 4)))) return true;
                return false;
            }

            double coarse = CoarseTicks * _step;
            double start = double.NaN;
            for (int k = 0; k < cache.Ms.Length && k * coarse <= endT; k++)
            {
                double T = k * coarse;
                if (!AxOnCoarse(k) && !(off.TryEvaluateNote(n, above, T, out var h, out var tl) && (OnScreen(h) || isHold && OnScreen(tl))))
                    continue;
                start = T;
                for (double f = Math.Max(0, T - coarse + _step); f < T; f += _step)
                    if (EitherOn(f)) { start = f; break; }
                break;
            }
            if (double.IsNaN(start)) return true;
            for (double T = start; T < endT; T += _step)
            {
                double ms = ToMs(T);
                if (ms > hitLo && ms < hitHi || ms > endLo) continue; // 打击/结束附近两边因取整可能差一点
                bool axShown = _ev.TryEvaluateNote(i, j, ms, out var st);
                bool ofShown = off.TryEvaluateNote(n, above, T, out var oh, out var ot);
                bool axOn = axShown && OnScreen(st, isHold);
                bool ofOn = ofShown && (OnScreen(oh) || isHold && OnScreen(ot));
                if (!axOn && !ofOn) continue;
                if (axShown != ofShown) return false;
                var head = st.LineWorld.Transform(st.Natural);
                if ((head - oh).Length > o.InlineTolerance) return false;
                // 尾巴: 打击前, 以及按住期间 (按住时线翻转, 身体会换到另一侧)
                if (isHold && (ms < hitLo || ms > hitHi))
                {
                    var tail = st.LineWorld.Transform(st.Natural + new Vec2(0, st.Tail - st.Head));
                    if ((tail - ot).Length > o.InlineTolerance) return false;
                }
            }
            return true;
        }

        /// <summary>判定线在粗扫网格 (每 <see cref="CoarseTicks"/> 刻) 上的变换、速度、速度积分、是否存在。</summary>
        private sealed class LineCache
        {
            public required double[] Ms;
            public required Affine2[] World;
            public required double[] Speed;
            public required double[] F;
            public required bool[] Active;
        }

        private readonly Dictionary<int, LineCache> _caches = new();

        private LineCache Cache(int i)
        {
            if (_caches.TryGetValue(i, out var c)) return c;
            double coarse = CoarseTicks * _step;
            int n = (int)Math.Floor(_endT / coarse) + 1;
            var line = chart.Lines[i];
            c = new LineCache
            {
                Ms = new double[n],
                World = new Affine2[n],
                Speed = new double[n],
                F = new double[n],
                Active = new bool[n],
            };
            for (int k = 0; k < n; k++)
            {
                double ms = ToMs(k * coarse);
                c.Ms[k] = ms;
                c.World[k] = _ev.LineWorldAt(i, ms);
                c.Speed[k] = line.Properties.Speed.Evaluate(ms, _time);
                c.F[k] = _ev.SpeedIntegral(i, ms);
                c.Active[k] = line.IsActiveAt(ms, _time);
            }
            _caches[i] = c;
            return c;
        }

        // ================= note: 载体 =================

        private CarrierNote CreateCarrier(int i, int j, int type)
        {
            var note = chart.Lines[i].Notes[j];
            var np = note.Properties;
            var (hitMs, endMs, isHold, _) = _ev.NoteTiming(i, j);
            double hitT = Math.Round(ToT(hitMs));
            var c = new CarrierNote
            {
                Line = i,
                Note = j,
                OffsetForm = _rigid[i] && _flipConst[i] && ConstantX(np.Position) is not null && IsStatic(np.Rotation)
                    && Math.Abs(Math.IEEERemainder(np.Rotation.InitialValue, 360)) < 1e-9
                    && (!_illegal || IsStaticValue(np.Scale, Vec2.One)),
                Type = type,
                HitT = hitT,
                HoldT = isHold ? Math.Max(1, Math.Round(ToT(endMs)) - hitT) : 0,
                HitMs = hitMs,
                EndMs = endMs,
                IsHold = isHold,
            };
            var (fx, fy, _) = ChainFrame(i, hitMs);
            c.LocalX = c.OffsetForm ? fx * ConstantX(np.Position)!.Value : 0;
            if (isHold && _ev.TryEvaluateNote(i, j, hitMs, out var atHit))
            {
                c.BodyLength = atHit.HoldLength / SceneMetrics.FlowPerSecond;
                // 身体朝向: 载体线角度 = 线角度 (偏移形式) 时看 Y 翻转; 完整形式的载体角度 = note 的 X 轴方向, 看变换是否镜像
                c.Below = c.OffsetForm ? atHit.Below != fy < 0 : Det(atHit.World) < 0;
            }

            double first = FirstTick(LineStartT(i), c.EndT, T => _ev.TryEvaluateNote(i, j, Math.Min(ToMs(T), endMs - Eps), out var st) && OnScreen(st, isHold));
            // 窗口至少从打击前一刻开始: 同一条载体线上, 打击时刻必须已经轮到这一段 (floorPosition 已抬到这一段的高度)
            c.StartT = Math.Max(0, Math.Min(double.IsNaN(first) ? hitT : first, hitT) - _step);
            c.StartT = Math.Floor(c.StartT / _step) * _step;
            return c;
        }

        /// <summary>按"相同线、相同打击/结束时刻"分桶, 桶内运动完全相同的合并成一组。</summary>
        private List<CarrierGroup> BuildGroups(List<CarrierNote> carriers)
        {
            var groups = new List<CarrierGroup>();
            IEnumerable<List<CarrierNote>> buckets = o.OptimizeCarriers
                ? carriers.GroupBy(c => (c.Line, c.OffsetForm, c.HitT, c.HoldT, c.IsHold, c.Below, Math.Round(c.BodyLength, 9)))
                    .Select(g => g.ToList())
                : carriers.Select(c => new List<CarrierNote> { c });
            foreach (var bucket in buckets)
            {
                ct.ThrowIfCancellationRequested();
                var head = bucket[0];
                double startT = bucket.Min(c => c.StartT);
                var bps = new List<double>();
                AddChainKeyframes(bps, head.Line);
                AddKeyframes(bps, chart.Lines[head.Line].Properties.Speed);
                AddLifetime(bps, chart.Lines[head.Line]);
                bps.Add(head.HitMs);
                foreach (var c in bucket)
                {
                    var np = chart.Lines[c.Line].Notes[c.Note].Properties;
                    AddKeyframes(bps, np.Position);
                    AddKeyframes(bps, np.Rotation);
                    AddKeyframes(bps, np.Anchor);
                    AddKeyframes(bps, np.Speed);
                    if (_illegal) AddKeyframes(bps, np.Scale);
                }
                var times = SampleTimes(startT, head.EndT, bps);
                double[] t = [.. times.Select(s => s.T)];

                var clusters = new List<(List<CarrierNote> Notes, double[] X, double[] Y, double[] R, double[] Len, bool[] Shown)>();
                foreach (var c in bucket)
                {
                    SampleCarrier(c, times, out var x, out var y, out var r, out var len, out var shown);
                    var match = clusters.FindIndex(k => Same(k.X, x) && Same(k.Y, y) && Same(k.R, r) && Same(k.Len, len) && k.Shown.AsSpan().SequenceEqual(shown));
                    if (match >= 0) clusters[match].Notes.Add(c);
                    else clusters.Add(([c], x, y, r, len, shown));
                    Advance();
                }
                foreach (var k in clusters)
                {
                    double s = k.Notes.Min(c => c.StartT);
                    int from = Array.FindIndex(t, v => v >= s - 1e-6);
                    groups.Add(new CarrierGroup
                    {
                        Notes = k.Notes,
                        StartT = t[from],
                        EndT = head.EndT,
                        HitT = head.HitT,
                        IsHold = head.IsHold,
                        BodyLength = head.BodyLength,
                        T = t[from..],
                        X = k.X[from..],
                        Y = k.Y[from..],
                        R = k.R[from..],
                        Len = k.Len[from..],
                        Shown = k.Shown[from..],
                    });
                }
            }
            return groups;
        }

        private void SampleCarrier(CarrierNote c, List<SampleAt> times, out double[] x, out double[] y, out double[] r, out double[] len, out bool[] shown)
        {
            int n = times.Count;
            x = new double[n];
            y = new double[n];
            r = new double[n];
            len = new double[n];
            shown = new bool[n];
            var np = chart.Lines[c.Line].Notes[c.Note].Properties;
            double prevRot = double.NaN;
            for (int k = 0; k < n; k++)
            {
                // 打击 (结束) 时刻按 T 取整后可能比预览略晚, 这段时间里保持最后的样子
                double ms = Math.Min(times[k].Ms, c.EndMs - Eps);
                if (!_ev.TryEvaluateNote(c.Line, c.Note, ms, out var st)) continue;
                shown[k] = true;
                Vec2 origin;
                double rot;
                if (c.OffsetForm)
                {
                    origin = st.LineWorld.Transform(new Vec2(0, st.Natural.Y));
                    rot = ChainRotation(c.Line, ms);
                }
                else
                {
                    var m = st.World;
                    origin = new Vec2(m.M31, m.M32);
                    if (_rigid[c.Line] && (!_illegal || IsStaticValue(np.Scale, Vec2.One)))
                    {
                        // note 的 X 轴方向: 线翻转 S·R(Θ) 下 note 自己的角度在镜像时取反, X 翻转再转 180°
                        var (fx, fy, theta) = ChainFrame(c.Line, ms);
                        rot = theta + fx * fy * np.Rotation.Evaluate(ms, _time) + (fx < 0 ? 180 : 0);
                    }
                    else rot = Unwrap(AxisAngle(m), ref prevRot);
                    // Hold 放在载体线的哪一侧按打击时刻定; 之后身体朝向 (变换是否镜像) 变了就把载体线转 180°, 身体仍朝正确的方向
                    if (c.IsHold && Det(m) < 0 != c.Below) rot += 180;
                }
                x[k] = ScreenX(origin.X);
                y[k] = ScreenY(origin.Y);
                r[k] = rot;
                len[k] = c.IsHold ? st.HoldLength / SceneMetrics.FlowPerSecond : 0;
            }
        }

        private static bool Same(double[] a, double[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(a[i] - b[i]) > 1e-9) return false;
            return true;
        }

        /// <summary>区间调度: 按开始时间排序, 能接在某条线后面 (留 1 刻抬高 floorPosition) 就复用, 否则新开一条。</summary>
        private List<List<CarrierGroup>> Schedule(List<CarrierGroup> groups)
        {
            var lines = new List<List<CarrierGroup>>();
            if (!o.OptimizeCarriers)
            {
                lines.AddRange(groups.Select(g => new List<CarrierGroup> { g }));
                return lines;
            }
            var free = new PriorityQueue<int, double>();
            foreach (var g in groups.OrderBy(g => g.StartT).ThenBy(g => g.EndT))
            {
                if (free.TryPeek(out int li, out double end) && end + _step <= g.StartT + 1e-6)
                {
                    free.Dequeue();
                    lines[li].Add(g);
                }
                else
                {
                    li = lines.Count;
                    lines.Add([g]);
                }
                free.Enqueue(li, g.EndT);
            }
            return lines;
        }

        private OfficialJudgeLine BuildCarrierLine(List<CarrierGroup> seq)
        {
            var t = new List<double>();
            var x = new List<double>();
            var y = new List<double>();
            var r = new List<double>();
            void Add(double T, double vx, double vy, double vr)
            {
                t.Add(T);
                x.Add(vx);
                y.Add(vy);
                r.Add(vr);
            }
            void Park(double T) => Add(T, ParkX, ParkY, 0);

            foreach (var g in seq)
            {
                if (t.Count == 0 || t[^1] < g.StartT) Park(g.StartT);
                bool prevShown = false;
                for (int k = 0; k < g.T.Length; k++)
                {
                    if (g.Shown[k])
                    {
                        if (!prevShown) Park(g.T[k]);
                        Add(g.T[k], g.X[k], g.Y[k], g.R[k]);
                        prevShown = true;
                    }
                    else
                    {
                        if (prevShown) Add(g.T[k], x[^1], y[^1], r[^1]);
                        Park(g.T[k]);
                        prevShown = false;
                    }
                }
                if (prevShown) Park(g.EndT);
            }

            // 速度: 平时为 0 (note 停在线上); 两段之间 1 刻内抬高 LevelGap;
            // Hold 按住期间按官谱规则 (尾部在结束时刻的 floorPosition 上) 逐刻烘焙: floorPosition(T) - floorPosition(打击) = 打击时的长度 - T 时剩下的长度
            var changes = new List<(double T, double V)> { (0, 0) };
            double burst = LevelGap / (_step * _secPerT);
            for (int k = 0; k < seq.Count; k++)
            {
                var g = seq[k];
                if (k > 0)
                {
                    double prevEnd = seq[k - 1].EndT;
                    changes.Add((prevEnd, burst));
                    changes.Add((prevEnd + _step, 0));
                }
                if (g.IsHold && g.BodyLength > 0) AddHoldSpeed(changes, g);
            }
            var speed = new List<OfficialSpeedEvent>();
            foreach (var (T, V) in changes)
            {
                if (speed.Count > 0 && T <= speed[^1].StartTime + 1e-9) { speed[^1].Value = V; continue; }
                if (speed.Count > 0 && speed[^1].Value == V) continue;
                speed.Add(new OfficialSpeedEvent { StartTime = T, Value = V });
            }
            double fp = 0;
            for (int k = 0; k < speed.Count; k++)
            {
                speed[k].EndTime = k + 1 < speed.Count ? speed[k + 1].StartTime : EventEnd;
                speed[k].FloorPosition = fp;
                if (k + 1 < speed.Count) fp += speed[k].Value * (speed[k].EndTime - speed[k].StartTime) * _secPerT;
            }

            var line = new OfficialJudgeLine
            {
                Bpm = _bpm,
                SpeedEvents = speed,
                JudgeLineMoveEvents = MoveEvents(t, x, y),
                JudgeLineRotateEvents = ValueEvents(t, r, o.RotationTolerance, 5),
                JudgeLineDisappearEvents = [new OfficialValueEvent { StartTime = EventStart, EndTime = EventEnd, Start = 0, End = 0 }],
            };
            var eval = new OfficialLineEvaluator(line);
            foreach (var g in seq)
            {
                foreach (var c in g.Notes)
                {
                    var n = new OfficialNote
                    {
                        Type = c.Type,
                        Time = c.HitT,
                        HoldTime = c.HoldT,
                        PositionX = Math.Round(c.LocalX / OfficialLineEvaluator.PositionXUnit, 6),
                        // Hold 的长度由速度积分决定, speed 不起作用; 同官方谱面写打击时刻的线速
                        Speed = c.IsHold ? eval.Speed(c.HitT) : 1,
                        FloorPosition = eval.FloorPosition(c.HitT),
                    };
                    (c.IsHold && c.Below ? line.NotesBelow : line.NotesAbove).Add(n);
                }
            }
            line.NotesAbove.Sort((a, b) => a.Time.CompareTo(b.Time));
            line.NotesBelow.Sort((a, b) => a.Time.CompareTo(b.Time));
            return line;
        }

        /// <summary>
        /// 载体线上 Hold 按住期间 [打击, 结束] 的速度: 由预览里逐刻剩下的长度得到 floorPosition (结束时正好比打击时高出整段长度),
        /// 再压成分段常值。打击前载体线速度为 0, 所以打击前的长度就是整段长度。
        /// </summary>
        private void AddHoldSpeed(List<(double T, double V)> changes, CarrierGroup g)
        {
            var t = new List<double> { g.HitT };
            var f = new List<double> { 0 };
            for (int k = 0; k < g.T.Length; k++)
            {
                double T = g.T[k];
                if (T <= t[^1] + 1e-9 || T >= g.EndT - 1e-9 || !g.Shown[k]) continue;
                t.Add(T);
                f.Add(g.BodyLength - g.Len[k]);
            }
            t.Add(g.EndT);
            f.Add(g.BodyLength);
            foreach (var s in LinearEventFitter.Fit(t, f, o.FloorPositionTolerance))
                changes.Add((t[s.From], (f[s.To] - f[s.From]) / ((t[s.To] - t[s.From]) * _secPerT)));
            changes.Add((g.EndT, 0));
        }

        // ================= 事件 =================

        private List<OfficialMoveEvent> MoveEvents(List<double> t, List<double> x, List<double> y)
        {
            t = [.. t];
            x = [.. x];
            y = [.. y];
            Dedupe(t, x, y, o.PositionTolerance);
            var events = new List<OfficialMoveEvent>();
            if (t.Count == 0) return events;
            if (t.Count > 1)
            {
                foreach (var s in LinearEventFitter.Fit(t, [x, y], [o.PositionTolerance, o.PositionTolerance]))
                {
                    events.Add(new OfficialMoveEvent
                    {
                        StartTime = RoundT(t[s.From]), EndTime = RoundT(t[s.To]),
                        Start = Math.Round(x[s.From], 7), End = Math.Round(x[s.To], 7),
                        Start2 = Math.Round(y[s.From], 7), End2 = Math.Round(y[s.To], 7),
                    });
                }
            }
            static bool Const(OfficialMoveEvent e) => e.Start == e.End && e.Start2 == e.End2;
            double fx = Math.Round(x[0], 7), fy = Math.Round(y[0], 7);
            if (events.Count > 0 && Const(events[0]) && events[0].Start == fx && events[0].Start2 == fy) events[0].StartTime = EventStart;
            else events.Insert(0, new OfficialMoveEvent { StartTime = EventStart, EndTime = events.Count > 0 ? events[0].StartTime : RoundT(t[0]), Start = fx, End = fx, Start2 = fy, End2 = fy });
            double lx = Math.Round(x[^1], 7), ly = Math.Round(y[^1], 7);
            var last = events[^1];
            if (Const(last) && last.End == lx && last.End2 == ly) last.EndTime = EventEnd;
            else events.Add(new OfficialMoveEvent { StartTime = last.EndTime, EndTime = EventEnd, Start = lx, End = lx, Start2 = ly, End2 = ly });
            return events;
        }

        private static List<OfficialValueEvent> ValueEvents(List<double> t, List<double> v, double tolerance, int digits)
        {
            t = [.. t];
            v = [.. v];
            Dedupe(t, v, null, tolerance);
            var events = new List<OfficialValueEvent>();
            if (t.Count == 0) return events;
            if (t.Count > 1)
            {
                foreach (var s in LinearEventFitter.Fit(t, v, tolerance))
                {
                    events.Add(new OfficialValueEvent
                    {
                        StartTime = RoundT(t[s.From]), EndTime = RoundT(t[s.To]),
                        Start = Math.Round(v[s.From], digits), End = Math.Round(v[s.To], digits),
                    });
                }
            }
            double first = Math.Round(v[0], digits), lastV = Math.Round(v[^1], digits);
            if (events.Count > 0 && events[0].Start == events[0].End && events[0].Start == first) events[0].StartTime = EventStart;
            else events.Insert(0, new OfficialValueEvent { StartTime = EventStart, EndTime = events.Count > 0 ? events[0].StartTime : RoundT(t[0]), Start = first, End = first });
            var last = events[^1];
            if (last.Start == last.End && last.End == lastV) last.EndTime = EventEnd;
            else events.Add(new OfficialValueEvent { StartTime = last.EndTime, EndTime = EventEnd, Start = lastV, End = lastV });
            return events;
        }

        /// <summary>由逐刻的 floorPosition 得到分段常值的速度事件 (段端点上 floorPosition 精确)。</summary>
        private List<OfficialSpeedEvent> SpeedEventsFromFloor(List<double> t, List<double> fp, double tailSpeed)
        {
            var events = new List<OfficialSpeedEvent>();
            if (t.Count < 2)
            {
                events.Add(new OfficialSpeedEvent { StartTime = 0, EndTime = EventEnd, Value = tailSpeed, FloorPosition = 0 });
                return events;
            }
            foreach (var s in LinearEventFitter.Fit(t, fp, o.FloorPositionTolerance))
            {
                double value = (fp[s.To] - fp[s.From]) / ((t[s.To] - t[s.From]) * _secPerT);
                if (events.Count > 0 && Math.Abs(events[^1].Value - value) < 1e-12)
                {
                    events[^1].EndTime = t[s.To];
                    continue;
                }
                events.Add(new OfficialSpeedEvent { StartTime = t[s.From], EndTime = t[s.To], Value = value, FloorPosition = fp[s.From] });
            }
            events[^1].EndTime = EventEnd;
            return events;
        }

        /// <summary>
        /// 合并时间相同且数值几乎相同的采样 (不是真正的跳变, 例如关键帧处的左极限), 保留后一个 (右值)。
        /// </summary>
        private static void Dedupe(List<double> t, List<double> a, List<double>? b, double tolerance)
        {
            double eps = tolerance * 0.01;
            int w = 0;
            for (int k = 0; k < t.Count; k++)
            {
                bool same = w > 0 && t[k] <= t[w - 1] + 1e-9 && Math.Abs(a[k] - a[w - 1]) <= eps
                    && (b is null || Math.Abs(b[k] - b[w - 1]) <= eps);
                if (!same) w++;
                t[w - 1] = t[k];
                a[w - 1] = a[k];
                if (b is not null) b[w - 1] = b[k];
            }
            t.RemoveRange(w, t.Count - w);
            a.RemoveRange(w, a.Count - w);
            b?.RemoveRange(w, b.Count - w);
        }

        // ================= 采样 =================

        /// <summary>
        /// [fromT, toT] 内的采样时刻: 每刻一个, 加上断点 (关键帧、存在区间端点) 的左极限和右值。
        /// 网格点与断点太近时让位给断点, 免得出现极短的事件。
        /// </summary>
        private List<SampleAt> SampleTimes(double fromT, double toT, List<double> breakMs)
        {
            var bps = breakMs.Where(double.IsFinite).Select(ms => ToT(ms))
                .Where(T => T > fromT + 1e-3 && T < toT - 1e-3).Order().ToList();
            var list = new List<SampleAt>();
            int bi = 0;
            double lastBp = double.NegativeInfinity;
            void EmitBreakpointsBefore(double T)
            {
                for (; bi < bps.Count && bps[bi] < T - 1e-3; bi++)
                {
                    if (bps[bi] - lastBp < 1e-3) continue;
                    double ms = ToMs(bps[bi]);
                    list.Add(new SampleAt(bps[bi], ms - Eps));
                    list.Add(new SampleAt(bps[bi], ms));
                    lastBp = bps[bi];
                }
            }
            bool NearBreakpoint(double T) =>
                Math.Abs(T - lastBp) < 1e-3 || (bi < bps.Count && Math.Abs(bps[bi] - T) < 1e-3);

            list.Add(new SampleAt(fromT, ToMs(fromT)));
            for (double g = (Math.Floor(fromT / _step) + 1) * _step; g < toT - 1e-3; g += _step)
            {
                EmitBreakpointsBefore(g);
                if (!NearBreakpoint(g)) list.Add(new SampleAt(g, ToMs(g)));
            }
            EmitBreakpointsBefore(toT);
            if (toT > fromT) list.Add(new SampleAt(toT, ToMs(toT)));
            return list;
        }

        /// <summary>从 <paramref name="fromT"/> 起第一个满足条件的刻 (先粗扫再细找); 没有返回 NaN。</summary>
        private double FirstTick(double fromT, double toT, Func<double, bool> on)
        {
            double coarse = CoarseTicks * _step;
            fromT = Math.Floor(fromT / _step) * _step;
            double prev = fromT;
            for (double T = fromT; T <= toT; T += coarse)
            {
                if (on(T))
                {
                    for (double f = Math.Max(fromT, prev + _step); f < T; f += _step)
                        if (on(f)) return f;
                    return T;
                }
                prev = T;
            }
            return double.NaN;
        }

        private double LineStartT(int i) =>
            chart.Lines[i].Start is { } s ? Math.Max(0, ToT(_time.ToMs(s))) : 0;

        private static bool OnScreen(Vec2 p) =>
            Math.Abs(p.X) <= SceneMetrics.Width / 2 + ScreenMargin && Math.Abs(p.Y) <= SceneMetrics.Height / 2 + ScreenMargin;

        /// <summary>note (Hold 含身体) 是否有一部分在画面内。</summary>
        private static bool OnScreen(in NoteState st, bool hold)
        {
            var w = st.LineWorld;
            if (OnScreen(w.Transform(st.Local.Transform(Vec2.Zero)))) return true;
            if (!hold) return false;
            for (int k = 1; k <= 4; k++)
                if (OnScreen(w.Transform(st.Local.Transform(new Vec2(0, st.HoldLength * k / 4))))) return true;
            return false;
        }

        // ================= 工具 =================

        private double ToT(double ms) => ms / _msPerT;

        private double ToMs(double t) => t * _msPerT;

        private static double RoundT(double t) => Math.Round(t, 4);

        private static double ScreenX(double worldX) => worldX / SceneMetrics.Width + 0.5;

        private static double ScreenY(double worldY) => worldY / SceneMetrics.Height + 0.5;

        private static double AxisAngle(Affine2 m) => Math.Atan2(m.M12, m.M11) * (180 / Math.PI);

        /// <summary>线性部分的行列式 (负 = 镜像)。</summary>
        private static double Det(Affine2 m) => m.M11 * m.M22 - m.M12 * m.M21;

        /// <summary>把 atan2 的角度接到上一个采样附近 (去掉 ±180° 的折返)。</summary>
        private static double Unwrap(double raw, ref double prev)
        {
            if (!double.IsNaN(prev)) raw = prev + Math.IEEERemainder(raw - prev, 360);
            prev = raw;
            return raw;
        }

        private int NoteType(Note note, bool isHold)
        {
            if (isHold) return 3;
            var kind = note.JudgedKind(_time);
            if (kind != NoteKind.Hold) return (int)kind;
            Warn("没有结束时间的 Hold 按 Tap 导出");
            return (int)NoteKind.Tap;
        }

        /// <summary>横坐标恒定 (只有 Y 在动) 时返回它。</summary>
        private static double? ConstantX(AnimatedProperty<Vec2> p)
        {
            if (p.HasActiveExpression || p.HasKeyframeExpressions) return null;
            if (!p.IsAnimated) return p.InitialValue.X;
            double x = p.Keyframes[0].Value.X;
            // 两端值相同的公式缓动在 X 相同的关键帧之间也会动 (幅度 k)
            if (p.Keyframes.Any(k => k.Easing is MathEasing { HasFlatEnds: true })) return null;
            return p.Keyframes.All(k => k.Value.X == x && k.ValueIn.X == x) ? x : null;
        }

        private static bool IsStatic(IAnimatedProperty p) =>
            !p.IsAnimated && !(p is IExpressionTarget e && e.ExpressionEnabled && e.ExpressionBinding is not null);

        private static bool IsStaticValue<T>(AnimatedProperty<T> p, T value) where T : struct =>
            IsStatic(p) && EqualityComparer<T>.Default.Equals(p.InitialValue, value);

        private void AddChainKeyframes(List<double> bps, int i)
        {
            foreach (int c in _chains[i])
            {
                var p = chart.Lines[c].Properties;
                AddKeyframes(bps, p.Anchor);
                AddKeyframes(bps, p.Position);
                AddKeyframes(bps, p.Rotation);
                AddKeyframes(bps, p.Scale); // 合法模式下的翻转也是跳变
            }
        }

        private void AddKeyframes(List<double> bps, IAnimatedProperty p)
        {
            if (!p.IsAnimated) return;
            bps.AddRange(p.ResolveSorted(_time).Times);
        }

        private void AddLifetime(List<double> bps, JudgeLine line)
        {
            if (line.Start is { } s) bps.Add(_time.ToMs(s));
            if (line.End is { } e) bps.Add(_time.ToMs(e));
        }

        private void Warn(string message) => _warnings[message] = _warnings.GetValueOrDefault(message) + 1;

        private void Advance(long units = 1)
        {
            _done += units;
            Report(_message);
        }

        private void Report(string message, bool force = false, double? fraction = null)
        {
            _message = message;
            if (progress is null) return;
            double f = fraction ?? Math.Clamp((double)_done / _total, 0, 0.99);
            if (!force && f - _lastReported < 0.005) return;
            _lastReported = f;
            progress.Report(new OfficialExportProgress(f, message));
        }
    }
}
