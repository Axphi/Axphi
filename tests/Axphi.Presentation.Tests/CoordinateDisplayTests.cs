using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 坐标写法 (设置 → 编辑器): 只换算界面上显示和输入的数, 数据仍是内部坐标。
/// 换算公式、往返精确、时间线轨道头 (含双向关键帧的进入值)、拖动方向和步长、有父线的判定线、note 属性面板、设置的保存。
/// </summary>
[TestClass]
public sealed class CoordinateDisplayTests
{
    private static readonly CoordinateDisplay AxphiUnits = new(CoordinateConvention.Axphi, CoordinateUnit.Units);
    private static readonly CoordinateDisplay AxphiPixels = new(CoordinateConvention.Axphi, CoordinateUnit.Pixels);
    private static readonly CoordinateDisplay ScreenUnits = new(CoordinateConvention.Screen, CoordinateUnit.Units);
    private static readonly CoordinateDisplay ScreenPixels = new(CoordinateConvention.Screen, CoordinateUnit.Pixels);

    // ================= 换算公式 =================

    [TestMethod]
    public void Point_Formulas()
    {
        Assert.IsTrue(AxphiUnits.IsInternal);
        Assert.IsTrue(CoordinateDisplay.Internal.IsInternal);
        Assert.IsFalse(ScreenUnits.IsInternal);

        // 屏幕 + 像素: x' = (x + 8) × 120, y' = (4.5 − y) × 120
        AssertPoint(ScreenPixels, 0, 0, 960, 540);
        AssertPoint(ScreenPixels, -8, 4.5, 0, 0);
        AssertPoint(ScreenPixels, 8, -4.5, 1920, 1080);
        AssertPoint(ScreenPixels, 1, 2, 1080, 300);
        // 屏幕 + 单位: x' = x + 8, y' = 4.5 − y
        AssertPoint(ScreenUnits, 0, 0, 8, 4.5);
        AssertPoint(ScreenUnits, -8, 4.5, 0, 0);
        AssertPoint(ScreenUnits, 1, 2, 9, 2.5);
        // Axphi + 像素: 只乘 120
        AssertPoint(AxphiPixels, 1, -2, 120, -240);
        // Axphi + 单位: 原样
        AssertPoint(AxphiUnits, 1.25, -2.5, 1.25, -2.5);
    }

    [TestMethod]
    public void Vector_And_Angle_Formulas()
    {
        // 偏移: 只翻转 Y、换单位, 原点不变
        Assert.AreEqual(120, ScreenPixels.ToDisplay(CoordinateKind.Vector, 0, 1));
        Assert.AreEqual(-120, ScreenPixels.ToDisplay(CoordinateKind.Vector, 1, 1));
        Assert.AreEqual(0.5, ScreenUnits.ToDisplay(CoordinateKind.Vector, 0, 0.5));
        Assert.AreEqual(-0.5, ScreenUnits.ToDisplay(CoordinateKind.Vector, 1, 0.5));
        Assert.AreEqual(-60, AxphiPixels.ToDisplay(CoordinateKind.Vector, 1, -0.5));
        // 角度: 屏幕写法取反 (顺时针为正), 与单位无关
        Assert.AreEqual(-30, ScreenPixels.ToDisplay(CoordinateKind.Angle, 0, 30));
        Assert.AreEqual(-30, ScreenUnits.ToDisplay(CoordinateKind.Angle, 0, 30));
        Assert.AreEqual(30, AxphiPixels.ToDisplay(CoordinateKind.Angle, 0, 30));
        Assert.AreEqual(45, ScreenUnits.FromDisplay(CoordinateKind.Angle, 0, -45));
        // 不是坐标的不换算
        Assert.AreEqual(0.7, ScreenPixels.ToDisplay(CoordinateKind.None, 1, 0.7));
        // 0 不显示成 "-0"
        Assert.AreEqual("0", TimeFormat.Number(ScreenPixels.ToDisplay(CoordinateKind.Vector, 1, 0)));
        Assert.AreEqual("0", TimeFormat.Number(ScreenPixels.ToDisplay(CoordinateKind.Angle, 0, 0)));
    }

