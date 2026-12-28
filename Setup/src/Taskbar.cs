using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace SetupKey;

/// <summary>
/// The order of the buttons on the taskbar. Windows puts a button at the right of its app when a window opens, so the buttons are
/// taken away and put back one by one in the order you chose. The windows themselves are not touched, and may be open already.
/// </summary>
internal static class Taskbar
{
    private static readonly ConcurrentDictionary<string, string> Last = new();
    private static readonly object One = new();

    public static void Arrange(SavedSetup setup, IEnumerable<KeyValuePair<SavedWindow, IntPtr>> placed)
    {
        var all = setup.Windows.ToList();
        if (!all.Any(w => w.Order > 0)) { Last.TryRemove(setup.Id, out _); return; }
        var at = placed.ToDictionary(p => p.Key, p => p.Value);
        // A window that was added later has no number yet: at the end, as in the layout.
        var list = all.Where(at.ContainsKey).OrderBy(w => w.Order > 0 ? w.Order : int.MaxValue).Where(w => Win.IsWindow(at[w])).ToList();
        var handles = list.Select(w => at[w]).Distinct().ToList();
        if (handles.Count < 2) return;
        var now = string.Join(",", handles);
        lock (One)
        {
            if (Last.TryGetValue(setup.Id, out var was) && was == now) return; // they stand like that already: no flicker
            try
            {
                var bar = (ITaskbarList)new TaskbarList();
                try
                {
                    Marshal.ThrowExceptionForHR(bar.HrInit());
                    try { foreach (var h in handles) bar.DeleteTab(h); }
                    finally { foreach (var h in handles) bar.AddTab(h); }
                    var front = Win.GetForegroundWindow();
                    if (handles.Contains(front)) bar.ActivateTab(front);
                }
                finally { Marshal.ReleaseComObject(bar); }
                // Another setup with some of the same windows has to put them right again.
                Last.Clear();
                Last[setup.Id] = now;
                Log.Write($"taskbar {setup.Id}: " + string.Join(", ", list.Select(w => w.Name)));
            }
            catch (Exception e) { Log.Write("taskbar: " + e.Message); }
        }
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] private class TaskbarList { }

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        [PreserveSig] int HrInit(); [PreserveSig] int AddTab(IntPtr h); [PreserveSig] int DeleteTab(IntPtr h); [PreserveSig] int ActivateTab(IntPtr h);
    }
}
