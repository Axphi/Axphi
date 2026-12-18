using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class ValueChoicesTests
{
    [TestMethod]
    public void DiscreteTypes_HaveChoices_InCycleOrder()
    {
        CollectionAssert.AreEqual(new object[] { false, true }, ValueChoices.Of(typeof(bool))!.ToArray());
        CollectionAssert.AreEqual(new object[] { NoteKind.Tap, NoteKind.Drag, NoteKind.Hold, NoteKind.Flick }, ValueChoices.Of(typeof(NoteKind))!.ToArray());
        Assert.IsNull(ValueChoices.Of(typeof(double)));
        Assert.IsNull(ValueChoices.Of(typeof(Vec2)));
        Assert.IsTrue(ValueChoices.IsChoice(typeof(NoteKind)));
        Assert.IsFalse(ValueChoices.IsChoice(typeof(double)));
    }

    [TestMethod]
    public void Step_WrapsBothWays_UnknownValueStartsAtEnds()
    {
        Assert.IsTrue((bool)ValueChoices.Step(false, 1));
        Assert.IsFalse((bool)ValueChoices.Step(true, 1));
        Assert.IsFalse((bool)ValueChoices.Step(true, -1));
        Assert.AreEqual(NoteKind.Tap, ValueChoices.Step(NoteKind.Flick, 1));
        Assert.AreEqual(NoteKind.Flick, ValueChoices.Step(NoteKind.Tap, -1));
        Assert.AreEqual(NoteKind.Hold, ValueChoices.Step(NoteKind.Tap, 2));
        Assert.AreEqual(NoteKind.Tap, ValueChoices.Step((NoteKind)99, 1));
        Assert.AreEqual(NoteKind.Flick, ValueChoices.Step((NoteKind)99, -1));
        StringAssert.Contains(ValueChoices.Tooltip("种类", typeof(NoteKind)), "Tap → Drag → Hold → Flick");
    }
}
