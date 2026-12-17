namespace ClaudePet;

/// <summary>
/// 把低级键盘钩子给的扫描码（物理位置）翻译成网页用的 KeyboardEvent.code。
/// 按扫描码而不是虚拟键码，所以和输入法、键盘布局无关，F 键、方向键、修饰键都能对上。
/// 小键盘映射到主键区对应的键（舞台是 80% 键盘，没有小键盘）。
/// </summary>
internal static class KeyMap
{
    private static readonly Dictionary<uint, string> Normal = new()
    {
        [0x01] = "Escape",
        [0x02] = "Digit1", [0x03] = "Digit2", [0x04] = "Digit3", [0x05] = "Digit4", [0x06] = "Digit5",
        [0x07] = "Digit6", [0x08] = "Digit7", [0x09] = "Digit8", [0x0A] = "Digit9", [0x0B] = "Digit0",
        [0x0C] = "Minus", [0x0D] = "Equal", [0x0E] = "Backspace", [0x0F] = "Tab",
        [0x10] = "KeyQ", [0x11] = "KeyW", [0x12] = "KeyE", [0x13] = "KeyR", [0x14] = "KeyT",
        [0x15] = "KeyY", [0x16] = "KeyU", [0x17] = "KeyI", [0x18] = "KeyO", [0x19] = "KeyP",
        [0x1A] = "BracketLeft", [0x1B] = "BracketRight", [0x1C] = "Enter", [0x1D] = "ControlLeft",
        [0x1E] = "KeyA", [0x1F] = "KeyS", [0x20] = "KeyD", [0x21] = "KeyF", [0x22] = "KeyG",
        [0x23] = "KeyH", [0x24] = "KeyJ", [0x25] = "KeyK", [0x26] = "KeyL",
        [0x27] = "Semicolon", [0x28] = "Quote", [0x29] = "Backquote", [0x2A] = "ShiftLeft", [0x2B] = "Backslash",
        [0x2C] = "KeyZ", [0x2D] = "KeyX", [0x2E] = "KeyC", [0x2F] = "KeyV", [0x30] = "KeyB",
        [0x31] = "KeyN", [0x32] = "KeyM", [0x33] = "Comma", [0x34] = "Period", [0x35] = "Slash",
        [0x36] = "ShiftRight", [0x37] = "Digit8" /* 小键盘 * */, [0x38] = "AltLeft", [0x39] = "Space", [0x3A] = "CapsLock",
        [0x3B] = "F1", [0x3C] = "F2", [0x3D] = "F3", [0x3E] = "F4", [0x3F] = "F5",
        [0x40] = "F6", [0x41] = "F7", [0x42] = "F8", [0x43] = "F9", [0x44] = "F10",
        [0x46] = "ScrollLock",
        // 小键盘（数字锁定开或关，扫描码一样）
        [0x47] = "Digit7", [0x48] = "Digit8", [0x49] = "Digit9", [0x4A] = "Minus",
        [0x4B] = "Digit4", [0x4C] = "Digit5", [0x4D] = "Digit6", [0x4E] = "Equal",
        [0x4F] = "Digit1", [0x50] = "Digit2", [0x51] = "Digit3", [0x52] = "Digit0", [0x53] = "Period",
        [0x54] = "PrintScreen" /* Alt+PrtSc */, [0x56] = "Backslash", [0x57] = "F11", [0x58] = "F12",
    };

    private static readonly Dictionary<uint, string> Extended = new()
    {
        [0x1C] = "Enter" /* 小键盘回车 */, [0x1D] = "ControlRight", [0x35] = "Slash" /* 小键盘 / */,
        [0x37] = "PrintScreen", [0x38] = "AltRight", [0x46] = "Pause" /* Ctrl+Pause */,
        [0x47] = "Home", [0x48] = "ArrowUp", [0x49] = "PageUp", [0x4B] = "ArrowLeft", [0x4D] = "ArrowRight",
        [0x4F] = "End", [0x50] = "ArrowDown", [0x51] = "PageDown", [0x52] = "Insert", [0x53] = "Delete",
        [0x5B] = "MetaLeft", [0x5C] = "MetaLeft", [0x5D] = "ContextMenu",
    };

    // 虚拟键码兜底（有些软件模拟按键时扫描码是 0）
    private static readonly HashSet<uint> ExtendedVk = new() { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0xA3, 0xA5, 0x2C };

    /// <summary>随机挑一个字母键，用在密码框里：网页拿不到真实按键。</summary>
    public static readonly string[] Letters = "QWERTYUIOPASDFGHJKLZXCVBNM".Select(c => "Key" + c).ToArray();

    public static string? ToCode(uint vk, uint scan, bool extended)
    {
        if (vk == 0x13) return "Pause";       // Pause 键走 E1 序列，扫描码和数字锁定一样是 0x45
        if (vk == 0x90) return null;          // 数字锁定：舞台上没有
        if (vk == 0x2C) return "PrintScreen";
        if (scan == 0)
        {
            scan = Native.MapVirtualKey(vk, 0);
            extended = ExtendedVk.Contains(vk);
            if (scan == 0) return null;
        }
        return (extended ? Extended : Normal).TryGetValue(scan, out var code) ? code : null;
    }
}
