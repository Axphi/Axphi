using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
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

    private sealed record Env(DocumentSession S, TimelineViewModel T, EasingPanelViewModel P, FakeClipboard Clip)
    {
        public JudgeLine Line => S.Chart.Lines[0];
        public IAnimatedProperty Rotation => Line.Properties.Rotation;
    }

    private Env Create(FakeClipboard? clip = null)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        clip ??= new FakeClipboard();
        return new Env(s, t, new EasingPanelViewModel(s, t, clip, new EasingFavoritesStore(FavPath)), clip);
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
        e.T.SelectKeyframes(kfs.Select(k => new KeyframeRef(e.Rotation, k)));

    private static IEnumerable<Easing> Easings(Env e) => e.Rotation.KeyframeList.Select(k => k.Easing);

    // ================= 选择 =================

    [TestMethod]
    public void Selection_Uniform_LoadsCurve_Mixed_ShowsMultiple_KeepsBuffer()
    {
        var e = Create();
        var cubic = new PresetEasing(EasingPreset.CubicOut);
        var (a, b, c) = AddThree(e, cubic, cubic, Easing.Linear);

        Assert.IsFalse(e.P.HasKeyframes);
        Assert.AreEqual("未选中关键帧", e.P.SelectionText);

        Select(e, a, b);
        Assert.AreEqual(cubic, e.P.Curve);
        Assert.IsFalse(e.P.IsMixed);
        Assert.AreEqual(2, e.P.EligibleCount);
        Assert.IsFalse(e.P.HasPendingChange);

        Select(e, a, c);
        Assert.IsTrue(e.P.IsMixed);
        StringAssert.Contains(e.P.SelectionText, "多个");
        Assert.AreEqual(cubic, e.P.Curve, "多选且不同时保留当前曲线");
        Assert.IsTrue(e.P.HasPendingChange);
    }

    [TestMethod]
    public void LayerSelectionChange_DoesNotOverwriteEditedCurve()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a);
        e.P.UsePresetCommand.Execute(EasingPresets.All.First(p => p.Name == "ease"));
        e.T.SelectLine(e.Line, toggle: false); // 关键帧选择没变
        Assert.AreEqual(EasingPresets.CssEase, e.P.Curve);
        Assert.AreEqual(Easing.Linear, a.Easing, "没点应用不写入");
    }

    [TestMethod]
    public void BpmKeyframes_AreIgnored()
    {
        var e = Create();
        var k = new TempoKeyframe(TimeRef.Beat(4), 150);
        e.S.Chart.Tempo.AddKeyframe(k);
        e.T.SelectKeyframes([new KeyframeRef(e.S.Chart.TempoProperty, k)]);
        Assert.IsFalse(e.P.HasKeyframes);
        Assert.IsFalse(e.P.ApplyCommand.CanExecute(null));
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

        CollectionAssert.AreEqual(new Easing[] { curve, curve, Easing.Linear }, Easings(e).ToArray());
        Assert.AreEqual(undoBefore + 1, e.S.History.UndoCount);
        Assert.AreEqual("应用缓动", e.S.History.UndoDescription);
        Assert.HasCount(2, e.T.SelectedKeyframes, "选择换成新的关键帧实例");
        Assert.IsTrue(e.T.SelectedKeyframes.All(r => e.Rotation.IndexOfKeyframe(r.Keyframe) >= 0 && r.Keyframe.Easing.Equals(curve)));
        Assert.IsFalse(e.P.IsMixed);
        Assert.IsFalse(e.P.HasPendingChange);

        e.S.History.Undo();
        CollectionAssert.AreEqual(new Easing[] { Easing.Linear, new PresetEasing(EasingPreset.SineIn), Easing.Linear }, Easings(e).ToArray());
        Assert.AreSame(a, e.Rotation.KeyframeList.Single(k => k.Time == a.Time));
        _ = c;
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
        e.P.PointerMoved(layout, layout.ToPixelX(-0.5), layout.ToPixelY(1.2), snap: false);
        e.P.PointerReleased();

        var b = (BezierEasing)e.P.Curve;
        Assert.AreEqual(0, b.X1, "X 限制在 [0,1]");
        Assert.AreEqual(1.2, b.Y1, 1e-9);
        Assert.AreEqual(Easing.Linear, e.Rotation.KeyframeList[0].Easing);
        Assert.AreEqual(0, e.S.History.UndoCount);
        Assert.IsTrue(e.P.HasPendingChange);
    }

    [TestMethod]
    public void DragHandle_Live_MergesIntoOneUndoStep_CancelRestores()
    {
        var e = Create();
        var (a, b, _) = AddThree(e, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(e, a, b);
        e.P.LiveApply = true;
        int before = e.S.History.UndoCount;

        var layout = e.P.LayoutFor(300, 300);
        var p2 = EasingPresets.LinearBezier;
        Assert.IsTrue(e.P.PointerPressed(layout, layout.ToPixelX(p2.X2), layout.ToPixelY(p2.Y2)));
        Assert.AreEqual(2, e.P.DragHandle);
        for (int i = 1; i <= 5; i++)
            e.P.PointerMoved(layout, layout.ToPixelX(0.5 + i * 0.05), layout.ToPixelY(1 + i * 0.1), snap: true);
        Assert.AreEqual(e.P.Curve, e.Rotation.KeyframeList[0].Easing, "拖动中实时写入");
        e.P.PointerReleased();

        Assert.AreEqual(before + 1, e.S.History.UndoCount, "一次拖动一步撤销");
        var final = (BezierEasing)e.P.Curve;
        Assert.AreEqual(0.75, final.X2, 1e-9);
        Assert.AreEqual(1.5, final.Y2, 1e-9);
        Assert.IsTrue(Easings(e).Take(2).All(x => x.Equals(final)));
        Assert.HasCount(2, e.T.SelectedKeyframes);

        e.S.History.Undo();
        Assert.IsTrue(Easings(e).All(x => x.Equals(Easing.Linear)));

        // 取消拖动: 回滚, 选择恢复为原来的关键帧
        Select(e, a, b);
        Assert.IsTrue(e.P.PointerPressed(layout, layout.ToPixelX(p2.X2), layout.ToPixelY(p2.Y2)));
        e.P.PointerMoved(layout, layout.ToPixelX(0.9), layout.ToPixelY(0.1), snap: false);
        Assert.AreNotEqual(Easing.Linear, e.Rotation.KeyframeList[0].Easing);
        e.P.CancelInteraction();
        Assert.IsTrue(Easings(e).All(x => x.Equals(Easing.Linear)));
        Assert.AreEqual(Easing.Linear, e.P.Curve);
        Assert.HasCount(2, e.T.SelectedKeyframes);
        Assert.IsTrue(e.T.IsSelected(new KeyframeRef(e.Rotation, a)));
    }

    [TestMethod]
    public void ScrubValue_Live_OneUndoStep_TextCommit_Clamps()
    {
        var e = Create();
        var (a, _, _) = AddThree(e, new PresetEasing(EasingPreset.CubicOut), Easing.Linear, Easing.Linear);
        Select(e, a);
        Assert.AreEqual("—", e.P.X1.DisplayText, "预设曲线不能直接编辑");
        e.P.LiveApply = true;

        e.P.Y1.BeginScrub();
        e.P.Y1.ScrubTo(0.1);
        e.P.Y1.ScrubTo(0.2);
        e.P.Y1.EndScrub();
        Assert.AreEqual(1, e.S.History.UndoCount);
        var b = (BezierEasing)e.Rotation.KeyframeList[0].Easing;
        Assert.AreEqual(0.33, b.X1, 1e-9, "从三次缓出的贝塞尔近似开始");
        Assert.AreEqual(1.2, b.Y1, 1e-9);

        Assert.IsTrue(e.P.X2.TryCommitText("1.7"));
        Assert.AreEqual(1, ((BezierEasing)e.P.Curve).X2);
        Assert.AreEqual(e.P.Curve, e.Rotation.KeyframeList[0].Easing);
        Assert.AreEqual(2, e.S.History.UndoCount);
        Assert.IsFalse(e.P.X1.TryCommitText("abc"));
    }

    // ================= 复制 / 粘贴 =================

    [TestMethod]
    public async Task CopyPaste_ViaSystemClipboard_AppliesToSelection()
    {
        var clip = new FakeClipboard();
        var e = Create(clip);
        var (a, b, _) = AddThree(e, new BezierEasing(0.1, 0.2, 0.3, 0.4), Easing.Linear, Easing.Linear);
        Select(e, a);
        await e.P.CopyCommand.ExecuteAsync(null);
        Assert.AreEqual("cubic-bezier(0.1, 0.2, 0.3, 0.4)", clip.Text);

        // 另一个窗口 (进程) 粘贴
        var other = Create(clip);
        var (oa, _, _) = AddThree(other, Easing.Linear, Easing.Linear, Easing.Linear);
        Select(other, oa);
        await other.P.PasteCommand.ExecuteAsync(null);
        Assert.AreEqual(new BezierEasing(0.1, 0.2, 0.3, 0.4), other.Rotation.KeyframeList[0].Easing);
        Assert.AreEqual("粘贴缓动", other.S.History.UndoDescription);

        // 剪贴板文本不可识别时用面板内部复制的
        Select(e, b);
        clip.Text = "随便什么";
        await e.P.PasteCommand.ExecuteAsync(null);
        Assert.AreEqual(new BezierEasing(0.1, 0.2, 0.3, 0.4), e.Rotation.KeyframeList[1].Easing);

        var fresh = Create(clip);
        await fresh.P.PasteCommand.ExecuteAsync(null);
        Assert.AreNotEqual("", fresh.P.Message);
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
        e.P.FavoriteName = "我的回弹";
        e.P.AddFavoriteCommand.Execute(null);
        e.P.UseCurve(new PresetEasing(EasingPreset.ExpoOut));
        var second = e.P.AddFavorite("");
        Assert.AreEqual("收藏 1", second.Name);
        Assert.IsTrue(File.Exists(FavPath));

        var reloaded = Create();
        Assert.HasCount(2, reloaded.P.Favorites);
        Assert.AreEqual("我的回弹", reloaded.P.Favorites[0].Name);
        Assert.AreEqual(curve, reloaded.P.Favorites[0].Easing);
        Assert.AreEqual(new PresetEasing(EasingPreset.ExpoOut), reloaded.P.Favorites[1].Easing);

        // 选中收藏载入曲线; 重命名、删除后持久化
        reloaded.P.SelectedFavorite = reloaded.P.Favorites[0];
        Assert.AreEqual(curve, reloaded.P.Curve);
        Assert.AreEqual("我的回弹", reloaded.P.FavoriteName);
        reloaded.P.FavoriteName = "  改名  ";
        reloaded.P.RenameFavoriteCommand.Execute(null);
        reloaded.P.DeleteFavorite(reloaded.P.Favorites[1]);

        var third = Create();
        Assert.HasCount(1, third.P.Favorites);
        Assert.AreEqual("改名", third.P.Favorites[0].Name);
    }

    [TestMethod]
    public void Favorites_CorruptFile_LoadsEmpty()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FavPath)!);
        File.WriteAllText(FavPath, "{ not json");
        var e = Create();
        Assert.IsEmpty(e.P.Favorites);
    }

    // ================= 其他 =================

    [TestMethod]
    public void ConvertToBezier_OnlyForApproximablePresets()
    {
        var e = Create();
        e.P.UseCurve(new PresetEasing(EasingPreset.BackOut));
        Assert.IsFalse(e.P.IsEditable);
        Assert.IsTrue(e.P.ConvertToBezierCommand.CanExecute(null));
        e.P.ConvertToBezierCommand.Execute(null);
        Assert.AreEqual(new BezierEasing(0.34, 1.56, 0.64, 1), e.P.Curve);
        Assert.IsGreaterThan(1.56, e.P.ViewMaxY, "纵向范围包含过冲");

        e.P.UseCurve(new PresetEasing(EasingPreset.BounceOut));
        Assert.IsFalse(e.P.ConvertToBezierCommand.CanExecute(null));
        Assert.AreEqual(0, e.P.HitTestHandle(e.P.LayoutFor(100, 100), 50, 50));
    }

    [TestMethod]
    public void Vec2Property_Supported_DiscreteNot()
    {
        Assert.IsTrue(EasingPanelViewModel.SupportsEasing(new AnimatedProperty<Vec2>(Vec2.Zero)));
        Assert.IsFalse(EasingPanelViewModel.SupportsEasing(new AnimatedProperty<bool>(false)));
    }
}
