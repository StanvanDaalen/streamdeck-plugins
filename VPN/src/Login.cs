using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VpnControl;

/// <summary>
/// The NordVPN login. You copy an access token in your Nord Account; with it the plugin asks NordVPN once for the
/// name and password of the connection and forgets the token. Those are kept encrypted for your Windows account.
/// </summary>
internal static partial class Login
{
    private const string Page = "https://my.nordaccount.com/dashboard/nordvpn/";
    private sealed record Saved(string User, string Password);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static string FilePath => Path.Combine(Store.Dir, "login.dat");
    private static Saved? _saved;
    private static CancellationTokenSource? _watch;

    /// <summary>What to do or what went wrong, for the settings and the key.</summary>
    public static string Text { get; private set; } = "";
    public static bool Waiting => _watch != null;
    public static event Action? Changed;

    public static bool Ready => _saved != null;
    /// <summary>For the proxy: "Basic …".</summary>
    public static string? Header => _saved is { } s ? "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(s.User + ":" + s.Password)) : null;

    public static void Load()
    {
        try { if (File.Exists(FilePath)) _saved = JsonSerializer.Deserialize<Saved>(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) { Store.Log("login: " + e.Message); }
    }

    private static void Tell(string text) { Text = text; Changed?.Invoke(); }

    /// <summary>Opens your Nord Account and waits until you have copied the token there. Only during these ten minutes the clipboard is looked at.</summary>
    public static void Start()
    {
        _watch?.Cancel();
        var watch = _watch = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        Tell("Copy the access token on the page that opened");
        if (!Store.Testing) Process.Start(new ProcessStartInfo(Page) { UseShellExecute = true });
        _ = Task.Run(async () =>
        {
            uint seen = GetClipboardSequenceNumber(); // what was already there does not count
            try
            {
                while (true)
                {
                    await Task.Delay(400, watch.Token);
                    if (GetClipboardSequenceNumber() is var now && now == seen) continue;
                    if (ReadClipboard() is not { } text) continue; // in use: next time
                    seen = now;
                    if (!Token().IsMatch(text.Trim())) continue;
                    if (await Use(text)) ClearClipboard(text);
                    return;
                }
            }
            catch (OperationCanceledException) { if (_watch == watch) { _watch = null; Tell(""); } }
            catch (Exception e) { Store.Log("clipboard: " + e.Message); if (_watch == watch) { _watch = null; Tell("Paste the token here"); } }
        });
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")] private static partial Regex Token();

    /// <summary>A token, or the service credentials: name and password with a space between.</summary>
    public static async Task<bool> Use(string text)
    {
        text = text.Trim();
        _watch?.Cancel();
        _watch = null;
        Tell("Logging in…");
        if (Token().IsMatch(text))
        {
            try
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, "https://api.nordvpn.com/v1/users/services/credentials");
                ask.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes("token:" + text)));
                using var r = await Http.SendAsync(ask);
                if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { Tell("NordVPN does not accept this token"); return false; }
                var found = r.IsSuccessStatusCode ? JsonNode.Parse(await r.Content.ReadAsStringAsync()) : null;
                if ((string?)found?["username"] is not { Length: > 0 } user || (string?)found["password"] is not { Length: > 0 } password)
                {
                    Store.Log("login: " + (int)r.StatusCode);
                    Tell("NordVPN gave no login. Try again later.");
                    return false;
                }
                Save(new Saved(user, password));
                return true;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { Store.Log("login: " + e.Message); Tell("No connection"); return false; }
        }
        if (text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [{ Length: > 5 } name, { Length: > 5 } pass]) { Save(new Saved(name, pass)); return true; }
        Tell("That is not an access token");
        return false;
    }

    private static void Save(Saved saved)
    {
        _saved = saved;
        try
        {
            Directory.CreateDirectory(Store.Dir);
            File.WriteAllBytes(FilePath, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(saved), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) { Store.Log("login save: " + e.Message); }
        Tell("");
    }

    public static void Forget()
    {
        _saved = null;
        try { File.Delete(FilePath); } catch (Exception e) { Store.Log("logout: " + e.Message); }
        Tell("");
    }

    // ---------- clipboard ----------

    [LibraryImport("user32.dll")] private static partial uint GetClipboardSequenceNumber();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EmptyClipboard();
    [LibraryImport("user32.dll")] private static partial nint GetClipboardData(uint format);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint memory);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint memory);
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint memory);

    /// <summary>Its text ("" for something else or a long one), or null while another program has it open.</summary>
    private static string? ReadClipboard()
    {
        if (!OpenClipboard(0)) return null;
        try
        {
            var h = GetClipboardData(13); // Unicode text
            if (h == 0 || GlobalSize(h) > 400) return "";
            var p = GlobalLock(h);
            if (p == 0) return "";
            try { return Marshal.PtrToStringUni(p) ?? ""; } finally { GlobalUnlock(h); }
        }
        finally { CloseClipboard(); }
    }

    // The token gives access to the account: it does not stay on the clipboard.
    private static void ClearClipboard(string token)
    {
        if (ReadClipboard() != token || !OpenClipboard(0)) return;
        EmptyClipboard();
        CloseClipboard();
    }
}
