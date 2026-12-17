using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Scene;

namespace Axphi.Presentation.Timeline;

/// <summary>界面上坐标的写法 (设置 → 编辑器)。只影响显示和输入的数值, 存储、求值、导出、表达式都用内部坐标。</summary>
public enum CoordinateConvention
{
    /// <summary>Axphi 内部坐标: 原点在画面中心, X 向右, Y 向上, 角度逆时针为正。</summary>
    Axphi,
    /// <summary>屏幕坐标 (同 AE): 原点在画面左上角, X 向右, Y 向下, 角度顺时针为正。</summary>
    Screen,
}

/// <summary>界面上坐标的单位。</summary>
public enum CoordinateUnit
{
    /// <summary>内部单位: 画面宽 16、高 9。</summary>
    Units,
    /// <summary>像素: 画面按 1920×1080 算, 每单位 <see cref="CoordinateDisplay.PixelsPerUnit"/> 像素。</summary>
    Pixels,
}

/// <summary>属性值在坐标写法下属于哪一类。</summary>
public enum CoordinateKind
{
    /// <summary>与坐标无关 (缩放、不透明度、速度等)。</summary>
    None,
    /// <summary>世界坐标里的点 (没有父线的判定线位置): 换原点、翻转 Y、换单位。</summary>
    Point,
    /// <summary>局部坐标里的偏移 (锚点、note 位置、有父线的判定线位置): 只翻转 Y、换单位, 原点不变。</summary>
    Vector,
    /// <summary>角度: 屏幕坐标下取反 (顺时针为正), 单位不变。</summary>
    Angle,
    /// <summary>
    /// 判定线流速 (距离 / 时间): 像素单位下显示为 像素/秒 (速度 1 = <see cref="CoordinateDisplay.PixelsPerSecondPerSpeed"/>),
    /// 单位下显示原值; 不随坐标系变化。note 的速度倍率不属于这一类。
    /// </summary>
    Speed,
}

/// <summary>
/// 一个分量的显示映射: 显示值 = 存储值 × <see cref="Scale"/> + <see cref="Offset"/>。
/// 显示值取整到 9 位小数, 输入的数换回存储值再显示时得到同一个数 (浮点误差被取整吃掉)。
/// </summary>
public readonly record struct AxisMap(double Scale, double Offset)
{
    public static AxisMap Identity { get; } = new(1, 0);

    public bool IsIdentity => Scale == 1 && Offset == 0;

    /// <summary>存储值 → 显示值 (加 0.0 去掉 -0, 免得显示成 "-0")。</summary>
    public double ToDisplay(double value) => Math.Round(value * Scale + Offset, 9) + 0.0;

    /// <summary>显示值 → 存储值。</summary>
    public double FromDisplay(double display) => (display - Offset) / Scale;
}

/// <summary>
/// 一个属性在界面上的显示方式: 单位符号 (<see cref="Unit"/>) 和每个分量的映射 (百分比 ×100, 坐标写法的换算)。
/// 时间线、属性面板的显示、输入、拖动都经过它; 拖动和相对输入 ("+=2") 按显示值加减, 所以向右拖总是让显示的数变大。
/// </summary>
public readonly record struct ValueDisplay(ValueUnit Unit, AxisMap X, AxisMap Y)
{
    /// <summary>只有单位、没有坐标换算的显示方式 (百分比 ×100)。</summary>
    public static ValueDisplay Of(ValueUnit unit)
    {
        var axis = unit == ValueUnit.Percent ? new AxisMap(100, 0) : AxisMap.Identity;
        return new(unit, axis, axis);
    }

    public static implicit operator ValueDisplay(ValueUnit unit) => Of(unit);

    public AxisMap Axis(int component) => component == 1 ? Y : X;

    public double ToDisplay(double value, int component = 0) => Axis(component).ToDisplay(value);

    public double FromDisplay(double display, int component = 0) => Axis(component).FromDisplay(display);
}

/// <summary>
/// 坐标在界面上的写法 (设置 → 编辑器, 存在本机的 <see cref="Services.UserPreferences"/>)。只是"纸面"上的数:
/// 工程数据、求值、导出、表达式都还是内部坐标 (原点在画面中心, Y 向上, 单位, 逆时针为正)。
/// <list type="bullet">
/// <item>没有父线的判定线位置是世界里的点: 屏幕写法下 x' = (x + 8) × k, y' = (4.5 − y) × k (k 为单位比例, 像素时 120)。</item>
/// <item>有父线的判定线位置在父线的局部坐标里, 原点就是父线的原点 (同 AE 子图层的位置相对父图层): x' = x × k, y' = −y × k。</item>
/// <item>锚点、note 位置是自身 / 所属判定线局部坐标里的偏移: 同上, 只翻转 Y、换单位。note 的 X 是沿线方向, 不变号。</item>
/// <item>角度 (判定线旋转、note 角度): 屏幕写法下 θ' = −θ (顺时针为正), 不随单位变化。</item>
/// <item>判定线速度 (流速, 距离 / 时间): 像素单位下是 像素/秒, v' = v × 648 (速度 1 = 每秒 0.6 个画面高 = 1080 × 0.6 像素); 不随坐标系变化。</item>
/// </list>
/// </summary>
public sealed record CoordinateDisplay(CoordinateConvention Convention, CoordinateUnit Unit)
{
    /// <summary>像素单位下每单位的像素数 (画面 1920×1080 = 16×9 单位)。</summary>
    public const double PixelsPerUnit = 1080 / SceneMetrics.Height;

