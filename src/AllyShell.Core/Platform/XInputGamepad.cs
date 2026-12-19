using System.Runtime.InteropServices;
using Windows.Gaming.Input;
namespace AllyShell.Core.Platform;
public sealed partial class XInputGamepad
{
    private const uint MaxControllers = 4;
    private const ushort SonyVendorId = 0x054c;
    [DllImport("xinput1_4.dll", EntryPoint="XInputGetState")] private static extern uint GetState(uint index, out State state);
    [StructLayout(LayoutKind.Sequential)] private struct State { public uint Packet; public ushort RawButtons; public byte LT, RT; public short LX, LY, RX, RY; }
    [Flags] private enum Buttons : uint { DPadUp=1, DPadDown=2, DPadLeft=4, DPadRight=8, Start=16, Back=32, A=4096, B=8192, X=16384, Y=32768, LB=256, RB=512, Guide=0x0400, LT=1<<16, RT=1<<17 }
    private static readonly Buttons[] ButtonValues = Enum.GetValues<Buttons>();
    // XInputGetStateEx includes Guide. Fall back on runtimes without ordinal 100.
    [DllImport("xinput1_4.dll", EntryPoint="#100", ExactSpelling=true)]
    private static extern uint GetStateEx(uint index, out State state);
    private bool _extendedAvailable = true;
    private uint ReadState(uint index, out State state)
    {
        if (_extendedAvailable)
        {
            try { return GetStateEx(index, out state); }
            catch (EntryPointNotFoundException) { _extendedAvailable = false; }
        }
        return GetState(index, out state);
    }

    public event Action<string>? ButtonPressed;
    public event Action<string>? ButtonReleased;
    public event Action<string>? ButtonRepeated;
    public event Action<double, double>? RightStickMoved;
    private (double X, double Y) _stick;
    public event Action<string>? Diagnostic;
    private bool _rawErrorReported;
    public volatile bool BackgroundMode;
    public volatile bool HomeNavigation;
    private Buttons _last;
    private string _selectedControllerId = "auto";
    private readonly Dictionary<Buttons, (long Started, long Next)> _repeat = [];
    private readonly Dictionary<RawGameController, RawBuffers> _rawBuffers = [];
    public string SelectedControllerId
    {
        get => Volatile.Read(ref _selectedControllerId);
        set => Volatile.Write(ref _selectedControllerId, string.IsNullOrWhiteSpace(value) ? "auto" : value);
    }

    public IReadOnlyList<GamepadDeviceInfo> GetConnectedControllers()
    {
        var devices = new List<GamepadDeviceInfo> { new("auto", "Automatic (recommended)", "Auto") };
        devices.AddRange(FindSonyDevices().Select(d => d.Info));
        for (uint index = 0; index < MaxControllers; index++)
            if (GetState(index, out _) == 0)
                devices.Add(new($"xinput:{index}", $"XInput Controller {index + 1}", "XInput"));
        try
        {
            foreach (var controller in RawGameController.RawGameControllers)
            {
                var model = controller.HardwareVendorId == SonyVendorId ? SonyModel(controller.HardwareProductId) : null;
                var name = model is not null ? $"{model} (Windows)" :
                    string.IsNullOrWhiteSpace(controller.DisplayName) ? "Raw Game Controller" : controller.DisplayName;
                var kind = controller.HardwareVendorId == SonyVendorId ? "PlayStation (Windows)" : "Windows Raw Input";
                devices.Add(new(RawId(controller), name, kind));
            }
        }
        catch (Exception ex) when (OperatingSystem.IsWindows()) { Diagnostic?.Invoke($"Enumeration failed: {ex.GetType().Name}"); }
        return devices;
    }
    public async Task RunAsync(CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // An already held confirm button is not a new press, even if the
        // initial library load finished after the intro.
        _last = ReadButtons() & (Buttons.A | Buttons.Guide);
        while (!token.IsCancellationRequested)
        {
            var background = BackgroundMode;
            var now = ReadButtons();
            if (background) now = BackgroundButtons(now);
            if (!background && _stick != default) RightStickMoved?.Invoke(_stick.X, _stick.Y);
            foreach (var b in ButtonValues) if (b != 0)
            {
                if (now.HasFlag(b) && !_last.HasFlag(b))
                {
                    ButtonPressed?.Invoke(b.ToString());
                    if (IsDirection(b)) _repeat[b] = (clock.ElapsedMilliseconds, clock.ElapsedMilliseconds + 300);
                }
                else if (!now.HasFlag(b) && _last.HasFlag(b))
                {
                    _repeat.Remove(b); ButtonReleased?.Invoke(b.ToString());
                }
                else if (now.HasFlag(b) && IsDirection(b) && _repeat.TryGetValue(b, out var state) && clock.ElapsedMilliseconds >= state.Next)
                {
                    ButtonRepeated?.Invoke(b.ToString());
                    var interval = clock.ElapsedMilliseconds - state.Started >= 1400 ? 55 : 82;
                    _repeat[b] = (state.Started, clock.ElapsedMilliseconds + interval);
                }
            }
            _last = now;
            await Task.Delay(background ? 60 : 12, token).ConfigureAwait(false);
        }
    }

