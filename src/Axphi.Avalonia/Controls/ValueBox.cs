using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Axphi.Presentation.Inspector;

namespace Axphi.Controls;

/// <summary>
/// 可拖动的数值框 (同 AE / 旧版 DraggableValueBox): 横向拖动修改, Shift ×10, Ctrl ×0.1 (同时间线轨道头);
/// 单击 (不拖动) 进入输入, 回车提交, Esc 取消, 失去焦点提交。拖动中按 Esc 或失去捕获则回滚。
/// <para>本身不含逻辑: 显示、修改、撤销事务都交给 <see cref="Source"/>。一次拖动在 ViewModel 里是一个事务 (一步撤销)。</para>
/// </summary>
public class ValueBox : Border
{
    public static readonly StyledProperty<IScrubValue?> SourceProperty =
        AvaloniaProperty.Register<ValueBox, IScrubValue?>(nameof(Source));

    private static readonly IBrush ValueBrush = new ImmutableSolidColorBrush(Color.Parse("#4DA3FF"));
    private static readonly IBrush HoverBrush = new ImmutableSolidColorBrush(Color.Parse("#14FFFFFF"));
    private const double DragThreshold = 2;

    private readonly TextBlock _text;
    private readonly TextBox _editor;
    private IScrubValue? _subscribed;
    private State _state;
    private double _pressX, _lastX, _delta;

    private enum State { Idle, Pending, Scrubbing, Editing }

    public ValueBox()
    {
        _text = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ValueBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _editor = new TextBox
        {
            IsVisible = false,
            MinHeight = 0,
            MinWidth = 0,
            Padding = new Thickness(3, 1),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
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
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(IScrubValue.DisplayText)) UpdateText();
    }

    private void UpdateText() => _text.Text = _subscribed?.DisplayText ?? string.Empty;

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
        _pressX = _lastX = e.GetPosition(this).X;
        _delta = 0;
        _state = State.Pending;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_state is not (State.Pending or State.Scrubbing) || _subscribed is not { } src) return;
        double x = e.GetPosition(this).X;
        if (_state == State.Pending)
        {
            if (Math.Abs(x - _pressX) <= DragThreshold) return;
            _state = State.Scrubbing;
            _lastX = _pressX;
            src.BeginScrub();
        }
        // 逐段累加: 中途按下/松开修饰键只影响之后的移动
        _delta += (x - _lastX) * src.ScrubStep * Factor(e.KeyModifiers);
        _lastX = x;
        src.ScrubTo(_delta);
        e.Handled = true;
    }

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
        _editor.Text = src.EditText;
        _text.IsVisible = false;
        _editor.IsVisible = true;
        _editor.Focus();
        _editor.SelectAll();
    }

    private void CommitEdit()
    {
        string text = _editor.Text ?? string.Empty;
        EndEdit();
        _subscribed?.TryCommitText(text);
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
