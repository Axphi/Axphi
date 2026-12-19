using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Documents;
using Avalonia.Media.Immutable;
using Axphi.Input;
using Axphi.Presentation.Input;
using Axphi.Presentation.Inspector;

namespace Axphi.Controls;

/// <summary>
/// 可拖动的数值框 (同 AE / 旧版 DraggableValueBox): 横向拖动修改, Shift ×10, Ctrl ×0.1 (同时间线轨道头);
/// 单击 (不拖动) 进入输入, 回车提交, Esc 取消, 失去焦点提交。拖动中按 Esc 或失去捕获则回滚。
/// <para>拖动时光标碰到屏幕边缘会瞬移到对边继续拖 (同旧版 / Blender, 左右上下都回环; 数值只跟横向位移),
/// 见 <see cref="WrapScrubTracker"/>; 只在能移动光标的平台 (Windows) 上回环。</para>
/// <para>本身不含逻辑: 显示、修改、撤销事务都交给 <see cref="Source"/>。一次拖动在 ViewModel 里是一个事务 (一步撤销)。</para>
/// </summary>
public class ValueBox : Border
{
    public static readonly StyledProperty<IScrubValue?> SourceProperty =
        AvaloniaProperty.Register<ValueBox, IScrubValue?>(nameof(Source));

    private static readonly IBrush ValueBrush = new ImmutableSolidColorBrush(Color.Parse("#4DA3FF"));
    /// <summary>单位符号 (%、°、x) 的颜色 (同时间线的暗色文字)。</summary>
    private static readonly IBrush UnitBrush = new ImmutableSolidColorBrush(Color.Parse("#8A8A8A"));
    private static readonly IBrush HoverBrush = new ImmutableSolidColorBrush(Color.Parse("#14FFFFFF"));
    private const double DragThreshold = 2;

    private readonly TextBlock _text;
    private readonly TextBox _editor;
    private string? _originalText;
    private readonly WrapScrubTracker _wrap = new() { Log = CursorWarp.Log };
    private IScrubValue? _subscribed;
    private State _state;
    private double _pressX, _delta;

    private enum State { Idle, Pending, Scrubbing, Editing }

    public ValueBox()
    {
        _text = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ValueBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        // 紧凑的就地输入框 (样式 TextBox.inline): 行高以内, 宽度跟着文字 (最宽到整个数值框),
        // 左移抵消边框和内边距, 让输入框里的文字和原来的数值对齐
        _editor = new TextBox
        {
            IsVisible = false,
            Classes = { "inline" },
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 28,
            Margin = new Thickness(-4, 0, -3, 0),
        };
        _editor.KeyDown += OnEditorKeyDown;
        _editor.LostFocus += (_, _) => { if (_state == State.Editing) CommitEdit(); };
        Child = new Panel { Children = { _text, _editor } };

        Background = Brushes.Transparent;
        MinHeight = 20;
        MinWidth = 36;
        Padding = new Thickness(3, 0);
        CornerRadius = new CornerRadius(2);
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

    public IScrubValue? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            if (_state == State.Scrubbing) _subscribed?.CancelScrub();
            if (_state == State.Editing) EndEdit();
            _state = State.Idle;
            Subscribe(VisualRoot is not null ? Source : null);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Subscribe(Source);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Subscribe(null);
    }

    private void Subscribe(IScrubValue? source)
    {
        if (_subscribed is not null) _subscribed.PropertyChanged -= OnSourceChanged;
        _subscribed = source;
        if (source is not null) source.PropertyChanged += OnSourceChanged;
        UpdateText();
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(IScrubValue.DisplayText) or nameof(IScrubValue.DisplayUnit)) UpdateText();
    }

    /// <summary>数字 + 暗色的单位符号。</summary>
    private void UpdateText()
    {
        string text = _subscribed?.DisplayText ?? string.Empty;
        string unit = _subscribed?.DisplayUnit ?? string.Empty;
        var inlines = _text.Inlines ??= new InlineCollection();
        inlines.Clear();
        inlines.Add(new Run(text));
        if (unit.Length > 0) inlines.Add(new Run(unit) { Foreground = UnitBrush });
    }

    // ---------------- 拖动 ----------------

    private static double Factor(KeyModifiers m) =>
        m.HasFlag(KeyModifiers.Shift) ? 10 : m.HasFlag(KeyModifiers.Control) ? 0.1 : 1;

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (_state != State.Editing) Background = HoverBrush;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Background = Brushes.Transparent;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_state == State.Editing || Source is null || !IsEffectivelyEnabled) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pos = e.GetPosition(this);
        _pressX = pos.X;
        _delta = 0;
        var screen = this.PointToScreen(pos);
        _wrap.Begin(screen.X, screen.Y, WrapAreaAt(screen));
        _state = State.Pending;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_state is not (State.Pending or State.Scrubbing) || _subscribed is not { } src) return;
        var pos = e.GetPosition(this);
        if (_state == State.Pending)
        {
            if (Math.Abs(pos.X - _pressX) <= DragThreshold) return;
            _state = State.Scrubbing;
            src.BeginScrub();
        }
        // 位移按屏幕物理像素算 (回环要用屏幕坐标), 换回逻辑像素再乘步长, 手感与缩放无关。
        // 逐段累加: 中途按下/松开修饰键只影响之后的移动
        var screen = this.PointToScreen(pos);
        var move = _wrap.Move(screen.X, screen.Y);
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _delta += move.DeltaX / scaling * src.ScrubStep * Factor(Axphi.Input.PlatformInput.Normalize(e.KeyModifiers));
        src.ScrubTo(_delta);
        if (move.Warp)
        {
            var target = new PixelPoint((int)Math.Round(move.WarpX), (int)Math.Round(move.WarpY));
            if (CursorWarp.TryMoveTo(target, out var landed)) _wrap.Warped(landed.X, landed.Y);
            else _wrap.WarpFailed();
        }
        e.Handled = true;
    }

    /// <summary>光标所在屏幕的范围 (物理像素); 不能移动光标的平台返回 null (不回环)。</summary>
    private WrapArea? WrapAreaAt(PixelPoint screenPoint) => CursorWarp.AreaAt(this, screenPoint);

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var state = _state;
        if (state is not (State.Pending or State.Scrubbing)) return;
        _state = State.Idle;
        // 先结束拖动再释放捕获: 释放捕获会触发 CaptureLost, 那里会把进行中的拖动当作取消
        if (state == State.Scrubbing) _subscribed?.EndScrub();
        e.Pointer.Capture(null);
        e.Handled = true;
        if (state == State.Pending) BeginEdit();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_state == State.Scrubbing) _subscribed?.CancelScrub();
        if (_state is State.Pending or State.Scrubbing) _state = State.Idle;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && _state == State.Scrubbing)
        {
            _state = State.Idle;
            _subscribed?.CancelScrub();
            e.Handled = true;
        }
    }

    // ---------------- 输入 ----------------

    private void BeginEdit()
    {
        if (_subscribed is not { } src) return;
        _state = State.Editing;
        Background = Brushes.Transparent;
        _editor.Text = _originalText = src.EditText;
        _text.IsVisible = false;
        _editor.IsVisible = true;
        _editor.Focus();
        _editor.SelectAll();
    }

    private void CommitEdit()
    {
        string text = _editor.Text ?? string.Empty;
        EndEdit();
        if (text != _originalText) _subscribed?.TryCommitText(text);
        UpdateText();
    }

    private void EndEdit()
    {
        _state = State.Idle;
        _editor.IsVisible = false;
        _text.IsVisible = true;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndEdit();
            UpdateText();
            e.Handled = true;
        }
    }
}
