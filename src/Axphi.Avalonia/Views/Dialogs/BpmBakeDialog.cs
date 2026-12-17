using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Axphi.Controls.EasingEditor;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Timeline;

namespace Axphi.Views.Dialogs;

/// <summary>烘焙对话框的结果: 终点 BPM、曲线、等分数。</summary>
public sealed record BpmBakeChoice(double TargetBpm, Easing Curve, int Steps);

/// <summary>
/// "烘焙 BPM 曲线" 对话框: 终点 BPM (默认下一个关键帧的值)、曲线 (缓动预设, 或输入 cubic-bezier / 预设名 / math: 公式, 同缓动面板的文本形式)、
/// 等分数 N, 下面实时预览烘焙出的阶梯。点 "烘焙" 返回选择, 取消或关闭返回 null。
/// </summary>
public sealed class BpmBakeDialog : Window
{
    private readonly BpmBakeRequest _request;
    private readonly TextBox _target;
    private readonly NumericUpDown _steps;
    private readonly ComboBox _preset;
    private readonly TextBox _custom;
    private readonly TextBlock _error;
    private readonly Button _ok;
    private readonly BpmBakePreview _preview;
    private BpmBakeChoice? _result;

    private BpmBakeDialog(BpmBakeRequest request)
    {
        _request = request;
        Title = "烘焙 BPM 曲线";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var presets = EasingPresets.Bezier.Where(p => p.Easing is not HoldEasing)
            .Concat(EasingPresets.OfficialSpecial).Concat(EasingPresets.OtherSpecial).ToList();

        _target = new TextBox { Text = Fmt(request.DefaultTargetBpm), Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        _steps = new NumericUpDown
        {
            Minimum = TempoBake.MinSteps,
            Maximum = TempoBake.MaxSteps,
            Increment = 1,
            Value = request.DefaultSteps,
            FormatString = "0",
            Width = 120,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _preset = new ComboBox
        {
            ItemsSource = presets,
            SelectedIndex = 0,
            Width = 240,
            MaxDropDownHeight = 420,
            ItemTemplate = new FuncDataTemplate<EasingPresetItem>((item, _) => new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new EasingThumbnail { Easing = item?.Easing, Width = 30, Height = 20 },
                    new TextBlock { Text = item?.Name, VerticalAlignment = VerticalAlignment.Center },
                },
            }),
        };
        _custom = new TextBox
        {
            Width = 240,
            PlaceholderText = "cubic-bezier(0.42, 0, 0.58, 1)、quadOut、math: x^2",
        };
        ToolTip.SetTip(_custom, "可选: 输入曲线 (同缓动面板的文本形式), 有内容时代替上面的预设");
        _error = new TextBlock { Foreground = new ImmutableSolidColorBrush(Color.Parse("#E07070")), IsVisible = false, TextWrapping = TextWrapping.Wrap };
        _preview = new BpmBakePreview { Height = 150, Width = 420 };

        _ok = new Button { Content = "烘焙", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) =>
        {
            if (Read() is { } choice)
            {
                _result = choice;
                Close();
            }
        };
        var cancel = new Button { Content = "取消", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close();

        _target.TextChanged += (_, _) => Update();
        _steps.ValueChanged += (_, _) => Update();
        _preset.SelectionChanged += (_, _) => Update();
        _custom.TextChanged += (_, _) => Update();

        var form = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            ColumnSpacing = 12,
            RowSpacing = 8,
        };
        AddRow(form, 0, "终点 BPM", _target);
        AddRow(form, 1, "等分 N", _steps);
        AddRow(form, 2, "曲线", _preset);
        AddRow(form, 3, "或输入曲线", _custom);

        string info = $"范围: {request.RangeText}\n起点 BPM: {Fmt(request.From.Bpm)}    下一个关键帧: {Fmt(request.To.Bpm)} BPM";
        if (request.ReplacedCount > 0) info += $"\n中间原有的 {request.ReplacedCount} 个 BPM 关键帧会被替换掉";

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = info, TextWrapping = TextWrapping.Wrap },
                form,
                _preview,
                new TextBlock
                {
                    Text = "这一段按拍等分成 N 份, 每份的 BPM 取曲线在这一份开头的值 (第一份就是起点的 BPM, 起点关键帧不变)。"
                           + "同时加一把 N 等分的尺子, 新的 BPM 关键帧都在它的刻度上。之后的 note 和关键帧跟着拍子走。一步撤销。",
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 420,
                    Foreground = new ImmutableSolidColorBrush(Color.Parse("#8A8A8A")),
                    FontSize = 11,
                },
                _error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { _ok, cancel },
                },
            },
        };
        Update();
    }

    private static void AddRow(Grid grid, int row, string label, Control control)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(text, row);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
    }

    private static string Fmt(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>读出当前的选择; 输入不合法时返回 null 并显示原因。</summary>
    private BpmBakeChoice? Read()
    {
        string? error = null;
        if (!double.TryParse(_target.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double target)
            || !double.IsFinite(target) || target < 0)
            error = "终点 BPM 要是不小于 0 的数";
        int steps = (int)Math.Round(_steps.Value ?? 0);
        if (error is null && (steps < TempoBake.MinSteps || steps > TempoBake.MaxSteps))
            error = $"等分数要在 {TempoBake.MinSteps}~{TempoBake.MaxSteps} 之间";
        Easing curve = (_preset.SelectedItem as EasingPresetItem)?.Easing ?? Easing.Linear;
        if (error is null && !string.IsNullOrWhiteSpace(_custom.Text))
        {
            if (EasingText.TryParse(_custom.Text, out var parsed)) curve = parsed;
            else error = "看不懂输入的曲线 (例如 cubic-bezier(0.42, 0, 0.58, 1)、quadOut、math: x^2)";
        }
        _error.Text = error;
        _error.IsVisible = error is not null;
        _ok.IsEnabled = error is null;
        return error is null ? new BpmBakeChoice(target, curve, steps) : null;
    }

    private void Update()
    {
        var choice = Read();
        _preview.Set(_request.From.Bpm, _request.To.Bpm, choice);
    }

    public static async Task<BpmBakeChoice?> ShowAsync(Window owner, BpmBakeRequest request)
    {
        var dialog = new BpmBakeDialog(request);
        await dialog.ShowDialog(owner);
        return dialog._result;
    }
}

