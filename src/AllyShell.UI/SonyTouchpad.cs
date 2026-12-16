using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AllyShell.UI;

// WinMM exposes Sony buttons and sticks but not touch contacts. Listen only for
// foreground gamepad reports, without opening the HID device or changing its mode.
internal sealed class SonyTouchpad : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Registration
    {
        public ushort Page, Usage;
        public uint Flags;
        public nint Target;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterRawInputDevices(ref Registration device, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint handle, uint command, [Out] byte[] buffer, ref uint size, uint headerSize);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputDeviceInfoW(nint device, uint command, [In, Out] uint[] info, ref uint size);

    private readonly HwndSource _source;
    private readonly Action<double, double> _move;
    private readonly string _selected;
    private readonly byte[] _buffer = new byte[1024];
    private readonly HashSet<nint> _ignored = [];
    private nint _device;
    private uint _product;
    private int _contact = -1, _x, _y;

    private SonyTouchpad(HwndSource source, string selected, Action<double, double> move)
    {
        _source = source;
        _selected = selected;
        _move = move;
        source.AddHook(OnMessage);
    }

    private static bool Register(nint target)
    {
        var gamepad = new Registration { Page = 1, Usage = 5, Target = target, Flags = target == 0 ? 1u : 0u };
        return RegisterRawInputDevices(ref gamepad, 1, (uint)Marshal.SizeOf<Registration>());
    }

    public static SonyTouchpad? Listen(Window window, string selected, Action<double, double> move)
    {
        if (selected != "auto" && !selected.StartsWith("sony:", StringComparison.Ordinal)) return null;
        if (PresentationSource.FromVisual(window) is not HwndSource source || !Register(source.Handle)) return null;
        return new SonyTouchpad(source, selected, move);
    }

    public void Dispose()
    {
        Register(0);
        if (!_source.IsDisposed) _source.RemoveHook(OnMessage);
    }

    private nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int wmInput = 0xFF;
        var header = 8 + 2 * IntPtr.Size;
        if (message != wmInput || wParam != 0) return 0;
        uint size = (uint)_buffer.Length;
        var read = GetRawInputData(lParam, 0x10000003, _buffer, ref size, (uint)header);
        if (read < header + 8 || read > _buffer.Length || BitConverter.ToUInt32(_buffer) != 2) return 0;
        var device = MemoryMarshal.Read<nint>(_buffer.AsSpan(8));
        if (device == 0 || _ignored.Contains(device)) return 0;
        if (device != _device)
        {
            var info = new uint[8];
            info[0] = size = 32;
            if (GetRawInputDeviceInfoW(device, 0x2000000B, info, ref size) != 32) return 0;
            if (info[2] != 0x054C || (_selected != "auto" && !_selected.StartsWith($"sony:{info[3]:X4}:", StringComparison.Ordinal)))
            {
                _ignored.Add(device);
                return 0;
            }
            _device = device;
            _contact = -1;
            _product = info[3];
        }
        var length = BitConverter.ToInt32(_buffer, header);
        var count = BitConverter.ToInt32(_buffer, header + 4);
        if (length < 64 || count < 1 || (long)length * count > read - header - 8) return 0;
        for (var i = 0; i < count; i++)
            ReadContact(_buffer.AsSpan(header + 8 + i * length, length));
        return 0;
    }

    private void ReadContact(ReadOnlySpan<byte> report)
    {
        // First finger in USB and extended Bluetooth input reports. Short Bluetooth
        // reports have no touch coordinates, so the right stick remains available.
        var offset = (_product, report[0]) switch
        {
            (0x05C4 or 0x09CC or 0x0BA0, 1) when report.Length == 64 => 35,
            (0x05C4 or 0x09CC or 0x0BA0, 0x11) when report.Length >= 78 => 37,
            (0x0CE6 or 0x0DF2, 1) when report.Length == 64 => 33,
            (0x0CE6 or 0x0DF2, 0x31) when report.Length >= 78 => 34,
            _ => 0
        };
        if (offset == 0 || report[offset] >= 128) { _contact = -1; return; }
        var id = report[offset];
        var x = report[offset + 1] | ((report[offset + 2] & 15) << 8);
        var y = (report[offset + 2] >> 4) | (report[offset + 3] << 4);
        if (id == _contact && (x != _x || y != _y))
            _move((x - _x) * 1.5, (y - _y) * 1.5);
        (_contact, _x, _y) = (id, x, y);
    }
}
