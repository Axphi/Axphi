using System.IO.Compression;
using System.Text.Json.Nodes;
using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.IO.Legacy;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.IO;

[TestClass]
public sealed class LegacyAxpImporterTests
{
    // ---------------- 旧版 JSON 的构造 (PascalCase, Vector = {X, Y}, 枚举是数字) ----------------

    private static JsonObject V(double x, double y) => new() { ["X"] = x, ["Y"] = y };

    private static JsonObject Bez(double x1, double y1, double x2, double y2) => new() { ["X1"] = x1, ["Y1"] = y1, ["X2"] = x2, ["Y2"] = y2 };

    private static JsonObject Kf(int time, JsonNode? value, bool freeze = false, JsonObject? easing = null) => new()
    {
        ["Time"] = time,
        ["Easing"] = easing ?? Bez(0.5, 0.5, 0.5, 0.5),
        ["IsFreezeKeyframe"] = freeze,
        ["Value"] = value,
    };

    private static JsonObject Prop(JsonNode init, JsonArray? keys = null, string? expr = null, bool exprOn = true) => new()
    {
        ["InitialValue"] = init,
        ["ExpressionEnabled"] = expr is not null && exprOn,
        ["ExpressionText"] = expr ?? "",
        ["KeyFrames"] = keys ?? [],
    };

    private static JsonObject Props(JsonObject? anchor = null, JsonObject? offset = null, JsonObject? scale = null, JsonObject? rotation = null, JsonObject? opacity = null) => new()
    {
        ["Anchor"] = anchor ?? Prop(V(0, 0)),
        ["Offset"] = offset ?? Prop(V(0, 0)),
        ["Scale"] = scale ?? Prop(V(1, 1)),
        ["Rotation"] = rotation ?? Prop(0),
        ["Opacity"] = opacity ?? Prop(100),
    };

    private static JsonObject Line(string id, string? parent = null, JsonObject? props = null, JsonArray? notes = null, double speed = 1,
        JsonArray? speedKeys = null, string speedMode = "Realtime", int start = 0, int duration = 7680, string name = "") => new()
    {
        ["ID"] = id,
        ["ParentLineId"] = parent,
        ["Name"] = name,
        ["InitialSpeed"] = speed,
        ["SpeedKeyFrames"] = speedKeys ?? [],
        ["SpeedExpressionEnabled"] = false,
        ["SpeedExpressionText"] = "",
        ["SpeedMode"] = speedMode,
        ["StartTick"] = start,
        ["DurationTicks"] = duration,
        ["AnimatableProperties"] = props ?? Props(),
        ["Notes"] = notes ?? [],
    };

    private static JsonObject NoteJson(int hit, int kind = 0, double? customSpeed = null, int holdDuration = 128, JsonObject? props = null, JsonArray? kindKeys = null) => new()
    {
        ["ID"] = Guid.NewGuid().ToString(),
        ["Name"] = "",
        ["InitialKind"] = kind,
        ["KindKeyFrames"] = kindKeys ?? [],
        ["HitTime"] = hit,
        ["HoldDuration"] = holdDuration,
        ["CustomSpeed"] = customSpeed,
        ["AnimatableProperties"] = props ?? Props(),
    };

    private static string ChartJson(JsonArray lines, double bpm = 120, JsonArray? bpmKeys = null, int direction = 1, int duration = 9600, Action<JsonObject>? extra = null)
    {
        var o = new JsonObject
        {
            ["Duration"] = duration,
            ["SoneName"] = "",
            ["Rank"] = 0,
            ["CustomRank"] = null,
            ["Level"] = 0,
            ["Composer"] = "",
            ["Charter"] = "",
            ["Illustrator"] = "",
            ["InitialBpm"] = bpm,
            ["BpmKeyFrames"] = bpmKeys ?? [],
            ["JudgementLines"] = lines,
            ["KeyFrameEasingDirection"] = direction,
        };
        extra?.Invoke(o);
        o["formatVersion"] = "1.0"; // 旧版的字段, 写在最后
        return o.ToJsonString();
    }

