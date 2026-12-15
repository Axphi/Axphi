using Axphi.Core.Editing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Preview;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class ExpressionSessionTests
{
    [TestMethod]
    public void SettingExpression_RebindsBeforeFrameCacheRecomputes_AndUndoRestores()
    {
        var s = new DocumentSession();
        var cache = new FrameCache(s);
        var line = s.Chart.Lines[0];
        Assert.AreEqual(0, cache.Get(0).Lines[0].World.M31, 1e-6);

        s.Execute(new SetExpressionCommand(line.Properties.Position, true, "vec(2, 0)"));
        Assert.AreEqual(2, cache.Get(0).Lines[0].World.M31, 1e-6);
        Assert.AreEqual(1, s.Expressions.BoundCount);

        s.History.Undo();
        Assert.AreEqual(0, cache.Get(0).Lines[0].World.M31, 1e-6);
        Assert.AreEqual(0, s.Expressions.BoundCount);
    }

    [TestMethod]
    public void ExpressionReferencingAnotherLine_FollowsItsEdits()
    {
        var s = new DocumentSession();
        var cache = new FrameCache(s);
        var a = s.Chart.Lines[0];
        var b = new Core.Model.JudgeLine { Name = "跟随" };
        s.Execute(new AddLineCommand(s.Chart, b));
        s.Execute(new SetExpressionCommand(b.Properties.Rotation, true, $"line('{a.Name}').rotation * 2"));

        s.Execute(new Core.History.SetValueCommand<double>("旋转", a.Properties.Rotation, "init", v => a.Properties.Rotation.InitialValue = v, 0, 30));
        Assert.AreEqual(60, b.Properties.Rotation.Evaluate(0, s.Chart.Rulers), 1e-9);
        Assert.AreEqual(60, cache.Evaluator.Evaluate(0) is var f ? Math.Round(Math.Atan2(f.Lines[1].World.M12, f.Lines[1].World.M11) * 180 / Math.PI, 6) : 0, 1e-6);
    }
}