    private static Buttons BackgroundButtons(Buttons buttons) => buttons & Buttons.Guide;

    // Steam Input exposes a DualShock 4 as a virtual XInput controller. It is
    // not guaranteed to occupy slot zero (the handheld's embedded controller
    // commonly keeps that slot), so merge the button state from all four
    // XInput slots. Merging also prevents duplicate actions when Steam changes
    // the virtual controller's slot while AllyShell is running.
    private Buttons ReadButtons()
    {
        _stick = default;
        var buttons = (Buttons)0;
        var selected = SelectedControllerId;
        if (selected == "auto")
        {
            for (uint index = 0; index < MaxControllers; index++)
                if (ReadState(index, out var state) == 0)
                    buttons |= ReadXInput(state);
        }
        else if (selected.StartsWith("xinput:", StringComparison.Ordinal) && uint.TryParse(selected.AsSpan(7), out var index) && index < MaxControllers && ReadState(index, out var state) == 0)
        {
            buttons |= ReadXInput(state);
        }
        if (selected.StartsWith("xinput:", StringComparison.Ordinal)) return buttons;
        if (selected == "auto" || selected.StartsWith("sony:", StringComparison.Ordinal))
            buttons |= ReadDirectSonyButtons(selected);
        if (selected.StartsWith("sony:", StringComparison.Ordinal)) return buttons;
        return buttons | ReadRawSonyButtons(selected);
    }

    private Buttons ReadXInput(State state)
    {
        var buttons = (Buttons)state.RawButtons;
        if (HomeNavigation)
        {
            // HOME has a horizontal choice. Use hysteresis so a held stick
            // moves once, without changing the game's or XMB's normal mapping.
            if (state.LX < ((_last & Buttons.DPadLeft) != 0 ? -11000 : -20000)) buttons |= Buttons.DPadLeft;
            if (state.LX > ((_last & Buttons.DPadRight) != 0 ? 11000 : 20000)) buttons |= Buttons.DPadRight;
        }
        if (RightStickMoved is null) return buttons;
        TrackStick(state.RX / 32768d, -state.RY / 32768d);
        // Separate press and release thresholds keep a held trigger from clicking twice.
        if (state.LT >= ((_last & Buttons.LT) != 0 ? 45 : 90)) buttons |= Buttons.LT;
        if (state.RT >= ((_last & Buttons.RT) != 0 ? 45 : 90)) buttons |= Buttons.RT;
        return buttons;
    }

    private void TrackStick(double x, double y)
    {
        // In automatic mode a physical pad and its virtual copy can both report movement.
        var lengthSquared = x * x + y * y;
        if (lengthSquared > 0.2 * 0.2 && lengthSquared > _stick.X * _stick.X + _stick.Y * _stick.Y)
            _stick = (x, y);
    }

