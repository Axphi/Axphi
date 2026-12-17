using System.ComponentModel;

namespace Axphi.Presentation.Inspector;

/// <summary>
/// 可拖动修改、也可输入的一个数值 (属性面板的数值框)。视图只管手势: 横向拖动时把累计变化量交过来, 单击后输入文本。
/// <para>一次拖动 = 一步撤销: <see cref="BeginScrub"/> 开事务, <see cref="EndScrub"/> 提交, <see cref="CancelScrub"/> 回滚。</para>
/// </summary>
public interface IScrubValue : INotifyPropertyChanged
{
    /// <summary>显示的文本 (数字, 不含单位符号)。</summary>
    string DisplayText { get; }

    /// <summary>跟在数字后面的单位符号 (%、°、x), 画成暗色; 没有单位为空。</summary>
    string DisplayUnit => "";

    /// <summary>进入输入状态时输入框里的初始文本。</summary>
    string EditText { get; }

    /// <summary>拖动时每像素的变化量 (修饰键的倍率由视图乘上去)。</summary>
    double ScrubStep { get; }

    void BeginScrub();

    /// <summary>拖动到相对起点累计变化 <paramref name="delta"/> 的位置。</summary>
    void ScrubTo(double delta);

    void EndScrub();

    void CancelScrub();

    /// <summary>提交输入的文本。无法解析时返回 false (不修改)。</summary>
    bool TryCommitText(string text);
}

/// <summary>选中的 note 在游标处有没有关键帧: 都没有 / 部分有 / 都有。</summary>
public enum KeyframeState
{
    None,
    Partial,
    All,
}

/// <summary>下拉框的一个选项 (值 + 显示名)。<paramref name="Enabled"/> 为 false 时列出来但不能选 (例如实验功能)。</summary>
public sealed record ChoiceOption<T>(T Value, string Name, bool Enabled = true) where T : struct
{
    public override string ToString() => Name;
}
