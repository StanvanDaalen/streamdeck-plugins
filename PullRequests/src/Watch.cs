namespace StanPullRequests;

/// <summary>What is known now. Message: why there is nothing to show; Stale: the list is from before the connection went.</summary>
internal sealed record State(IReadOnlyList<Group>? Groups, string? Message, bool Setup, bool Stale)
{
    public static readonly State Loading = new(null, null, false, false);
    public IReadOnlyList<Pull> Pulls { get; } = Groups?.SelectMany(g => g.Pulls).ToList() ?? new();
}

/// <summary>One source for every key and dial. The plugin asks <see cref="Due"/> only while one of them is in sight.</summary>
internal sealed class Watch
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(15);
    private readonly object _lock = new();
    private GitHub? _github;
    private DateTime _next = DateTime.MinValue;
    private int _failed, _round;
    private bool _busy;

    public State Now { get; private set; } = State.Loading;
    public Config? Config { get; private set; }
    public string? Wrong { get; private set; }
    public DateTime LastOk { get; private set; }

    public Watch() => Reload();

    /// <summary>Reads the settings again; what is on its way with the old ones no longer counts.</summary>
    public void Reload()
    {
        lock (_lock)
        {
            _round++;
            _busy = false;
            _failed = 0;
            _github = null; // the round that still uses it ends by itself
            Config = null;
            Wrong = null;
            LastOk = DateTime.MinValue;
            var token = Store.GetToken();
            try { Config = StanPullRequests.Config.Of(Store.Load()); }
            catch (ConfigException e) { Wrong = e.Message; }
            var message = Config == null ? Wrong : token == null ? "Add your token" : Config.Repos.Count == 0 ? "Add a repository" : null;
            Now = message == null ? State.Loading : new(null, message, true, false);
            _next = message == null ? DateTime.MinValue : DateTime.MaxValue;
            if (message == null) _github = new(token);
        }
    }

    public bool Due { get { lock (_lock) return !_busy && DateTime.UtcNow >= _next; } }

    /// <summary>Reads now, unless it is reading already or something still has to be filled in.</summary>
    public async Task RefreshAsync()
    {
        GitHub github; Config config; int round;
        lock (_lock)
        {
            if (_busy || _github == null || Config == null) return;
            _busy = true;
            (github, config, round) = (_github, Config, _round);
        }
        State now; TimeSpan wait = TimeSpan.FromSeconds(config.Seconds); bool ok = false;
        try { now = new(await github.ReadAsync(config), null, false, false); ok = true; }
        catch (Exception e)
        {
            var g = e as GitHubException;
            Log.Write("reading failed: " + (g?.Message ?? e.GetType().Name));
            lock (_lock) now = g?.Offline != false && Now.Groups != null ? Now with { Stale = true } : new(null, g?.Message ?? "GitHub error", false, false);
        }
        lock (_lock)
        {
            if (round != _round) return;
            _busy = false;
            _failed = ok ? 0 : Math.Min(_failed + 1, 10);
            if (ok) LastOk = DateTime.UtcNow;
            Now = now;
            wait = TimeSpan.FromSeconds(Math.Min(wait.TotalSeconds * Math.Pow(2, _failed), Math.Max(wait.TotalSeconds, LongestWait.TotalSeconds)));
            _next = DateTime.UtcNow + wait;
        }
    }
}
