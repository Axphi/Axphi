using Axphi.Core.Animation;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Services;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>公式缓动的截取倍数 (存在曲线上, 设置里是新公式的默认值) 与被截取曲线的显示 (固定范围、剪断、箭头)。</summary>
[TestClass]
public sealed class EasingLimitTests
{
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("axphi-easing-limit-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string FavPath => Path.Combine(_dir, "fav.json");

    private (EasingPanelViewModel P, UserPreferences Prefs) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var prefs = new UserPreferences(null);
        return (new EasingPanelViewModel(s, t.Selection, new EasingFavoritesStore(FavPath), prefs), prefs);
    }

    private static void Type(EasingPanelViewModel p, string formula, string a, string b)
    {
        p.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        p.CustomStart = a;
        p.CustomEnd = b;
        p.CustomFormula = formula;
    }

    // ================= 倍数 =================

    [TestMethod]
    public void LimitField_ShownOnlyWhenClamped_PlaceholderIsDefault()
    {
        var (p, _) = Create();
        Type(p, "sin(x)", "5", "10");
        Assert.IsFalse(p.ShowCustomLimit, "正常的公式不显示倍数框");
        Assert.AreEqual("1e4", p.CustomLimitPlaceholder);

        p.CustomFormula = "1/x";
        p.CustomStart = "-1";
        p.CustomEnd = "1";
        Assert.IsTrue(p.HasCustomWarning);
        Assert.IsTrue(p.ShowCustomLimit);
        Assert.AreEqual("", p.CustomLimit, "空 = 默认值");
        Assert.AreEqual(1e4, ((MathEasing)p.Curve).LimitFactor);
        Assert.AreEqual("在 x ≈ 0 附近取值过大, 已限制在 ±1e+4", p.CustomWarning);
    }

    [TestMethod]
    public void LimitField_Edit_ChangesCurve_StaysVisibleAfterNoLongerClamped()
    {
        var (p, _) = Create();
        Type(p, "1/(x^2 + 1e-8)", "-1", "3"); // 尖峰 1e8
        Assert.IsTrue(p.ShowCustomLimit);
        p.CustomLimit = "1e6";
        Assert.AreEqual(1e6, ((MathEasing)p.Curve).LimitFactor);
        StringAssert.EndsWith(p.CustomWarning, "±1e+6");
        p.CustomLimit = "1e9";
        Assert.IsFalse(p.HasCustomWarning, "改大到不再截取");
        Assert.IsTrue(p.ShowCustomLimit, "自己填的倍数: 输入框不会在手底下消失");
        Assert.AreEqual(new MathEasing("1/(x^2 + 1e-8)", -1, 3, 1e9), p.Curve);
        Assert.AreEqual(1e9, ((MathEasing)p.Curve).LimitFactor);
        // 改公式仍沿用自己填的倍数
        p.CustomFormula = "1/x";
        Assert.AreEqual(1e9, ((MathEasing)p.Curve).LimitFactor);
        // 清空: 回到默认值; 不截取时输入框收起
        p.CustomFormula = "sin(x)";
        p.CustomLimit = "";
        Assert.IsFalse(p.ShowCustomLimit);
    }

    [TestMethod]
    public void LimitField_Invalid_IsError_KeepsLastCurve()
    {
        var (p, _) = Create();
        Type(p, "1/x", "-1", "1");
        var before = p.Curve;
        p.CustomLimit = "abc";
        Assert.AreEqual("限制倍数不是数: abc", p.CustomError);
        Assert.AreEqual(before, p.Curve);
        Assert.IsFalse(p.AddCurrentToFavoritesCommand.CanExecute(null), "输入有误时不能收藏 (同应用)");
        p.CustomLimit = "5";
        StringAssert.Contains(p.CustomError, "限制倍数应在");
        Assert.IsTrue(p.ShowCustomLimit, "出错时输入框仍在");
        p.CustomLimit = "10^5";
        Assert.IsFalse(p.HasCustomError, p.CustomError);
        Assert.AreEqual(1e5, ((MathEasing)p.Curve).LimitFactor, "可以写常量表达式");
    }