    private static string MetaJson(int offsetTicks = 0, double volume = 100, int total = 9600, int wsStart = 0, int wsEnd = 9600) => new JsonObject
    {
        ["AudioOffsetTicks"] = offsetTicks,
        ["AudioVolume"] = volume,
        ["PlayheadTimeSeconds"] = 1.5,
        ["CurrentHorizontalScrollOffset"] = 12,
        ["ZoomScale"] = 3,
        ["TotalDurationTicks"] = total,
        ["WorkspaceStartTick"] = wsStart,
        ["WorkspaceEndTick"] = wsEnd,
        ["IsAudioTrackExpanded"] = true,
        ["IsAudioTrackLocked"] = true,
        ["PlaybackSpeed"] = 0.5,
        ["BackgroundDimOpacity"] = 0.8,
        ["PreserveAudioPitch"] = false,
    }.ToJsonString();

    private static double Ms(Chart c, double tick) => c.Time.ToMs(TimeRef.Beat(tick / 32));

    // ---------------- 旧版的画面数学 (WPF 行向量矩阵, 屏幕 Y 向下), 用来算期望值 ----------------

    // WPF RotateTransform(θ) 的矩阵是 (c, s, -s, c), 数值上与 Affine2.Rotation(θ) 相同 (只是在 Y 向下的屏幕上看是顺时针)
    private static Affine2 WpfRotate(double deg) => Affine2.Rotation(deg);
    private static Affine2 T(double x, double y) => Affine2.Translation(x, y);

    // ---------------- 测试 ----------------

    [TestMethod]
    public void UnitsAndSigns_LineAsIs_NoteYAndAngleFlipped()
    {
        var note = NoteJson(64, customSpeed: 2, props: Props(anchor: Prop(V(0.2, 0.1)), offset: Prop(V(1, 0.5)), rotation: Prop(10)));
        var line = Line("a", props: Props(anchor: Prop(V(0.5, 0)), offset: Prop(V(1, 2)), rotation: Prop(30), opacity: Prop(50)), notes: [note], speed: 1.5);
        var r = LegacyAxpImporter.ImportJson(ChartJson([line]), MetaJson());
        var chart = r.Project.Chart;
        var l = chart.Lines[0];
        Assert.AreEqual(new Vec2(1, 2), l.Properties.Position.InitialValue);
        Assert.AreEqual(new Vec2(0.5, 0), l.Properties.Anchor.InitialValue);
        Assert.AreEqual(30, l.Properties.Rotation.InitialValue);
        Assert.AreEqual(0.5, l.Properties.Opacity.InitialValue);
        Assert.AreEqual(1.5, l.Properties.Speed.InitialValue);
        Assert.AreEqual(SpeedMode.Realtime, l.SpeedMode);
        Assert.AreEqual("判定线 1", l.Name); // 旧版名字为空
        var n = l.Notes[0];
        Assert.AreEqual(new Vec2(1, -0.5), n.Properties.Position.InitialValue);
        Assert.AreEqual(new Vec2(0.2, -0.1), n.Properties.Anchor.InitialValue);
        Assert.AreEqual(-10, n.Properties.Rotation.InitialValue);
        Assert.AreEqual(2, n.Properties.Speed.InitialValue);
        Assert.AreEqual(TimeRef.Beat(2), n.HitTime);
        Assert.AreEqual(NoteAnchorMode.Self, n.AnchorMode);
        Assert.IsFalse(chart.IsIllegalMode);

        // 旧版 ChartRenderer: note 中心 = 0·[T(-a) R(rot) T(a) T(o.x, o.y - 距离)] · [T(-pa) R(-lineRot) T(pa) T(off.x, -off.y)], pa = (ax, -ay)
        double tick = 32, dist = 5.4 * 1.5 * 2 * (1.0 - 0.5);
        var noteM = T(-0.2, -0.1) * WpfRotate(10) * T(0.2, 0.1) * T(1, 0.5 - dist);
        var lineM = T(-0.5, 0) * WpfRotate(-30) * T(0.5, 0) * T(1, -2);
        var screen = (noteM * lineM).Transform(Vec2.Zero);
        var expected = new Vec2(screen.X, -screen.Y);

        var eval = new SceneEvaluator(chart);
        Assert.IsTrue(eval.TryEvaluateNote(0, 0, Ms(chart, tick), out var st));
        var actual = st.World.Transform(Vec2.Zero);
        Assert.AreEqual(expected.X, actual.X, 1e-9);
        Assert.AreEqual(expected.Y, actual.Y, 1e-9);
    }

