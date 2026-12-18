using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 合法模式下的判定线缩放 (只能 ±100%, 翻转) 和百分比显示的不透明度:
/// 输入、拖动、单击翻转、定格关键帧、缓动面板、不透明度限制在 0~100%、轨道头的单位和命中范围。
/// </summary>
[TestClass]
public sealed class ScaleOpacityEditingTests
{
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 600);
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static PropertyRow Row(TimelineViewModel t, string id)
    {
        var lineRow = t.Rows.OfType<LineRow>().First();
        if (!lineRow.IsExpanded) t.ToggleExpand(lineRow);
        return t.Rows.OfType<PropertyRow>().First(r => r.Id == id && r.Owner is not null && r.NoteOwner is null);
    }

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    /// <summary>某个分量的数值文字中间的 x。</summary>
    private static double ValueX(TimelineViewModel t, PropertyRow row, HeaderZone zone = HeaderZone.Value0)
    {
        var slot = t.ValueSlots(row).Single(s => s.Zone == zone);
        var (from, to) = t.ValueHitRange(slot);
        return (from + to) / 2;
    }

    private static void Drag(TimelineViewModel t, double x0, double x1, double y)
    {
        t.HeaderPointerPressed(x0, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved((x0 + x1) / 2, y, InputModifiers.None);
        t.HeaderPointerMoved(x1, y, InputModifiers.None);
        t.HeaderPointerReleased(x1, y, InputModifiers.None);
    }

    private static void Click(TimelineViewModel t, double x, double y)
    {
        t.HeaderPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(x, y, InputModifiers.None);
    }

    // ================= 缩放 (合法模式: ±100%) =================

    [TestMethod]
    public void LegalScale_IsVisible_ShowsPercentWithUnit()
    {
        var (s, t) = Create();
        s.Chart.Lines[0].Properties.Scale.InitialValue = new Vec2(1, -1);
        s.MarkDirty();
        var row = Row(t, "scale");
        Assert.IsTrue(t.IsSignScale(row));
        var slots = t.ValueSlots(row);
        CollectionAssert.AreEqual(new[] { "100", "-100" }, slots.Select(x => x.Number).ToArray());
        Assert.IsTrue(slots.All(x => x.Unit == "%"));
    }

    [TestMethod]
    public void LegalScale_TypingSnapsToSign()
    {
        var (s, t) = Create();
        var row = Row(t, "scale");
        var scale = s.Chart.Lines[0].Properties.Scale;
        Assert.IsTrue(t.TrySetValueFromText(row, "-30", component: 0));
        Assert.AreEqual(new Vec2(-1, 1), scale.InitialValue, "负数 → -100%");
        Assert.IsTrue(t.TrySetValueFromText(row, "50%", component: 0));
        Assert.AreEqual(new Vec2(1, 1), scale.InitialValue, "其余 → 100%");
        Assert.IsTrue(t.TrySetValueFromText(row, "0, -100"));
        Assert.AreEqual(new Vec2(1, -1), scale.InitialValue);

        // 非法模式下是普通的百分比
        s.Chart.IsIllegalMode = true;
        s.MarkDirty();
        row = Row(t, "scale");
        Assert.IsFalse(t.IsSignScale(row));
        Assert.IsTrue(t.TrySetValueFromText(row, "50", component: 0));
        Assert.AreEqual(new Vec2(0.5, -1), scale.InitialValue);
    }

    [TestMethod]
    public void LegalScale_ClickToggles_DragPicksSignByDirection()
    {
        var (s, t) = Create();
        var row = Row(t, "scale");
        var scale = s.Chart.Lines[0].Properties.Scale;
        double y = CenterY(t, row);
        bool editRequested = false;
        Fakes.HostOf(t).OnEditValue += (_, _) => editRequested = true;

        Click(t, ValueX(t, row, HeaderZone.Value1), y);
        Assert.AreEqual(new Vec2(1, -1), scale.InitialValue, "单击 Y 分量: 翻转");
        Assert.IsFalse(editRequested, "单击不弹输入框");
        Click(t, ValueX(t, row, HeaderZone.Value1), y);
        Assert.AreEqual(new Vec2(1, 1), scale.InitialValue);

        double x = ValueX(t, row);
        Drag(t, x, x - 20, y);
        Assert.AreEqual(new Vec2(-1, 1), scale.InitialValue, "向左拖: -100%");
        Drag(t, x, x + 3, y);
        Assert.AreEqual(new Vec2(1, 1), scale.InitialValue, "向右拖: 100% (不会出现中间值)");
        s.History.Undo();
        Assert.AreEqual(new Vec2(-1, 1), scale.InitialValue, "一次拖动一步撤销");
    }

    [TestMethod]
    public void LegalScale_NewKeyframesAreHold()
    {
        var (s, t) = Create();
        var row = Row(t, "scale");
        var scale = s.Chart.Lines[0].Properties.Scale;
        t.Playhead.Ms = 0;
        t.ToggleKeyframeAtPlayhead(row);
        Assert.IsInstanceOfType<HoldEasing>(scale.Keyframes.Single().Easing);
        t.Playhead.Ms = 1000;
        t.ToggleSignAtPlayhead(row, 0);
        Assert.HasCount(2, scale.Keyframes);
        Assert.IsTrue(scale.Keyframes.All(k => k.Easing is HoldEasing), "自动建的关键帧也是定格");
        Assert.AreEqual(new Vec2(-1, 1), scale.Keyframes.Single(k => k.Time.Local > 0).Value);
        t.Playhead.Ms = 500;
        Assert.AreEqual(new Vec2(1, 1), t.CurrentValue(row), "定格: 翻转是瞬间的");

        // 非法模式下新关键帧照常是线性
        s.Chart.IsIllegalMode = true;
        s.MarkDirty();
        t.Playhead.Ms = 1500;
        Assert.IsTrue(t.TrySetValueFromText(Row(t, "scale"), "50", component: 0));
        Assert.IsInstanceOfType<LinearEasing>(scale.Keyframes.Single(k => s.Chart.Rulers.ToMs(k.Time) > 1200).Easing);
    }

    [TestMethod]
    public void LegalScale_DisplaysSnappedValue_ForLeftoverIllegalData()
    {
        var (s, t) = Create();
        s.Chart.Lines[0].Properties.Scale.InitialValue = new Vec2(0.5, -0.2);
        s.MarkDirty();
        Assert.AreEqual(new Vec2(1, -1), t.CurrentValue(Row(t, "scale")), "合法模式下按正负号显示 (即实际生效的值)");
    }

    [TestMethod]
    public void EasingPanel_SkipsLegalScaleKeyframes_AndExplains()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var dir = Directory.CreateTempSubdirectory("axphi-scale-easing-").FullName;
        try
        {
            var p = new EasingPanelViewModel(s, t.Selection, new EasingFavoritesStore(Path.Combine(dir, "fav.json")));
            var line = s.Chart.Lines[0];
            var k0 = new Keyframe<Vec2>(TimeRef.Ms(0), Vec2.One, Easing.Hold);
            var k1 = new Keyframe<Vec2>(TimeRef.Ms(500), new Vec2(-1, 1), Easing.Hold);
            line.Properties.Scale.SetAll([k0, k1]);
            var r0 = new Keyframe<double>(TimeRef.Ms(0), 0);
            line.Properties.Rotation.SetAll([r0, new Keyframe<double>(TimeRef.Ms(500), 10)]);
            s.MarkDirty();

            t.Selection.SelectKeyframes([new KeyframeRef(line.Properties.Scale, k0), new KeyframeRef(line.Properties.Scale, k1)]);
            Assert.IsFalse(p.HasKeyframes);
            StringAssert.Contains(p.SelectionText, "只能是 ±100%");
            Assert.IsFalse(p.ApplyCommand.CanExecute(null));

            t.Selection.SelectKeyframes([new KeyframeRef(line.Properties.Scale, k0), new KeyframeRef(line.Properties.Rotation, r0)]);
            Assert.AreEqual(1, p.EligibleCount);
            StringAssert.Contains(p.SelectionText, "1 个缩放关键帧");
            p.UseCurve(Easing.Linear);
            p.UseCurve(new BezierEasing(0.4, 0, 0.2, 1));
            p.ApplyCommand.Execute(null);
            Assert.IsTrue(line.Properties.Scale.Keyframes.All(k => k.Easing is HoldEasing), "缩放关键帧保持定格");
            Assert.IsInstanceOfType<BezierEasing>(line.Properties.Rotation.Keyframes.Single(k => k.Time.Local == 0).Easing);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public async Task PasteKeyframes_FromIllegalScale_IntoLegalMode_SnapsAndHolds()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var notes = new NoteSelection(s);
        var editor = new LineEditor.LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, notes);
        var c = new ClipboardController(s, t.Grid, t.Selection, t, notes, editor, new FakeClipboard());
        var a = s.Chart.Lines[0];
        var b = new JudgeLine { Name = "B" };
        s.Chart.AddLine(b);
        s.NotifyViewStateChanged();
        // 非法模式下做的缩放动画 (线性, 0.5 → -2)
        var k0 = new Keyframe<Vec2>(TimeRef.Beat(0), new Vec2(0.5, 1));
        var k1 = new Keyframe<Vec2>(TimeRef.Beat(1), new Vec2(-2, 1));
        a.Properties.Scale.SetAll([k0, k1]);
        t.Selection.SelectKeyframes([new KeyframeRef(a.Properties.Scale, k0), new KeyframeRef(a.Properties.Scale, k1)]);
        await c.CopyCommand.ExecuteAsync(null);

        t.Selection.ClearKeyframes();
        t.Selection.SelectLine(b, toggle: false);
        await c.PasteCommand.ExecuteAsync(null);
        var pasted = b.Properties.Scale.Keyframes;
        Assert.HasCount(2, pasted);
        CollectionAssert.AreEquivalent(new[] { new Vec2(1, 1), new Vec2(-1, 1) }, pasted.Select(k => k.Value).ToArray(), "粘贴到合法模式: 按正负号取 ±100%");
        Assert.IsTrue(pasted.All(k => k.Easing is HoldEasing), "合法模式下的缩放关键帧为定格");
    }

    [TestMethod]
    public async Task PasteKeyframes_Opacity_IsClamped()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var notes = new NoteSelection(s);
        var editor = new LineEditor.LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, notes);
        var c = new ClipboardController(s, t.Grid, t.Selection, t, notes, editor, new FakeClipboard());
        var a = s.Chart.Lines[0];
        var b = new JudgeLine { Name = "B" };
        s.Chart.AddLine(b);
        s.NotifyViewStateChanged();
        var k = new Keyframe<double>(TimeRef.Beat(0), -1); // 例如从 RPE 导入的负数不透明度
        a.Properties.Opacity.Add(k);
        t.Selection.SelectKeyframes([new KeyframeRef(a.Properties.Opacity, k)]);
        await c.CopyCommand.ExecuteAsync(null);
        t.Selection.ClearKeyframes();
        t.Selection.SelectLine(b, toggle: false);
        await c.PasteCommand.ExecuteAsync(null);
        Assert.AreEqual(0.0, b.Properties.Opacity.Keyframes.Single().Value);
        Assert.AreEqual(-1.0, a.Properties.Opacity.Keyframes.Single().Value, "原来的数据不动");
    }

    [TestMethod]
    public void Settings_WarnsAboutNonSignScaleInLegalMode()
    {
        var s = new DocumentSession();
        var vm = new SettingsViewModel(s, Fakes.CreatePreview(s));
        Assert.IsNull(vm.ScaleNotice);
        s.Chart.Lines[0].Properties.Scale.InitialValue = new Vec2(0.5, 1);
        Assert.IsNotNull(vm.ScaleNotice, "合法模式下有 ±100% 以外的缩放数据: 提示按正负号解释");
        vm.IsIllegalMode = true;
        Assert.IsNull(vm.ScaleNotice);
        Assert.IsFalse(vm.HasScaleNotice);
    }

    // ================= 不透明度 (百分比, 限制在 0~100%) =================

    [TestMethod]
    public void Opacity_ShowsPercent_TypingIsPercent()
    {
        var (s, t) = Create();
        var row = Row(t, "opacity");
        var opacity = s.Chart.Lines[0].Properties.Opacity;
        opacity.InitialValue = 0.245;
        s.MarkDirty();
        var slot = t.ValueSlots(row).Single();
        Assert.AreEqual("24.5", slot.Number);
        Assert.AreEqual("%", slot.Unit);
        Assert.AreEqual("24.5", t.ComponentText(row, t.CurrentValue(row), -1), "输入框里是百分数");

        Assert.IsTrue(t.TrySetValueFromText(row, "50"));
        Assert.AreEqual(0.5, opacity.InitialValue, 1e-12);
        Assert.IsTrue(t.TrySetValueFromText(row, "12.5%"));
        Assert.AreEqual(0.125, opacity.InitialValue, 1e-12);
        Assert.IsTrue(t.TrySetValueFromText(row, "+=10"));
        Assert.AreEqual(0.225, opacity.InitialValue, 1e-12, "相对修改也按百分数");
    }

    [TestMethod]
    public void Opacity_TypingIsClamped()
    {
        var (s, t) = Create();
        var row = Row(t, "opacity");
        var opacity = s.Chart.Lines[0].Properties.Opacity;
        Assert.IsTrue(t.TrySetValueFromText(row, "-54.5"));
        Assert.AreEqual(0.0, opacity.InitialValue);
        Assert.IsTrue(t.TrySetValueFromText(row, "150"));
        Assert.AreEqual(1.0, opacity.InitialValue);
    }

    [TestMethod]
    public void Opacity_ScrubStepsInPercent_AndClamps()
    {
        var (s, t) = Create();
        var row = Row(t, "opacity");
        var opacity = s.Chart.Lines[0].Properties.Opacity;
        opacity.InitialValue = 0.5;
        s.MarkDirty();
        double y = CenterY(t, row);
        double x = ValueX(t, row);
        Drag(t, x, x + 10, y);
        Assert.AreEqual(0.6, opacity.InitialValue, 1e-9, "每像素 1%");
        Drag(t, x, x - 200, y);
        Assert.AreEqual(0.0, opacity.InitialValue, "拖过 0% 停在 0%");
        Drag(t, x, x + 300, y);
        Assert.AreEqual(1.0, opacity.InitialValue, "拖过 100% 停在 100%");
    }

    [TestMethod]
    public void Opacity_SetValueAtPlayhead_ClampsKeyframes()
    {
        var (s, t) = Create();
        var opacity = s.Chart.Lines[0].Properties.Opacity;
        opacity.Add(new Keyframe<double>(TimeRef.Ms(0), 1));
        s.MarkDirty();
        t.Playhead.Ms = 1000;
        t.SetValueAtPlayhead(opacity, "不透明度", -0.3);
        Assert.AreEqual(0.0, opacity.Keyframes.Single(k => k.Time.Local > 0).Value, "新关键帧也限制在 0~1");
        t.SetValueAtPlayhead(opacity, "不透明度", 7.0);
        Assert.AreEqual(1.0, opacity.Keyframes.Single(k => k.Time.Local > 0).Value, "改已有关键帧也限制");
    }

    [TestMethod]
    public void Opacity_ImportedNegativeValuesAreKept_UntilEdited()
    {
        // 导入的负数不透明度 (RPE 用来隐藏) 原样保留, 求值按 0; 只有编辑时才限制
        var (s, t) = Create();
        var opacity = s.Chart.Lines[0].Properties.Opacity;
        opacity.InitialValue = -1;
        s.MarkDirty();
        var row = Row(t, "opacity");
        Assert.AreEqual(-1.0, opacity.InitialValue);
        Assert.AreEqual("-100", t.ValueSlots(row).Single().Number, "显示的是数据本身");
        Assert.IsTrue(t.TrySetValueFromText(row, "+=30"));
        Assert.AreEqual(0.0, opacity.InitialValue, "编辑后的结果限制在 0~100%");
    }

    [TestMethod]
    public void Rotation_UnitIsDegrees()
    {
        var (s, t) = Create();
        s.Chart.Lines[0].Properties.Rotation.InitialValue = 30;
        s.MarkDirty();
        var slot = t.ValueSlots(Row(t, "rotation")).Single();
        Assert.AreEqual("30", slot.Number);
        Assert.AreEqual("°", slot.Unit);
        Assert.IsTrue(t.TrySetValueFromText(Row(t, "rotation"), "45°"));
        Assert.AreEqual(45.0, s.Chart.Lines[0].Properties.Rotation.InitialValue);
    }

    // ================= 轨道头数值的命中范围: 只在文字本身 =================

    [TestMethod]
    public void HeaderValueHit_OnlyOnTextItself_WithFakeMeasurer()
    {
        var (s, t) = Create();
        t.MeasureText = (text, size) => text.Length * 8; // 每个字符 8 像素
        var row = Row(t, "rotation");
        double y = CenterY(t, row);
        double vx = t.Layout.ValueX;
        // "0°": 数字 8 + 空隙 1 + "°" 8 = 17, 两边各 3 → [vx-3, vx+20)
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(vx + 2, y).Zone);
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(vx + 19, y).Zone);
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(vx + 21, y).Zone, "文字右边的空白不是数值");
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(vx + 80, y).Zone);

        // 长一点的数: 命中范围跟着变宽
        s.Chart.Lines[0].Properties.Rotation.InitialValue = 123.25;
        s.MarkDirty();
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(vx + 58, y).Zone); // "123.25°" = 6×8 + 1 + 8 = 57, 加 3 → vx + 60
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(vx + 61, y).Zone);
    }

    [TestMethod]
    public void HeaderValueHit_MinimumWidth_AndVec2Components()
    {
        var (_, t) = Create();
        t.MeasureText = (text, size) => text.Length * 4; // 很窄的字: 至少 18 像素可以抓
        var row = Row(t, "position");
        double y = CenterY(t, row);
        var l = t.Layout;
        var (x1, _) = l.ValueComponent(1, 2);
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(l.ValueX + 14, y).Zone, "\"0\" 只有 4 像素宽, 命中范围至少 18");
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(l.ValueX + 30, y).Zone);
        Assert.AreEqual(HeaderZone.Value1, t.HitTestHeader(x1 + 5, y).Zone);
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(x1 + 40, y).Zone);
    }

    [TestMethod]
    public void HeaderValueHit_ClickOutsideTextSelectsNothingSpecial()
    {
        var (_, t) = Create();
        t.MeasureText = (text, size) => text.Length * 8;
        var row = Row(t, "rotation");
        bool edit = false;
        Fakes.HostOf(t).OnEditValue += (_, _) => edit = true;
        Click(t, t.Layout.ValueX + 100, CenterY(t, row));
        Assert.IsFalse(edit, "点在数值文字外面不进入输入");
        Click(t, t.Layout.ValueX + 4, CenterY(t, row));
        Assert.IsTrue(edit);
    }

    [TestMethod]
    public void HeaderValueHit_AudioOffsetAndVolume()
    {
        var (_, t) = Create();
        t.MeasureText = (text, size) => text.Length * 8;
        var audioRow = t.Rows.OfType<AudioRow>().Single();
        double y = CenterY(t, audioRow);
        // "+0" + " ms" = 16 + 1 + 24 = 41
        Assert.AreEqual(HeaderZone.AudioOffset, t.HitTestHeader(t.Layout.ValueX + 40, y).Zone);
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(t.Layout.ValueX + 50, y).Zone);
    }

    // ================= note 属性面板 =================

    [TestMethod]
    public void NoteInspector_OpacityInPercent_Clamped()
    {
        var s = new DocumentSession();
        s.Chart.IsIllegalMode = true; // note 不透明度是非法属性
        var t = Fakes.CreateTimeline(s);
        var sel = new NoteSelection(s);
        var i = new NoteInspectorViewModel(s, t.Grid, t, sel);
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        var b = new Note(NoteKind.Tap, TimeRef.Beat(2));
        s.Execute(new AddNotesCommand([(s.Chart.Lines[0], a), (s.Chart.Lines[0], b)]));
        sel.Set([a]);
        Assert.AreEqual("100", i.Opacity.X.DisplayText);
        Assert.AreEqual("%", i.Opacity.X.DisplayUnit);
        Assert.AreEqual("100", i.Opacity.X.EditText);
        Assert.AreEqual("°", i.Rotation.X.DisplayUnit);
        Assert.AreEqual("", i.Position.X.DisplayUnit);

        Assert.IsTrue(i.Opacity.X.TryCommitText("24.5"));
        Assert.AreEqual(0.245, a.Properties.Opacity.InitialValue, 1e-12);
        Assert.AreEqual("24.5", i.Opacity.X.DisplayText);
        Assert.IsTrue(i.Opacity.X.TryCommitText("-20%"));
        Assert.AreEqual(0.0, a.Properties.Opacity.InitialValue);

        // 拖动: 每像素 1% (ScrubStep 是显示单位), 限制在 0~100%
        Assert.AreEqual(1.0, i.Opacity.X.ScrubStep);
        i.Opacity.X.BeginScrub();
        i.Opacity.X.ScrubTo(30);
        i.Opacity.X.EndScrub();
        Assert.AreEqual(0.3, a.Properties.Opacity.InitialValue, 1e-9);
        i.Opacity.X.BeginScrub();
        i.Opacity.X.ScrubTo(500);
        i.Opacity.X.EndScrub();
        Assert.AreEqual(1.0, a.Properties.Opacity.InitialValue);

        // 多选: 增量也是百分数
        sel.Set([a, b]);
        Assert.IsTrue(i.Opacity.X.TryCommitText("-25"));
        Assert.AreEqual(0.75, a.Properties.Opacity.InitialValue, 1e-9);
        Assert.AreEqual(0.75, b.Properties.Opacity.InitialValue, 1e-9);
    }
}