    [TestMethod]
    public void Preference_IsDefaultForNewFormulas_ChangeReevaluatesOnlyTypedCurve()
    {
        var (p, prefs) = Create();
        prefs.MathEasingLimitFactor = 1e5;
        Assert.AreEqual("1e5", p.CustomLimitPlaceholder);
        Type(p, "1/x", "-1", "1");
        Assert.AreEqual(1e5, ((MathEasing)p.Curve).LimitFactor);
        // 设置改了: 倍数框为空的自定义曲线按新默认值重新求值
        prefs.MathEasingLimitFactor = 1e6;
        Assert.AreEqual(1e6, ((MathEasing)p.Curve).LimitFactor);
        Assert.AreEqual("1e6", p.CustomLimitPlaceholder);
        // 当前曲线不是自定义栏生成的 (例如点了预设): 不受影响
        p.UseCurve(Easing.Linear);
        prefs.MathEasingLimitFactor = 1e4;
        Assert.AreEqual(Easing.Linear, p.Curve);
        // 范围外的值被夹住
        prefs.MathEasingLimitFactor = 1;
        Assert.AreEqual(MathEasing.MinLimitFactor, prefs.MathEasingLimitFactor);
    }

    [TestMethod]
    public void Preference_SavedAndReloaded()
    {
        string path = Path.Combine(_dir, "prefs.json");
        var prefs = new UserPreferences(path);
        Assert.AreEqual(1e4, prefs.MathEasingLimitFactor);
        prefs.MathEasingLimitFactor = 1e6;
        Assert.AreEqual(1e6, new UserPreferences(path).MathEasingLimitFactor);
        File.WriteAllText(path, "{\"mathEasingLimitFactor\": -3}");
        Assert.AreEqual(MathEasing.MinLimitFactor, new UserPreferences(path).MathEasingLimitFactor, "手改坏的值夹到范围内");
    }

    [TestMethod]
    public void Settings_ChoiceWritesPreference()
    {
        var s = new DocumentSession();
        var prefs = new UserPreferences(null);
        var vm = new SettingsViewModel(s, Fakes.CreatePreview(s), preferences: prefs);
        Assert.AreEqual(1e4, vm.SelectedMathEasingLimit!.Value);
        vm.SelectedMathEasingLimit = SettingsViewModel.MathEasingLimitChoices.First(c => c.Value == 1e6);
        Assert.AreEqual(1e6, prefs.MathEasingLimitFactor);
        bool notified = false;
        vm.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(SettingsViewModel.SelectedMathEasingLimit);
        prefs.MathEasingLimitFactor = 1e8;
        Assert.IsTrue(notified);
        Assert.AreEqual(1e8, vm.SelectedMathEasingLimit!.Value);
    }

    [TestMethod]
    public void LoadingCurve_FillsItsOwnFactor()
    {
        var (p, _) = Create();
        p.LoadCurve(new MathEasing("1/x", -1, 1, 1e6));
        Assert.AreEqual("1e6", p.CustomLimit);
        Assert.IsTrue(p.ShowCustomLimit);
        // 改定义域仍用这条曲线的倍数
        p.CustomEnd = "2";
        Assert.AreEqual(new MathEasing("1/x", -1, 2, 1e6), p.Curve);
        // 倍数不影响、且是默认值的曲线: 倍数框留空
        p.LoadCurve(new MathEasing("sin(x)", 5, 10));
        Assert.AreEqual("", p.CustomLimit);
        Assert.IsFalse(p.ShowCustomLimit);
        // 被截取且是默认倍数: 也填上 (这条曲线自己的倍数)
        p.LoadCurve(new MathEasing("1/x", -1, 1));
        Assert.AreEqual("1e4", p.CustomLimit);
    }

    [TestMethod]
    public void OneLinePaste_WithLimit_Distributes()
    {
        var (p, _) = Create();
        p.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        p.CustomFormula = "1/x; -1, 1; limit 1e6";
        Assert.AreEqual("1/x", p.CustomFormula);
        Assert.AreEqual("-1", p.CustomStart);
        Assert.AreEqual("1", p.CustomEnd);
        Assert.AreEqual("1e6", p.CustomLimit);
        Assert.AreEqual(new MathEasing("1/x", -1, 1, 1e6), p.Curve);
    }

