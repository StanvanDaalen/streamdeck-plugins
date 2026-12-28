using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace StanPullRequests;

/// <summary>
/// What you filled in, the same for every key and dial. The GitHub token is kept in Windows Credential Manager and never in
/// this file, the settings of a key or the log.
/// </summary>
internal static class Store
{
    public static readonly string Dir = Environment.GetEnvironmentVariable("STAN_PULLREQUESTS_DIR") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanPullRequests");
    public static readonly bool Testing = Environment.GetEnvironmentVariable("STAN_PULLREQUESTS_DIR") is { Length: > 0 };
    private static readonly string Target = Testing ? "StanPullRequestsTest/github" : "StanPullRequests/github";
    private static string File => Path.Combine(Dir, "settings.json");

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

    public static void SetToken(string token)
    {
        var bytes = Encoding.Unicode.GetBytes(token);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new Credential { Type = 1, TargetName = Target, UserName = "GitHub token", Comment = "Pull Requests plugin for Stream Deck", Blob = blob, BlobSize = bytes.Length, Persist = 2 };
            if (!CredWriteW(ref c, 0)) throw new IOException("Windows could not keep the token (" + Marshal.GetLastWin32Error() + ")");
        }
        finally { Marshal.FreeHGlobal(blob); }
    }

    public static string? GetToken()
    {
        if (!CredReadW(Target, 1, 0, out var p)) return null;
        try { var c = Marshal.PtrToStructure<Credential>(p); return Marshal.PtrToStringUni(c.Blob, c.BlobSize / 2); }
        finally { CredFree(p); }
    }

    public static void RemoveToken() => CredDeleteW(Target, 1, 0);
}
