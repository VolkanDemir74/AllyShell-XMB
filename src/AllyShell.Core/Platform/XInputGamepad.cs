using System.Runtime.InteropServices;
using Windows.Gaming.Input;
namespace AllyShell.Core.Platform;
public sealed class XInputGamepad
{
    private const uint MaxControllers = 4;
    private const ushort SonyVendorId = 0x054c;
    [DllImport("xinput1_4.dll", EntryPoint="XInputGetState")] private static extern uint GetState(uint index, out State state);
    [StructLayout(LayoutKind.Sequential)] private struct State { public uint Packet; public Buttons Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [Flags] private enum Buttons : ushort { DPadUp=1, DPadDown=2, DPadLeft=4, DPadRight=8, Start=16, Back=32, A=4096, B=8192, X=16384, Y=32768, LB=256, RB=512 }
    public event Action<string>? ButtonPressed;
    public event Action<string>? ButtonReleased;
    public event Action<string>? ButtonRepeated;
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
        for (uint index = 0; index < MaxControllers; index++)
            if (GetState(index, out _) == 0)
                devices.Add(new($"xinput:{index}", $"XInput Controller {index + 1}", "XInput"));
        try
        {
            foreach (var controller in RawGameController.RawGameControllers)
            {
                var name = string.IsNullOrWhiteSpace(controller.DisplayName) ? "Raw Game Controller" : controller.DisplayName;
                var kind = controller.HardwareVendorId == SonyVendorId ? "PlayStation (Direct)" : "Windows Raw Input";
                devices.Add(new(RawId(controller), name, kind));
            }
        }
        catch (Exception) when (OperatingSystem.IsWindows()) { }
        return devices;
    }
    public async Task RunAsync(CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!token.IsCancellationRequested)
        {
            var now = ReadButtons();
            foreach (var b in Enum.GetValues<Buttons>()) if (b != 0)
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
            await Task.Delay(12, token).ConfigureAwait(false);
        }
    }

    // Steam Input exposes a DualShock 4 as a virtual XInput controller. It is
    // not guaranteed to occupy slot zero (the handheld's embedded controller
    // commonly keeps that slot), so merge the button state from all four
    // XInput slots. Merging also prevents duplicate actions when Steam changes
    // the virtual controller's slot while AllyShell is running.
    private Buttons ReadButtons()
    {
        var buttons = (Buttons)0;
        var selected = SelectedControllerId;
        if (selected == "auto")
        {
            for (uint index = 0; index < MaxControllers; index++)
                if (GetState(index, out var state) == 0)
                    buttons |= state.Buttons;
        }
        else if (selected.StartsWith("xinput:", StringComparison.Ordinal) && uint.TryParse(selected.AsSpan(7), out var index) && index < MaxControllers && GetState(index, out var state) == 0)
        {
            buttons |= state.Buttons;
        }
        return buttons | ReadRawSonyButtons();
    }

    // A DS4 connected over USB or Bluetooth can be visible to Steam while no
    // virtual XInput controller is exposed to AllyShell. Windows.Gaming.Input
    // supplies the physical Sony controller in that case. Button labels keep
    // this mapping independent from report-array positions and product IDs.
    private Buttons ReadRawSonyButtons()
    {
        var mapped = (Buttons)0;
        try
        {
            foreach (var controller in RawGameController.RawGameControllers)
            {
                var selected = SelectedControllerId;
                if (selected == "auto" ? controller.HardwareVendorId != SonyVendorId : selected != RawId(controller)) continue;
                if (!_rawBuffers.TryGetValue(controller, out var data) || !data.Matches(controller))
                    _rawBuffers[controller] = data = new RawBuffers(controller);

                controller.GetCurrentReading(data.Buttons, data.Switches, data.Axes);
                for (var index = 0; index < data.Buttons.Length; index++)
                    if (data.Buttons[index]) mapped |= MapRawButton(controller.GetButtonLabel(index));
                foreach (var position in data.Switches)
                    mapped |= MapRawSwitch(position);
            }
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            // Keep XInput available if the WinRT controller service is absent
            // or temporarily unavailable while a device reconnects.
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
        public bool[] Buttons { get; } = new bool[controller.ButtonCount];
        public GameControllerSwitchPosition[] Switches { get; } = new GameControllerSwitchPosition[controller.SwitchCount];
        public double[] Axes { get; } = new double[controller.AxisCount];
        public bool Matches(RawGameController other) => Buttons.Length == other.ButtonCount && Switches.Length == other.SwitchCount && Axes.Length == other.AxisCount;
    }

    private static bool IsDirection(Buttons button) => button is Buttons.DPadUp or Buttons.DPadDown or Buttons.DPadLeft or Buttons.DPadRight;
}

public sealed record GamepadDeviceInfo(string Id, string Name, string Kind);