    [TestMethod]
    public void Text_CarriesLimit_LegacyTextKeepsOldCurve()
    {
        var clamped = new MathEasing("1/x", -1, 1);
        Assert.AreEqual("math: 1/x; -1, 1; limit 1e4", EasingText.Format(clamped));
        Assert.IsTrue(EasingText.TryParse(EasingText.Format(clamped), out var back));
        Assert.AreEqual(clamped, back);
        var noDomain = new MathEasing("1/x", 0, 1, 1e6);
        Assert.AreEqual("math: 1/x; 0, 1; limit 1e6", EasingText.Format(noDomain));
        Assert.IsTrue(EasingText.TryParse(EasingText.Format(noDomain), out var back2));
        Assert.AreEqual(noDomain, back2);
        // 正常的公式不带倍数
        Assert.AreEqual("math: sin(x); 5, 10", EasingText.Format(new MathEasing("sin(x)", 5, 10)));
        Assert.AreEqual("math: t*t", EasingText.Format(new MathEasing("t*t")));
        // 旧的文字 (没有 limit): 会被截取的按旧版 1e6
        Assert.IsTrue(EasingText.TryParse("math: 1/x; -1, 1", out var legacy));
        Assert.AreEqual(1e6, ((MathEasing)legacy).LimitFactor);
        Assert.IsTrue(EasingText.TryParse("math: 1/x; -1, 1; limit=1e5", out var eq));
        Assert.AreEqual(1e5, ((MathEasing)eq).LimitFactor);
        Assert.IsFalse(EasingText.TryParse("math: 1/x; -1, 1; limit abc", out _));
        // 显示名: 非默认倍数且有截取时标出
        Assert.AreEqual("自定义: 1/x, [-1, 1], 限制倍数 1e6", EasingPresets.DisplayName(new MathEasing("1/x", -1, 1, 1e6)));
        Assert.AreEqual("自定义: 1/x, [-1, 1]", EasingPresets.DisplayName(clamped));
    }

    [TestMethod]
    public void Favorites_CarryLimit()
    {
        var (p, _) = Create();
        p.UseCurve(new MathEasing("1/x", -1, 1, 1e6));
        p.AddFavorite("奇点");
        p.UseCurve(new MathEasing("1/x", -1, 1));
        p.AddFavorite("奇点默认");
        var loaded = new EasingFavoritesStore(FavPath).Load();
        Assert.AreEqual(new MathEasing("1/x", -1, 1, 1e6), loaded[0].Easing);
        Assert.AreEqual(new MathEasing("1/x", -1, 1), loaded[1].Easing);
        Assert.AreNotEqual(loaded[0].Easing, loaded[1].Easing);
    }

    // ================= 被截取的曲线的显示 =================

    [TestMethod]
    [DataRow("1/x", "-1", "1")]
    [DataRow("1/x", "-1", "1.5")]
    [DataRow("tan(x)", "0", "3")]
    public void CappedView_FixedRange_ClippedSegments_ArrowsBothWays(string f, string a, string b)
    {
        var (p, _) = Create();
        Type(p, f, a, b);
        Assert.IsTrue(p.HasCustomWarning, p.CustomError);
        Assert.IsTrue(p.IsViewCapped);
        // 范围不跟着放大到上万: 最多 [−1, 2] 加余量
        Assert.IsGreaterThanOrEqualTo(-1 - EasingPanelViewModel.ViewMargin - 1e-9, p.ViewMinY);
        Assert.IsLessThanOrEqualTo(2 + EasingPanelViewModel.ViewMargin + 1e-9, p.ViewMaxY);
        Assert.IsLessThanOrEqualTo(-0.5, p.ViewMinY, "飞出去的方向上范围顶到上限");
        Assert.IsGreaterThanOrEqualTo(1.5, p.ViewMaxY);
        // 曲线剪成两段: 起点 (0, 0) 到下边, 上边到终点 (1, 1)
        Assert.HasCount(2, p.CurveSegments);
        Assert.AreEqual((0.0, 0.0), p.CurveSegments[0][0]);
        Assert.AreEqual((1.0, 1.0), p.CurveSegments[1][^1]);
        foreach (var seg in p.CurveSegments)
            foreach (var (_, y) in seg)
                Assert.IsTrue(y >= p.ViewMinY - 1e-9 && y <= p.ViewMaxY + 1e-9, $"y = {y} 在范围内");
        Assert.AreEqual(p.ViewMinY, p.CurveSegments[0][^1].Y, 1e-12, "断在下边上");
        Assert.AreEqual(p.ViewMaxY, p.CurveSegments[1][0].Y, 1e-12, "从上边回来");
        // 箭头: 飞出处朝下、顺着前进方向; 飞回处朝上、逆着前进方向 (指向它从哪边来)
        Assert.HasCount(2, p.CurveExits);
        var down = p.CurveExits[0];
        var up = p.CurveExits[1];
        Assert.IsFalse(down.IsUp);
        Assert.IsTrue(up.IsUp);
        Assert.IsGreaterThan(0, down.DirX);
        Assert.IsLessThan(0, down.DirY);
        Assert.IsLessThan(0, up.DirX);
        Assert.IsGreaterThan(0, up.DirY);
        Assert.AreEqual(1, down.DirX * down.DirX + down.DirY * down.DirY, 1e-9);
        Assert.AreEqual(p.CurveSegments[0][^1].X, down.X, 1e-12);
        Assert.AreEqual(p.CurveSegments[1][0].X, up.X, 1e-12);
        // 箭头方向是曲线的切线: 与曲线在断点处的走向一致
        var e = (MathEasing)p.Curve;
        double h = 1e-4;
        double slope = (e.Evaluate(down.X) - e.Evaluate(down.X - h)) / h;
        Assert.AreEqual(Math.Atan2(slope, 1), Math.Atan2(down.DirY, down.DirX), 0.05);
    }