    /// <summary>像素单位下判定线速度 1 对应的 像素/秒 (每秒 <see cref="SceneMetrics.FlowPerSecond"/> 单位 = 648)。</summary>
    public const double PixelsPerSecondPerSpeed = SceneMetrics.FlowPerSecond * PixelsPerUnit;

    /// <summary>内部写法 (不做任何换算)。</summary>
    public static CoordinateDisplay Internal { get; } = new(CoordinateConvention.Axphi, CoordinateUnit.Units);

    public bool IsInternal => Convention == CoordinateConvention.Axphi && Unit == CoordinateUnit.Units;

    /// <summary>长度的比例 (像素 120, 单位 1)。</summary>
    public double UnitScale => Unit == CoordinateUnit.Pixels ? PixelsPerUnit : 1;

    private bool FlipY => Convention == CoordinateConvention.Screen;

    /// <summary>属性角色对应的坐标类别。<paramref name="parented"/>: 所属判定线有父线 (只影响判定线位置)。</summary>
    public static CoordinateKind KindOf(PropertyRole role, bool parented) => role switch
    {
        PropertyRole.LinePosition => parented ? CoordinateKind.Vector : CoordinateKind.Point,
        PropertyRole.Anchor or PropertyRole.NotePosition => CoordinateKind.Vector,
        PropertyRole.Rotation => CoordinateKind.Angle,
        PropertyRole.LineSpeed => CoordinateKind.Speed,
        _ => CoordinateKind.None,
    };

    /// <summary>判定线是否有 (存在的) 父线。父线 Id 指向不存在的线时求值按没有父线算, 这里也一样。</summary>
    public static bool IsParented(Chart chart, JudgeLine? line) =>
        line?.ParentId is { } id && chart.FindLine(id) is not null;

    /// <summary>某类坐标第 <paramref name="component"/> 个分量 (0 = X, 1 = Y; 角度只有 0) 的映射。</summary>
    public AxisMap Map(CoordinateKind kind, int component)
    {
        double k = UnitScale;
        double ky = FlipY ? -k : k;
        return kind switch
        {
            CoordinateKind.Point when component == 0 => new(k, FlipY ? SceneMetrics.Width / 2 * k : 0),
            CoordinateKind.Point => new(ky, FlipY ? SceneMetrics.Height / 2 * k : 0),
            CoordinateKind.Vector => component == 0 ? new(k, 0) : new(ky, 0),
            CoordinateKind.Angle => new(FlipY ? -1 : 1, 0),
            CoordinateKind.Speed => new(Unit == CoordinateUnit.Pixels ? PixelsPerSecondPerSpeed : 1, 0),
            _ => AxisMap.Identity,
        };
    }

    public double ToDisplay(CoordinateKind kind, int component, double value) => Map(kind, component).ToDisplay(value);

    public double FromDisplay(CoordinateKind kind, int component, double display) => Map(kind, component).FromDisplay(display);

    /// <summary>
    /// 属性的显示方式: 单位 (<see cref="ValueFormat.UnitOf"/>) 加上坐标换算。<paramref name="parented"/>: 所属判定线有父线。
    /// </summary>
    public ValueDisplay DisplayOf(IAnimatedProperty property, bool parented)
    {
        var unit = ValueFormat.UnitOf(property);
        var kind = KindOf(property.Role, parented);
        return kind == CoordinateKind.None ? ValueDisplay.Of(unit) : new(unit, Map(kind, 0), Map(kind, 1));
    }

    /// <summary>
    /// 拖动数值时每像素变化的显示值: 像素单位下的长度每像素 1 像素 (同 AE), 判定线速度每像素 10 像素/秒
    /// (和单位下的默认步长 0.02 ≈ 13 像素/秒差不多), 其余用 <paramref name="baseStep"/>
    /// (内部单位下的步长, 角度、百分比本来就是显示值的步长)。
    /// </summary>
    public double ScrubStep(CoordinateKind kind, double baseStep) => Unit != CoordinateUnit.Pixels ? baseStep : kind switch
    {
        CoordinateKind.Point or CoordinateKind.Vector => 1,
        CoordinateKind.Speed => 10,
        _ => baseStep,
    };
}
