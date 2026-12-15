using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Axphi.Presentation.Inspector;

namespace Axphi.Controls;

/// <summary>
/// 关键帧开关 (菱形, 同时间线轨道头): 游标处有关键帧时实心, 多选时部分 note 有则画半个。点击执行 <see cref="Command"/>。
/// </summary>
public class KeyframeToggle : Control
{
    public static readonly StyledProperty<KeyframeState> StateProperty =
        AvaloniaProperty.Register<KeyframeToggle, KeyframeState>(nameof(State));

    public static readonly StyledProperty<bool> IsAnimatedProperty =
        AvaloniaProperty.Register<KeyframeToggle, bool>(nameof(IsAnimated));

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<KeyframeToggle, ICommand?>(nameof(Command));

    private static readonly IBrush Accent = new ImmutableSolidColorBrush(Color.Parse("#4DA3FF"));
    private static readonly IPen ActiveOutline = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#BDBDBD")), 1);
    private static readonly IPen IdleOutline = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#5A5A5A")), 1);
    private static readonly Geometry Diamond = Geometry.Parse("M 0,-4.5 L 4.5,0 L 0,4.5 L -4.5,0 Z");
    private static readonly Geometry LeftHalf = Geometry.Parse("M 0,-4.5 L 0,4.5 L -4.5,0 Z");

    private bool _pressed;

    static KeyframeToggle()
    {
        AffectsRender<KeyframeToggle>(StateProperty, IsAnimatedProperty);
    }

    public KeyframeToggle()
    {
        Width = 16;
        Height = 16;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public KeyframeState State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    /// <summary>属性有关键帧 (外框亮一些)。</summary>
    public bool IsAnimated
    {
        get => GetValue(IsAnimatedProperty);
        set => SetValue(IsAnimatedProperty, value);
    }

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        // 整块透明背景, 让点击容易命中
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        using var _ = context.PushTransform(Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2));
        var outline = IsAnimated || State != KeyframeState.None ? ActiveOutline : IdleOutline;
        switch (State)
        {
            case KeyframeState.All:
                context.DrawGeometry(Accent, null, Diamond);
                break;
            case KeyframeState.Partial:
                context.DrawGeometry(Accent, null, LeftHalf);
                context.DrawGeometry(null, outline, Diamond);
                break;
            default:
                context.DrawGeometry(null, outline, Diamond);
                break;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pressed) return;
        _pressed = false;
        e.Handled = true;
        if (new Rect(Bounds.Size).Contains(e.GetPosition(this)) && Command is { } cmd && cmd.CanExecute(null))
            cmd.Execute(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _pressed = false;
    }
}