    [TestMethod]
    public void Easing_BezierAndFreeze_ToNext()
    {
        var keys = new JsonArray
        {
            Kf(0, 0, easing: Bez(0.42, 0, 1, 1)),
            Kf(32, 10, freeze: true),
            Kf(64, 20),
            Kf(96, 30),
        };
        var chart = LegacyAxpImporter.ImportJson(ChartJson([Line("a", props: Props(rotation: Prop(0, keys)))])).Project.Chart;
        var rot = chart.Lines[0].Properties.Rotation;
        Assert.AreEqual(EasingDirection.ToNext, chart.EasingDirection);
        Assert.AreEqual(new BezierEasing(0.42, 0, 1, 1), rot.Keyframes[0].Easing);
        Assert.AreEqual(Easing.Hold, rot.Keyframes[1].Easing);
        Assert.AreEqual(Easing.Linear, rot.Keyframes[2].Easing); // 旧版默认 (0.5, 0.5, 0.5, 0.5) 就是线性
        Assert.AreEqual(10 * new BezierEasing(0.42, 0, 1, 1).Evaluate(0.5), rot.Evaluate(Ms(chart, 16), chart.Time), 1e-12);
        Assert.AreEqual(10, rot.Evaluate(Ms(chart, 48), chart.Time), 1e-12);  // 定格
        Assert.AreEqual(25, rot.Evaluate(Ms(chart, 80), chart.Time), 1e-12);
        Assert.AreEqual(0, rot.Evaluate(Ms(chart, -10), chart.Time));          // 第一个之前取第一个
        Assert.AreEqual(30, rot.Evaluate(Ms(chart, 200), chart.Time));
    }

    [TestMethod]
    public void Easing_FromLast_FreezeMovesToNextKeyframe()
    {
        var keys = new JsonArray
        {
            Kf(0, 0),
            Kf(32, 10, freeze: true, easing: Bez(0.42, 0, 1, 1)), // FromLast: 这个缓动作用于 0→32
            Kf(64, 20, easing: Bez(0, 0, 0.58, 1)),                // 32→64 被上一个定格盖掉
        };
        var chart = LegacyAxpImporter.ImportJson(ChartJson([Line("a", props: Props(rotation: Prop(0, keys)))], direction: 0)).Project.Chart;
        var rot = chart.Lines[0].Properties.Rotation;
        Assert.AreEqual(EasingDirection.FromPrevious, chart.EasingDirection);
        Assert.AreEqual(Easing.Hold, rot.Keyframes[2].Easing);
        Assert.AreEqual(10 * new BezierEasing(0.42, 0, 1, 1).Evaluate(0.5), rot.Evaluate(Ms(chart, 16), chart.Time), 1e-12);
        Assert.AreEqual(10, rot.Evaluate(Ms(chart, 48), chart.Time), 1e-12);
        Assert.AreEqual(20, rot.Evaluate(Ms(chart, 64), chart.Time), 1e-12);
    }

    [TestMethod]
    public void SameTimeKeyframes_BecomeSplitKeyframe()
    {
        var keys = new JsonArray { Kf(0, 0), Kf(32, 10), Kf(32, -10), Kf(64, 0) };
        var chart = LegacyAxpImporter.ImportJson(ChartJson([Line("a", props: Props(rotation: Prop(0, keys)))])).Project.Chart;
        var rot = chart.Lines[0].Properties.Rotation;
        Assert.HasCount(3, rot.Keyframes);
        Assert.AreEqual(5, rot.Evaluate(Ms(chart, 16), chart.Time), 1e-12);   // 趋近第一个的值
        Assert.AreEqual(-10, rot.Evaluate(Ms(chart, 32), chart.Time), 1e-12); // 之后用最后一个的值
        Assert.AreEqual(-5, rot.Evaluate(Ms(chart, 48), chart.Time), 1e-12);
    }

