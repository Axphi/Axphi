using Axphi.Core.IO.Legacy;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Expressions.Tests;

/// <summary>旧版 (WPF) 工程里的表达式转换后在新引擎上的结果与旧版一致。</summary>
[TestClass]
public sealed class LegacyExpressionTests
{
    private static string Prop(string init, string expr = "", bool on = true) =>
        $$"""{"InitialValue":{{init}},"ExpressionEnabled":{{(on && expr != "" ? "true" : "false")}},"ExpressionText":{{System.Text.Json.JsonSerializer.Serialize(expr)}},"KeyFrames":[]}""";

    private static string Props(string anchor = "", string offset = "", string rotation = "", string opacity = "") =>
        $$"""{"Anchor":{{(anchor == "" ? Prop("{\"X\":0,\"Y\":0}") : anchor)}},"Offset":{{(offset == "" ? Prop("{\"X\":0,\"Y\":0}") : offset)}},"Scale":{{Prop("{\"X\":1,\"Y\":1}")}},"Rotation":{{(rotation == "" ? Prop("0") : rotation)}},"Opacity":{{(opacity == "" ? Prop("100") : opacity)}}}""";

    private static string Line(string id, string props, string notes = "", string speedExpr = "") =>
        $$"""{"ID":"{{id}}","ParentLineId":null,"Name":"","InitialSpeed":1.5,"SpeedKeyFrames":[],"SpeedExpressionEnabled":{{(speedExpr != "" ? "true" : "false")}},"SpeedExpressionText":{{System.Text.Json.JsonSerializer.Serialize(speedExpr)}},"SpeedMode":"Realtime","StartTick":0,"DurationTicks":7680,"AnimatableProperties":{{props}},"Notes":[{{notes}}]}""";

    private static string Note(string props) =>
        $$"""{"ID":"n1","Name":"","InitialKind":0,"KindKeyFrames":[],"HitTime":640,"HoldDuration":128,"CustomSpeed":null,"AnimatableProperties":{{props}}}""";

    private static (Chart Chart, ExpressionRuntime Rt) Import()
    {
        var line0 = Line("a",
            Props(offset: Prop("{\"X\":1,\"Y\":2}", "n = tick % 32;\r\n[time, n / 32] + value"),
                  rotation: Prop("0", "bpm"),
                  opacity: Prop("100", "value - 50")),
            Note(Props(offset: Prop("{\"X\":0,\"Y\":0}", "[1, tick]"), rotation: Prop("0", "time"))),
            speedExpr: "value * 2");
        var line1 = Line("b", Props(rotation: Prop("0", "typeof n === 'undefined' ? 1 : 2")));
        // 计时从 120 开始 (旧版忽略 InitialBpm); 表达式里的 bpm 却从 InitialBpm (100) 开始, 第 0 tick 起 120, 第 64 tick 起 60
        string chart = $$"""
            {"Duration":9600,"SoneName":"","Rank":0,"CustomRank":null,"Level":0,"Composer":"","Charter":"","Illustrator":"",
             "InitialBpm":100,"BpmKeyFrames":[{"Time":0,"Easing":{"X1":0.5,"Y1":0.5,"X2":0.5,"Y2":0.5},"IsFreezeKeyframe":false,"Value":120},
                                              {"Time":64,"Easing":{"X1":0.5,"Y1":0.5,"X2":0.5,"Y2":0.5},"IsFreezeKeyframe":false,"Value":60}],
             "JudgementLines":[{{line0}},{{line1}}],"KeyFrameEasingDirection":1,"formatVersion":"1.0"}
            """;
        var result = LegacyAxpImporter.ImportJson(chart);
        var rt = new ExpressionRuntime();
        rt.Bind(result.Project.Chart);
        return (result.Project.Chart, rt);
    }

    private static double Ms(Chart c, double tick) => c.Time.ToMs(TimeRef.Beat(tick / 32));

    [TestMethod]
    public void ConvertedExpressions_MatchOldResults()
    {
        var (chart, rt) = Import();
        Assert.IsEmpty(rt.Errors, string.Join("; ", rt.Errors.Select(e => e.Message)));
        Assert.AreEqual(7, rt.BoundCount);
        var t = chart.Time;
        var line = chart.Lines[0];

        // tick 16: time = 16 × 1.875 / 120 = 0.25 秒, n = 16; 二维属性最后一句的 + 是向量加法
        double ms = Ms(chart, 16);
        Assert.AreEqual(new Vec2(1.25, 2.5), line.Properties.Position.Evaluate(ms, t));
        Assert.AreEqual(120, line.Properties.Rotation.Evaluate(ms, t), 1e-12);
        Assert.AreEqual(60, line.Properties.Rotation.Evaluate(Ms(chart, 80), t), 1e-12);
        Assert.AreEqual(0.5, line.Properties.Opacity.Evaluate(ms, t), 1e-12);   // 旧单位 100 - 50 = 50 → 0.5
        Assert.AreEqual(3, line.Properties.Speed.Evaluate(ms, t), 1e-12);

        // note: Y 向下、角度顺时针; 旧版 note 表达式里 time 就是 tick
        var note = line.Notes[0];
        var p = note.Properties.Position.Evaluate(ms, t);
        Assert.AreEqual(1, p.X, 1e-12);
        Assert.AreEqual(-16, p.Y, 1e-9);
        Assert.AreEqual(-16, note.Properties.Rotation.Evaluate(ms, t), 1e-9);
        Assert.AreEqual(-48.5, note.Properties.Rotation.Evaluate(Ms(chart, 48.5), t), 1e-9);
    }

    [TestMethod]
    public void UndeclaredVariables_DoNotLeakBetweenExpressions()
    {
        var (chart, _) = Import();
        double ms = Ms(chart, 16);
        chart.Lines[0].Properties.Position.Evaluate(ms, chart.Time); // 给 n 赋值
        Assert.AreEqual(1, chart.Lines[1].Properties.Rotation.Evaluate(ms, chart.Time), 1e-12);
    }
}
