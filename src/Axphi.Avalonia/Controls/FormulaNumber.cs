using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Axphi.Core.Animation.Expressions;

namespace Axphi.Controls;

/// <summary>带上下箭头的数值框。在回车时求算式，范围、格式和整数限制仍由原控件处理。</summary>
public sealed class FormulaNumber : NumericUpDown
{
    protected override Type StyleKeyOverride => typeof(NumericUpDown);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !decimal.TryParse(Text, ParsingNumberStyle, NumberFormat, out _)
            && MathExpressionCompiler.TryNumber(Text, out double value))
            SetCurrentValue(TextProperty, value.ToString("G15", NumberFormat ?? CultureInfo.CurrentCulture.NumberFormat));
        base.OnKeyDown(e);
    }
}
