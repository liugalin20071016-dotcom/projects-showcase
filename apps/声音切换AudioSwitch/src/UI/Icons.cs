using AudioSwitch.Audio;

namespace AudioSwitch.UI;

/// <summary>Segoe Fluent Icons 字形（Win11 自带字体，系统托盘和设置里用的就是它）。</summary>
static class Icons
{
    public const string Volume0 = "", Volume1 = "", Volume2 = "", Volume3 = "", Mute = "";
    public const string Mic = "", MicOff = "";
    public const string Speakers = "", Headphones = "", Headset = "", Display = "", Bluetooth = "";
    public const string Check = "", Settings = "", Mixer = "";

    public static string For(DeviceKind k) => k switch
    {
        DeviceKind.Speaker => Speakers,
        DeviceKind.Headphones => Headphones,
        DeviceKind.Headset => Headset,
        DeviceKind.Display => Display,
        DeviceKind.Bluetooth => Bluetooth,
        DeviceKind.Microphone => Mic,
        DeviceKind.LineIn => Mic,
        _ => Volume3,
    };
}