    [TestMethod]
    public void KindOf_ByRoleAndParent()
    {
        Assert.AreEqual(CoordinateKind.Point, CoordinateDisplay.KindOf(PropertyRole.LinePosition, parented: false));
        Assert.AreEqual(CoordinateKind.Vector, CoordinateDisplay.KindOf(PropertyRole.LinePosition, parented: true));
        Assert.AreEqual(CoordinateKind.Vector, CoordinateDisplay.KindOf(PropertyRole.Anchor, parented: false));
        Assert.AreEqual(CoordinateKind.Vector, CoordinateDisplay.KindOf(PropertyRole.NotePosition, parented: false));
        Assert.AreEqual(CoordinateKind.Angle, CoordinateDisplay.KindOf(PropertyRole.Rotation, parented: true));
        Assert.AreEqual(CoordinateKind.None, CoordinateDisplay.KindOf(PropertyRole.Opacity, parented: false));
        Assert.AreEqual(CoordinateKind.None, CoordinateDisplay.KindOf(PropertyRole.LineScale, parented: false));
        Assert.AreEqual(CoordinateKind.None, CoordinateDisplay.KindOf(PropertyRole.None, parented: false));
        Assert.AreEqual(CoordinateKind.Speed, CoordinateDisplay.KindOf(PropertyRole.LineSpeed, parented: true));
        Assert.AreEqual(PropertyRole.LineSpeed, new JudgeLine().Properties.Speed.Role);
        Assert.AreEqual(PropertyRole.None, new Note(NoteKind.Tap, TimeRef.Beat(0)).Properties.Speed.Role, "note 的速度倍率不是流速");

        // 父线 Id 指向不存在的线: 按没有父线算 (同求值)
        var chart = new Chart();
        var line = new JudgeLine { ParentId = "missing" };
        Assert.IsFalse(CoordinateDisplay.IsParented(chart, line));
        Assert.IsFalse(CoordinateDisplay.IsParented(chart, null));
    }

    [TestMethod]
    public void RoundTrip_DisplayedValueIsExact()
    {
        double[] shown = [0, 1, -1, 0.1, 0.3, 100, 100.5, 333.333, -860, 959.999, 1920, 12.345, 4.5, 8.001];
        foreach (var c in new[] { AxphiUnits, AxphiPixels, ScreenUnits, ScreenPixels })
            foreach (var kind in new[] { CoordinateKind.Point, CoordinateKind.Vector, CoordinateKind.Angle })
                for (int comp = 0; comp < 2; comp++)
                    foreach (double d in shown)
                    {
                        double stored = c.FromDisplay(kind, comp, d);
                        Assert.AreEqual(d, c.ToDisplay(kind, comp, stored), $"{c} {kind} {comp} {d}");
                    }
        // 存储值换过去再换回来 (允许浮点误差)
        foreach (var c in new[] { ScreenUnits, ScreenPixels })
            foreach (double x in new[] { 0.1, -3.7, 2.0001, 4.5 })
                Assert.AreEqual(x, c.FromDisplay(CoordinateKind.Point, 1, c.ToDisplay(CoordinateKind.Point, 1, x)), 1e-9);
    }

    [TestMethod]
    public void ValueFormat_ParsesWithDisplay()
    {
        var display = ScreenPixels.DisplayOf(new JudgeLine().Properties.Position, parented: false);
        var cur = new Vec2(0, 0);
        Assert.AreEqual("960, 540", ValueFormat.EditText(cur, -1, display));
        Assert.AreEqual("540", ValueFormat.EditText(cur, 1, display));
        Assert.IsTrue(ValueFormat.TryParse(typeof(Vec2), "1080, 300", cur, display, out var v));
        Assert.AreEqual(1, ((Vec2)v).X, 1e-12);
        Assert.AreEqual(2, ((Vec2)v).Y, 1e-12);
        // 相对修改按显示的数算: Y 向下 +120 像素 = 内部 Y −1
        Assert.IsTrue(ValueFormat.TryParse(typeof(Vec2), ", +=120", cur, display, out var w));
        Assert.AreEqual(new Vec2(0, -1), (Vec2)w);
        // 角度
        var rot = ScreenUnits.DisplayOf(new JudgeLine().Properties.Rotation, parented: false);
        Assert.AreEqual("-30°", ValueFormat.Format(30.0, rot));
        Assert.IsTrue(ValueFormat.TryParse(typeof(double), "90°", 0.0, rot, out var r));
        Assert.AreEqual(-90.0, (double)r);
        // 百分比不受坐标写法影响
        var opacity = ScreenPixels.DisplayOf(new JudgeLine().Properties.Opacity, parented: false);
        Assert.AreEqual("50%", ValueFormat.Format(0.5, opacity));
    }

