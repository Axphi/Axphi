using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>缓动面板"自定义"栏的幅度 k: 框能否编辑、默认值、"自动"的显示、走不到 B 的提示、应用。</summary>
[TestClass]
public sealed class EasingAmplitudeTests
{
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("axphi-easing-k-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed record Env(DocumentSession S, TimelineViewModel T, EasingPanelViewModel P)
    {
        public LineProperties Props => S.Chart.Lines[0].Properties;
    }

    private Env Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var p = new EasingPanelViewModel(s, t.Selection, new EasingFavoritesStore(Path.Combine(_dir, "fav.json")))
        {
            PresetTabIndex = EasingPanelViewModel.CustomTabIndex,
        };
        return new Env(s, t, p);
    }

    private static (Keyframe<double> A, Keyframe<double> B) Rotation(Env e, double a, double b)
    {
        var ka = new Keyframe<double>(TimeRef.Ms(0), a);
        var kb = new Keyframe<double>(TimeRef.Ms(1000), b);
        IAnimatedProperty p = e.Props.Rotation;
        p.AddKeyframe(ka);
        p.AddKeyframe(kb);
        return (ka, kb);
    }

    private static void Select(Env e, IAnimatedProperty property, params IKeyframe[] kfs) =>
        e.T.Selection.SelectKeyframes(kfs.Select(k => new KeyframeRef(property, k)));

    private static void Sine(Env e)
    {
        e.P.CustomFormula = "sin(x)";
        e.P.CustomStart = "0";
        e.P.CustomEnd = "2*pi";
        Assert.AreEqual("", e.P.CustomError);
        Assert.IsTrue(((MathEasing)e.P.Curve).HasFlatEnds);
    }

    [TestMethod]
    public void NoSelection_Disabled_ShowsAuto()
    {
        var e = Create();
        Sine(e);
        Assert.IsFalse(e.P.IsKxEnabled);
        Assert.IsFalse(e.P.IsKyEnabled);
        Assert.IsFalse(e.P.ShowKy);
        Assert.AreEqual("自动", e.P.CustomKx);
        Assert.IsFalse(e.P.HasAmplitudeWarning);
        // 两端值相同的公式有中性提示
        StringAssert.Contains(e.P.CustomHint, "f(a) = f(b)");
    }

    [TestMethod]
    public void SameValues_FlatFormula_EnablesK_DefaultOne_Apply()
    {
        var e = Create();
        var (a, b) = Rotation(e, 10, 10);
        Select(e, e.Props.Rotation, a, b);
        Sine(e);
        Assert.IsTrue(e.P.IsKxEnabled);
        Assert.IsFalse(e.P.ShowKy, "标量属性只有一个框");
        Assert.AreEqual("1", e.P.CustomKx, "默认 1");
        Assert.AreEqual(1, ((MathEasing)e.P.Curve).AmplitudeX);

        e.P.CustomKx = "50";
        Assert.AreEqual(50, ((MathEasing)e.P.Curve).AmplitudeX);
        Assert.AreEqual("50", e.P.CustomKx);
        Assert.IsTrue(e.P.ApplyCommand.CanExecute(null));
        e.P.ApplyCommand.Execute(null);

        var keys = e.Props.Rotation.Keyframes.OrderBy(k => e.S.Chart.Time.ToMs(k.Time)).ToList();
        var applied = (MathEasing)keys[0].Easing;
        Assert.AreEqual(50, applied.AmplitudeX, "k 跟着缓动写进关键帧");
        Assert.AreEqual(Easing.Linear, keys[1].Easing, "选中两个时最后一个不改");
        Assert.AreEqual(60, e.Props.Rotation.Evaluate(250, e.S.Chart.Time), 1e-9);

        // 撤销回到原样
        e.S.History.Undo();
        Assert.AreEqual(Easing.Linear, e.Props.Rotation.Keyframes.OrderBy(k => e.S.Chart.Time.ToMs(k.Time)).First().Easing);
    }

    [TestMethod]
    public void DifferentValues_NormalFormula_AutoShowsComputedK()
    {
        var e = Create();
        var (a, b) = Rotation(e, 0, 10);
        Select(e, e.Props.Rotation, a, b);
        e.P.CustomFormula = "x^2";
        e.P.CustomStart = "1";
        e.P.CustomEnd = "3";
        Assert.IsFalse(e.P.IsKxEnabled);
        // k = (B − A) / (f(b) − f(a)) = 10 / 8
        Assert.AreEqual("自动 = 1.25", e.P.CustomKx);
        Assert.IsFalse(e.P.HasAmplitudeWarning);

        // 前后相同的普通公式: k = 0 (不动)
        var e2 = Create();
        var (c, d) = Rotation(e2, 5, 5);
        Select(e2, e2.Props.Rotation, c, d);
        e2.P.CustomFormula = "x^2";
        Assert.AreEqual("自动 = 0", e2.P.CustomKx);
    }

