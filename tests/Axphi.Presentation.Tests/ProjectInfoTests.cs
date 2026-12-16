using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>工程信息: 难度可以从建议里选 (EZ / HD / IN / AT / SP / Legacy), 也可以输入任意文本。</summary>
[TestClass]
public sealed class ProjectInfoTests
{
    [TestMethod]
    public void Suggestions_AreBuiltInDifficulties()
    {
        CollectionAssert.AreEqual(new[] { "EZ", "HD", "IN", "AT", "SP", "Legacy" }, ProjectInfoViewModel.DifficultySuggestions.ToArray());
    }

    [TestMethod]
    public void DifficultyText_CustomText_BuiltInName_Blank_EachOneUndoStep()
    {
        var s = new DocumentSession();
        var vm = new ProjectInfoViewModel(s);
        var info = s.Chart.Info;
        info.Difficulty = Difficulty.AT;
        Assert.AreEqual("AT", vm.DifficultyText);

        vm.DifficultyText = "SP?";
        Assert.AreEqual(Difficulty.AT, info.Difficulty, "自定义文本不改内置难度");
        Assert.AreEqual("SP?", info.CustomDifficulty);
        Assert.AreEqual("SP?", vm.DifficultyText);
        Assert.AreEqual("修改难度", s.History.UndoDescription);

        vm.DifficultyText = "hd"; // 内置难度名不区分大小写, 清掉自定义
        Assert.AreEqual(Difficulty.HD, info.Difficulty);
        Assert.IsNull(info.CustomDifficulty);
        Assert.AreEqual("HD", vm.DifficultyText);

        s.History.Undo(); // 内置难度和自定义文本一起回去
        Assert.AreEqual(Difficulty.AT, info.Difficulty);
        Assert.AreEqual("SP?", info.CustomDifficulty);

        vm.DifficultyText = "  "; // 清空: 回到内置难度
        Assert.AreEqual(Difficulty.AT, info.Difficulty);
        Assert.IsNull(info.CustomDifficulty);
        Assert.AreEqual("AT", vm.DifficultyText);
    }

    [TestMethod]
    public void DifficultyText_Unchanged_NoUndoStep_ButRefreshesDisplay()
    {
        var s = new DocumentSession();
        var vm = new ProjectInfoViewModel(s);
        s.Chart.Info.Difficulty = Difficulty.IN;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        int undo = s.History.UndoCount;

        vm.DifficultyText = " in ";
        Assert.AreEqual(undo, s.History.UndoCount);
        CollectionAssert.Contains(changed, nameof(ProjectInfoViewModel.DifficultyText), "输入框显示规范化成 \"IN\"");
        Assert.AreEqual("IN", vm.DifficultyText);
    }
}
