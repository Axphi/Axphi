using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>设置父级: 默认保持位置不动 (同 AE), 设置里可改为保留数值, 按住 Shift 反过来; 多条线一步撤销。</summary>
[TestClass]
public sealed class TimelineParentingTests
{
    private static (DocumentSession S, TimelineViewModel T, JudgeLine Parent, JudgeLine Child) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        var parent = s.Chart.Lines[0];
        parent.Properties.Position.InitialValue = new Vec2(2, 1);
        parent.Properties.Rotation.InitialValue = 90;
        t.NewLineCommand.Execute(null);
        var child = s.Chart.Lines[1];
        child.Properties.Position.InitialValue = new Vec2(1, 0);
        s.MarkDirty();
        return (s, t, parent, child);
    }

    private static LineRow RowOf(TimelineViewModel t, JudgeLine line) => t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, line));

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    private static Vec2 WorldOrigin(DocumentSession s, JudgeLine line) =>
        ParentConversion.WorldAt(s.Chart, line, 0).Transform(Vec2.Zero);

    private static void AssertNear(Vec2 expected, Vec2 actual)
    {
        Assert.AreEqual(expected.X, actual.X, 1e-9, $"{actual}");
        Assert.AreEqual(expected.Y, actual.Y, 1e-9, $"{actual}");
    }

    private static void PickWhip(TimelineViewModel t, JudgeLine child, JudgeLine parent, InputModifiers mods = InputModifiers.None)
    {
        double wx = t.Layout.ParentWhipX + 5;
        t.HeaderPointerPressed(wx, CenterY(t, RowOf(t, child)), InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(100, CenterY(t, RowOf(t, parent)), mods);
        t.HeaderPointerReleased(100, CenterY(t, RowOf(t, parent)), mods);
    }

    [TestMethod]
    public void PickWhip_Default_KeepsLineInPlace_OneUndo()
    {
        var (s, t, parent, child) = Create();
        var before = WorldOrigin(s, child);

        PickWhip(t, child, parent);
        Assert.AreEqual(parent.Id, child.ParentId);
        AssertNear(before, WorldOrigin(s, child));
        Assert.AreEqual(-90, child.Properties.Rotation.InitialValue, 1e-9);
        Assert.AreEqual("设置父级", s.History.UndoDescription);

        s.History.Undo();
        Assert.IsNull(child.ParentId);
        Assert.AreEqual(new Vec2(1, 0), child.Properties.Position.InitialValue);
        Assert.AreEqual(0, child.Properties.Rotation.InitialValue);
    }

    [TestMethod]
    public void PickWhip_Shift_KeepsValues_LineJumps()
    {
        var (s, t, parent, child) = Create();
        PickWhip(t, child, parent, InputModifiers.Shift);
        Assert.AreEqual(parent.Id, child.ParentId);
        Assert.AreEqual(new Vec2(1, 0), child.Properties.Position.InitialValue);
        AssertNear(new Vec2(2, 2), WorldOrigin(s, child)); // 父级转 90° 后 (1, 0) → (0, 1), 再加 (2, 1)
    }

    [TestMethod]
    public void Preference_KeepValues_AndShiftInvertsIt()
    {
        var (s, t, parent, child) = Create();
        t.Preferences.ParentingBehavior = ParentingBehavior.KeepValues;
        PickWhip(t, child, parent);
        Assert.AreEqual(new Vec2(1, 0), child.Properties.Position.InitialValue, "保留数值");
        s.History.Undo();

        var before = WorldOrigin(s, child);
        PickWhip(t, child, parent, InputModifiers.Shift);
        AssertNear(before, WorldOrigin(s, child));
    }

    [TestMethod]
    public void ParentMenu_None_UnparentsInPlace_ShiftFlagInverts()
    {
        var (s, t, parent, child) = Create();
        t.SetParent(child, parent);
        var before = WorldOrigin(s, child);

        t.ParentChoices(child)[0].Execute!(); // "无"
        Assert.IsNull(child.ParentId);
        AssertNear(before, WorldOrigin(s, child));
        AssertNear(new Vec2(1, 0), child.Properties.Position.InitialValue);
        s.History.Undo();

        t.ParentMenuShift = true;
        var values = child.Properties.Position.InitialValue;
        t.ParentChoices(child)[0].Execute!();
        Assert.IsNull(child.ParentId);
        Assert.AreEqual(values, child.Properties.Position.InitialValue, "按住 Shift: 保留数值");
        Assert.IsFalse(t.ParentMenuShift, "用一次就清掉");
    }

    [TestMethod]
    public void SeveralSelectedLines_AllGetParent_InPlace_OneUndo()
    {
        var (s, t, parent, child) = Create();
        t.NewLineCommand.Execute(null);
        var other = s.Chart.Lines[2];
        other.Properties.Position.InitialValue = new Vec2(-3, 2);
        other.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(0), 10, Easing.Linear));
        other.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 20, Easing.Linear));
        s.MarkDirty();
        t.SelectLine(child, toggle: false);
        t.SelectLine(other, toggle: true);
        var b1 = WorldOrigin(s, child);
        var b2 = WorldOrigin(s, other);
        int undo = s.History.UndoCount;

        PickWhip(t, child, parent);
        Assert.AreEqual(parent.Id, child.ParentId);
        Assert.AreEqual(parent.Id, other.ParentId);
        AssertNear(b1, WorldOrigin(s, child));
        AssertNear(b2, WorldOrigin(s, other));
        Assert.AreEqual(-80, other.Properties.Rotation.Keyframes[0].Value, 1e-9);
        Assert.AreEqual(undo + 1, s.History.UndoCount, "一步撤销");

        s.History.Undo();
        Assert.IsNull(child.ParentId);
        Assert.IsNull(other.ParentId);
        Assert.AreEqual(10, other.Properties.Rotation.Keyframes[0].Value);

        // 父级菜单同样作用于所有选中的线
        t.ParentChoices(other).First(c => c.Header == (string.IsNullOrEmpty(parent.Name) ? "判定线" : parent.Name)).Execute!();
        Assert.AreEqual(parent.Id, child.ParentId);
        Assert.AreEqual(parent.Id, other.ParentId);
    }

    [TestMethod]
    public void SelectedKeyframes_StaySelectedAfterConversion()
    {
        var (s, t, parent, child) = Create();
        child.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(1, 0), Easing.Linear));
        s.MarkDirty();
        var prop = (IAnimatedProperty)child.Properties.Position;
        t.SelectKeyframes([new KeyframeRef(prop, child.Properties.Position.Keyframes[0])]);

        t.SetParent(child, parent);
        Assert.HasCount(1, t.SelectedKeyframes);
        Assert.AreSame(child.Properties.Position.Keyframes[0], t.SelectedKeyframes.Single().Keyframe);
    }

    [TestMethod]
    public void PropertyExpression_RaisesWarning()
    {
        var (s, t, parent, child) = Create();
        child.Properties.Rotation.ExpressionEnabled = true;
        child.Properties.Rotation.ExpressionText = "time * 10";
        s.MarkDirty();
        string? warning = null;
        t.ParentWarningRaised += (_, w) => warning = w;

        t.SetParent(child, parent);
        Assert.IsNotNull(warning);
        StringAssert.Contains(warning, "旋转带有表达式");
        Assert.AreEqual(warning, t.LastParentWarning);
    }

    [TestMethod]
    public void Settings_ParentingBehaviorChoice()
    {
        var s = new DocumentSession();
        var prefs = new UserPreferences();
        var vm = new SettingsViewModel(s, Fakes.CreatePreview(s), preferences: prefs);
        Assert.AreEqual(ParentingBehavior.KeepPlacement, vm.SelectedParentingBehavior!.Value, "默认保持位置不动");
        vm.SelectedParentingBehavior = SettingsViewModel.ParentingBehaviors[1];
        Assert.AreEqual(ParentingBehavior.KeepValues, prefs.ParentingBehavior);
    }

    [TestMethod]
    public void Preference_SavedAndLoaded()
    {
        string dir = Path.Combine(Path.GetTempPath(), "axphi-pref-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "preferences.json");
        try
        {
            new UserPreferences(path).ParentingBehavior = ParentingBehavior.KeepValues;
            Assert.AreEqual(ParentingBehavior.KeepValues, new UserPreferences(path).ParentingBehavior);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
