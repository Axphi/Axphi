using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class EasingPanelTests
{
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("axphi-easing-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string FavPath => Path.Combine(_dir, "sub", "easing-favorites.json");

    private sealed record Env(DocumentSession S, TimelineViewModel T, EasingPanelViewModel P)
    {
        public JudgeLine Line => S.Chart.Lines[0];
        public IAnimatedProperty Rotation => Line.Properties.Rotation;
    }

    private Env Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        return new Env(s, t, new EasingPanelViewModel(s, t.Selection, new EasingFavoritesStore(FavPath)));
    }

    private static (Keyframe<double> A, Keyframe<double> B, Keyframe<double> C) AddThree(Env e, Easing a, Easing b, Easing c)
    {
        var ka = new Keyframe<double>(TimeRef.Ms(0), 0, a);
        var kb = new Keyframe<double>(TimeRef.Ms(500), 10, b);
        var kc = new Keyframe<double>(TimeRef.Ms(1000), 20, c);
        e.Rotation.AddKeyframe(ka);
        e.Rotation.AddKeyframe(kb);
        e.Rotation.AddKeyframe(kc);
        return (ka, kb, kc);
    }

    private static void Select(Env e, params IKeyframe[] kfs) =>
        e.T.Selection.SelectKeyframes(kfs.Select(k => new KeyframeRef(e.Rotation, k)));

    private static IEnumerable<Easing> Easings(Env e) => e.Rotation.KeyframeList.Select(k => k.Easing);

    // ================= 选择 =================

    [TestMethod]
    public void Selection_DoesNotChangeCurve_OnlyUpdatesInfo()
    {
        var e = Create();
        var cubic = new PresetEasing(EasingPreset.CubicOut);
        var (a, b, c) = AddThree(e, cubic, cubic, Easing.Linear);
        var brush = new BezierEasing(0.2, 0.7, 0.4, 1);
        e.P.UseCurve(brush);

        Assert.IsFalse(e.P.HasKeyframes);
        Assert.IsFalse(e.P.ApplyCommand.CanExecute(null));
        Assert.AreEqual("未选中关键帧", e.P.SelectionText);

        // 选中缓动相同的关键帧: 只更新选中信息, 当前曲线 (刷子) 不变
        Select(e, a, b);
        Assert.AreEqual(brush, e.P.Curve, "选中关键帧不载入它们的缓动");
        Assert.IsFalse(e.P.IsMixed);
        Assert.AreEqual(2, e.P.EligibleCount);
        Assert.AreEqual(cubic, e.P.SelectedEasing);
        Assert.AreEqual("2 个关键帧: 三次 缓出", e.P.SelectionText);
        Assert.IsTrue(e.P.ApplyCommand.CanExecute(null));
        Assert.IsTrue(e.P.HasPendingChange);

        // 同一属性选中多个时只看它们之间的段: a、c 之间要改的只有 a (c 是最后一个, 不改), 所以不是"多个"
        Select(e, a, c);
        Assert.IsFalse(e.P.IsMixed);
        Assert.AreEqual(cubic, e.P.SelectedEasing);
        Assert.AreEqual(brush, e.P.Curve);

        Select(e, c);
        Assert.AreEqual(brush, e.P.Curve);
        Assert.AreEqual(Easing.Linear, e.P.SelectedEasing);

        e.T.Selection.SelectKeyframes([]);
        Assert.AreEqual(brush, e.P.Curve, "取消选择也不改当前曲线");
        Assert.IsFalse(e.P.ApplyCommand.CanExecute(null));
    }

    [TestMethod]
    public void Brush_AppliedCurve_StaysAfterSelectingOtherKeyframes()
    {
        var e = Create();
        var (a, b, c) = AddThree(e, Easing.Linear, new PresetEasing(EasingPreset.SineIn), Easing.Hold);
        var brush = new PresetEasing(EasingPreset.QuartOut);
        e.P.UseCurve(brush);
        Select(e, a);
        e.P.ApplyCommand.Execute(null);
        Select(e, e.Rotation.KeyframeList[1], c);
        Assert.AreEqual(brush, e.P.Curve, "选别的关键帧后刷子还是同一条曲线, 可以继续应用");
        e.P.ApplyCommand.Execute(null);
        CollectionAssert.AreEqual(new Easing[] { brush, brush, Easing.Hold }, Easings(e).ToArray(), "选中 b、c 只改 b→c 这一段");
        _ = b;
    }

    [TestMethod]
    public void LayerSelectionChange_DoesNotOverwriteEditedCurve()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a);
        e.P.UsePresetCommand.Execute(EasingPresets.All.First(p => p.Easing.Equals(EasingPresets.CssEase)));
        e.T.Selection.SelectLine(e.Line, toggle: false); // 关键帧选择没变
        Assert.AreEqual(EasingPresets.CssEase, e.P.Curve);
        Assert.AreEqual(Easing.Linear, a.Easing, "没点应用不写入");
    }

    [TestMethod]
    public void BpmKeyframes_TakeEasing_LikeAnyKeyframe_OneUndo()
    {
        var e = Create();
        var tempo = e.S.Chart.Tempo;
        var k = new TempoKeyframe(TimeRef.Beat(4), 120);
        var end = new TempoKeyframe(TimeRef.Beat(8), 180);
        tempo.AddKeyframe(k);
        tempo.AddKeyframe(end);
        Assert.AreEqual(Easing.Hold, k.Easing, "BPM 关键帧默认定格");
        Assert.IsEmpty(tempo.Ramps);
        e.T.Selection.SelectKeyframes([new KeyframeRef(e.S.Chart.TempoProperty, k)]);
        Assert.IsTrue(e.P.HasKeyframes);
        StringAssert.StartsWith(e.P.SelectionText, "1 个关键帧: 定格");

        var curve = new BezierEasing(0.3, 0, 0.7, 1);
        e.P.UseCurve(curve);
        int before = e.S.History.UndoCount;
        e.P.ApplyCommand.Execute(null);
        Assert.AreEqual(before + 1, e.S.History.UndoCount);
        var applied = tempo.Keyframes.Single(x => x.Time == k.Time);
        Assert.AreEqual(curve, applied.Easing);
        Assert.AreEqual(TempoCurve.DefaultSteps, applied.Steps);
        Assert.IsNull(applied.Blend, "默认积分相等");
        Assert.AreSame(applied, tempo.Ramps.Single().From, "有了 BPM 曲线");
        Assert.AreSame(applied, e.T.Selection.Keyframes.Single().Keyframe, "选择换成新的关键帧");

        // 公式缓动也可以
        e.P.UseCurve(MathEasing.FromStored("x^2", 0, 1, null));
        e.P.ApplyCommand.Execute(null);
        Assert.IsInstanceOfType<MathEasing>(tempo.Keyframes.Single(x => x.Time == k.Time).Easing);

        e.S.History.Undo();
        e.S.History.Undo();
        Assert.AreSame(k, tempo.Keyframes.Single(x => x.Time == k.Time));
        Assert.IsEmpty(tempo.Ramps);
    }

    // ================= 应用 / 撤销 =================

    [TestMethod]
    public void Apply_AllSelected_OneUndoStep_SelectionRemapped()
    {
        var e = Create();
        var (a, b, c) = AddThree(e, Easing.Linear, new PresetEasing(EasingPreset.SineIn), Easing.Linear);
        Select(e, a, b);
        int undoBefore = e.S.History.UndoCount;

        var curve = new BezierEasing(0.2, 0.8, 0.3, 1);
        e.P.UseCurve(curve);
        Assert.AreEqual(Easing.Linear, e.Rotation.KeyframeList[0].Easing, "未开实时应用时只改面板");
        e.P.ApplyCommand.Execute(null);

        CollectionAssert.AreEqual(new Easing[] { curve, new PresetEasing(EasingPreset.SineIn), Easing.Linear }, Easings(e).ToArray(),
            "选中 a、b 只改 a→b 这一段, b 是最后一个, 不改 (不连带 b→c)");
        Assert.AreEqual(undoBefore + 1, e.S.History.UndoCount);
        Assert.AreEqual("应用缓动", e.S.History.UndoDescription);
        Assert.HasCount(2, e.T.Selection.Keyframes, "选择换成新的关键帧实例");
        Assert.IsTrue(e.T.Selection.Keyframes.All(r => e.Rotation.IndexOfKeyframe(r.Keyframe) >= 0));
        Assert.AreEqual(curve, e.T.Selection.Keyframes.Single(r => r.Keyframe.Time == a.Time).Keyframe.Easing);
        Assert.IsFalse(e.P.IsMixed);
        Assert.IsFalse(e.P.HasPendingChange);

        e.S.History.Undo();
        CollectionAssert.AreEqual(new Easing[] { Easing.Linear, new PresetEasing(EasingPreset.SineIn), Easing.Linear }, Easings(e).ToArray());
        Assert.AreSame(a, e.Rotation.KeyframeList.Single(k => k.Time == a.Time));
        _ = c;
    }

    [TestMethod]
    public void Apply_SeveralOnOneProperty_OnlySegmentsBetweenThem_PerDirection()
    {
        var sine = new PresetEasing(EasingPreset.SineIn);
        var curve = new BezierEasing(0.2, 0.8, 0.3, 1);

        // 到下一个: 最后一个不改
        var e = Create();
        var (a, b, c) = AddThree(e, Easing.Linear, sine, Easing.Hold);
        Select(e, a, b, c);
        Assert.IsTrue(e.P.IsMixed, "要改的是 a、b (线性、正弦), 不同");
        e.P.UseCurve(curve);
        e.P.ApplyCommand.Execute(null);
        CollectionAssert.AreEqual(new Easing[] { curve, curve, Easing.Hold }, Easings(e).ToArray());

        // 从上一个: 第一个不改
        e = Create();
        e.S.Chart.EasingDirection = EasingDirection.FromPrevious;
        (a, b, c) = AddThree(e, Easing.Linear, sine, Easing.Hold);
        Select(e, a, b);
        e.P.UseCurve(curve);
        e.P.ApplyCommand.Execute(null);
        CollectionAssert.AreEqual(new Easing[] { Easing.Linear, curve, Easing.Hold }, Easings(e).ToArray());

        // 只选中一个: 改它
        e = Create();
        (a, _, _) = AddThree(e, Easing.Linear, sine, Easing.Hold);
        Select(e, a);
        e.P.UseCurve(curve);
        e.P.ApplyCommand.Execute(null);
        CollectionAssert.AreEqual(new Easing[] { curve, sine, Easing.Hold }, Easings(e).ToArray());
        _ = b; _ = c;
    }

    [TestMethod]
    public void Apply_NoChange_NoUndoEntry()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a);
        int before = e.S.History.UndoCount;
        e.P.ApplyCommand.Execute(null);
        Assert.AreEqual(before, e.S.History.UndoCount);
    }

    [TestMethod]
    public void DragHandle_NotLive_ChangesBufferOnly_XClamped()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a);
        var layout = e.P.LayoutFor(200, 200);
        var p1 = EasingPresets.LinearBezier;
        Assert.IsTrue(e.P.PointerPressed(layout, layout.ToPixelX(p1.X1), layout.ToPixelY(p1.Y1)));
        Assert.AreEqual(1, e.P.DragHandle);
        e.P.PointerMoved(layout, layout.ToPixelX(-0.5), layout.ToPixelY(1.2), InputModifiers.None);
        e.P.PointerReleased();

        var b = (BezierEasing)e.P.Curve;
        Assert.AreEqual(0, b.X1, "X 限制在 [0,1]");
        Assert.AreEqual(1.2, b.Y1, 1e-9);
        Assert.AreEqual(Easing.Linear, e.Rotation.KeyframeList[0].Easing);
        Assert.AreEqual(0, e.S.History.UndoCount);
        Assert.IsTrue(e.P.HasPendingChange);
    }

    [TestMethod]
    public void DragHandle_CancelRestoresCurve_KeyframesUntouched()
    {
        var e = Create();
        var (a, b, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a, b);

        var layout = e.P.LayoutFor(300, 300);
        var p2 = EasingPresets.LinearBezier;
        Assert.IsTrue(e.P.PointerPressed(layout, layout.ToPixelX(p2.X2), layout.ToPixelY(p2.Y2)));
        e.P.PointerMoved(layout, layout.ToPixelX(0.9), layout.ToPixelY(0.1), InputModifiers.None);
        Assert.AreNotEqual(Easing.Linear, e.P.Curve);
        e.P.CancelInteraction();
        Assert.AreEqual(Easing.Linear, e.P.Curve);
        Assert.IsTrue(Easings(e).All(x => x.Equals(Easing.Linear)), "拖动只改编辑缓冲");
        Assert.AreEqual(0, e.S.History.UndoCount);
    }

    [TestMethod]
    public void ScrubValue_SpecialEasing_ShowsApproximation_ConvertsOnEdit_TextClamps()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, new PresetEasing(EasingPreset.CubicOut), Easing.Linear, Easing.Linear);
        Select(e, a);
        e.P.UseCurve(new PresetEasing(EasingPreset.CubicOut));
        Assert.AreEqual("≈0.33", e.P.X1.DisplayText, "特殊缓动显示贝塞尔近似值");

        e.P.Y1.BeginScrub();
        e.P.Y1.ScrubTo(0.1);
        e.P.Y1.ScrubTo(0.2);
        e.P.Y1.EndScrub();
        var b = (BezierEasing)e.P.Curve;
        Assert.AreEqual(0.33, b.X1, 1e-9, "从三次缓出的贝塞尔近似开始");
        Assert.AreEqual(1.2, b.Y1, 1e-9);
        Assert.AreEqual("0.33", e.P.X1.DisplayText);
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicOut), e.Rotation.KeyframeList[0].Easing, "点应用前不写入");

        Assert.IsTrue(e.P.X2.TryCommitText("1.7"));
        Assert.AreEqual(1, ((BezierEasing)e.P.Curve).X2);
        Assert.IsFalse(e.P.X1.TryCommitText("abc"));

        e.P.ApplyCommand.Execute(null);
        Assert.AreEqual(e.P.Curve, e.Rotation.KeyframeList[0].Easing);
        Assert.AreEqual(1, e.S.History.UndoCount);
    }

    [TestMethod]
    public void EasingText_RoundTrip_AndCssKeywords()
    {
        Easing[] all = [Easing.Linear, Easing.Hold, new BezierEasing(0, -0.5, 1, 1.5), new PresetEasing(EasingPreset.BackInOut), new MathEasing("t*t")];
        foreach (var x in all)
        {
            Assert.IsTrue(EasingText.TryParse(EasingText.Format(x), out var y), EasingText.Format(x));
            Assert.AreEqual(x, y);
        }
        Assert.IsTrue(EasingText.TryParse("ease-in-out", out var css));
        Assert.AreEqual(EasingPresets.CssEaseInOut, css);
        Assert.IsTrue(EasingText.TryParse("[0.1, 0, 0.2, 1]", out var arr));
        Assert.AreEqual(new BezierEasing(0.1, 0, 0.2, 1), arr);
        Assert.IsFalse(EasingText.TryParse("cubic-bezier(1.5, 0, 0.2, 1)", out _), "X 超出 [0,1]");
        Assert.IsFalse(EasingText.TryParse("3", out _));
    }

    // ================= 收藏 =================

    [TestMethod]
    public void Favorites_AddRenameDelete_PersistRoundTrip()
    {
        var e = Create();
        var curve = new BezierEasing(0.3, -0.4, 0.6, 1.3);
        e.P.UseCurve(curve);
        e.P.AddFavorite("我的回弹");
        e.P.UseCurve(new PresetEasing(EasingPreset.ExpoOut));
        var second = e.P.AddFavorite("");
        Assert.AreEqual("收藏 1", second.Name);
        Assert.AreEqual("我的回弹 1", e.P.AddFavorite("我的回弹").Name, "重名自动编号");
        e.P.DeleteFavoriteCommand.Execute(e.P.Favorites[2]);
        Assert.IsTrue(File.Exists(FavPath));

        var reloaded = Create();
        Assert.HasCount(2, reloaded.P.Favorites);
        Assert.AreEqual("我的回弹", reloaded.P.Favorites[0].Name);
        Assert.AreEqual(curve, reloaded.P.Favorites[0].Easing);
        Assert.AreEqual(new PresetEasing(EasingPreset.ExpoOut), reloaded.P.Favorites[1].Easing);

        // 点收藏载入曲线; 重命名、删除后持久化
        reloaded.P.UseFavoriteCommand.Execute(reloaded.P.Favorites[0]);
        Assert.AreEqual(curve, reloaded.P.Curve);
        Assert.IsTrue(reloaded.P.RenameFavorite(reloaded.P.Favorites[0], "  改名  "));
        Assert.IsFalse(reloaded.P.RenameFavorite(reloaded.P.Favorites[0], "   "), "空名字不改");
        reloaded.P.DeleteFavoriteCommand.Execute(reloaded.P.Favorites[1]);

        var third = Create();
        Assert.HasCount(1, third.P.Favorites);
        Assert.AreEqual("改名", third.P.Favorites[0].Name);
    }

    [TestMethod]
    public void Favorites_AnyEasingType_PersistRoundTrip()
    {
        var e = Create();
        Easing[] curves = [new BezierEasing(0.1, 0.9, 0.2, 1), new MathEasing("t*t*t"), new PresetEasing(EasingPreset.BounceOut), Easing.Hold, Easing.Linear];
        foreach (var c in curves)
        {
            e.P.UseCurve(c);
            e.P.AddFavorite(null);
        }
        var reloaded = Create();
        CollectionAssert.AreEqual(curves, reloaded.P.Favorites.Select(f => f.Easing).ToArray());
    }

    [TestMethod]
    public void Favorites_Move_ReordersAndPersists()
    {
        var e = Create();
        e.P.UseCurve(new PresetEasing(EasingPreset.QuadOut));
        var a = e.P.AddFavorite("甲");
        e.P.UseCurve(new PresetEasing(EasingPreset.CubicOut));
        e.P.AddFavorite("乙");
        e.P.UseCurve(new PresetEasing(EasingPreset.QuartOut));
        var c = e.P.AddFavorite("丙");

        e.P.MoveFavoriteBackCommand.Execute(c);
        e.P.MoveFavoriteBackCommand.Execute(c);
        CollectionAssert.AreEqual(new[] { "丙", "甲", "乙" }, e.P.Favorites.Select(f => f.Name).ToArray());
        Assert.IsFalse(e.P.MoveFavorite(c, -1), "超出范围不动");

        // 移动不改变当前曲线
        e.P.UseCurve(Easing.Linear);
        Assert.IsTrue(e.P.MoveFavorite(a, +5));
        e.P.MoveFavoriteForwardCommand.Execute(a); // 已在最后, 不动
        Assert.AreEqual(Easing.Linear, e.P.Curve);
        CollectionAssert.AreEqual(new[] { "丙", "乙", "甲" }, e.P.Favorites.Select(f => f.Name).ToArray());

        var reloaded = Create();
        CollectionAssert.AreEqual(new[] { "丙", "乙", "甲" }, reloaded.P.Favorites.Select(f => f.Name).ToArray());
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicOut), reloaded.P.Favorites[1].Easing);
    }

    [TestMethod]
    public void Favorites_OldFileFormat_StillLoads()
    {
        // 旧版写出的文件 (格式没变): 贝塞尔数组、预设名字符串、表达式对象
        Directory.CreateDirectory(Path.GetDirectoryName(FavPath)!);
        File.WriteAllText(FavPath, """
            [
              {"name": "回弹", "easing": [0.3, -0.4, 0.6, 1.3]},
              {"name": "三次", "easing": "cubicOut"},
              {"name": "表达式", "easing": {"math": "t*t"}},
              {"name": "定格", "easing": "hold"}
            ]
            """);
        var e = Create();
        Assert.HasCount(4, e.P.Favorites);
        Assert.AreEqual(new BezierEasing(0.3, -0.4, 0.6, 1.3), e.P.Favorites[0].Easing);
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicOut), e.P.Favorites[1].Easing);
        Assert.AreEqual(new MathEasing("t*t"), e.P.Favorites[2].Easing);
        Assert.AreEqual(Easing.Hold, e.P.Favorites[3].Easing);
    }

    [TestMethod]
    public void Favorites_CorruptFile_LoadsEmpty()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FavPath)!);
        File.WriteAllText(FavPath, "{ not json");
        var e = Create();
        Assert.IsEmpty(e.P.Favorites);
    }

    // ================= 预设分栏 =================

    private static readonly string[] OfficialFamilies = ["Quad", "Cubic", "Quart", "Quint"];

    private static EasingPreset PresetOf(EasingPresetItem item) => ((PresetEasing)item.Easing).Preset;

    [TestMethod]
    public void SpecialTab_OfficialGroup_Exactly12_QuadToQuint()
    {
        var e = Create();
        var official = e.P.OfficialSpecialPresets;
        Assert.HasCount(12, official);
        Assert.IsTrue(official.All(p => p.Easing is PresetEasing));
        var expected = OfficialFamilies.SelectMany(f => new[] { f + "In", f + "Out", f + "InOut" }).Select(Enum.Parse<EasingPreset>).ToArray();
        CollectionAssert.AreEqual(expected, official.Select(PresetOf).ToArray(), "按族排列, 每族 缓入/缓出/缓入缓出");
    }

    [TestMethod]
    public void SpecialTab_OtherGroup_Exactly18_RestOfPenner()
    {
        var e = Create();
        var other = e.P.OtherSpecialPresets;
        Assert.HasCount(18, other);
        Assert.IsTrue(other.All(p => p.Easing is PresetEasing));
        Assert.IsFalse(other.Any(p => OfficialFamilies.Any(f => PresetOf(p).ToString().StartsWith(f))));
        foreach (var family in new[] { "Sine", "Expo", "Circ", "Back", "Elastic", "Bounce" })
            Assert.AreEqual(3, other.Count(p => PresetOf(p).ToString().StartsWith(family)), family);

        // 两组合起来恰好是全部 Penner 预设, 不重不漏
        var all = e.P.OfficialSpecialPresets.Concat(other).Select(PresetOf).ToHashSet();
        Assert.HasCount(Enum.GetValues<EasingPreset>().Length, all);
        Assert.HasCount(30, all);
    }

    [TestMethod]
    public void BezierTab_NoPennerPresets_BezierItemsAreEditable()
    {
        var e = Create();
        var bez = e.P.BezierPresets;
        Assert.IsFalse(bez.Any(p => p.Easing is PresetEasing), "Penner 缓动只放在特殊缓动栏");
        CollectionAssert.IsSubsetOf(
            new Easing[] { Easing.Linear, EasingPresets.CssEase, EasingPresets.CssEaseIn, EasingPresets.CssEaseOut, EasingPresets.CssEaseInOut },
            bez.Select(p => p.Easing).ToArray());

        // 点贝塞尔预设后可以直接拖动控制点继续编辑
        foreach (var item in bez.Where(p => p.Easing is BezierEasing or LinearEasing))
        {
            e.P.UsePresetCommand.Execute(item);
            Assert.IsTrue(e.P.IsEditable, item.Name);
        }

        // 预设名唯一, 显示名可查到
        Assert.AreEqual(EasingPresets.All.Count, EasingPresets.All.Select(p => p.Name).Distinct().Count());
        Assert.HasCount(bez.Count + 30, EasingPresets.All);
        Assert.AreEqual("三次 缓出", EasingPresets.DisplayName(new PresetEasing(EasingPreset.CubicOut)));
    }

    [TestMethod]
    public void SpecialPreset_AppliesExactPresetToKeyframes()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a);
        var item = e.P.OfficialSpecialPresets.First(p => PresetOf(p) == EasingPreset.QuartInOut);
        e.P.UsePresetCommand.Execute(item);
        e.P.ApplyCommand.Execute(null);
        Assert.AreEqual(new PresetEasing(EasingPreset.QuartInOut), e.Rotation.KeyframeList[0].Easing, "预设写入精确公式而不是贝塞尔近似");
    }

    // ================= 拖动的修饰键 =================

    /// <summary>按住第一个控制点 (线性的 1/3, 1/3), 带修饰键移到 (<paramref name="x"/>, <paramref name="y"/>), 返回拖动后的控制点。</summary>
    private static (double X, double Y) DragFirstHandle(Env e, double x, double y, InputModifiers mods)
    {
        e.P.UseCurve(Easing.Linear);
        var layout = e.P.LayoutFor(240, 240);
        var p = EasingPresets.LinearBezier;
        Assert.IsTrue(e.P.PointerPressed(layout, layout.ToPixelX(p.X1), layout.ToPixelY(p.Y1)));
        e.P.PointerMoved(layout, layout.ToPixelX(x), layout.ToPixelY(y), mods);
        e.P.PointerReleased();
        var b = (BezierEasing)e.P.Curve;
        return (b.X1, b.Y1);
    }

    private static void AssertPoint((double X, double Y) expected, (double X, double Y) actual, string message)
    {
        Assert.AreEqual(expected.X, actual.X, 1e-9, message + " (x)");
        Assert.AreEqual(expected.Y, actual.Y, 1e-9, message + " (y)");
    }

    [TestMethod]
    public void Drag_Shift_QuantizesTo005()
    {
        var e = Create();
        AssertPoint((0.4, 0.65), DragFirstHandle(e, 0.412, 0.638, InputModifiers.Shift), "Shift 吸附到 0.05");
        AssertPoint((0.412, 0.638), DragFirstHandle(e, 0.412, 0.638, InputModifiers.None), "不按修饰键保留 3 位小数");
    }

    [TestMethod]
    public void Drag_Ctrl_SnapsToNearestEdge_SlidesAlongIt()
    {
        var e = Create();
        AssertPoint((0, 0.437), DragFirstHandle(e, 0.1, 0.437, InputModifiers.Ctrl), "最近的是左边 x=0");
        AssertPoint((1, 0.6), DragFirstHandle(e, 0.93, 0.6, InputModifiers.Ctrl), "最近的是右边 x=1");
        AssertPoint((0.512, 0), DragFirstHandle(e, 0.512, 0.08, InputModifiers.Ctrl), "最近的是下边 y=0");
        AssertPoint((0.3, 1), DragFirstHandle(e, 0.3, 0.88, InputModifiers.Ctrl), "最近的是上边 y=1");
        // 方格外: 投影到边 (线段) 上, 过冲很大时贴上边而不是跳到左右边
        AssertPoint((0.5, 1), DragFirstHandle(e, 0.5, 1.8, InputModifiers.Ctrl), "上方过冲贴到上边");
        AssertPoint((0.4, 0), DragFirstHandle(e, 0.4, -0.7, InputModifiers.Ctrl), "下方过冲贴到下边");
        AssertPoint((1, 1), DragFirstHandle(e, 1.3, 1.2, InputModifiers.Ctrl), "角外贴到角上");
    }

    [TestMethod]
    public void Drag_CtrlShift_OnEdge_QuantizedAlongIt()
    {
        var e = Create();
        AssertPoint((0, 0.45), DragFirstHandle(e, 0.08, 0.437, InputModifiers.Ctrl | InputModifiers.Shift), "贴左边, 沿边吸附到 0.05");
        AssertPoint((0.7, 1), DragFirstHandle(e, 0.712, 1.4, InputModifiers.Ctrl | InputModifiers.Shift), "贴上边, 沿边吸附到 0.05");
    }

    [TestMethod]
    public void SnapToEdge_InsideAndOutside()
    {
        Assert.AreEqual((0.0, 0.3), EasingPanelViewModel.SnapToEdge(0.2, 0.3));
        Assert.AreEqual((0.75, 1.0), EasingPanelViewModel.SnapToEdge(0.75, 0.9));
        Assert.AreEqual((0.0, 0.0), EasingPanelViewModel.SnapToEdge(-1, -2));
    }

    // ================= 编辑器布局 =================

    [TestMethod]
    public void Layout_UnitBoxIsSquare_CenteredWithEqualMargins()
    {
        var e = Create();
        e.P.UseCurve(EasingPresets.CssEase);
        foreach (double size in new[] { 200.0, 264, 344 })
        {
            var l = e.P.LayoutFor(size, size);
            double w = l.ToPixelX(1) - l.ToPixelX(0), h = l.ToPixelY(0) - l.ToPixelY(1);
            Assert.AreEqual(w, h, 1e-9, "单位方格是正方形");
            Assert.AreEqual(l.ToPixelX(0), size - l.ToPixelX(1), 1e-9, "左右留白相等");
            Assert.AreEqual(l.ToPixelY(1), size - l.ToPixelY(0), 1e-9, "不过冲时上下留白也相等");
            Assert.IsGreaterThan(size * 0.7, w, "不过冲时方格占大部分宽度");
            Assert.AreEqual(0.3, l.ToUnitX(l.ToPixelX(0.3)), 1e-9);
            Assert.AreEqual(1.4, l.ToUnitY(l.ToPixelY(1.4)), 1e-9);
        }
    }

    [TestMethod]
    public void Layout_Overshoot_ShrinksUniformly_StillSquareAndCentered()
    {
        var e = Create();
        e.P.UseCurve(EasingPresets.CssEase);
        var plain = e.P.LayoutFor(260, 260);
        e.P.UseCurve(new BezierEasing(0.3, -0.8, 0.6, 1.9));
        var big = e.P.LayoutFor(260, 260);

        double plainW = plain.ToPixelX(1) - plain.ToPixelX(0), bigW = big.ToPixelX(1) - big.ToPixelX(0);
        Assert.IsLessThan(plainW, bigW, "过冲时方格缩小");
        Assert.AreEqual(bigW, big.ToPixelY(0) - big.ToPixelY(1), 1e-9, "缩小后仍是正方形");
        Assert.AreEqual(big.ToPixelX(0), 260 - big.ToPixelX(1), 1e-9, "缩小后仍水平居中");
        Assert.IsGreaterThanOrEqualTo(0, big.ToPixelY(e.P.ViewMaxY), "显示范围放得下");
        Assert.IsLessThanOrEqualTo(260, big.ToPixelY(e.P.ViewMinY));
        Assert.IsGreaterThan(5, big.ToPixelY(1.9) - big.ToPixelY(e.P.ViewMaxY), "控制点不贴边");
    }

    // ================= 其他 =================

    [TestMethod]
    public void SpecialEasing_DragApproximateHandle_ConvertsToBezier()
    {
        var e = Create();
        e.P.UseCurve(new PresetEasing(EasingPreset.BackOut));
        Assert.IsFalse(e.P.IsEditable);
        Assert.AreEqual(new BezierEasing(0.34, 1.56, 0.64, 1), e.P.HandlePoints);
        Assert.IsGreaterThan(1.56, e.P.ViewMaxY, "纵向范围包含近似控制点的过冲");

        // 拖动近似控制点 (原地按下松开也算) 即转为贝塞尔
        var layout = e.P.LayoutFor(300, 300);
        Assert.IsTrue(e.P.PointerPressed(layout, layout.ToPixelX(0.64), layout.ToPixelY(1)));
        e.P.PointerMoved(layout, layout.ToPixelX(0.6), layout.ToPixelY(1), InputModifiers.Shift);
        e.P.PointerReleased();
        Assert.AreEqual(new BezierEasing(0.34, 1.56, 0.6, 1), e.P.Curve);

        // 无法近似的 (弹跳) 没有控制点
        e.P.UseCurve(new PresetEasing(EasingPreset.BounceOut));
        Assert.IsNull(e.P.HandlePoints);
        Assert.AreEqual("—", e.P.X1.DisplayText);
        Assert.AreEqual(0, e.P.HitTestHandle(e.P.LayoutFor(100, 100), 50, 50));
    }

    [TestMethod]
    public void Favorites_UnknownEntrySkipped_OthersKept_OriginalBackedUp()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FavPath)!);
        string original = """[{"name":"好","easing":[0.25,0.1,0.25,1]},{"name":"未来的","easing":{"kind":"from-the-future"}},{"name":"也好","easing":"hold"}]""";
        File.WriteAllText(FavPath, original);
        var store = new EasingFavoritesStore(FavPath);
        var loaded = store.Load();
        CollectionAssert.AreEqual(new[] { "好", "也好" }, loaded.Select(f => f.Name).ToArray());
        Assert.AreEqual(original, File.ReadAllText(FavPath + ".bak"));

        // 整个文件坏了: 空列表, 也备份
        File.WriteAllText(FavPath, "{not json");
        Assert.IsEmpty(store.Load());
        Assert.AreEqual("{not json", File.ReadAllText(FavPath + ".1.bak"));
    }

    [TestMethod]
    public void Vec2Property_Supported_DiscreteNot()
    {
        Assert.IsTrue(EasingPanelViewModel.SupportsEasing(new AnimatedProperty<Vec2>(Vec2.Zero)));
        Assert.IsFalse(EasingPanelViewModel.SupportsEasing(new AnimatedProperty<bool>(false)));
    }
    // ================= 自定义 (公式 + 定义域) =================

    [TestMethod]
    public void Custom_TypingUpdatesCurveLive_HeaderName()
    {
        var e = Create();
        e.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        Assert.AreEqual("0", e.P.CustomStart);
        Assert.AreEqual("1", e.P.CustomEnd);
        e.P.CustomFormula = "x^2";
        Assert.AreEqual(new MathEasing("x^2"), e.P.Curve);
        Assert.AreEqual("自定义: x^2", e.P.CurveName, "定义域 [0, 1] 不显示");
        Assert.IsNull(e.P.HandlePoints, "公式曲线没有控制点");
        Assert.IsFalse(e.P.HasCustomError);

        e.P.CustomFormula = "sin(x)";
        e.P.CustomStart = "5";
        e.P.CustomEnd = "10";
        Assert.AreEqual(new MathEasing("sin(x)", 5, 10), e.P.Curve);
        Assert.AreEqual("自定义: sin(x), [5, 10]", e.P.CurveName);
        Assert.AreEqual("math: sin(x); 5, 10", e.P.CurveText);
        Assert.AreEqual(0, e.P.Samples[0].Y, 1e-12);
        Assert.AreEqual(1, e.P.Samples[^1].Y, 1e-12);

        // 常量表达式也能当定义域; a > b 合法 (倒着取), 只提示
        e.P.CustomEnd = "Math.PI";
        Assert.IsFalse(e.P.HasCustomError, e.P.CustomError);
        Assert.AreEqual(new MathEasing("sin(x)", 5, Math.PI), e.P.Curve);
        StringAssert.Contains(e.P.CustomHint, "a > b: x 从 a 倒着取到 b");
        // a = b 才是错误
        e.P.CustomEnd = "5";
        StringAssert.Contains(e.P.CustomError, "定义域两端不能相同 (a = b)");
        Assert.AreEqual(new MathEasing("sin(x)", 5, Math.PI), e.P.Curve, "保持上一条有效曲线");
        e.P.CustomStart = "0";
        e.P.CustomEnd = "pi/2";
        Assert.AreEqual(new MathEasing("sin(x)", 0, Math.PI / 2), e.P.Curve);
        Assert.AreEqual("pi/2", e.P.CustomEnd, "保留用户的原文");
    }

    [TestMethod]
    public void Custom_Invalid_KeepsLastValidCurve_ApplyDisabledOnlyOnCustomTab()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a);
        e.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        e.P.CustomFormula = "x^3";
        var valid = e.P.Curve;
        Assert.IsTrue(e.P.ApplyCommand.CanExecute(null));

        e.P.CustomFormula = "x^3 +";
        Assert.IsTrue(e.P.HasCustomError);
        Assert.AreEqual(valid, e.P.Curve, "保持上一条有效曲线");
        Assert.IsFalse(e.P.CanApply);
        Assert.IsFalse(e.P.ApplyCommand.CanExecute(null));

        e.P.CustomFormula = "1/(x*(1-x))";
        StringAssert.Contains(e.P.CustomError, "都取值过大");
        e.P.CustomFormula = "0/(x-0.5)";
        StringAssert.Contains(e.P.CustomError, "定义域内有无定义的值 (x = 0.5)");
        e.P.CustomStart = "abc";
        e.P.CustomFormula = "x";
        StringAssert.Contains(e.P.CustomError, "a 不是数");
        e.P.CustomStart = "";
        StringAssert.Contains(e.P.CustomError, "请填写");
        Assert.AreEqual(valid, e.P.Curve);

        // 换到别的栏选了预设: 能应用
        e.P.PresetTabIndex = 1;
        Assert.IsTrue(e.P.ApplyCommand.CanExecute(null));
        e.P.UsePresetCommand.Execute(EasingPresets.Bezier[1]);
        e.P.ApplyCommand.Execute(null);
        Assert.AreEqual(EasingPresets.Bezier[1].Easing, Easings(e).First());

        // 改回来就能应用
        e.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        Assert.IsFalse(e.P.CanApply);
        e.P.CustomStart = "0";
        Assert.IsFalse(e.P.HasCustomError);
        Assert.IsTrue(e.P.ApplyCommand.CanExecute(null));
        e.P.ApplyCommand.Execute(null);
        Assert.AreEqual(new MathEasing("x"), Easings(e).First());

        // 空公式不算错误
        e.P.CustomFormula = "";
        Assert.IsFalse(e.P.HasCustomError);
    }

    [TestMethod]
    public void Custom_ReversedDomain_ShowsHintNotError()
    {
        var e = Create();
        e.P.CustomFormula = "cos(x)";
        e.P.CustomEnd = "3.14159";
        Assert.IsFalse(e.P.HasCustomError);
        Assert.IsTrue(e.P.HasCustomHint);
        StringAssert.Contains(e.P.CustomHint, "翻转");
        Assert.AreEqual(1, e.P.Curve.Evaluate(1), 1e-12);
        e.P.CustomFormula = "sin(x)";
        Assert.IsFalse(e.P.HasCustomHint);
    }

    [TestMethod]
    [DataRow("Math.sin(x);5,10", "Math.sin(x)", "5", "10")]
    [DataRow("sin(x); 5; 10", "sin(x)", "5", "10")]
    [DataRow("x**2+2;1;2", "x**2+2", "1", "2")]
    [DataRow("pow(x, 2); [-1, 2]", "pow(x, 2)", "-1", "2")]
    [DataRow(" cos(x) ; 0 , pi ", "cos(x)", "0", "pi")]
    public void Custom_PasteOneLine_SplitsIntoFields(string pasted, string formula, string a, string b)
    {
        var e = Create();
        e.P.CustomFormula = pasted; // 一次插入多个字符 = 粘贴
        Assert.AreEqual(formula, e.P.CustomFormula);
        Assert.AreEqual(a, e.P.CustomStart);
        Assert.AreEqual(b, e.P.CustomEnd);
        Assert.IsFalse(e.P.HasCustomError, e.P.CustomError);
        Assert.IsInstanceOfType<MathEasing>(e.P.Curve);
    }

    [TestMethod]
    public void Custom_TypingOneLine_EvaluatesLive_SplitsOnCommit()
    {
        var e = Create();
        foreach (char c in "sin(x);5,10") e.P.CustomFormula += c;
        // 逐字输入不拆 (光标下的文字不能被挪走), 但已经按这一行求值
        Assert.AreEqual("sin(x);5,10", e.P.CustomFormula);
        Assert.AreEqual(new MathEasing("sin(x)", 5, 10), e.P.Curve);
        Assert.AreEqual("0", e.P.CustomStart);

        e.P.CustomFormula = "sin(x);5,";
        StringAssert.Contains(e.P.CustomError, "f(x); a, b");
        e.P.CustomFormula = "sin(x);5,10";
        e.P.CommitCustomFormula();
        Assert.AreEqual("sin(x)", e.P.CustomFormula);
        Assert.AreEqual("5", e.P.CustomStart);
        Assert.AreEqual("10", e.P.CustomEnd);
        Assert.AreEqual(new MathEasing("sin(x)", 5, 10), e.P.Curve);
    }

    [TestMethod]
    public void Custom_Favorites_RoundTrip_RestoresFields()
    {
        var e = Create();
        e.P.CustomFormula = "Math.sin(x)";
        e.P.CustomStart = "5";
        e.P.CustomEnd = "10";
        var curve = e.P.Curve;
        e.P.AddFavorite("正弦段");
        StringAssert.Contains(File.ReadAllText(FavPath), "\"domain\"");

        var other = Create();
        Assert.AreEqual(curve, other.P.Favorites[0].Easing);
        Assert.AreEqual("", other.P.CustomFormula);
        other.P.UseFavoriteCommand.Execute(other.P.Favorites[0]);
        Assert.AreEqual(curve, other.P.Curve);
        other.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        Assert.AreEqual("Math.sin(x)", other.P.CustomFormula);
        Assert.AreEqual("5", other.P.CustomStart);
        Assert.AreEqual("10", other.P.CustomEnd);
        Assert.IsFalse(other.P.HasCustomError);

        // 翻转的也带提示
        other.P.UseCurve(new MathEasing("cos(x)", 0, Math.PI));
        Assert.AreEqual(CustomEasingInput.Exact(Math.PI), other.P.CustomEnd);
        Assert.IsTrue(other.P.HasCustomHint);

        // 选中关键帧不载入它的缓动 (刷子)
        var (a, _, _) = AddThree(other, new MathEasing("x^5"), Easing.Linear, Easing.Linear);
        Select(other, a);
        Assert.AreEqual("cos(x)", other.P.CustomFormula);
    }

    [TestMethod]
    public void Custom_EasingText_DomainRoundTrip()
    {
        var m = new MathEasing("sin(x)", 5, 10.5);
        Assert.AreEqual("math: sin(x); 5, 10.5", EasingText.Format(m));
        Assert.IsTrue(EasingText.TryParse(EasingText.Format(m), out var back));
        Assert.AreEqual(m, back);
        // 两端值相同: 不是错误 (按幅度 k 动)
        Assert.IsTrue(EasingText.TryParse("math: sin(pi*x)", out var flat));
        Assert.IsTrue(((MathEasing)flat).HasFlatEnds);
        Assert.IsFalse(EasingText.TryParse("math: sin(x); 5", out _));
    }

    // ================= 读取 =================

    /// <summary>在旋转属性上加 n 个关键帧 (每 100ms 一个), 缓动依次取 <paramref name="easings"/>。</summary>
    private static List<Keyframe<double>> AddMany(Env e, params Easing[] easings)
    {
        var list = new List<Keyframe<double>>();
        for (int i = 0; i < easings.Length; i++)
        {
            var k = new Keyframe<double>(TimeRef.Ms(i * 100), i, easings[i]);
            e.Rotation.AddKeyframe(k);
            list.Add(k);
        }
        return list;
    }

    [TestMethod]
    public void Read_DisabledWithoutKeyframes()
    {
        var e = Create();
        Assert.IsFalse(e.P.ReadCommand.CanExecute(null));
        var (a, _, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a);
        Assert.IsTrue(e.P.ReadCommand.CanExecute(null));
        e.T.Selection.SelectKeyframes([]);
        Assert.IsFalse(e.P.ReadCommand.CanExecute(null));
    }

    [TestMethod]
    public void Read_OneKeyframe_LoadsItsEasing_SwitchesTab_DoesNotApply()
    {
        var e = Create();
        var bez = new BezierEasing(0.1, 0.8, 0.3, 1);
        var cubic = new PresetEasing(EasingPreset.CubicOut);
        var math = new MathEasing("sin(x)", 5, 10);
        var (a, b, c) = AddThree(e, bez, cubic, math);
        e.P.UseCurve(Easing.Hold);

        Select(e, b);
        e.P.ReadCommand.Execute(null);
        Assert.AreEqual(cubic, e.P.Curve);
        Assert.AreEqual(EasingPanelViewModel.SpecialTabIndex, e.P.PresetTabIndex, "特殊缓动 → 特殊栏");
        Assert.IsFalse(e.P.HasCandidates);

        Select(e, a);
        e.P.ReadCommand.Execute(null);
        Assert.AreEqual(bez, e.P.Curve);
        Assert.AreEqual(EasingPanelViewModel.BezierTabIndex, e.P.PresetTabIndex, "贝塞尔 → 贝塞尔栏");

        // 公式 → 自定义栏, 三个框填好 (即使框里原来是输错的文字)
        e.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        e.P.CustomFormula = "x +";
        Assert.IsTrue(e.P.HasCustomError);
        Select(e, c);
        e.P.ReadCommand.Execute(null);
        Assert.AreEqual(math, e.P.Curve);
        Assert.AreEqual(EasingPanelViewModel.CustomTabIndex, e.P.PresetTabIndex);
        Assert.AreEqual("sin(x)", e.P.CustomFormula);
        Assert.AreEqual("5", e.P.CustomStart);
        Assert.AreEqual("10", e.P.CustomEnd);
        Assert.IsFalse(e.P.HasCustomError);
        Assert.IsTrue(e.P.CanApply);

        // 读取不写关键帧, 也不进撤销栈
        CollectionAssert.AreEqual(new Easing[] { bez, cubic, math }, Easings(e).ToArray());
        Assert.IsFalse(e.S.History.CanUndo);

        // 线性、定格在贝塞尔栏
        Assert.AreEqual(EasingPanelViewModel.BezierTabIndex, EasingPanelViewModel.TabFor(Easing.Linear));
        Assert.AreEqual(EasingPanelViewModel.BezierTabIndex, EasingPanelViewModel.TabFor(Easing.Hold));
    }

    [TestMethod]
    public void Read_TwoKeyframes_ReadsTheSegmentBetweenThem()
    {
        var e = Create();
        var first = new PresetEasing(EasingPreset.QuadIn);
        var second = new PresetEasing(EasingPreset.QuadOut);
        var (a, b, _) = AddThree(e, first, second, Easing.Linear);

        // 到下一个 (默认): 前一个关键帧的缓动, 与选择的先后无关
        e.T.Selection.SelectKeyframes([new KeyframeRef(e.Rotation, b), new KeyframeRef(e.Rotation, a)]);
        e.P.ReadCommand.Execute(null);
        Assert.AreEqual(first, e.P.Curve);
        Assert.IsFalse(e.P.HasCandidates);

        // 从上一个: 那一段由后一个关键帧决定
        e.S.Chart.EasingDirection = EasingDirection.FromPrevious;
        e.P.UseCurve(Easing.Hold);
        e.P.ReadCommand.Execute(null);
        Assert.AreEqual(second, e.P.Curve);
    }

    [TestMethod]
    public void Read_TwoKeyframesSameTime_DifferentEasings_ShowsCandidates()
    {
        var e = Create();
        var ka = new Keyframe<double>(TimeRef.Ms(0), 0, Easing.Hold);
        var kb = new Keyframe<double>(TimeRef.Ms(0), 1, Easing.Linear);
        e.Rotation.AddKeyframe(ka);
        ((IAnimatedProperty)e.Line.Properties.Opacity).AddKeyframe(kb);
        e.T.Selection.SelectKeyframes([new KeyframeRef(e.Rotation, ka), new KeyframeRef(e.Line.Properties.Opacity, kb)]);
        e.P.ReadCommand.Execute(null);
        Assert.IsTrue(e.P.HasCandidates, "同一时刻分不出先后, 让用户挑");
        Assert.HasCount(2, e.P.Candidates);
    }

    [TestMethod]
    public void Read_ManyIdentical_LoadsDirectly()
    {
        var e = Create();
        var cubic = new PresetEasing(EasingPreset.CubicInOut);
        var kfs = AddMany(e, cubic, cubic, cubic, cubic);
        Select(e, [.. kfs]);
        e.P.ReadCommand.Execute(null);
        Assert.AreEqual(cubic, e.P.Curve);
        Assert.IsFalse(e.P.HasCandidates);
    }

    [TestMethod]
    public void Read_ManyDifferent_ListsCandidates_SortedByCount_UseKeepsListOpen()
    {
        var e = Create();
        var quad = new PresetEasing(EasingPreset.QuadOut);
        var bez = new BezierEasing(0.2, 0.7, 0.4, 1);
        var math = new MathEasing("1/x", -1, 1);
        var favCurve = new BezierEasing(0.5, 0, 0.5, 1);
        e.P.UseCurve(favCurve);
        e.P.AddFavorite("我的超长名字的收藏曲线");
        var kfs = AddMany(e, bez, quad, quad, math, quad, bez, favCurve, Easing.Hold);
        Select(e, [.. kfs]);
        e.P.UseCurve(Easing.Linear);

        e.P.ReadCommand.Execute(null);
        Assert.IsTrue(e.P.HasCandidates);
        Assert.AreEqual(Easing.Linear, e.P.Curve, "列出候选时不改当前曲线");
        Assert.AreEqual("8 个关键帧有 5 种缓动, 点一种读取", e.P.CandidatesTitle);
        // 按个数从多到少, 一样多按最早的关键帧
        CollectionAssert.AreEqual(new Easing[] { quad, bez, math, favCurve, Easing.Hold }, e.P.Candidates.Select(c => c.Easing).ToArray());
        CollectionAssert.AreEqual(new[] { 3, 2, 1, 1, 1 }, e.P.Candidates.Select(c => c.Count).ToArray());
        Assert.AreEqual("二次 缓出", e.P.Candidates[0].Name);
        Assert.AreEqual("我的超长名字的收藏曲线", e.P.Candidates[3].Name, "收藏过的用收藏名");
        Assert.AreEqual("定格", e.P.Candidates[4].Name);
        Assert.AreEqual("×3", e.P.Candidates[0].CountText);
        StringAssert.Contains(e.P.Candidates[2].ToolTip, "math: 1/x; -1, 1");

        // 点候选: 载入并切栏, 列表不收起 (可以接着比较)
        e.P.UseCandidateCommand.Execute(e.P.Candidates[2]);
        Assert.AreEqual(math, e.P.Curve);
        Assert.AreEqual(EasingPanelViewModel.CustomTabIndex, e.P.PresetTabIndex);
        Assert.AreEqual("1/x", e.P.CustomFormula);
        Assert.IsTrue(e.P.HasCustomWarning, "奇点: 警告");
        Assert.IsTrue(e.P.HasCandidates);
        e.P.UseCandidateCommand.Execute(e.P.Candidates[0]);
        Assert.AreEqual(quad, e.P.Curve);
        Assert.AreEqual(EasingPanelViewModel.SpecialTabIndex, e.P.PresetTabIndex);
        CollectionAssert.AreEqual(new Easing[] { bez, quad, quad, math, quad, bez, favCurve, Easing.Hold }, Easings(e).ToArray(), "读取不写关键帧");

        // 收起
        e.P.CloseCandidatesCommand.Execute(null);
        Assert.IsFalse(e.P.HasCandidates);
        Assert.IsEmpty(e.P.Candidates);
    }

    [TestMethod]
    public void Read_Candidates_CloseWhenSelectionOrKeyframesChange()
    {
        var e = Create();
        var kfs = AddMany(e, Easing.Linear, Easing.Hold, new PresetEasing(EasingPreset.SineIn));
        Select(e, [.. kfs]);
        e.P.ReadCommand.Execute(null);
        Assert.IsTrue(e.P.HasCandidates);

        // 无关的界面刷新 (同样的选择) 不收起
        e.S.NotifyViewStateChanged();
        Assert.IsTrue(e.P.HasCandidates);

        // 换了选择: 收起
        Select(e, kfs[0], kfs[1]);
        Assert.IsFalse(e.P.HasCandidates);

        // 应用 (关键帧的缓动变了): 收起
        Select(e, [.. e.Rotation.KeyframeList]);
        e.P.ReadCommand.Execute(null);
        Assert.IsTrue(e.P.HasCandidates);
        e.P.UseCandidateCommand.Execute(e.P.Candidates[0]);
        e.P.ApplyCommand.Execute(null);
        Assert.IsFalse(e.P.HasCandidates);
    }

    // ================= + (立即收藏) =================

    [TestMethod]
    public void AddCurrentToFavorites_AddsWithDefaultName_NoDuplicates_Persists()
    {
        var e = Create();
        var c1 = new BezierEasing(0.3, 0, 0.7, 1);
        e.P.UseCurve(c1);
        Assert.IsTrue(e.P.AddCurrentToFavoritesCommand.CanExecute(null));
        e.P.AddCurrentToFavoritesCommand.Execute(null);
        Assert.HasCount(1, e.P.Favorites);
        Assert.AreEqual("收藏 1", e.P.Favorites[0].Name);
        Assert.AreEqual(c1, e.P.Favorites[0].Easing);
        Assert.AreEqual("已收藏为「收藏 1」", e.P.Notice);

        // 同样的曲线不重复收藏
        e.P.AddCurrentToFavoritesCommand.Execute(null);
        Assert.HasCount(1, e.P.Favorites);
        Assert.AreEqual("已在收藏里: 收藏 1", e.P.Notice);

        // 曲线一变提示就清掉
        e.P.UseCurve(new PresetEasing(EasingPreset.BackOut));
        Assert.AreEqual("", e.P.Notice);
        e.P.AddCurrentToFavoritesCommand.Execute(null);
        Assert.AreEqual("收藏 2", e.P.Favorites[1].Name);

        var reloaded = new EasingFavoritesStore(FavPath).Load();
        CollectionAssert.AreEqual(new[] { "收藏 1", "收藏 2" }, reloaded.Select(f => f.Name).ToArray());
    }

    [TestMethod]
    public void AddCurrentToFavorites_DisabledWhileCustomInputInvalid()
    {
        var e = Create();
        e.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        e.P.CustomFormula = "x^2 +";
        Assert.IsFalse(e.P.AddCurrentToFavoritesCommand.CanExecute(null));
        e.P.PresetTabIndex = EasingPanelViewModel.BezierTabIndex;
        Assert.IsTrue(e.P.AddCurrentToFavoritesCommand.CanExecute(null));
        e.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        e.P.CustomFormula = "x^2";
        Assert.IsTrue(e.P.AddCurrentToFavoritesCommand.CanExecute(null));
    }

    // ================= 收藏: 拖动排序 =================

    [TestMethod]
    [DataRow(0, 0, "A,B,C,D")] // 放回自己前面: 不动
    [DataRow(0, 1, "A,B,C,D")] // 放到自己后面: 不动
    [DataRow(0, 2, "B,A,C,D")]
    [DataRow(0, 4, "B,C,D,A")]
    [DataRow(3, 0, "D,A,B,C")]
    [DataRow(2, 1, "A,C,B,D")]
    [DataRow(1, 3, "A,C,B,D")]
    [DataRow(1, 99, "A,C,D,B")] // 超出范围: 放到最后
    public void MoveFavoriteTo_InsertsBeforeIndex_Persists(int from, int insertBefore, string expected)
    {
        var e = Create();
        foreach (var (n, i) in new[] { ("A", 0), ("B", 1), ("C", 2), ("D", 3) })
        {
            e.P.UseCurve(new BezierEasing(0.1 * (i + 1), 0, 0.5, 1));
            e.P.AddFavorite(n);
        }
        bool moved = e.P.MoveFavoriteTo(e.P.Favorites[from], insertBefore);
        Assert.AreEqual(expected != "A,B,C,D", moved);
        Assert.AreEqual(expected, string.Join(",", e.P.Favorites.Select(f => f.Name)));
        Assert.AreEqual(expected, string.Join(",", new EasingFavoritesStore(FavPath).Load().Select(f => f.Name)), "顺序写入文件");
    }

    // ================= 自定义: 奇点 =================

    [TestMethod]
    public void Custom_Singularity_WarnsInYellow_ApplyStaysEnabled_SavedCurveMatchesDisplay()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a);
        e.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        e.P.CustomFormula = "1/x";
        e.P.CustomStart = "-1";
        e.P.CustomEnd = "1";
        Assert.IsFalse(e.P.HasCustomError, e.P.CustomError);
        Assert.IsTrue(e.P.HasCustomWarning);
        Assert.AreEqual("在 x ≈ 0 附近取值过大, 已限制在 ±1e+4", e.P.CustomWarning);
        Assert.IsTrue(e.P.CanApply);
        Assert.IsTrue(e.P.ApplyCommand.CanExecute(null));
        var shown = e.P.Samples.ToArray();
        e.P.ApplyCommand.Execute(null);
        var saved = Easings(e).First();
        Assert.AreEqual(new MathEasing("1/x", -1, 1), saved);
        foreach (var (t, y) in shown.Where(p => p.X < 1)) Assert.AreEqual(y, saved.Evaluate(t), 1e-9, "存下的曲线与显示的一致");

        // NaN 仍是错误
        e.P.CustomFormula = "sqrt(x)";
        Assert.IsTrue(e.P.HasCustomError);
        Assert.IsFalse(e.P.HasCustomWarning);
        Assert.IsFalse(e.P.CanApply);
        // 回到正常的公式警告消失
        e.P.CustomFormula = "x^3";
        Assert.IsFalse(e.P.HasCustomWarning);
    }

    [TestMethod]
    public void Custom_ReversedDomain_AllowedWithHint()
    {
        var e = Create();
        e.P.CustomFormula = "x^2";
        e.P.CustomStart = "2";
        e.P.CustomEnd = "1";
        Assert.IsFalse(e.P.HasCustomError, e.P.CustomError);
        Assert.AreEqual(new MathEasing("x^2", 2, 1), e.P.Curve);
        Assert.AreEqual("a > b: x 从 a 倒着取到 b\nf(a) > f(b): 曲线已上下翻转", e.P.CustomHint);
        Assert.AreEqual("自定义: x^2, [2, 1]", e.P.CurveName);
        Assert.IsTrue(EasingText.TryParse(e.P.CurveText, out var back));
        Assert.AreEqual(e.P.Curve, back);
    }

    [TestMethod]
    public void SwitchingTabs_NeverChangesCurve()
    {
        var e = Create();
        e.P.PresetTabIndex = EasingPanelViewModel.CustomTabIndex;
        e.P.CustomFormula = "x^3";
        e.P.CustomFormula = "x^3 +"; // 自定义栏里留着输错的文字
        var curve = new PresetEasing(EasingPreset.ElasticOut);
        e.P.UseCurve(curve);
        for (int round = 0; round < 2; round++)
            foreach (int tab in new[] { 0, 1, 2, 3, 2, 1, 0, 3 })
            {
                e.P.PresetTabIndex = tab;
                Assert.AreEqual(curve, e.P.Curve, $"切到第 {tab} 栏");
            }
    }
}
