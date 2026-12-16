using System.Runtime.InteropServices;
using Avalonia;

namespace Axphi.Input;

/// <summary>
/// 把系统光标瞬移到屏幕上的某一点 (拖动数值时的屏幕边缘回环)。
/// <para>目前只支持 Windows (SetCursorPos / GetCursorPos); 其他系统 <see cref="IsSupported"/> 为 false, 调用方不回环。</para>
/// <para>DPI: Avalonia 在 Windows 上把进程设为 Per-Monitor V2 DPI 感知, 这时 SetCursorPos / GetCursorPos、
/// <see cref="Visual.PointToScreen"/> 和 <c>Screen.Bounds</c> 用的都是同一套物理像素坐标, 不需要换算;
/// 移动后用 GetCursorPos 读回实际落点 (可能被 ClipCursor 等夹住), 而不是假定落在请求的位置。</para>
/// </summary>
internal static class CursorWarp
{
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary><paramref name="visual"/> 上屏幕点 <paramref name="screenPoint"/> 所在屏幕的范围 (物理像素); 不能移动光标时返回 null (不回环)。</summary>
    public static Presentation.Input.WrapArea? AreaAt(Visual visual, PixelPoint screenPoint)
    {
        if (!IsSupported) return null;
        if (Avalonia.Controls.TopLevel.GetTopLevel(visual)?.Screens?.ScreenFromPoint(screenPoint) is not { } screen) return null;
        var b = screen.Bounds;
        return new Presentation.Input.WrapArea(b.X, b.Y, b.Right, b.Bottom);
    }

    /// <summary>把光标移到 <paramref name="target"/> (屏幕物理像素), 成功时 <paramref name="landed"/> 为实际落点。</summary>
    public static bool TryMoveTo(PixelPoint target, out PixelPoint landed)
    {
        landed = target;
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            if (!SetCursorPos(target.X, target.Y)) return false;
            if (GetCursorPos(out var p)) landed = new PixelPoint(p.X, p.Y);
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);
}