    private static void AssertPoint(CoordinateDisplay c, double x, double y, double dx, double dy)
    {
        Assert.AreEqual(dx, c.ToDisplay(CoordinateKind.Point, 0, x), 1e-9, $"{c} x");
        Assert.AreEqual(dy, c.ToDisplay(CoordinateKind.Point, 1, y), 1e-9, $"{c} y");
        Assert.AreEqual(x, c.FromDisplay(CoordinateKind.Point, 0, dx), 1e-9, $"{c} x back");
        Assert.AreEqual(y, c.FromDisplay(CoordinateKind.Point, 1, dy), 1e-9, $"{c} y back");
    }

    // ================= 时间线 =================

    private static (DocumentSession S, TimelineViewModel T) CreateTimeline(CoordinateConvention convention, CoordinateUnit unit)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 600);
        t.ScrollTo(ms: 0, y: 0);
        t.Preferences.CoordinateConvention = convention;
        t.Preferences.CoordinateUnit = unit;
        return (s, t);
    }

    private static PropertyRow Row(TimelineViewModel t, JudgeLine line, string id)
    {
        var lineRow = t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, line));
        if (!lineRow.IsExpanded) t.ToggleExpand(lineRow);
        return t.Rows.OfType<PropertyRow>().First(r => r.Id == id && ReferenceEquals(r.Owner, line) && r.NoteOwner is null);
    }

    private static string[] Numbers(TimelineViewModel t, PropertyRow row) => t.ValueSlots(row).Select(x => x.Number).ToArray();

    private static double ValueX(TimelineViewModel t, PropertyRow row, HeaderZone zone)
    {
        var slot = t.ValueSlots(row).Single(s => s.Zone == zone);
        var (from, to) = t.ValueHitRange(slot);
        return (from + to) / 2;
    }

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    private static void Drag(TimelineViewModel t, double x0, double x1, double y, InputModifiers mods = InputModifiers.None)
    {
        t.HeaderPointerPressed(x0, y, mods, PointerButton.Left, 1);
        t.HeaderPointerMoved((x0 + x1) / 2, y, mods);
        t.HeaderPointerMoved(x1, y, mods);
        t.HeaderPointerReleased(x1, y, mods);
    }

    [TestMethod]
    public void Timeline_RootLine_ShowsScreenPixels()
    {
        var (s, t) = CreateTimeline(CoordinateConvention.Screen, CoordinateUnit.Pixels);
        var line = s.Chart.Lines[0];
        var p = line.Properties;
        p.Position.InitialValue = new Vec2(1, 2);
        p.Anchor.InitialValue = new Vec2(0.5, 0.5);
        p.Rotation.InitialValue = 30;
        p.Opacity.InitialValue = 0.5;
        p.Speed.InitialValue = 1.5;
        s.MarkDirty();

        CollectionAssert.AreEqual(new[] { "1080", "300" }, Numbers(t, Row(t, line, "position")));
        CollectionAssert.AreEqual(new[] { "60", "-60" }, Numbers(t, Row(t, line, "anchor")));
        var rot = t.ValueSlots(Row(t, line, "rotation")).Single();
        Assert.AreEqual("-30", rot.Number);
        Assert.AreEqual("°", rot.Unit);
        CollectionAssert.AreEqual(new[] { "50" }, Numbers(t, Row(t, line, "opacity")), "百分比不变");
        CollectionAssert.AreEqual(new[] { "972" }, Numbers(t, Row(t, line, "speed")), "判定线速度: 像素/秒 (1.5 × 648)");
        Assert.AreEqual("300", t.ComponentText(Row(t, line, "position"), t.CurrentValue(Row(t, line, "position")), 1));

        // 换回 Axphi 写法: 数据没动, 显示回到内部值
        t.Preferences.CoordinateConvention = CoordinateConvention.Axphi;
        t.Preferences.CoordinateUnit = CoordinateUnit.Units;
        CollectionAssert.AreEqual(new[] { "1", "2" }, Numbers(t, Row(t, line, "position")));
        Assert.AreEqual("30", t.ValueSlots(Row(t, line, "rotation")).Single().Number);
    }

    [TestMethod]
    public void Timeline_Typing_StoresInternalValues_UndoIsInternal()
    {
        var (s, t) = CreateTimeline(CoordinateConvention.Screen, CoordinateUnit.Pixels);
        var line = s.Chart.Lines[0];
        var row = Row(t, line, "position");

        Assert.IsTrue(t.TrySetValueFromText(row, "1080", 0));
        Assert.IsTrue(t.TrySetValueFromText(row, "300", 1));
        Assert.AreEqual(1, line.Properties.Position.InitialValue.X, 1e-12);
        Assert.AreEqual(2, line.Properties.Position.InitialValue.Y, 1e-12);
        CollectionAssert.AreEqual(new[] { "1080", "300" }, Numbers(t, row), "输入的数原样显示回来");

        Assert.IsTrue(t.TrySetValueFromText(row, "+=120", 1)); // 往下 120 像素
        Assert.AreEqual(1, line.Properties.Position.InitialValue.Y, 1e-12);

        var rotRow = Row(t, line, "rotation");
        Assert.IsTrue(t.TrySetValueFromText(rotRow, "45"));
        Assert.AreEqual(-45.0, line.Properties.Rotation.InitialValue, "顺时针 45° = 内部 −45°");

        s.History.Undo();
        Assert.AreEqual(0.0, line.Properties.Rotation.InitialValue);
        s.History.Undo();
        Assert.AreEqual(2, line.Properties.Position.InitialValue.Y, 1e-12);
    }

    [TestMethod]
    public void Timeline_ChangingConvention_DoesNotTouchData_AndRedraws()
    {
        var (s, t) = CreateTimeline(CoordinateConvention.Axphi, CoordinateUnit.Units);
        int redraws = 0;
        t.Invalidated += (_, _) => redraws++;
        bool canUndo = s.History.CanUndo;
        t.Preferences.CoordinateConvention = CoordinateConvention.Screen;
        Assert.IsGreaterThan(0, redraws);
        Assert.AreEqual(canUndo, s.History.CanUndo, "本机设置, 不进撤销栈");
        Assert.AreEqual(Vec2.Zero, s.Chart.Lines[0].Properties.Position.InitialValue);
    }

    [TestMethod]
    public void Timeline_ParentedLine_PositionIsParentLocalOffset()
    {
        var (s, t) = CreateTimeline(CoordinateConvention.Screen, CoordinateUnit.Pixels);
        var parent = s.Chart.Lines[0];
        t.NewLineCommand.Execute(null);
        var child = s.Chart.Lines.First(l => !ReferenceEquals(l, parent));
        child.Properties.Position.InitialValue = new Vec2(1, 2);
        child.Properties.Anchor.InitialValue = new Vec2(-1, 1);
        child.Properties.Rotation.InitialValue = 10;
        s.MarkDirty();

        // 没有父线: 世界里的点
        CollectionAssert.AreEqual(new[] { "1080", "300" }, Numbers(t, Row(t, child, "position")));

        // 有父线: 父线局部坐标里的偏移 (原点就是父线的原点, 只翻转 Y、换单位)
        Assert.IsTrue(t.SetParent(child, parent));
        CollectionAssert.AreEqual(new[] { "120", "-240" }, Numbers(t, Row(t, child, "position")));
        CollectionAssert.AreEqual(new[] { "-120", "-120" }, Numbers(t, Row(t, child, "anchor")), "锚点不受父线影响");
        Assert.AreEqual("-10", t.ValueSlots(Row(t, child, "rotation")).Single().Number);
        CollectionAssert.AreEqual(new[] { "960", "540" }, Numbers(t, Row(t, parent, "position")), "父线自己仍是世界坐标");

        Assert.IsTrue(t.TrySetValueFromText(Row(t, child, "position"), "60", 1));
        Assert.AreEqual(-0.5, child.Properties.Position.InitialValue.Y, 1e-12);

        // 屏幕 + 单位
        t.Preferences.CoordinateUnit = CoordinateUnit.Units;
        CollectionAssert.AreEqual(new[] { "1", "0.5" }, Numbers(t, Row(t, child, "position")));
    }

    [TestMethod]
    public void Timeline_ScrubRight_IncreasesDisplayedValue()
    {
        var (s, t) = CreateTimeline(CoordinateConvention.Screen, CoordinateUnit.Pixels);
        var line = s.Chart.Lines[0];
        var row = Row(t, line, "position");
        double y = CenterY(t, row);

        // Y 向下的写法: 向右拖 Y = 往下移 (内部 Y 变小); 像素单位每像素 1 像素
        double x0 = ValueX(t, row, HeaderZone.Value1);
        Drag(t, x0, x0 + 30, y);
        Assert.AreEqual("570", Numbers(t, row)[1]);
        Assert.AreEqual(-30 / 120.0, line.Properties.Position.InitialValue.Y, 1e-12);

        // X 照常: 向右拖 = 往右
        x0 = ValueX(t, row, HeaderZone.Value0);
        Drag(t, x0, x0 + 12, y);
        Assert.AreEqual("972", Numbers(t, row)[0]);
        Assert.AreEqual(0.1, line.Properties.Position.InitialValue.X, 1e-12);

        // 角度: 向右拖 = 顺时针变大 (内部逆时针变小)
        var rotRow = Row(t, line, "rotation");
        double rx = ValueX(t, rotRow, HeaderZone.Value0);
        Drag(t, rx, rx + 20, CenterY(t, rotRow));
        Assert.AreEqual("20", Numbers(t, rotRow)[0]);
        Assert.AreEqual(-20.0, line.Properties.Rotation.InitialValue);

        // 屏幕 + 单位: 步长同内部 (每像素 0.02)
        t.Preferences.CoordinateUnit = CoordinateUnit.Units;
        double before = line.Properties.Position.InitialValue.Y;
        x0 = ValueX(t, row, HeaderZone.Value1);
        Drag(t, x0, x0 + 10, y);
        Assert.AreEqual(before - 0.2, line.Properties.Position.InitialValue.Y, 1e-9);
    }

    [TestMethod]
    public void LineSpeed_PixelsAsPixelsPerSecond_UnitsRaw()
    {
        Assert.AreEqual(648, ScreenPixels.ToDisplay(CoordinateKind.Speed, 0, 1), "速度 1 = 每秒 0.6 个画面高 = 1080 × 0.6");
        Assert.AreEqual(648, AxphiPixels.ToDisplay(CoordinateKind.Speed, 0, 1), "与坐标系无关");
        Assert.AreEqual(-324, AxphiPixels.ToDisplay(CoordinateKind.Speed, 0, -0.5), "负的速度照样换算");
        Assert.AreEqual(1.5, ScreenUnits.ToDisplay(CoordinateKind.Speed, 0, 1.5), "单位: 原值");
        Assert.AreEqual(2, AxphiPixels.FromDisplay(CoordinateKind.Speed, 0, 1296));

        var (s, t) = CreateTimeline(CoordinateConvention.Axphi, CoordinateUnit.Pixels);
        var line = s.Chart.Lines[0];
        var row = Row(t, line, "speed");
        var slot = t.ValueSlots(row).Single();
        Assert.AreEqual("648", slot.Number);
        Assert.AreEqual("", slot.Unit, "同像素单位的坐标: 不带单位符号");
        Assert.IsTrue(t.TrySetValueFromText(row, "1296"));
        Assert.AreEqual(2.0, line.Properties.Speed.InitialValue, 1e-12, "输入 1296 = 速度 2");
        Assert.AreEqual("1296", t.ValueSlots(row).Single().Number);
        Assert.IsTrue(t.TrySetValueFromText(row, "+=324"));
        Assert.AreEqual(2.5, line.Properties.Speed.InitialValue, 1e-12);
        Assert.AreEqual("1620", t.ComponentText(row, t.CurrentValue(row), 0), "输入框里也是 像素/秒");

        // 拖动: 每像素 10 像素/秒
        double x0 = ValueX(t, row, HeaderZone.Value0);
        Drag(t, x0, x0 + 30, CenterY(t, row));
        Assert.AreEqual("1920", t.ValueSlots(row).Single().Number);

        // 关键帧上也一样; 换回单位: 原值
        line.Properties.Speed.Add(new Keyframe<double>(TimeRef.Ms(0), 0.25));
        s.MarkDirty();
        Assert.AreEqual("162", t.ValueSlots(row).Single().Number);
        t.Preferences.CoordinateUnit = CoordinateUnit.Units;
        Assert.AreEqual("0.25", t.ValueSlots(row).Single().Number);
        Assert.IsTrue(t.TrySetValueFromText(row, "3"));
        Assert.AreEqual(3.0, line.Properties.Speed.Keyframes.Single().Value);
    }

    [TestMethod]
    public void NoteSpeedMultiplier_NotConverted()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var sel = new NoteSelection(s);
        var i = new NoteInspectorViewModel(s, t.Grid, t, sel);
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        a.Properties.Speed.InitialValue = 1.5;
        s.Execute(new AddNotesCommand([(s.Chart.Lines[0], a)]));
        sel.Set([a]);
        t.Preferences.CoordinateUnit = CoordinateUnit.Pixels;
        Assert.AreEqual("1.5", i.Speed.X.DisplayText, "note 的速度倍率不换算");
        Assert.AreEqual(0.02, i.Speed.X.ScrubStep);
    }

    [TestMethod]
    public void Timeline_SplitInValue_UsesDisplay()
    {
        var (s, t) = CreateTimeline(CoordinateConvention.Screen, CoordinateUnit.Pixels);
        var line = s.Chart.Lines[0];
        line.Properties.Position.InitialValue = new Vec2(1, 2);
        s.MarkDirty();
        var row = Row(t, line, "position");
        Assert.IsTrue(t.ToggleSplitAtPlayhead(row));

        var slots = t.ValueSlots(row);
        CollectionAssert.AreEqual(new[] { "1080", "300" },
            slots.Where(x => x.Zone is HeaderZone.InValue0 or HeaderZone.InValue1).Select(x => x.Number).ToArray());
        Assert.IsTrue(t.TrySetInValueFromText(row, "420", 1));
        var k = t.KeyframeAtPlayhead(row)!;
        Assert.AreEqual(1, ((Vec2)k.BoxedInValue!).Y, 1e-12, "进入值 420 像素 = 内部 Y 1");
        Assert.AreEqual(2, ((Vec2)k.BoxedValue).Y, 1e-12, "离开值不变");
        Assert.AreEqual("420", t.ComponentText(row, k.BoxedInValue!, 1));

        // 拖动进入值同样按显示的数
        double x0 = ValueX(t, row, HeaderZone.InValue1);
        Drag(t, x0, x0 + 60, CenterY(t, row));
        k = t.KeyframeAtPlayhead(row)!;
        Assert.AreEqual(0.5, ((Vec2)k.BoxedInValue!).Y, 1e-12);
    }

    // ================= note 属性面板 =================

    [TestMethod]
    public void Inspector_NoteValues_UseConvention()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var sel = new NoteSelection(s);
        var i = new NoteInspectorViewModel(s, t.Grid, t, sel);
        var line = s.Chart.Lines[0];
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        var b = new Note(NoteKind.Tap, TimeRef.Beat(2));
        a.Properties.Position.InitialValue = new Vec2(1, 0.5);
        a.Properties.Rotation.InitialValue = 45;
        b.Properties.Position.InitialValue = new Vec2(-2, 0);
        s.Execute(new AddNotesCommand([(line, a), (line, b)]));
        sel.Set([a]);

        var changed = new List<string?>();
        i.Position.Y.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        t.Preferences.CoordinateConvention = CoordinateConvention.Screen;
        t.Preferences.CoordinateUnit = CoordinateUnit.Pixels;
        Assert.IsNotEmpty(changed, "改设置后数值框刷新");

        // note 位置是判定线局部坐标里的偏移: X 沿线不变号, Y 翻转
        Assert.AreEqual("120", i.Position.X.DisplayText);
        Assert.AreEqual("-60", i.Position.Y.DisplayText);
        Assert.AreEqual("-60", i.Position.Y.EditText);
        Assert.AreEqual("-45", i.Rotation.X.DisplayText);
        Assert.AreEqual("°", i.Rotation.X.DisplayUnit);
        Assert.AreEqual(1, i.Position.Y.ScrubStep, "像素单位每像素 1 像素");

        Assert.IsTrue(i.Position.Y.TryCommitText("60"));
        Assert.AreEqual(-0.5, a.Properties.Position.InitialValue.Y, 1e-12);
        Assert.AreEqual("60", i.Position.Y.DisplayText);
        Assert.IsTrue(i.Rotation.X.TryCommitText("90"));
        Assert.AreEqual(-90.0, a.Properties.Rotation.InitialValue);

        // 拖动: 向右 = 显示的数变大
        i.Position.Y.BeginScrub();
        i.Position.Y.ScrubTo(30);
        i.Position.Y.EndScrub();
        Assert.AreEqual("90", i.Position.Y.DisplayText);
        Assert.AreEqual(-0.75, a.Properties.Position.InitialValue.Y, 1e-12);

        // 多选增量: 输入的是显示的增量 (+120 像素 = 内部 X +1; Y 往下 120 像素 = 内部 Y −1)
        sel.Set([a, b]);
        Assert.IsTrue(i.Position.X.TryCommitText("120"));
        Assert.AreEqual(2, a.Properties.Position.InitialValue.X, 1e-12);
        Assert.AreEqual(-1, b.Properties.Position.InitialValue.X, 1e-12);
        Assert.IsTrue(i.Position.Y.TryCommitText("120"));
        Assert.AreEqual(-1.75, a.Properties.Position.InitialValue.Y, 1e-12);
        Assert.AreEqual(-1, b.Properties.Position.InitialValue.Y, 1e-12);
        i.Position.Y.BeginScrub();
        i.Position.Y.ScrubTo(-12);
        i.Position.Y.EndScrub();
        Assert.AreEqual(-1.65, a.Properties.Position.InitialValue.Y, 1e-12);
        Assert.AreEqual(-0.9, b.Properties.Position.InitialValue.Y, 1e-12);

        // 撤销按内部值
        s.History.Undo();
        Assert.AreEqual(-1.75, a.Properties.Position.InitialValue.Y, 1e-12);
    }

    // ================= 判定线编辑区 =================

    [TestMethod]
    public void LineEditor_GhostLabel_ShowsXInDisplayUnits()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var sel = new NoteSelection(s);
        var p = new PreviewViewModel(s, t.Playhead, t.Cache, t.Selection, t, sel);
        p.SetViewport(1700, 1000);
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, sel, p);
        e.SetViewport(1700, 1000);
        e.Layout = CenterLayout.Split;
        Assert.AreSame(t.Preferences, e.Preferences, "判定线编辑区与时间线共用设置");

        // 视口 1700×1000: 并排时每单位 100 像素, x=0 在 850; 判定线 y=820, 每拍 125 像素
        e.PointerMoved(850 + 1.9 * 100, 820 - 1.26 * 125, InputModifiers.None);
        Assert.AreEqual("1 + 1/4  x 2", e.GhostLabel);
        t.Preferences.CoordinateConvention = CoordinateConvention.Screen;
        Assert.AreEqual("1 + 1/4  x 2", e.GhostLabel, "沿线方向不随 Y 翻转变号");
        t.Preferences.CoordinateUnit = CoordinateUnit.Pixels;
        Assert.AreEqual("1 + 1/4  x 240", e.GhostLabel);
    }

    // ================= 设置 =================

    [TestMethod]
    public void Preferences_PersistCoordinates_AndTolerateBadValues()
    {
        var path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var p = new UserPreferences(path);
            Assert.AreEqual(CoordinateConvention.Axphi, p.CoordinateConvention);
            Assert.AreEqual(CoordinateUnit.Units, p.CoordinateUnit);
            Assert.IsTrue(p.Coordinates.IsInternal);

            var changed = new List<string?>();
            p.PropertyChanged += (_, a) => changed.Add(a.PropertyName);
            p.CoordinateConvention = CoordinateConvention.Screen;
            p.CoordinateUnit = CoordinateUnit.Pixels;
            CollectionAssert.Contains(changed, nameof(UserPreferences.CoordinateConvention));
            CollectionAssert.Contains(changed, nameof(UserPreferences.CoordinateUnit));
            CollectionAssert.Contains(changed, nameof(UserPreferences.Coordinates));
            Assert.AreEqual(new CoordinateDisplay(CoordinateConvention.Screen, CoordinateUnit.Pixels), p.Coordinates);

            string json = File.ReadAllText(path);
            StringAssert.Contains(json, "\"coordinateConvention\": \"Screen\"");
            StringAssert.Contains(json, "\"coordinateUnit\": \"Pixels\"");

            var reloaded = new UserPreferences(path);
            Assert.AreEqual(CoordinateConvention.Screen, reloaded.CoordinateConvention);
            Assert.AreEqual(CoordinateUnit.Pixels, reloaded.CoordinateUnit);
            Assert.IsFalse(reloaded.ReverseLineEditorWheel, "其他设置不受影响");

            // 旧文件 (没有这两项) 用默认值
            File.WriteAllText(path, "{ \"reverseLineEditorWheel\": true }");
            reloaded = new UserPreferences(path);
            Assert.IsTrue(reloaded.ReverseLineEditorWheel);
            Assert.AreEqual(CoordinateConvention.Axphi, reloaded.CoordinateConvention);

            // 不认识的数值回到默认
            File.WriteAllText(path, "{ \"coordinateConvention\": 7, \"coordinateUnit\": 1 }");
            reloaded = new UserPreferences(path);
            Assert.AreEqual(CoordinateConvention.Axphi, reloaded.CoordinateConvention);
            Assert.AreEqual(CoordinateUnit.Pixels, reloaded.CoordinateUnit);

            // 设成未定义的值: 忽略
            reloaded.CoordinateConvention = (CoordinateConvention)42;
            Assert.AreEqual(CoordinateConvention.Axphi, reloaded.CoordinateConvention);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Settings_EditorPage_BindsCoordinates()
    {
        var s = new DocumentSession();
        var prefs = new UserPreferences();
        var vm = new SettingsViewModel(s, Fakes.CreatePreview(s), preferences: prefs);
        Assert.HasCount(2, SettingsViewModel.CoordinateConventions);
        Assert.HasCount(2, SettingsViewModel.CoordinateUnits);
        Assert.AreEqual(CoordinateConvention.Axphi, vm.SelectedCoordinateConvention!.Value);
        Assert.AreEqual(CoordinateUnit.Units, vm.SelectedCoordinateUnit!.Value);
        StringAssert.Contains(vm.CoordinateExample, "画面中心 (0, 0)");

        var changed = new List<string?>();
        vm.PropertyChanged += (_, a) => changed.Add(a.PropertyName);
        vm.SelectedCoordinateConvention = SettingsViewModel.CoordinateConventions[1];
        vm.SelectedCoordinateUnit = SettingsViewModel.CoordinateUnits[1];
        Assert.AreEqual(CoordinateConvention.Screen, prefs.CoordinateConvention);
        Assert.AreEqual(CoordinateUnit.Pixels, prefs.CoordinateUnit);
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.SelectedCoordinateConvention));
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.SelectedCoordinateUnit));
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.CoordinateExample));
        Assert.AreEqual("画面中心 (960, 540) · 左上角 (0, 0) · 右下角 (1920, 1080) · 逆时针转 30° 显示为 -30° · 判定线速度 1 显示为 648 (像素/秒)",
            vm.CoordinateExample);

        vm.SelectedCoordinateConvention = null; // 下拉框取消选中
        Assert.AreEqual(CoordinateConvention.Screen, prefs.CoordinateConvention);
        Assert.IsFalse(s.History.CanUndo, "本机设置, 不进撤销栈");
    }
}
