using System.Runtime.InteropServices;
using System.Text;
namespace AllyShell.Core.Security;

public static class DpapiSecretStore
{
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError=true, CharSet=CharSet.Unicode)] private static extern bool CryptProtectData(ref Blob input, string description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError=true)] private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

    public static void Save(string path, string secret) => File.WriteAllBytes(path, Transform(Encoding.UTF8.GetBytes(secret), true));
    public static string? Load(string path) { try { return File.Exists(path) ? Encoding.UTF8.GetString(Transform(File.ReadAllBytes(path), false)) : null; } catch { return null; } }
    private static byte[] Transform(byte[] data, bool protect)
    {
        var input = new Blob { Length=data.Length, Data=Marshal.AllocHGlobal(data.Length) };
        try { Marshal.Copy(data,0,input.Data,data.Length); Blob output; var ok=protect ? CryptProtectData(ref input,"AllyShell SteamGridDB",IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,0,out output) : CryptUnprotectData(ref input,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,0,out output); if(!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); try { var bytes=new byte[output.Length]; Marshal.Copy(output.Data,bytes,0,bytes.Length); return bytes; } finally { LocalFree(output.Data); } }
        finally { Marshal.FreeHGlobal(input.Data); }
    }
}
