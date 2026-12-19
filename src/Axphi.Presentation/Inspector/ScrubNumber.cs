using System.Globalization;
using Axphi.Core.Animation.Expressions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Inspector;

/// <summary>
/// 不进撤销栈的一个数值 (显示设置里的播放速度、背景暗度等), 给可拖动数值框用。
/// 读写都委托出去; 值在别处变化时调用 <see cref="Refresh"/>。<paramref name="suffix"/> 是单位符号 (见 <see cref="DisplayUnit"/>)。
/// </summary>
public sealed class ScrubNumber(Func<double> get, Action<double> set, double min, double max, double step, string format, string suffix = "")
    : ObservableObject, IScrubValue
{
    private double? _start;

    public double Value
    {
        get => get();
        set
        {
            if (!double.IsFinite(value)) return;
            set(Math.Clamp(value, min, max));
            Refresh();
        }
    }

    public string DisplayText => Value.ToString(format, CultureInfo.InvariantCulture);

    public string DisplayUnit => suffix;

    public string EditText => Value.ToString(format, CultureInfo.InvariantCulture);

    public double ScrubStep => step;

    public void BeginScrub() => _start ??= Value;

    public void ScrubTo(double delta)
    {
        if (_start is { } s) Value = Math.Round(s + delta, 4);
    }

    public void EndScrub() => _start = null;

    public void CancelScrub()
    {
        if (_start is { } s) Value = s;
        _start = null;
    }

    public bool TryCommitText(string text)
    {
        text = text.Trim().TrimEnd('x', 'X', '×').Trim();
        if (suffix == "%") text = text.TrimEnd('%', '％');
        if (!MathExpressionCompiler.TryNumber(text, out double v)) return false;
        Value = v;
        return true;
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(DisplayUnit));
        OnPropertyChanged(nameof(EditText));
    }
}
