using Axphi.Core.Animation;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>缓动面板的"转成表达式": 与"应用"改同样的段, 一步撤销 (值相同由 Axphi.Expressions.Tests 用真正的运行时检查)。</summary>
[TestClass]
public sealed class EasingConvertTests
{
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("axphi-easing-convert-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private (DocumentSession S, TimelineViewModel T, EasingPanelViewModel P) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var p = new EasingPanelViewModel(s, t.Selection, new EasingFavoritesStore(Path.Combine(_dir, "fav.json")));
        return (s, t, p);
    }

    [TestMethod]
    public void SameSegmentsAsApply_OneUndoStep()
    {
        var (s, t, p) = Create();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        Easing bezier = new BezierEasing(0.2, 0.8, 0.3, 1), quad = new PresetEasing(EasingPreset.QuadOut);
        var a = new Keyframe<double>(TimeRef.Ms(0), 0, bezier);
        var b = new Keyframe<double>(TimeRef.Ms(1000), 50, quad);
        var c = new Keyframe<double>(TimeRef.Ms(2000), 80, Easing.Linear);
        rot.Add(a);
        rot.Add(b);
        rot.Add(c);
        Assert.IsFalse(p.ConvertToExpressionCommand.CanExecute(null), "没选中关键帧");

        // 选中 A、B: 只转换 A → B 这一段 (与"应用"相同, B → C 不动)
        t.Selection.SelectKeyframes([new KeyframeRef(rot, a), new KeyframeRef(rot, b)]);
        Assert.IsTrue(p.ConvertToExpressionCommand.CanExecute(null));
        int undoBefore = s.History.UndoCount;
        p.ConvertToExpressionCommand.Execute(null);

        Assert.AreEqual(undoBefore + 1, s.History.UndoCount, "一步撤销");
        var (k0, k1, k2) = (rot.Keyframes[0], rot.Keyframes[1], rot.Keyframes[2]);
        Assert.AreEqual(Easing.Linear, k0.Easing);
        Assert.AreEqual(quad, k1.Easing, "B → C 不动");
        Assert.IsNotNull(k0.ValueExpression);
        Assert.AreEqual(k0.ValueExpression, k1.ValueExpression, "两端同一个表达式");
        Assert.IsNull(k2.ValueExpression);
        StringAssert.Contains(p.Notice, "1 段");

        s.History.Undo();
        Assert.AreEqual(bezier, rot.Keyframes[0].Easing);
        Assert.IsNull(rot.Keyframes[0].ValueExpression);
        Assert.IsNull(rot.Keyframes[1].ValueExpression);
    }

    [TestMethod]
    public void ExistingExpression_Skipped_Reported()
    {
        var (s, t, p) = Create();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        var a = new Keyframe<double>(TimeRef.Ms(0), 0, new PresetEasing(EasingPreset.SineIn)) { ValueExpression = "value + 1" };
        var b = new Keyframe<double>(TimeRef.Ms(1000), 50);
        rot.Add(a);
        rot.Add(b);
        t.Selection.SelectKeyframes([new KeyframeRef(rot, a)]);
        int undoBefore = s.History.UndoCount;
        p.ConvertToExpressionCommand.Execute(null);

        Assert.AreEqual(undoBefore, s.History.UndoCount, "没有变化, 不记撤销");
        Assert.AreEqual("value + 1", rot.Keyframes[0].ValueExpression);
        StringAssert.Contains(p.Notice, "跳过 1 段");
    }
}
