using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 拖动多个关键帧 / note 时的吸附 (只吸附抓着的那个, 或谁近吸谁) 和等量平移按拍算
/// (120 BPM, 0.1 px/ms: 1 拍 = 50px; 吸附细分 1 拍, 网格每 50px 一条, 吸附距离 8px)。
/// </summary>
[TestClass]
public sealed class GroupDragSnapTests
{
    private static (DocumentSession S, TimelineViewModel T) Create(GroupDragSnap mode)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        t.Snapper.BeatDivision = 1;
        t.Preferences.GroupDragSnap = mode;
        return (s, t);
    }

    private static double Beat(DocumentSession s, TimeRef t) => s.Chart.Rulers.ToBeat(t);

    /// <summary>旋转属性上第 2 拍 (x = 100) 和第 5.5 拍 (x = 275) 两个关键帧, 都选中, 抓住第一个往右拖 17.5px (0.35 拍)。</summary>
    private static (Keyframe<double> A, Keyframe<double> B) DragTwoKeyframes(DocumentSession s, TimelineViewModel t, InputModifiers mods)
    {
        var line = s.Chart.Lines[0];
        var rot = line.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 0));
        rot.Add(new Keyframe<double>(TimeRef.Beat(5.5), 10));
        s.MarkDirty();
        t.RevealProperty("rotation", additive: false);
        var row = t.Rows.OfType<PropertyRow>().Single(r => r.Id == "rotation");
        double y = row.Top + row.Height / 2 - t.ScrollY;
        t.GraphPointerPressed(100, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(100, y, InputModifiers.None);
        t.GraphPointerPressed(275, y, InputModifiers.Shift, PointerButton.Left, 1); // Shift+单击加选
        t.GraphPointerReleased(275, y, InputModifiers.Shift);
        Assert.HasCount(2, t.Selection.Keyframes);

        t.GraphPointerPressed(100, y, mods, PointerButton.Left, 1);
        t.GraphPointerMoved(117.5, y, mods);
        t.GraphPointerReleased(117.5, y, mods);
        return ((Keyframe<double>)rot.Keyframes[0], (Keyframe<double>)rot.Keyframes[1]);
    }

    [TestMethod]
    public void Keyframes_GrabbedOnly_Default_OthersFollow()
    {
        var (s, t) = Create(GroupDragSnap.Grabbed);
        Assert.AreEqual(GroupDragSnap.Grabbed, new Services.UserPreferences().GroupDragSnap, "默认只吸附抓着的那个");
        var (a, b) = DragTwoKeyframes(s, t, InputModifiers.None);
        // 抓着的 (2.35 拍) 离网格 17.5px, 不吸附; 另一个 (5.85 拍) 离第 6 拍只有 7.5px, 但不吸它
        Assert.AreEqual(2.35, Beat(s, a.Time), 1e-6);
        Assert.AreEqual(5.85, Beat(s, b.Time), 1e-6);
    }

    [TestMethod]
    public void Keyframes_Nearest_WholeGroupShiftsSoClosestLandsOnSnapPoint()
    {
        var (s, t) = Create(GroupDragSnap.Nearest);
        var (a, b) = DragTwoKeyframes(s, t, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(6), b.Time, "离吸附点最近的那个落上去");
        Assert.AreEqual(TimeRef.Beat(2.5), a.Time, "整组一起平移 (0.5 拍)");
    }

    [TestMethod]
    public void Keyframes_Nearest_ShiftTemporarilyDisablesSnap()
    {
        var (s, t) = Create(GroupDragSnap.Nearest);
        var (a, b) = DragTwoKeyframes(s, t, InputModifiers.Shift); // 一直吸附时 Shift 临时不吸附
        Assert.AreEqual(2.34375, Beat(s, a.Time), 1e-9, "不吸附: 落在最小单位 (1/32 拍) 上");
        Assert.AreEqual(5.84375, Beat(s, b.Time), 1e-9);
    }

    [TestMethod]
    public void Keyframes_Nearest_GrabbedWinsWhenItIsClosest()
    {
        var (s, t) = Create(GroupDragSnap.Nearest);
        var line = s.Chart.Lines[0];
        var rot = line.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 0));
        rot.Add(new Keyframe<double>(TimeRef.Beat(5.5), 10));
        s.MarkDirty();
        t.RevealProperty("rotation", additive: false);
        var row = t.Rows.OfType<PropertyRow>().Single(r => r.Id == "rotation");
        double y = row.Top + row.Height / 2 - t.ScrollY;
        t.SelectProperty(row, toggle: false); // 选中属性 = 选中它的所有关键帧
        // 抓住第一个拖 +47px: 它离第 3 拍 3px, 另一个 (6.44 拍) 离第 6 拍 22px
        t.GraphPointerPressed(100, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(147, y, InputModifiers.None);
        t.GraphPointerReleased(147, y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(3), rot.Keyframes[0].Time);
        Assert.AreEqual(TimeRef.Beat(6.5), rot.Keyframes[1].Time);
    }

    [TestMethod]
    public void Notes_Nearest_HoldEndCountsToo()
    {
        var (s, t) = Create(GroupDragSnap.Nearest);
        var line = s.Chart.Lines[0];
        var a = new Note(NoteKind.Tap, TimeRef.Beat(2));                                   // x = 100
        var h = new Note(NoteKind.Hold, TimeRef.Beat(3.25)) { HoldEnd = TimeRef.Beat(5.5) }; // 尾 x = 275
        s.Execute(new AddNotesCommand([(line, a), (line, h)]));
        t.ExpandLine(line);
        t.Notes.Set([a, h]);
        var row = t.Rows.OfType<NoteRow>().Single();
        double y = row.Top + row.Height / 2 - t.ScrollY;
        Assert.AreSame(a, t.HitTestNote(100, y)?.Note);

        t.GraphPointerPressed(100, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(117.5, y, InputModifiers.None);
        t.GraphPointerReleased(117.5, y, InputModifiers.None);
        // 打击时刻 2.35 / 3.6 都离网格远, Hold 尾 5.85 离第 6 拍 7.5px: 按它平移 0.5 拍
        Assert.AreEqual(TimeRef.Beat(2.5), a.HitTime);
        Assert.AreEqual(TimeRef.Beat(3.75), h.HitTime);
        Assert.AreEqual(TimeRef.Beat(6), h.HoldEnd);
    }

    [TestMethod]
    public void Notes_GrabbedOnly_OthersFollowByBeats()
    {
        var (s, t) = Create(GroupDragSnap.Grabbed);
        var line = s.Chart.Lines[0];
        var a = new Note(NoteKind.Tap, TimeRef.Beat(2));
        var b = new Note(NoteKind.Tap, TimeRef.Beat(5.5));
        s.Execute(new AddNotesCommand([(line, a), (line, b)]));
        t.ExpandLine(line);
        t.Notes.Set([a, b]);
        var row = t.Rows.OfType<NoteRow>().Single();
        double y = row.Top + row.Height / 2 - t.ScrollY;
        t.GraphPointerPressed(100, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(147, y, InputModifiers.None);
        t.GraphPointerReleased(147, y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(3), a.HitTime, "抓着的吸到第 3 拍");
        Assert.AreEqual(TimeRef.Beat(6.5), b.HitTime);
    }

    // ================= 等量平移按拍算 =================

    [TestMethod]
    public void Shift_DerivedBeatRuler_FollowsByBeatsAcrossTempoChange_TimeStaysMs()
    {
        var s = new DocumentSession();
        var chart = s.Chart;
        // 第 8 拍起 240 BPM
        s.Execute(new KeyframesCommand("BPM", [new(chart.TempoProperty, null, new TempoKeyframe(TimeRef.Beat(8), 240) { Easing = Easing.Hold })]));
        var id = new RulerId("R1");
        s.Execute(new AddRulersCommand(chart.Rulers,
            [new Ruler { Id = id, Start = TimeRef.Beat(4), End = TimeRef.Beat(12), DivisionsPerBeat = 2, Beats = 8 }], "尺子"));
        var rulers = chart.Rulers;
        var from = TimeRef.Beat(4);
        var to = TimeRef.Beat(10); // +6 拍, 跨过变速

        // R1 上的第 2 格 (第 5 拍) 跟着平移 6 拍 = 第 14 格 (第 11 拍), 不是按毫秒差 (那样会到第 12 拍)
        var moved = TimePlacement.Shift(new TimeRef(id, 2), from, to, rulers);
        Assert.AreEqual(id, moved.Ruler, "仍留在自己的尺子上");
        Assert.AreEqual(14, moved.Local, 1e-9);
        // B0 上的按拍差
        Assert.AreEqual(TimeRef.Beat(11), TimePlacement.Shift(TimeRef.Beat(5), from, to, rulers));
        // T0 上的按毫秒差
        double msDelta = rulers.ToMs(to) - rulers.ToMs(from);
        Assert.AreEqual(TimeRef.Ms(100 + msDelta), TimePlacement.Shift(TimeRef.Ms(100), from, to, rulers));
    }

    // ================= 设置 =================

    [TestMethod]
    public void Setting_GroupDragSnap_SavedLocally_ShownInSettings()
    {
        string path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var prefs = new Services.UserPreferences(path);
            var s = new DocumentSession();
            var vm = new SettingsViewModel(s, Fakes.CreatePreview(s), null, prefs);
            CollectionAssert.AreEqual(new[] { "只吸附抓着的那个", "谁离吸附点近就吸谁" }, SettingsViewModel.GroupDragSnaps.Select(o => o.Name).ToArray());
            Assert.AreEqual(GroupDragSnap.Grabbed, vm.SelectedGroupDragSnap!.Value);
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            vm.SelectedGroupDragSnap = SettingsViewModel.GroupDragSnaps[1];
            CollectionAssert.Contains(changed, nameof(SettingsViewModel.SelectedGroupDragSnap));
            Assert.AreEqual(GroupDragSnap.Nearest, new Services.UserPreferences(path).GroupDragSnap, "存在本机");

            File.WriteAllText(path, "{ \"groupDragSnap\": 7 }");
            Assert.AreEqual(GroupDragSnap.Grabbed, new Services.UserPreferences(path).GroupDragSnap, "不认识的值: 默认");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
