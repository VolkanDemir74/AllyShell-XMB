using System.Runtime.InteropServices;

namespace AllyShell.UI;

internal sealed record BatteryStatus(int Percent, bool Charging, bool PluggedIn)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public static BatteryStatus? Read() => GetSystemPowerStatus(out var status)
        ? FromWindows(status.AcLineStatus, status.BatteryFlag, status.BatteryLifePercent)
        : null;

    internal static BatteryStatus? FromWindows(byte ac, byte flags, byte percent)
    {
        // 255 means unknown. In particular it must never look like a charging battery.
        if (percent > 100 || (flags != 255 && (flags & 128) != 0)) return null;
        return new(percent, flags != 255 && (flags & 8) != 0 && ac != 0, ac == 1);
    }
}
