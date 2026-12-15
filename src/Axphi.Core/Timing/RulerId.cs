namespace Axphi.Core.Timing;

/// <summary>
/// 尺子标识。两把根尺子: <see cref="Beat"/> (B0, 节拍根) 和 <see cref="Time"/> (T0, 毫秒根)。
/// default(RulerId) 视为 T0。
/// </summary>
public readonly struct RulerId : IEquatable<RulerId>
{
    private readonly string? _value;

    public RulerId(string value)
    {
        if (!IsValid(value))
            throw new ArgumentException($"非法的尺子标识 '{value}': 只能包含字母、数字和下划线, 且不能为空。", nameof(value));
        _value = value;
    }

    /// <summary>节拍根: 1 个整数刻度 = 1 拍, 受 BPM 影响。</summary>
    public static readonly RulerId Beat = new("B0");

    /// <summary>毫秒根: 1 个整数刻度 = 1 毫秒, 均匀流动。</summary>
    public static readonly RulerId Time = new("T0");

    public string Value => _value ?? "T0";

    public bool IsRoot => Equals(Beat) || Equals(Time);

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        foreach (char c in value)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_')) return false;
        return true;
    }

    public bool Equals(RulerId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is RulerId other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
    public override string ToString() => Value;

    public static bool operator ==(RulerId a, RulerId b) => a.Equals(b);
    public static bool operator !=(RulerId a, RulerId b) => !a.Equals(b);
}
