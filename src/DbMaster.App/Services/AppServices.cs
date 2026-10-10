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
        return _opening.GetOrAdd(profile.Id, _ => OpenCoreAsync(profile, ct));
    }

    private async Task<ServerSession?> OpenCoreAsync(ConnectionProfile profile, CancellationToken ct)
    {
        try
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
        finally
        {
            _opening.TryRemove(profile.Id, out _);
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

/// <summary>Schema snapshots per (server, database), loaded in the background and refreshed after DDL.</summary>
public sealed class SchemaCacheRegistry
{
    private readonly ConcurrentDictionary<(string, string), Task<SchemaCache>> _tasks = new();
    public event Action<string, string>? Loaded;

    public SchemaCache? TryGet(ServerSession server, string database)
    {
        var t = GetAsync(server, database);
        return t.IsCompletedSuccessfully ? t.Result : null;
    }

    public Task<SchemaCache> GetAsync(ServerSession server, string database)
    {
        var key = (server.Profile.Id, database);
        var task = _tasks.GetOrAdd(key, _ => Load(server, database));
        if (task.IsFaulted) { _tasks.TryRemove(key, out _); task = _tasks.GetOrAdd(key, _ => Load(server, database)); }
        return task;
    }

    private async Task<SchemaCache> Load(ServerSession server, string database)
    {
        var c = await SchemaCache.LoadAsync(server, database);
        Loaded?.Invoke(server.Profile.Id, database);
        return c;
    }

    public void Invalidate(ServerSession server, string database)
    {
        _tasks.TryRemove((server.Profile.Id, database), out _);
        _ = GetAsync(server, database);
    }

    public IEnumerable<string> DatabasesFor(string profileId) => _tasks.Keys.Where(k => k.Item1 == profileId).Select(k => k.Item2).ToList();

    public void InvalidateServer(string profileId)
    {
        foreach (var k in _tasks.Keys.Where(k => k.Item1 == profileId).ToList()) _tasks.TryRemove(k, out _);
    }
}
