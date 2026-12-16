using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>"分析父子关系"用的测试谱面。</summary>
internal static class NullParentCharts
{
    private static Keyframe<Vec2> Kf(double beat, Vec2 value, Easing? easing = null) =>
        new(TimeRef.Beat(beat), value, easing ?? Easing.Linear);

    /// <summary>
    /// 往谱面里加四条线: A、B、E 在第 1~3 拍和第 5~7 拍一起平移 (中间各走各的, 所以是两个互相冲突的候选),
    /// C、D 在第 1~7 拍一起平移。
    /// </summary>
    public static void AddGroups(Chart chart)
    {
        (double Beat, Vec2 P, Easing E)[] shared =
        [
            (1, new(0, 0), new PresetEasing(EasingPreset.QuadOut)), (1.5, new(1, 1), Easing.Linear),
            (2, new(2, 0), new PresetEasing(EasingPreset.SineInOut)), (2.5, new(1, -1), Easing.Linear), (3, new(0, 0), Easing.Linear),
            (5, new(0, 0), new PresetEasing(EasingPreset.CubicIn)), (5.5, new(-1, 2), Easing.Linear),
            (6, new(-2, 0), new PresetEasing(EasingPreset.QuadInOut)), (6.5, new(-1, -1), Easing.Linear), (7, new(0, 0), Easing.Linear),
        ];
        (string Name, Vec2 Offset, Vec2 Wander)[] ab = [("A", new(-3, 2), new(5, -2)), ("B", new(3, 2), new(-4, 3)), ("E", new(0, 4), new(1, -5))];
        foreach (var (name, offset, wander) in ab)
        {
            var line = new JudgeLine { Name = name };
            line.Properties.Position.InitialValue = offset;
            foreach (var (beat, p, e) in shared)
            {
                line.Properties.Position.Add(Kf(beat, offset + p, e));
                if (beat == 3) line.Properties.Position.Add(Kf(4, offset + wander));
            }
            chart.AddLine(line);
        }

        foreach (var (name, offset) in new[] { ("C", new Vec2(-2, -3)), ("D", new Vec2(2, -3.5)) })
        {
            var line = new JudgeLine { Name = name };
            line.Properties.Position.InitialValue = offset;
            for (int k = 0; k <= 12; k++)
            {
                double beat = 1 + k / 2.0;
                var p = new Vec2(3 * Math.Sin(k * 0.9), k % 3 - 1);
                line.Properties.Position.Add(Kf(beat, offset + p, k % 2 == 0 ? new PresetEasing(EasingPreset.SineOut) : Easing.Linear));
            }
            chart.AddLine(line);
        }
    }

    public static Chart Create()
    {
        var chart = new Chart(120) { Duration = TimeRef.Beat(10) };
        AddGroups(chart);
        return chart;
    }
}

[TestClass]
public sealed class NullParentAnalysisViewModelTests
{
    private static string Lines(NullParentCandidateItem item) => string.Join(",", item.Candidate.LineNames.Order());

    [TestMethod]
    public void Candidates_ListedWithConflicts_BestSelectedByDefault()
    {
        var candidates = NullParentAnalyzer.Analyze(NullParentCharts.Create());
        var vm = new NullParentAnalysisViewModel(candidates);
        Assert.HasCount(3, vm.Items);
        Assert.IsTrue(vm.HasItems);
        Assert.IsFalse(vm.IsEmpty);
        Assert.IsFalse(vm.CanReanalyze);
        CollectionAssert.AreEqual(new[] { "#1", "#2", "#3" }, vm.Items.Select(i => i.IndexText).ToArray());
        Assert.IsTrue(vm.Items.All(i => i.KindText == "平移"));

        var abe = vm.Items.Where(i => Lines(i) == "A,B,E").ToList();
        var cd = vm.Items.Single(i => Lines(i) == "C,D");
        Assert.HasCount(2, abe);
        Assert.IsTrue(abe.All(i => i.HasConflict));
        StringAssert.Contains(abe[0].ConflictText, abe[1].IndexText);
        Assert.IsFalse(cd.HasConflict);

        // 默认选出互不冲突、省得最多的组合
        Assert.IsTrue(cd.IsChecked);
        Assert.AreEqual(1, abe.Count(i => i.IsChecked));
        Assert.HasCount(2, vm.SelectedCandidates);
        Assert.IsTrue(vm.CanApply);
        StringAssert.Contains(vm.Summary, "共 3 组, 已选 2 组");

        // 勾上冲突的另一个, 原来那个自动取消
        var off = abe.Single(i => !i.IsChecked);
        var on = abe.Single(i => i.IsChecked);
        off.IsChecked = true;
        Assert.IsFalse(on.IsChecked);
        Assert.IsTrue(cd.IsChecked);
        Assert.HasCount(2, vm.SelectedCandidates);

        vm.SelectNoneCommand.Execute(null);
        Assert.IsEmpty(vm.SelectedCandidates);
        Assert.IsFalse(vm.CanApply);
        StringAssert.Contains(vm.Summary, "已选 0 组");

        vm.SelectBestCommand.Execute(null);
        Assert.HasCount(2, vm.SelectedCandidates);
    }

    [TestMethod]
    public async Task Reanalyze_UsesSelectedToleranceScale()
    {
        var chart = NullParentCharts.Create();
        var scales = new List<double>();
        var vm = new NullParentAnalysisViewModel([], scale =>
        {
            scales.Add(scale);
            return Task.FromResult<IReadOnlyList<NullParentCandidate>?>(NullParentAnalyzer.Analyze(chart));
        });
        Assert.IsTrue(vm.IsEmpty);
        Assert.IsFalse(vm.CanApply);
        StringAssert.Contains(vm.Summary, "没有找到");
        Assert.AreEqual(1, vm.SelectedTolerance.Scale);

        vm.SelectedTolerance = NullParentAnalysisViewModel.ToleranceOptions.Single(o => o.Scale == 2);
        await vm.ReanalyzeCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 2.0 }, scales);
        Assert.HasCount(3, vm.Items);
        Assert.IsTrue(vm.CanApply);
        StringAssert.Contains(vm.ToleranceHint, "2 倍");

        // 取消 (返回 null) 时保留原来的结果
        var cancelled = new NullParentAnalysisViewModel([], _ => Task.FromResult<IReadOnlyList<NullParentCandidate>?>(null));
        await cancelled.ReanalyzeCommand.ExecuteAsync(null);
        Assert.IsTrue(cancelled.IsEmpty);
    }
}