    [TestMethod]
    public void ParentAndLifetime()
    {
        var parent = Line("p", props: Props(offset: Prop(V(2, 0)), rotation: Prop(90)), start: 32, duration: 64);
        var child = Line("c", parent: "p", props: Props(offset: Prop(V(1, 0))), duration: 100000);
        var self = Line("s", parent: "s");
        var orphan = Line("o", parent: "missing");
        var r = LegacyAxpImporter.ImportJson(ChartJson([parent, child, self, orphan]));
        var chart = r.Project.Chart;
        Assert.AreEqual("p", chart.Lines[1].ParentId);
        Assert.IsNull(chart.Lines[2].ParentId);
        Assert.IsNull(chart.Lines[3].ParentId);
        Assert.IsTrue(r.Warnings.Any(w => w.Contains("父线不存在")));

        Assert.AreEqual(TimeRef.Beat(1), chart.Lines[0].Start);
        Assert.AreEqual(TimeRef.Beat(3), chart.Lines[0].End);
        Assert.IsNull(chart.Lines[1].Start);
        Assert.IsNull(chart.Lines[1].End); // 超过谱面结尾
        Assert.IsFalse(chart.Lines[0].IsActiveAt(Ms(chart, 31), chart.Time));
        Assert.IsTrue(chart.Lines[0].IsActiveAt(Ms(chart, 50), chart.Time));
        Assert.IsFalse(chart.Lines[0].IsActiveAt(Ms(chart, 97), chart.Time));

        // 子线继承父线的完整变换 (父线不在存在区间内也继承)
        var world = new SceneEvaluator(chart).LineWorldAt(1, Ms(chart, 0)).Transform(Vec2.Zero);
        Assert.AreEqual(2, world.X, 1e-12);
        Assert.AreEqual(1, world.Y, 1e-12);
    }

    [TestMethod]
    public void Notes_KindsHoldAndKindKeyframes()
    {
        var notes = new JsonArray
        {
            NoteJson(32, kind: 0),
            NoteJson(64, kind: 1, holdDuration: 48),
            NoteJson(96, kind: 2),
            NoteJson(128, kind: 3, kindKeys: [Kf(100, 1), Kf(120, 0)]),
        };
        var chart = LegacyAxpImporter.ImportJson(ChartJson([Line("a", notes: notes, speedMode: "Integral")])).Project.Chart;
        var l = chart.Lines[0];
        Assert.AreEqual(SpeedMode.Integral, l.SpeedMode);
        Assert.AreEqual(NoteKind.Tap, l.Notes[0].Properties.Kind.InitialValue);
        Assert.IsNull(l.Notes[0].HoldEnd);
        Assert.AreEqual(NoteKind.Hold, l.Notes[1].Properties.Kind.InitialValue);
        Assert.AreEqual(TimeRef.Beat(2), l.Notes[1].HitTime);
        Assert.AreEqual(TimeRef.Beat(3.5), l.Notes[1].HoldEnd);
        Assert.AreEqual(NoteKind.Drag, l.Notes[2].Properties.Kind.InitialValue);
        var kinds = l.Notes[3].Properties.Kind;
        Assert.AreEqual(NoteKind.Flick, kinds.InitialValue);
        Assert.HasCount(2, kinds.Keyframes);
        Assert.AreEqual(Easing.Hold, kinds.Keyframes[0].Easing);
        Assert.AreEqual(NoteKind.Hold, kinds.Evaluate(Ms(chart, 50), chart.Time));  // 第一个之前取第一个
        Assert.AreEqual(NoteKind.Tap, l.Notes[3].JudgedKind(chart.Time));
        Assert.IsNotNull(l.Notes[3].HoldEnd); // 可能变成 Hold, 保留时长
    }

    [TestMethod]
    public void Speed_RealtimeUsesCurrentSpeed_KeyframesInterpolate()
    {
        var keys = new JsonArray { Kf(0, 1), Kf(64, 3) };
        var chart = LegacyAxpImporter.ImportJson(ChartJson([Line("a", notes: [NoteJson(128)], speedKeys: keys)])).Project.Chart;
        Assert.HasCount(2, chart.Lines[0].Properties.Speed.Keyframes);
        var eval = new SceneEvaluator(chart);
        // tick 32 = 0.5 秒, 打击在 2 秒, 当前速度 2: 旧版距离 = 5.4 × 2 × 1.5
        Assert.IsTrue(eval.TryEvaluateNote(0, 0, Ms(chart, 32), out var st));
        Assert.AreEqual(5.4 * 2 * 1.5, st.Head, 1e-9);
    }