    [TestMethod]
    public void DifferentValues_FlatFormula_Warns()
    {
        var e = Create();
        var (a, b) = Rotation(e, 0, 10);
        Select(e, e.Props.Rotation, a, b);
        Sine(e);
        Assert.IsFalse(e.P.IsKxEnabled);
        Assert.AreEqual("自动", e.P.CustomKx);
        Assert.IsTrue(e.P.HasAmplitudeWarning);
        Assert.AreEqual("此缓动和关键帧冲突, 缓动退化为线性", e.P.AmplitudeWarning);

        // 换成普通曲线, 提示消失
        e.P.UseCurve(Easing.Linear);
        Assert.IsFalse(e.P.HasAmplitudeWarning);
    }

    [TestMethod]
    public void Vec2_PerComponent()
    {
        var e = Create();
        IAnimatedProperty pos = e.Props.Position;
        var a = new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(1, 2));
        var b = new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(1, 5));
        pos.AddKeyframe(a);
        pos.AddKeyframe(b);
        Select(e, pos, a, b);
        Sine(e);
        Assert.IsTrue(e.P.ShowKy, "二维属性: x、y 两个框");
        Assert.IsTrue(e.P.IsKxEnabled, "x 前后相同");
        Assert.IsFalse(e.P.IsKyEnabled, "y 前后不同");
        Assert.AreEqual("自动", e.P.CustomKy);
        Assert.IsTrue(e.P.HasAmplitudeWarning, "y 走不到 B");

        e.P.CustomKx = "3";
        e.P.ApplyCommand.Execute(null);
        var applied = (MathEasing)e.Props.Position.Keyframes.First(k => k.Time == TimeRef.Ms(0)).Easing;
        Assert.AreEqual(3, applied.AmplitudeX);
        Assert.AreEqual(1, applied.AmplitudeY);
        var v = e.Props.Position.Evaluate(250, e.S.Chart.Time);
        Assert.AreEqual(4, v.X, 1e-9);     // 1 + 3·sin(π/2)
        Assert.AreEqual(2.75, v.Y, 1e-9);  // 退路: 直线
    }

    [TestMethod]
    public void InvalidK_ErrorOnlyWhileEnabled_EmptyIsOne()
    {
        var e = Create();
        var (a, b) = Rotation(e, 10, 10);
        Select(e, e.Props.Rotation, a, b);
        Sine(e);
        e.P.CustomKx = "abc";
        StringAssert.Contains(e.P.CustomError, "幅度 k 不是数");
        Assert.IsFalse(e.P.CanApply);

        // 取消选择: 框不能编辑 (显示"自动"), 错误消失, 按 1
        e.T.Selection.SelectKeyframes(Array.Empty<KeyframeRef>());
        Assert.AreEqual("", e.P.CustomError);
        Assert.AreEqual(1, ((MathEasing)e.P.Curve).AmplitudeX);

        Select(e, e.Props.Rotation, a, b);
        StringAssert.Contains(e.P.CustomError, "幅度 k 不是数");
        e.P.CustomKx = "";
        Assert.AreEqual("", e.P.CustomError);
        Assert.AreEqual(1, ((MathEasing)e.P.Curve).AmplitudeX, "空 = 1");
        e.P.CustomKx = "2*pi";
        Assert.AreEqual(2 * Math.PI, ((MathEasing)e.P.Curve).AmplitudeX, 1e-12);
    }

    [TestMethod]
    public void PasteOneLine_DistributesK_AndLoadFillsK()
    {
        var e = Create();
        var (a, b) = Rotation(e, 10, 10);
        Select(e, e.Props.Rotation, a, b);
        e.P.CustomFormula = "sin(x); 0, 2*pi; k 7";
        Assert.AreEqual("sin(x)", e.P.CustomFormula);
        Assert.AreEqual("7", e.P.CustomKx);
        Assert.AreEqual(7, ((MathEasing)e.P.Curve).AmplitudeX);

        // 读取关键帧的缓动: 填回 k
        var curve = new MathEasing("sin(x)", 0, 2 * Math.PI).WithAmplitude(-4, 9);
        e.P.LoadCurve(curve);
        Assert.AreEqual("-4", e.P.CustomKx);
        Assert.AreEqual(curve, e.P.Curve);
    }

    [TestMethod]
    public void EasingText_RoundTripsK()
    {
        var one = new MathEasing("sin(x)", 0, 2 * Math.PI).WithAmplitude(50, 50);
        StringAssert.EndsWith(EasingText.Format(one), "; k 50");
        Assert.IsTrue(EasingText.TryParse(EasingText.Format(one), out var back));
        Assert.AreEqual(one, back);

        var two = new MathEasing("sin(pi*x)").WithAmplitude(3, -2.5);
        Assert.AreEqual("math: sin(pi*x); k 3, -2.5", EasingText.Format(two));
        Assert.IsTrue(EasingText.TryParse(EasingText.Format(two), out back));
        Assert.AreEqual(two, back);
        // 与 limit 的顺序不限
        Assert.IsTrue(EasingText.TryParse("math: sin(x); 0, 2*pi; k 2; limit 1e5", out back));
        Assert.AreEqual(2, ((MathEasing)back).AmplitudeX);
        Assert.AreEqual(1e5, ((MathEasing)back).LimitFactor);

        StringAssert.Contains(EasingPresets.DisplayName(two), "k = (3, -2.5)".Replace("(", "").Replace(")", ""));
    }
}
