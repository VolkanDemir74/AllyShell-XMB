using System.Runtime.InteropServices;

namespace AllyShell.Core.Platform;

public sealed partial class XInputGamepad
{
    // Windows can expose a Sony HID joystick even when Steam has no XInput
    // slot for it and Windows.Gaming.Input returns an empty device list.
    [DllImport("winmm.dll")] private static extern uint joyGetNumDevs();
    [DllImport("winmm.dll")] private static extern uint joyGetDevCapsW(nuint index, out JoyCaps caps, uint size);
    [DllImport("winmm.dll")] private static extern uint joyGetPosEx(uint index, ref JoyInfo position);

    // JOYCAPSW includes three fixed WCHAR buffers. Only the first two WORDs
    // are needed to identify the hardware without relying on localized names.
    [StructLayout(LayoutKind.Explicit, Size = 728)]
    private struct JoyCaps
    {
        [FieldOffset(0)] public ushort Vendor;
        [FieldOffset(2)] public ushort Product;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JoyInfo
    {
        public uint Size, Flags, X, Y, Z, R, U, V, Mask, Number, Pov, Reserved1, Reserved2;
    }

    private static string? SonyModel(ushort product) => product switch
    {
        0x05C4 or 0x09CC or 0x0BA0 => "DualShock 4",
        0x0CE6 or 0x0DF2 => "DualSense",
        _ => null
    };

    private sealed record SonyDevice(uint Slot, ushort Product, GamepadDeviceInfo Info)
    {
        public bool Available;
        public bool InputSeen;
    }

    private SonyDevice[] _sonyDevices = [];
    private long _nextScan;
    private static readonly Buttons[] SonyLayout =
        [Buttons.X, Buttons.A, Buttons.B, Buttons.Y, Buttons.LB, Buttons.RB, Buttons.LT, Buttons.RT, Buttons.Back, Buttons.Start,
         0, 0, Buttons.Guide]; // L3, R3, PS
    private const Buttons Directions = Buttons.DPadUp | Buttons.DPadDown | Buttons.DPadLeft | Buttons.DPadRight;

    private bool HasDirectReader(ushort product)
    {
        foreach (var device in _sonyDevices)
            if (device.Product == product && device.Available) return true;
        return false;
    }

    private static bool TryReadSony(uint slot, out JoyInfo info, bool includeRightStick = false)
    {
        // JOY_RETURNX | JOY_RETURNY | JOY_RETURNPOV | JOY_RETURNBUTTONS
        info = new JoyInfo { Size = (uint)Marshal.SizeOf<JoyInfo>(), Flags = includeRightStick ? 0xCFu : 0xC3u };
        return joyGetPosEx(slot, ref info) == 0;
    }

    private static IEnumerable<SonyDevice> FindSonyDevices()
    {
        var count = joyGetNumDevs();
        for (uint slot = 0; slot < count; slot++)
        {
            if (joyGetDevCapsW(slot, out var caps, (uint)Marshal.SizeOf<JoyCaps>()) != 0 ||
                caps.Vendor != SonyVendorId || SonyModel(caps.Product) is not { } model ||
                !TryReadSony(slot, out _)) continue;
            yield return new(slot, caps.Product, new($"sony:{caps.Product:X4}:{slot}", $"{model} (Direct {slot + 1})", "PlayStation (Direct)"));
        }
    }

    private Buttons ReadDirectSonyButtons(string selected)
    {
        var now = Environment.TickCount64;
        if (now >= _nextScan)
        {
            _nextScan = now + 2000;
            _sonyDevices = FindSonyDevices().Select(device =>
                _sonyDevices.FirstOrDefault(old => old.Info.Id == device.Info.Id) ?? device).ToArray();
        }
        Buttons result = 0;
        foreach (var device in _sonyDevices)
        {
            if (selected != "auto" && device.Info.Id != selected) continue;
            var pointer = RightStickMoved is not null;
            var connected = TryReadSony(device.Slot, out var info, pointer);
            if (connected != device.Available)
                Diagnostic?.Invoke($"{device.Info.Name} connected={connected}");
            device.Available = connected;
            if (!connected) continue;
            if (pointer) TrackStick(info.Z / 32767.5 - 1, info.R / 32767.5 - 1);
            var current = SonyButtons(info.Mask, info.Pov, info.X, info.Y);
            if (!device.InputSeen && current != 0)
            {
                Diagnostic?.Invoke($"{device.Info.Name} first input received");
                device.InputSeen = true;
            }
            result |= current;
        }
        return result;
    }

    private static Buttons SonyButtons(uint mask, uint pov, uint x, uint y)
    {
        Buttons buttons = 0;
        for (var i = 0; i < SonyLayout.Length; i++)
            if ((mask & (1u << i)) != 0) buttons |= SonyLayout[i];
        // POV is clockwise in hundredths of a degree. A centered hat is 65535.
        if (pov >= 36000) return buttons | SonyStick(x / 65535d, y / 65535d);
        return buttons | (((pov + 2250) / 4500 % 8) switch
        {
            0 => Buttons.DPadUp,
            1 => Buttons.DPadUp | Buttons.DPadRight,
            2 => Buttons.DPadRight,
            3 => Buttons.DPadRight | Buttons.DPadDown,
            4 => Buttons.DPadDown,
            5 => Buttons.DPadDown | Buttons.DPadLeft,
            6 => Buttons.DPadLeft,
            _ => Buttons.DPadLeft | Buttons.DPadUp
        });
    }

    private static Buttons SonyStick(double x, double y)
    {
        var dx = x - 0.5;
        var dy = y - 0.5;
        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < 0.30) return 0;
        if (Math.Abs(dx) > Math.Abs(dy)) return dx < 0 ? Buttons.DPadLeft : Buttons.DPadRight;
        return dy < 0 ? Buttons.DPadUp : Buttons.DPadDown;
    }
}
