using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CameraControl;

/// <summary>Where the camera is. Degrees as the camera counts them: pan is positive to the left of the picture.</summary>
internal readonly record struct Pose(double Pan, double Tilt, int Zoom, int Mode);

/// <summary>
/// An Insta360 Link over USB, beside whatever app shows its picture. Zoom is a standard UVC control, reached through
/// kernel streaming; direction and AI tracking are the camera's own controls in extension unit faf1672d:
/// 2 = video mode (first byte: 0 normal, 1 AI tracking, 4 whiteboard, 5 overhead, 6 DeskView; 255 while it changes),
/// 12 = serial number, 26 = tilt and then pan (not the other way around) in 1/3600 degree.
/// </summary>
internal sealed class Device : IDisposable
{
    public const int Normal = 0, Tracking = 1, DeskView = 6, Changing = 255;

    private static readonly Guid Cameras = new("e5323777-f976-4f5b-9b55-b94699c46e44"), CameraControl = new("C6E13370-30AC-11d0-A18C-00A0C9118956"),
        Unit = new("faf1672d-b71b-4793-8c91-7b1c9b7f95f8");
    // Only these have a motor; the Link 2C models do not.
    private static readonly string[] Models = { "vid_2e1a&pid_4c01", "vid_2e1a&pid_4c04", "vid_2e1a&pid_4c06" };
    private const int AsleepAt = 54;
    private const int Get = 1, Set = 2, Topology = 0x10000000, ZoomId = 3;

    private readonly SafeFileHandle _h;
    private readonly int _node, _modeLength;

    private Device(SafeFileHandle h, int node, int modeLength) => (_h, _node, _modeLength) = (h, node, modeLength);

    /// <summary>Null without a camera.</summary>
    public static Device? Open()
    {
        var category = Cameras;
        if (CM_Get_Device_Interface_List_SizeW(out int n, ref category, null, 0) != 0 || n < 2) return null;
        var list = new char[n];
        if (CM_Get_Device_Interface_ListW(ref category, null, list, n, 0) != 0) return null;
        foreach (var path in new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Models.Any(m => path.Contains(m, StringComparison.OrdinalIgnoreCase))) continue;
            var h = CreateFileW(path, 0xC0000000, 3, 0, 3, 0, 0);
            if (h.IsInvalid) { h.Dispose(); continue; }
            // The unit is the first of the extension units on every model so far, but look for it anyway.
            for (int node = 0; node < 10; node++)
            {
                var ask = Request(Unit, 2, Get | Topology, node, 0);
                if (!DeviceIoControl(h, Property, ask, ask.Length, null, 0, out int length, 0) && Marshal.GetLastWin32Error() != 234) continue;
                if (length is >= 2 and <= 256) return new Device(h, node, length);
            }
            h.Dispose();
        }
        return null;
    }

    /// <summary>In its own privacy mode, lens down: one bit near the end of the mode control. It then ignores
    /// every direction and mode, until someone lifts the lens or an app opens the picture anew.</summary>
    public bool Asleep() => _modeLength >= 61 && (GetUnit(2, _modeLength)[AsleepAt] & 1) != 0;

    public Pose Read()
    {
        var at = GetUnit(26, 8);
        var zoom = Request(CameraControl, ZoomId, Get, 0, 0, 0, 0);
        var value = new byte[40];
        Call(zoom, value, "zoom");
        return new(BitConverter.ToInt32(at, 4) / 3600.0, BitConverter.ToInt32(at, 0) / 3600.0, BitConverter.ToInt32(value, 24), GetUnit(2, _modeLength)[0]);
    }

    /// <summary>For tests: the direction by the standard UVC controls, in whole degrees, apart from the camera's own ones.</summary>
    public (int Pan, int Tilt) Standard()
    {
        int One(int id) { var v = new byte[40]; Call(Request(CameraControl, id, Get, 0, 0, 0, 0), v, "standard " + id); return BitConverter.ToInt32(v, 24); }
        return (One(0), One(1));
    }

    public string Serial() => System.Text.Encoding.ASCII.GetString(GetUnit(12, 32)).TrimEnd('\0');

    public void SetMode(int mode)
    {
        var data = new byte[_modeLength];
        data[0] = (byte)mode;
        SetUnit(2, data);
    }

    public void Aim(double pan, double tilt)
    {
        var data = new byte[8];
        BitConverter.TryWriteBytes(data.AsSpan(4), (int)Math.Round(pan * 3600));
        BitConverter.TryWriteBytes(data.AsSpan(0), (int)Math.Round(tilt * 3600));
        SetUnit(26, data);
    }

    public void Zoom(int zoom)
    {
        var r = Request(CameraControl, ZoomId, Set, zoom, 2 /* manual */, 0, 0);
        Call(r, (byte[])r.Clone(), "set zoom");
    }

    private byte[] GetUnit(int control, int length)
    {
        var data = new byte[length];
        Call(Request(Unit, control, Get | Topology, _node, 0), data, "read " + control);
        return data;
    }

    private void SetUnit(int control, byte[] data) => Call(Request(Unit, control, Set | Topology, _node, 0), data, "write " + control);

    private void Call(byte[] request, byte[] data, string what)
    {
        if (!DeviceIoControl(_h, Property, request, request.Length, data, data.Length, out _, 0))
            throw new IOException($"camera: {what} failed ({Marshal.GetLastWin32Error()})");
    }

    /// <summary>KSPROPERTY (set, id, flags) followed by the fields of the property.</summary>
    private static byte[] Request(Guid set, int id, int flags, params int[] rest)
    {
        var b = new byte[24 + 4 * rest.Length];
        set.TryWriteBytes(b);
        BitConverter.TryWriteBytes(b.AsSpan(16), id);
        BitConverter.TryWriteBytes(b.AsSpan(20), flags);
        for (int i = 0; i < rest.Length; i++) BitConverter.TryWriteBytes(b.AsSpan(24 + 4 * i), rest[i]);
        return b;
    }

    public void Dispose() => _h.Dispose();

    private const uint Property = 0x2F0003; // IOCTL_KS_PROPERTY
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid category, string? id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_Interface_ListW(ref Guid category, string? id, [Out] char[] list, int length, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint create, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inputLength, byte[]? output, int outputLength, out int returned, nint overlapped);
}