    [TestMethod]
    public void BpmChanges_FollowOldTimingQuirk_AndAudioOffset()
    {
        // 旧版 TimeTickConverter: 有 BPM 关键帧时从第一个关键帧的值 (150) 开始, 忽略 InitialBpm (120)
        var bpm = new JsonArray { Kf(64, 150), Kf(128, 60) };
        var r = LegacyAxpImporter.ImportJson(ChartJson([Line("a")], bpm: 120, bpmKeys: bpm), MetaJson(offsetTicks: 160, volume: 64, wsStart: 32, wsEnd: 9600));
        var chart = r.Project.Chart;
        Assert.AreEqual(150, chart.Tempo.InitialBpm);
        Assert.IsTrue(r.Warnings.Any(w => w.Contains("忽略初始 BPM")));
        Assert.AreEqual(800, Ms(chart, 64), 1e-9);
        Assert.AreEqual(1600, Ms(chart, 128), 1e-9);
        Assert.AreEqual(2600, Ms(chart, 160), 1e-9);

        var m = r.Project.Metadata;
        Assert.AreEqual(2600, m.AudioOffsetMs, 1e-9); // 音频从第 160 tick 开始 (正数 = 音频推后)
        Assert.AreEqual(0.64, m.AudioVolume, 1e-12);
        Assert.AreEqual(TimeRef.Beat(1), m.WorkAreaStart);
        Assert.IsNull(m.WorkAreaEnd);
        Assert.AreEqual(1500, m.PlayheadMs, 1e-9);
        Assert.AreEqual(0.5, m.PlaybackSpeed);
        Assert.IsFalse(m.PreservePitch);
        Assert.AreEqual(0.8, m.BackgroundDim);
        Assert.IsTrue(m.AudioTrackExpanded);
        Assert.IsTrue(m.AudioTrackLocked);
        Assert.AreEqual(TimeRef.Beat(300), chart.Duration);
    }

    [TestMethod]
    public void NoMetadata_OffsetAndVolumeFromChart()
    {
        var json = ChartJson([Line("a")], bpm: 100, duration: 640, extra: o => { o["Offset"] = 64; o["AudioVolume"] = 50; });
        var p = LegacyAxpImporter.ImportJson(json).Project;
        Assert.AreEqual(64 * 1.875 / 100 * 1000, p.Metadata.AudioOffsetMs, 1e-9);
        Assert.AreEqual(0.5, p.Metadata.AudioVolume);
        Assert.AreEqual(TimeRef.Beat(20), p.Chart.Duration);
    }

    [TestMethod]
    public void Info_IncludingSoneNameTypo()
    {
        var json = ChartJson([], extra: o =>
        {
            o["SoneName"] = "曲名";
            o["Rank"] = 3;
            o["CustomRank"] = "SP?";
            o["Level"] = 15.5;
            o["Composer"] = "曲师";
            o["Charter"] = "谱师";
            o["Illustrator"] = "画师";
        });
        var info = LegacyAxpImporter.ImportJson(json).Project.Chart.Info;
        Assert.AreEqual("曲名", info.SongName);
        Assert.AreEqual(Difficulty.AT, info.Difficulty);
        Assert.AreEqual("SP?", info.CustomDifficulty);
        Assert.AreEqual(15.5, info.Level);
        Assert.AreEqual("曲师", info.Composer);
        Assert.AreEqual("谱师", info.Charter);
        Assert.AreEqual("画师", info.Illustrator);
    }

    [TestMethod]
    public void ScaleOrNoteOpacity_TurnsOnIllegalMode()
    {
        var note = NoteJson(64, props: Props(opacity: Prop(50)));
        var r = LegacyAxpImporter.ImportJson(ChartJson([Line("a", notes: [note])]));
        Assert.IsTrue(r.Project.Chart.IsIllegalMode);
        Assert.AreEqual(0.5, r.Project.Chart.Lines[0].Notes[0].Properties.Opacity.InitialValue);
        Assert.IsTrue(r.Warnings.Any(w => w.Contains("非法模式")));

        var scaled = LegacyAxpImporter.ImportJson(ChartJson([Line("a", props: Props(scale: Prop(V(2, 1))))])).Project.Chart;
        Assert.IsTrue(scaled.IsIllegalMode);
        Assert.AreEqual(new Vec2(2, 1), scaled.Lines[0].Properties.Scale.InitialValue);
    }

    [TestMethod]
    public void FlipOnlyScale_StaysLegal()
    {
        // 缩放只是翻转 (±1): 合法模式下也能表示, 不打开非法模式
        var flipped = LegacyAxpImporter.ImportJson(ChartJson([Line("a", props: Props(scale: Prop(V(-1, 1))))])).Project.Chart;
        Assert.IsFalse(flipped.IsIllegalMode);
        Assert.AreEqual(new Vec2(-1, 1), flipped.Lines[0].Properties.Scale.InitialValue);
    }

