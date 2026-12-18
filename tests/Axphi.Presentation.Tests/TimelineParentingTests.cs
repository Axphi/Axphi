using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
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
        t.Selection.SelectLine(child, toggle: false);
        t.Selection.SelectLine(other, toggle: true);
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
        t.Selection.SelectKeyframes([new KeyframeRef(prop, child.Properties.Position.Keyframes[0])]);

        t.SetParent(child, parent);
        Assert.HasCount(1, t.Selection.Keyframes);
        Assert.AreSame(child.Properties.Position.Keyframes[0], t.Selection.Keyframes.Single().Keyframe);
    }

    [TestMethod]
    public void PropertyExpression_RaisesWarning()
    {
        var (s, t, parent, child) = Create();
        child.Properties.Rotation.ExpressionEnabled = true;
        child.Properties.Rotation.ExpressionText = "time * 10";
        s.MarkDirty();
        string? warning = null;
        Fakes.HostOf(t).OnShowNotice += n => { if (n.Level == NoticeLevel.Warning) warning = n.Message; };

        t.SetParent(child, parent);
        Assert.IsNotNull(warning);
        StringAssert.Contains(warning, "旋转带有表达式");
        Assert.AreEqual(warning, t.LastParentWarning);
    }

    // ---------------- 删除父级 ----------------

    /// <summary>世界变换的原点和一个方向向量 (看位置、旋转、缩放是否都不变)。</summary>
    private static (Vec2 Origin, Vec2 Axis) Placement(DocumentSession s, JudgeLine line, double ms)
    {
        var m = ParentConversion.WorldAt(s.Chart, line, ms);
        return (m.Transform(Vec2.Zero), m.Transform(new Vec2(1, 0)) - m.Transform(Vec2.Zero));
    }

    [TestMethod]
    public void DeleteParent_ChildStaysInPlace_GetsGrandparent_OneUndoRestoresExactly()
    {
        var (s, t, parent, child) = Create();
        // 祖父 → 父 → 子 (还有一个孙线跟着子线, 不用换); 父级有动画: 游标时刻不动
        t.NewLineCommand.Execute(null);
        var grand = s.Chart.Lines[^1];
        grand.Properties.Position.InitialValue = new Vec2(-3, 2);
        grand.Properties.Scale.InitialValue = new Vec2(1, -1); // 翻转
        t.NewLineCommand.Execute(null);
        var grandchild = s.Chart.Lines[^1];
        grandchild.Properties.Position.InitialValue = new Vec2(0.5, 0.5);
        parent.ParentId = grand.Id;
        child.ParentId = parent.Id;
        grandchild.ParentId = child.Id;
        parent.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(0), 0));
        parent.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(4000), 180));
        child.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(1, 0)));
        child.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(3000), new Vec2(2, 1)));
        s.MarkDirty();
        t.Playhead.Ms = 2000;
        var childBefore = Placement(s, child, 2000);
        var grandchildBefore = Placement(s, grandchild, 2000);
        var oldPositionKeys = child.Properties.Position.Keyframes.ToList();
        var oldRotation = child.Properties.Rotation.InitialValue;
        var oldScale = child.Properties.Scale.InitialValue;
        int undo = s.History.UndoCount;

        t.Selection.SelectLine(parent, toggle: false);
        t.DeleteSelectionCommand.Execute(null);
        Assert.IsNull(s.Chart.FindLine(parent.Id));
        Assert.AreEqual(grand.Id, child.ParentId, "子线改以被删的线的父级为父级");
        Assert.AreEqual(child.Id, grandchild.ParentId, "孙线不变");
        var after = Placement(s, child, 2000);
        AssertNear(childBefore.Origin, after.Origin);
        AssertNear(childBefore.Axis, after.Axis);
        AssertNear(grandchildBefore.Origin, Placement(s, grandchild, 2000).Origin);
        Assert.AreEqual(undo + 1, s.History.UndoCount, "一步撤销");
        Assert.AreEqual("删除图层", s.History.UndoDescription);
        Assert.IsNull(t.LastParentWarning);

        s.History.Undo();
        Assert.AreSame(parent, s.Chart.FindLine(parent.Id));
        Assert.AreEqual(parent.Id, child.ParentId);
        CollectionAssert.AreEqual(oldPositionKeys, child.Properties.Position.Keyframes.ToList(), "撤销后关键帧原样恢复");
        Assert.AreEqual(oldRotation, child.Properties.Rotation.InitialValue);
        Assert.AreEqual(oldScale, child.Properties.Scale.InitialValue);
        AssertNear(childBefore.Origin, Placement(s, child, 2000).Origin);
    }

    [TestMethod]
    public void DeleteParent_WithoutGrandparent_ChildBecomesRootInPlace()
    {
        var (s, t, parent, child) = Create();
        t.SetParent(child, parent);
        var before = WorldOrigin(s, child);
        t.Selection.SelectLine(parent, toggle: false);
        t.DeleteSelectionCommand.Execute(null);
        Assert.IsNull(child.ParentId);
        AssertNear(before, WorldOrigin(s, child));
        AssertNear(new Vec2(1, 0), child.Properties.Position.InitialValue);
        Assert.AreEqual(0, child.Properties.Rotation.InitialValue, 1e-9);
    }

    [TestMethod]
    public void DeleteParentAndChildTogether_OrGroup_NoConversionNeeded()
    {
        var (s, t, parent, child) = Create();
        t.SetParent(child, parent);
        t.Selection.SelectLine(parent, toggle: false);
        t.Selection.SelectLine(child, toggle: true);
        t.DeleteSelectionCommand.Execute(null);
        Assert.HasCount(0, s.Chart.Lines);
        s.History.Undo();
        Assert.HasCount(2, s.Chart.Lines);
        Assert.AreEqual(parent.Id, child.ParentId);
        Assert.AreEqual(-90, child.Properties.Rotation.InitialValue, 1e-9, "撤销后数值原样");
    }

    [TestMethod]
    public void DeleteParent_PreferenceKeepValues_ChildJumpsAsBefore()
    {
        var (s, t, parent, child) = Create();
        t.SetParent(child, parent);
        var values = child.Properties.Position.InitialValue;
        t.Preferences.ParentingBehavior = ParentingBehavior.KeepValues;
        t.Selection.SelectLine(parent, toggle: false);
        t.DeleteSelectionCommand.Execute(null);
        Assert.IsNull(child.ParentId, "同以前: 变成无父级");
        Assert.AreEqual(values, child.Properties.Position.InitialValue, "数值不变 (线会跳)");
        s.History.Undo();
        Assert.AreEqual(parent.Id, child.ParentId);
    }

    [TestMethod]
    public void DeleteParent_PropertyExpressionOnChild_RaisesWarning()
    {
        var (s, t, parent, child) = Create();
        t.SetParent(child, parent);
        child.Properties.Rotation.ExpressionEnabled = true;
        child.Properties.Rotation.ExpressionText = "time * 10";
        s.MarkDirty();
        string? warning = null;
        Fakes.HostOf(t).OnShowNotice += n => { if (n.Level == NoticeLevel.Warning) warning = n.Message; };
        t.Selection.SelectLine(parent, toggle: false);
        t.DeleteSelectionCommand.Execute(null);
        Assert.IsNotNull(warning);
        StringAssert.Contains(warning, "删除父级");
        StringAssert.Contains(warning, "旋转带有表达式");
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