/// <summary>
/// 烘焙预览: 横轴是这一段的拍 (等分成 N 份), 纵轴是 BPM。细线是曲线, 方块是烘焙出的每一份的 BPM (阶梯), 右边一小段虚线是下一个关键帧的 BPM。
/// </summary>
internal sealed class BpmBakePreview : Control
{
    private static readonly IBrush Bg = new ImmutableSolidColorBrush(Color.Parse("#1B1B1B"));
    private static readonly IBrush StepFill = new ImmutableSolidColorBrush(Color.Parse("#664DA3FF"));
    private static readonly IPen StepPen = new ImmutablePen(Color.Parse("#4DA3FF").ToUInt32(), 1);
    private static readonly IPen CurvePen = new ImmutablePen(Color.Parse("#DBDBDB").ToUInt32(), 1.5);
    private static readonly IPen NextPen = new ImmutablePen(Color.Parse("#8A8A8A").ToUInt32(), 1.5, new ImmutableDashStyle([3, 3], 0));
    private static readonly IPen GridPen = new ImmutablePen(Color.Parse("#2E2E2E").ToUInt32(), 1);
    private static readonly IBrush TextBrush = new ImmutableSolidColorBrush(Color.Parse("#8A8A8A"));

    private double _from, _next;
    private BpmBakeChoice? _choice;

    public void Set(double from, double next, BpmBakeChoice? choice)
    {
        _from = from;
        _next = next;
        _choice = choice;
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        var b = Bounds;
        dc.DrawRectangle(Bg, null, new Rect(b.Size), 3, 3);
        if (_choice is not { } c) return;
        var values = TempoBake.Sample(_from, c.TargetBpm, c.Curve, c.Steps);
        const int curveSamples = 120;
        var curve = new double[curveSamples + 1];
        for (int i = 0; i <= curveSamples; i++)
        {
            double p = c.Curve.Evaluate((double)i / curveSamples);
            curve[i] = _from + (c.TargetBpm - _from) * (double.IsFinite(p) ? p : 0);
        }
        double lo = Math.Min(Math.Min(values.Min(), curve.Min()), _next), hi = Math.Max(Math.Max(values.Max(), curve.Max()), _next);
        if (hi - lo < 1e-9) { lo -= 1; hi += 1; }
        double padL = 44, padR = 34, padT = 10, padB = 18;
        double w = b.Width - padL - padR, h = b.Height - padT - padB;
        double X(double f) => padL + f * w;
        double Y(double v) => padT + (hi - v) / (hi - lo) * h;

        var font = new Typeface(FontFamily.Default);
        void Label(string s, double x, double y, bool right = false)
        {
            var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, 10, TextBrush);
            dc.DrawText(ft, new Point(right ? x - ft.Width : x, y - ft.Height / 2));
        }
        foreach (double v in new[] { lo, hi })
        {
            dc.DrawLine(GridPen, new Point(padL, Y(v)), new Point(padL + w, Y(v)));
            Label(Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture), padL - 4, Y(v), right: true);
        }

        int n = values.Length;
        for (int i = 0; i < n; i++)
        {
            double x0 = X((double)i / n), x1 = X((double)(i + 1) / n);
            var r = new Rect(x0, Y(values[i]), Math.Max(1, x1 - x0), Math.Max(1, Y(lo) - Y(values[i])));
            dc.DrawRectangle(StepFill, null, r);
            dc.DrawLine(StepPen, new Point(x0, Y(values[i])), new Point(x1, Y(values[i])));
            if (i + 1 < n) dc.DrawLine(StepPen, new Point(x1, Y(values[i])), new Point(x1, Y(values[i + 1])));
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(X(0), Y(curve[0])), false);
            for (int i = 1; i <= curveSamples; i++) ctx.LineTo(new Point(X((double)i / curveSamples), Y(curve[i])));
            ctx.EndFigure(false);
        }
        dc.DrawGeometry(null, CurvePen, g);
        // 下一个关键帧之后的 BPM
        dc.DrawLine(NextPen, new Point(X(1), Y(_next)), new Point(X(1) + padR - 4, Y(_next)));
        Label($"{n} 段", padL, b.Height - padB / 2 - 1);
        Label("下一个关键帧", X(1), b.Height - padB / 2 - 1, right: true);
    }
}