    [TestMethod]
    public void CappedView_1xOnMinus1To1_ExitPointsWhereCurveLeaves()
    {
        // g(t) = (1/x + 1) / 2, x = 2t − 1; 范围 [−1.1, 2.1] (采样里 [−1, 2] 内的值顶到 −1 和 2, 再加 0.1 余量)
        var (p, _) = Create();
        Type(p, "1/x", "-1", "1");
        Assert.AreEqual(-1.1, p.ViewMinY, 0.02);
        Assert.AreEqual(2.1, p.ViewMaxY, 0.02);
        // 飞出: (1/x + 1)/2 = ViewMinY → x = 1/(2·ViewMinY − 1)
        double xDown = 1 / (2 * p.ViewMinY - 1), xUp = 1 / (2 * p.ViewMaxY - 1);
        Assert.AreEqual((xDown + 1) / 2, p.CurveExits[0].X, 1e-6);
        Assert.AreEqual((xUp + 1) / 2, p.CurveExits[1].X, 1e-6);
    }

    [TestMethod]
    [DataRow("sin(x)", "5", "10")]
    [DataRow("x^2", "0", "1")]
    [DataRow("exp(x)", "0", "20")]
    [DataRow("40 * x * (x - 1) * (x - 0.5) + x", "0", "1")]
    public void NormalFormula_ViewUnchanged(string f, string a, string b)
    {
        var (p, _) = Create();
        Type(p, f, a, b);
        Assert.IsFalse(p.HasCustomWarning);
        Assert.IsFalse(p.IsViewCapped);
        Assert.IsEmpty(p.CurveExits);
        Assert.HasCount(1, p.CurveSegments);
        CollectionAssert.AreEqual(p.Samples.ToArray(), p.CurveSegments[0]);
    }

    [TestMethod]
    public void HugeButNotClamped_AlsoCapped_ModerateOvershootNot()
    {
        var (p, _) = Create();
        Type(p, "1/(x^2 + 1e-8)", "-1", "3");
        p.CustomLimit = "1e9"; // 不再截取, 但归一化后的尖峰约 −1e8
        Assert.IsFalse(p.HasCustomWarning);
        Assert.IsTrue(p.IsViewCapped, "值大到上百: 同样固定范围, 不缩成一条竖线");
        Assert.IsGreaterThanOrEqualTo(-1.2, p.ViewMinY);
        Assert.HasCount(2, p.CurveExits);
        // 过冲超出 [−1, 2] 但不算大的公式照常放大范围 (约 −1.13 ~ 2.13)
        p.CustomLimit = "";
        Type(p, "40 * x * (x - 1) * (x - 0.5) + x", "0", "1");
        Assert.IsFalse(p.IsViewCapped);
        Assert.IsGreaterThan(2.2, p.ViewMaxY);
        Assert.IsLessThan(-1.2, p.ViewMinY);
    }

    [TestMethod]
    public void Bezier_BigOvershoot_StillFitsWholeCurve()
    {
        var (p, _) = Create();
        p.UseCurve(new BezierEasing(0.3, 4, 0.7, -3));
        Assert.IsFalse(p.IsViewCapped);
        Assert.IsGreaterThan(2.1, p.ViewMaxY, "拖出来的贝塞尔照旧放大范围装下整条曲线");
        Assert.IsLessThan(-1.1, p.ViewMinY);
        Assert.IsEmpty(p.CurveExits);
    }

    [TestMethod]
    public void ClampedCurveView_OnlyUpperExcursion()
    {
        // 1/(x − 0.5)² 在 [0, 1] 上: 只往上飞 (中间一段), 两个箭头都在上边
        var m = new MathEasing("-1/(x - 0.5)^2 + 4*x", 0, 1);
        Assert.IsTrue(m.IsClamped, m.Error);
        var view = ClampedCurveView.Build(m, 256, 0.1);
        Assert.HasCount(2, view.Exits);
        Assert.IsTrue(view.Exits.All(x => x.IsUp) || view.Exits.All(x => !x.IsUp));
        Assert.HasCount(2, view.Segments);
    }
}