    // A DS4 connected over USB or Bluetooth can be visible to Steam while no
    // virtual XInput controller is exposed to AllyShell. Windows.Gaming.Input
    // may expose it too. Prefer one physical reader per model in automatic mode.
    private Buttons ReadRawSonyButtons(string selected)
    {
        var mapped = (Buttons)0;
        try
        {
            foreach (var controller in RawGameController.RawGameControllers)
            {
                if (selected == "auto" ? controller.HardwareVendorId != SonyVendorId : selected != RawId(controller)) continue;
                if (selected == "auto" && HasDirectReader(controller.HardwareProductId)) continue;
                if (!_rawBuffers.TryGetValue(controller, out var data) || !data.Matches(controller))
                    _rawBuffers[controller] = data = new RawBuffers(controller);

                controller.GetCurrentReading(data.Buttons, data.Switches, data.Axes);
                if (RightStickMoved is not null && data.Sony && data.Axes.Length >= 6)
                    TrackStick(2 * data.Axes[2] - 1, 2 * data.Axes[5] - 1);
                for (var index = 0; index < data.Buttons.Length; index++)
                    if (data.Buttons[index]) mapped |= data.Sony && index < SonyLayout.Length ? SonyLayout[index] : MapRawButton(controller.GetButtonLabel(index));
                foreach (var position in data.Switches)
                    mapped |= MapRawSwitch(position);
                if (data.Sony && data.Axes.Length >= 2 && (mapped & Directions) == 0)
                    mapped |= SonyStick(data.Axes[0], data.Axes[1]);
            }
            _rawErrorReported = false;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows())
        {
            // Keep XInput available if the WinRT controller service is absent
            // or temporarily unavailable while a device reconnects.
            if (!_rawErrorReported) Diagnostic?.Invoke($"Windows reading failed: {ex.GetType().Name}");
            _rawErrorReported = true;
        }
        return mapped;
    }

    private static string RawId(RawGameController controller) => "raw:" + controller.NonRoamableId;

    private static Buttons MapRawButton(GameControllerButtonLabel label) => label switch
    {
        GameControllerButtonLabel.Cross or GameControllerButtonLabel.XboxA => Buttons.A,
        GameControllerButtonLabel.Circle or GameControllerButtonLabel.XboxB => Buttons.B,
        GameControllerButtonLabel.Square or GameControllerButtonLabel.XboxX => Buttons.X,
        GameControllerButtonLabel.Triangle or GameControllerButtonLabel.XboxY => Buttons.Y,
        GameControllerButtonLabel.LeftBumper or GameControllerButtonLabel.Left1 or GameControllerButtonLabel.XboxLeftBumper => Buttons.LB,
        GameControllerButtonLabel.RightBumper or GameControllerButtonLabel.Right1 or GameControllerButtonLabel.XboxRightBumper => Buttons.RB,
        GameControllerButtonLabel.Options or GameControllerButtonLabel.Start or GameControllerButtonLabel.XboxStart => Buttons.Start,
        GameControllerButtonLabel.Share or GameControllerButtonLabel.Back or GameControllerButtonLabel.Select or GameControllerButtonLabel.XboxBack => Buttons.Back,
        GameControllerButtonLabel.Up or GameControllerButtonLabel.XboxUp => Buttons.DPadUp,
        GameControllerButtonLabel.Down or GameControllerButtonLabel.XboxDown => Buttons.DPadDown,
        GameControllerButtonLabel.Left or GameControllerButtonLabel.XboxLeft => Buttons.DPadLeft,
        GameControllerButtonLabel.Right or GameControllerButtonLabel.XboxRight => Buttons.DPadRight,
        _ => 0
    };

    private static Buttons MapRawSwitch(GameControllerSwitchPosition position) => position switch
    {
        GameControllerSwitchPosition.Up => Buttons.DPadUp,
        GameControllerSwitchPosition.UpRight => Buttons.DPadUp | Buttons.DPadRight,
        GameControllerSwitchPosition.Right => Buttons.DPadRight,
        GameControllerSwitchPosition.DownRight => Buttons.DPadDown | Buttons.DPadRight,
        GameControllerSwitchPosition.Down => Buttons.DPadDown,
        GameControllerSwitchPosition.DownLeft => Buttons.DPadDown | Buttons.DPadLeft,
        GameControllerSwitchPosition.Left => Buttons.DPadLeft,
        GameControllerSwitchPosition.UpLeft => Buttons.DPadUp | Buttons.DPadLeft,
        _ => 0
    };

    private sealed class RawBuffers(RawGameController controller)
    {
        public bool Sony { get; } = controller.HardwareVendorId == SonyVendorId && SonyModel(controller.HardwareProductId) is not null;
        public bool[] Buttons { get; } = new bool[controller.ButtonCount];
        public GameControllerSwitchPosition[] Switches { get; } = new GameControllerSwitchPosition[controller.SwitchCount];
        public double[] Axes { get; } = new double[controller.AxisCount];
        public bool Matches(RawGameController other) => Buttons.Length == other.ButtonCount && Switches.Length == other.SwitchCount && Axes.Length == other.AxisCount;
    }

    private static bool IsDirection(Buttons button) => button is Buttons.DPadUp or Buttons.DPadDown or Buttons.DPadLeft or Buttons.DPadRight;
}

public sealed record GamepadDeviceInfo(string Id, string Name, string Kind);
