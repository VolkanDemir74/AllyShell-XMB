using System.Runtime.InteropServices;
namespace AllyShell.Core.Platform;
public sealed class XInputGamepad
{
    private const uint MaxControllers = 4;
    [DllImport("xinput1_4.dll", EntryPoint="XInputGetState")] private static extern uint GetState(uint index, out State state);
    [StructLayout(LayoutKind.Sequential)] private struct State { public uint Packet; public Buttons Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [Flags] private enum Buttons : ushort { DPadUp=1, DPadDown=2, DPadLeft=4, DPadRight=8, Start=16, Back=32, A=4096, B=8192, X=16384, Y=32768, LB=256, RB=512 }
    public event Action<string>? ButtonPressed;
    public event Action<string>? ButtonReleased;
    public event Action<string>? ButtonRepeated;
    private Buttons _last;
    private readonly Dictionary<Buttons, (long Started, long Next)> _repeat = [];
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
    private static Buttons ReadButtons()
    {
        var buttons = (Buttons)0;
        for (uint index = 0; index < MaxControllers; index++)
            if (GetState(index, out var state) == 0)
                buttons |= state.Buttons;
        return buttons;
    }

    private static bool IsDirection(Buttons button) => button is Buttons.DPadUp or Buttons.DPadDown or Buttons.DPadLeft or Buttons.DPadRight;
}
