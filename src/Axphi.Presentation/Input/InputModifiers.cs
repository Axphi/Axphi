namespace Axphi.Presentation.Input;

/// <summary>指针手势时按着的修饰键 (macOS 上 ⌘ 算 Ctrl, 见视图层的归一化)。与 UI 框架无关。</summary>
[Flags]
public enum InputModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
}

/// <summary>指针按键。</summary>
public enum PointerButton
{
    Left,
    Right,
    Middle,
}
