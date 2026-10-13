using System.Collections.Concurrent;
using DbMaster.Core.Completion;
using DbMaster.Core.Connections;
using DbMaster.Core.Settings;
using DbMaster.Core.Storage;
using Npgsql;

namespace DbMaster.App.Services;

/// <summary>Process-wide services. Kept deliberately small and explicit (no DI container: faster startup).</summary>
public static class AppServices
{
    public static AppSettings Settings { get; private set; } = new();
    public static ConnectionStore Connections { get; private set; } = null!;
    public static HistoryStore History { get; private set; } = null!;
    public static SnippetStore Snippets { get; private set; } = null!;
    public static ServerRegistry Servers { get; } = new();
    public static SchemaCacheRegistry Caches { get; } = new();

    /// <summary>Raised after settings change so open editors, grids and the theme update without a restart.</summary>
    public static event Action? SettingsChanged;

    public static void ApplySettings(bool save = true)
    {
        if (save) Settings.Save();
        Appearance.Apply();
        SettingsChanged?.Invoke();
    }

    public static void Init()
    {
        Settings = AppSettings.Load();
        Connections = new ConnectionStore();
        History = new HistoryStore();
        Snippets = new SnippetStore();
    }

    /// <summary>Test hook.</summary>
    public static void InitForTests(string dataDir)
    {
        AppPaths.Override(dataDir);
        Init();
    }
}

public sealed class ServerRegistry
{
    private readonly ConcurrentDictionary<string, ServerSession> _open = new();
    private readonly ConcurrentDictionary<string, Task<ServerSession?>> _opening = new();
    public event Action<string>? Changed;

    public ServerSession? Get(string profileId) => _open.TryGetValue(profileId, out var s) ? s : null;
    public bool IsOpen(string profileId) => _open.ContainsKey(profileId);
    public IEnumerable<ServerSession> All => _open.Values;

    /// <summary>
    /// Opens (or returns) the server session for a profile. Prompts for a password when none is saved or the saved
    /// one is rejected. Returns null if the user cancels.
    /// </summary>
    public Task<ServerSession?> OpenAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        if (_open.TryGetValue(profile.Id, out var s)) return Task.FromResult<ServerSession?>(s);
        lock (_opening)
        {
            if (_opening.TryGetValue(profile.Id, out var pending)) return pending;
            // on the thread pool: decrypting the password, resolving the host and the TLS / authentication handshake
            // run synchronously in part, and must not hold up the window (prompts marshal themselves to the UI thread)
            var task = Task.Run(() => OpenCoreAsync(profile, ct));
            _opening[profile.Id] = task;
            // forget the attempt once it ends (even if it already has), so the next call tries again
            task.ContinueWith(_ => _opening.TryRemove(new KeyValuePair<string, Task<ServerSession?>>(profile.Id, task)), TaskScheduler.Default);
            return task;
        }
    }

    private async Task<ServerSession?> OpenCoreAsync(ConnectionProfile profile, CancellationToken ct)
    {
        string? password = SecretProtector.Unprotect(profile.PasswordProtected);
        string? sshSecret = null;
        if (profile.Ssh.Enabled && profile.Ssh.SecretProtected == null && profile.Ssh.Auth == SshAuthMethod.Password)
        {
            sshSecret = await Dialogs.PromptAsync("SSH password", $"Password for {profile.Ssh.User}@{profile.Ssh.Host}", "", isPassword: true).ConfigureAwait(false);
            if (sshSecret == null) return null;
        }
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                // Context-free on purpose: the task is shared by every caller that asks for this profile while it
                // opens, so its continuation must not depend on the first caller's synchronization context.
                var session = await ServerSession.OpenAsync(profile, password, sshSecret, ct).ConfigureAwait(false);
                _open[profile.Id] = session;
                profile.LastUsedUtc = DateTime.UtcNow;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => AppServices.Connections.Save());
                Changed?.Invoke(profile.Id);
                return session;
            }
            catch (Exception ex) when (IsAuthFailure(ex) && attempt < 3)
            {
                var msg = attempt == 0 && password == null ? $"Password for {profile.Username}@{profile.Host}" : "Authentication failed. Try again:";
                password = await Dialogs.PromptAsync("Connect to " + profile.Name, msg, "", isPassword: true).ConfigureAwait(false);
                if (password == null) return null;
            }
        }
    }

    private static bool IsAuthFailure(Exception ex) =>
        ex is PostgresException { SqlState: "28P01" or "28000" } ||
        (ex is NpgsqlException && ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)) ||
        (ex.InnerException != null && IsAuthFailure(ex.InnerException));

    public async Task CloseAsync(string profileId)
    {
        if (_open.TryRemove(profileId, out var s))
        {
            AppServices.Caches.InvalidateServer(profileId);
            await s.DisposeAsync();
            Changed?.Invoke(profileId);
        }
    }

    public async Task CloseAllAsync()
    {
        foreach (var id in _open.Keys.ToList()) await CloseAsync(id);
    }
}

