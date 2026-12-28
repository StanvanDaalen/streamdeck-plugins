using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace StanCalendar;

/// <summary>
/// The calendars you added. Whoever has an iCal link can read the whole calendar, so the links are kept in Windows Credential
/// Manager and never in this file, the settings of a key or the log. The file only has the names and colors.
/// </summary>
internal static class Store
{
    public static readonly string Dir = Environment.GetEnvironmentVariable("STAN_CALENDAR_DIR") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanCalendar");
    public static readonly bool Testing = Environment.GetEnvironmentVariable("STAN_CALENDAR_DIR") is { Length: > 0 };
    private static readonly string Prefix = Testing ? "StanCalendarTest/" : "StanCalendar/";
    private static string File => Path.Combine(Dir, "calendars.json");

    public static JsonObject Load()
    {
        try { return JsonNode.Parse(System.IO.File.ReadAllText(File)) as JsonObject ?? new(); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return new(); }
    }

    public static void Save(JsonObject data)
    {
        Directory.CreateDirectory(Dir);
        System.IO.File.WriteAllText(File + ".new", data.ToJsonString(new() { WriteIndented = true }));
        System.IO.File.Move(File + ".new", File, true);
    }

    // ---------- Windows Credential Manager ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CredWriteW(ref Credential c, int flags);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CredReadW(string target, int type, int flags, out IntPtr c);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport("advapi32")] private static extern void CredFree(IntPtr c);

    public static void SetLink(string id, string link)
    {
        var bytes = Encoding.Unicode.GetBytes(link);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new Credential { Type = 1, TargetName = Prefix + id, UserName = "iCal link", Comment = "Calendar plugin for Stream Deck", Blob = blob, BlobSize = bytes.Length, Persist = 2 };
            if (!CredWriteW(ref c, 0)) throw new IOException("Windows could not keep the link (" + Marshal.GetLastWin32Error() + ")");
        }
        finally { Marshal.FreeHGlobal(blob); }
    }

    public static string? GetLink(string id)
    {
        if (!CredReadW(Prefix + id, 1, 0, out var p)) return null;
        try { var c = Marshal.PtrToStructure<Credential>(p); return Marshal.PtrToStringUni(c.Blob, c.BlobSize / 2); }
        finally { CredFree(p); }
    }

    public static void RemoveLink(string id) => CredDeleteW(Prefix + id, 1, 0);
}
