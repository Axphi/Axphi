using Axphi.Core.Mathematics;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

[TestClass]
public class NumericInputTests
{
    [TestMethod]
    public void Arithmetic_UsesDisplayUnitsAndWorksInSettings()
    {
        Assert.IsTrue(ValueFormat.TryParse(typeof(Vec2), "100 * 0.8, (6+2)/2", Vec2.Zero, out var value));
        Assert.AreEqual(new Vec2(80, 4), value);
        Assert.IsTrue(ValueFormat.TryDisplayNumber("+= 10*2%", 50, ValueUnit.Percent, out double v));
        Assert.AreEqual(70, v);
        Assert.IsTrue(ValueFormat.TryParseField("max(3, 10 * 2)", new Vec2(1, 2), ValueUnit.None, 1, out var pos));
        Assert.AreEqual(new Vec2(1, 20), pos);
        double number = 42;
        var box = new ScrubNumber(() => number, x => number = x, 0, 200, 1, "0");
        Assert.IsTrue(box.TryCommitText("100*0.8"));
        Assert.AreEqual(80, number);
        foreach (string text in new[] { "1/0", "x+2", "1+", "sqrt(-1)" })
            Assert.IsFalse(box.TryCommitText(text));
        Assert.AreEqual(80, number);
    }
}