    [TestMethod]
    public void Expressions_WrappedWithOldConventions()
    {
        var line = Line("a", props: Props(
            offset: Prop(V(0, 0), expr: "n = tick % 32;\r\n[0, n / 32]"),
            opacity: Prop(100, expr: "value / 2", exprOn: false)),
            notes: [NoteJson(64, props: Props(rotation: Prop(0, expr: "time + bpm")))]);
        var chart = LegacyAxpImporter.ImportJson(ChartJson([line])).Project.Chart;
        var pos = chart.Lines[0].Properties.Position;
        Assert.IsTrue(pos.ExpressionEnabled);
        StringAssert.Contains(pos.ExpressionText, "var tick = ");
        StringAssert.Contains(pos.ExpressionText, "var n;");
        StringAssert.Contains(pos.ExpressionText, "n = tick % 32; return ([0, n / 32]);");
        Assert.DoesNotContain("\r", pos.ExpressionText);

        var op = chart.Lines[0].Properties.Opacity;
        Assert.IsFalse(op.ExpressionEnabled); // 旧版关着的照样关着
        StringAssert.Contains(op.ExpressionText, "var value = value * 100;");
        StringAssert.Contains(op.ExpressionText, "__r / 100");

        var rot = chart.Lines[0].Notes[0].Properties.Rotation;
        StringAssert.Contains(rot.ExpressionText, "var time = tick;"); // 旧版 note 表达式没有谱面: time 就是 tick
        StringAssert.Contains(rot.ExpressionText, "var bpm = 120;");
        StringAssert.Contains(rot.ExpressionText, "-__r");
    }

    [TestMethod]
    public void VectorSugar_TopLevelPlusMinusBecomesVectorAdd()
    {
        Assert.AreEqual("return (__ax_vecSub(__ax_vecAdd(value, [1, 2]), vec(0, 1)));",
            LegacyExpressionConverter.Normalize("value + [1, 2] - vec(0, 1)", expectsVector: true));
        Assert.AreEqual("a = 1; return (a - 2);", LegacyExpressionConverter.Normalize("a = 1; a - 2;", expectsVector: false));
        Assert.AreEqual("return 3", LegacyExpressionConverter.Normalize("return 3;", expectsVector: true));
    }

    [TestMethod]
    public void LegacyDetection()
    {
        Assert.IsTrue(LegacyAxpImporter.IsLegacyChartJson("{\"Duration\":1,\"JudgementLines\":[],\"formatVersion\":\"1.0\"}"u8));
        Assert.IsTrue(LegacyAxpImporter.IsLegacyChartJson("{\"JudgementLines\":[]}"u8));
        Assert.IsTrue(LegacyAxpImporter.IsLegacyChartJson("{\"formatVersion\":1}"u8));
        Assert.IsFalse(LegacyAxpImporter.IsLegacyChartJson("{\"formatVersion\":2,\"lines\":[]}"u8));
        Assert.IsFalse(LegacyAxpImporter.IsLegacyChartJson("{\"formatVersion\":3}"u8));
        Assert.IsFalse(LegacyAxpImporter.IsLegacyChartJson("not json"u8));
    }

    [TestMethod]
    public void Zip_AxpFileRefuses_ImporterConverts_SavesAsNewFormat()
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Text(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
            Text("chart.json", ChartJson([Line("a", notes: [NoteJson(64)])], bpm: 103));
            Text("metadata.json", MetaJson(offsetTicks: 128, volume: 64));
            using (var s = zip.CreateEntry("audio").Open()) s.Write("ID3\u0004"u8);
            using (var s = zip.CreateEntry("illustration").Open()) s.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10]);
        }

        ms.Position = 0;
        Assert.ThrowsExactly<LegacyAxpFormatException>(() => AxpFile.Load(ms));
        ms.Position = 0;
        var r = LegacyAxpImporter.Import(ms);
        Assert.AreEqual("audio.mp3", r.Project.Audio!.FileName);
        Assert.AreEqual("illustration.png", r.Project.Illustration!.FileName);
        Assert.AreEqual(128 * 1.875 / 103 * 1000, r.Project.Metadata.AudioOffsetMs, 1e-9);

        var saved = new MemoryStream();
        AxpFile.Save(r.Project, saved);
        saved.Position = 0;
        var reloaded = AxpFile.Load(saved);
        Assert.HasCount(1, reloaded.Chart.Lines[0].Notes);
        Assert.AreEqual(103, reloaded.Chart.Tempo.InitialBpm);
        Assert.AreEqual("audio.mp3", reloaded.Audio!.FileName);
    }
}
