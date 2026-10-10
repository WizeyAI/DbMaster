namespace DbMaster.Core.Storage;

/// <summary>
/// Resolves where DbMaster keeps its data. DbMaster is portable: by default everything lives in a
/// "DbMaster.Data" folder next to the executable. If that folder is not writable (for example the exe sits in
/// Program Files) it falls back to %LOCALAPPDATA%\DbMaster. DBMASTER_DATA_DIR overrides both.
/// </summary>
public static class AppPaths
{
    private static string? _dataDir;

    public static string DataDir
    {
        get
        {
            if (_dataDir != null) return _dataDir;
            _dataDir = Resolve();
            Directory.CreateDirectory(_dataDir);
            return _dataDir;
        }
    }

    public static bool IsPortable => DataDir.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase);

    /// <summary>Test hook: force a data directory.</summary>
    public static void Override(string dir)
    {
        Directory.CreateDirectory(dir);
        _dataDir = dir;
    }

    public static string File(string name) => Path.Combine(DataDir, name);

    public static string SubDir(string name)
    {
        var p = Path.Combine(DataDir, name);
        Directory.CreateDirectory(p);
        return p;
    }

    private static string Resolve()
    {
        var env = Environment.GetEnvironmentVariable("DBMASTER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env)) return env;

        var portable = Path.Combine(AppContext.BaseDirectory, "DbMaster.Data");
        if (CanWrite(portable)) return portable;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local)) local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(local, "DbMaster");
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test");
            System.IO.File.WriteAllText(probe, "ok");
            System.IO.File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