/// <summary>
/// Schema snapshots per (server, database) for autocomplete, "go to object" and the tools. Readers always get
/// the last good snapshot at once; reloads run in the background (after DDL, or when the periodic check sees
/// that the catalog changed) and swap the new snapshot in when done, so completion never waits on the network
/// and never goes blank while a reload is in flight.
/// </summary>
public sealed class SchemaCacheRegistry
{
    private sealed class Entry(ServerSession server, string database)
    {
        public ServerSession Server = server;
        public readonly string Database = database;
        public volatile SchemaCache? Current;
        public Task<SchemaCache> Pending = null!;
        public int Version;
        public long LastUsed = Environment.TickCount64, LastChecked = Environment.TickCount64;
        public int Checking;
    }

    private readonly ConcurrentDictionary<(string, string), Entry> _entries = new();
    private Timer? _timer;

    /// <summary>Raised (on a background thread) when a snapshot is loaded or replaced.</summary>
    public event Action<string, string>? Loaded;

    /// <summary>Databases whose cache was not used for this long are no longer checked for changes.</summary>
    public TimeSpan IdleAfter { get; set; } = TimeSpan.FromMinutes(15);

    public SchemaCache? TryGet(ServerSession server, string database) => Use(server, database).Current;

    /// <summary>The newest snapshot: an in-flight reload if there is one, otherwise the current snapshot.</summary>
    public Task<SchemaCache> GetAsync(ServerSession server, string database)
    {
        var e = Use(server, database);
        lock (e)
        {
            if (e.Pending.IsFaulted || e.Pending.IsCanceled)
            {
                if (e.Current != null) return Task.FromResult(e.Current);
                StartLoad(e);
            }
            return e.Pending;
        }
    }

    private Entry Use(ServerSession server, string database)
    {
        var e = _entries.GetOrAdd((server.Profile.Id, database), _ =>
        {
            var n = new Entry(server, database);
            StartLoad(n);
            return n;
        });
        e.Server = server; // a reconnect creates a new session for the same profile
        e.LastUsed = Environment.TickCount64;
        if (_timer == null) EnsureTimer();
        return e;
    }

    private void StartLoad(Entry e)
    {
        lock (e)
        {
            int version = ++e.Version;
            e.Pending = LoadAsync(e, version);
        }
    }

    private async Task<SchemaCache> LoadAsync(Entry e, int version)
    {
        // On the thread pool, not just off the caller's context: a reload is usually started from the UI thread (a
        // query tab attaching, DDL), and with an idle pooled connection and buffered rows Npgsql completes
        // synchronously, so mapping thousands of catalog rows would otherwise run on the UI thread and freeze it.
        var c = await Task.Run(() => SchemaCache.LoadAsync(e.Server, e.Database)).ConfigureAwait(false);
        lock (e)
        {
            if (version != e.Version) return c; // a newer reload was started; it decides what is current
            e.Current = c;
            e.LastChecked = Environment.TickCount64;
        }
        Loaded?.Invoke(e.Server.Profile.Id, e.Database);
        return c;
    }

    /// <summary>Reloads in the background; readers keep the previous snapshot until the new one is ready.</summary>
    public void Invalidate(ServerSession server, string database) => StartLoad(Use(server, database));

    /// <summary>
    /// Cheap check (one small catalog query) that reloads the snapshot only if objects changed, e.g. because
    /// another tool or colleague ran DDL. Returns true when a reload was started.
    /// </summary>
    public async Task<bool> CheckForChangesAsync(ServerSession server, string database)
    {
        if (!_entries.TryGetValue((server.Profile.Id, database), out var e)) return false;
        return await CheckAsync(e).ConfigureAwait(false);
    }

    private async Task<bool> CheckAsync(Entry e)
    {
        if (Interlocked.Exchange(ref e.Checking, 1) == 1) return false;
        try
        {
            var current = e.Current;
            if (current == null || !e.Pending.IsCompleted) return false;
            var fp = await Task.Run(() => SchemaCache.FingerprintAsync(e.Server, e.Database)).ConfigureAwait(false);
            e.LastChecked = Environment.TickCount64;
            if (fp == current.Fingerprint) return false;
            StartLoad(e);
            return true;
        }
        catch
        {
            return false; // offline or busy: try again next round, keep the snapshot we have
        }
        finally { Volatile.Write(ref e.Checking, 0); }
    }

    private void EnsureTimer()
    {
        lock (_entries)
            _timer ??= new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    private async Task TickAsync()
    {
        int every = AppServices.Settings.SchemaRefreshSeconds;
        if (every <= 0) return;
        long now = Environment.TickCount64;
        foreach (var e in _entries.Values)
        {
            if (now - e.LastUsed > IdleAfter.TotalMilliseconds) continue;
            if (now - e.LastChecked < every * 1000L) continue;
            await CheckAsync(e).ConfigureAwait(false);
        }
    }

    public IEnumerable<string> DatabasesFor(string profileId) => _entries.Keys.Where(k => k.Item1 == profileId).Select(k => k.Item2).ToList();

    public void InvalidateServer(string profileId)
    {
        foreach (var k in _entries.Keys.Where(k => k.Item1 == profileId).ToList()) _entries.TryRemove(k, out _);
    }
}
