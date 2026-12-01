using System.Runtime.InteropServices;
namespace AllyShell.Core.Platform;
public sealed class XInputGamepad
{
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
            if (GetState(0, out var s) == 0)
            {
                var now = s.Buttons;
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
            }
            await Task.Delay(12, token).ConfigureAwait(false);
        }
    }
    private static bool IsDirection(Buttons button) => button is Buttons.DPadUp or Buttons.DPadDown or Buttons.DPadLeft or Buttons.DPadRight;
}
