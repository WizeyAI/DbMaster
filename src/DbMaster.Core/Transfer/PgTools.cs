using System.Diagnostics;
using System.Text.RegularExpressions;
using DbMaster.Core.Connections;

namespace DbMaster.Core.Transfer;

public sealed record PgTool(string Name, string Path, Version Version);

/// <summary>Finds pg_dump / pg_restore / psql / pg_dumpall: configured folder, a "pgtools" folder next to the exe, PATH, then standard install locations.</summary>
public static class PgTools
{
    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    public static IEnumerable<string> CandidateDirs(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) yield return configured;
        yield return Path.Combine(AppContext.BaseDirectory, "pgtools");
        yield return Path.Combine(AppContext.BaseDirectory, "pgtools", "bin");
        foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) yield return p;
        var roots = OperatingSystem.IsWindows()
            ? new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
                .Where(r => !string.IsNullOrEmpty(r)).Select(r => Path.Combine(r, "PostgreSQL"))
            : new[] { "/usr/lib/postgresql", "/usr/pgsql", "/opt/homebrew/opt", "/usr/local/opt" };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var d in Directory.GetDirectories(root).OrderByDescending(x => x)) yield return Path.Combine(d, "bin");
        }
        if (!OperatingSystem.IsWindows()) { yield return "/usr/bin"; yield return "/usr/local/bin"; }
    }

    /// <summary>All copies of a tool found, newest first.</summary>
    public static List<PgTool> FindAll(string name, string? configured)
    {
        var list = new List<PgTool>();
        foreach (var dir in CandidateDirs(configured).Distinct())
        {
            var p = Path.Combine(dir, Exe(name));
            if (!File.Exists(p) || list.Any(t => string.Equals(t.Path, p, StringComparison.OrdinalIgnoreCase))) continue;
            var v = VersionOf(p);
            if (v != null) list.Add(new PgTool(name, p, v));
        }
        return list.OrderByDescending(t => t.Version).ToList();
    }

    /// <summary>pg_dump must be at least the server's major version; the newest suitable copy is chosen.</summary>
    public static PgTool? Find(string name, int serverMajor, string? configured) =>
        FindAll(name, configured).FirstOrDefault(t => t.Version.Major >= serverMajor) ?? null;

    public static Version? VersionOf(string path)
    {
        try
        {
            var psi = new ProcessStartInfo(path, "--version") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            var m = Regex.Match(output, @"(\d+)\.(\d+)");
            return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
        }
        catch { return null; }
    }
}

public sealed class DumpOptions
{
    /// <summary>p = plain SQL, c = custom, d = directory, t = tar.</summary>
    public string Format { get; set; } = "c";
    public string File { get; set; } = "";
    public int Jobs { get; set; } = 1;
    public int? Compression { get; set; }
    public bool SchemaOnly { get; set; }
    public bool DataOnly { get; set; }
    public bool Clean { get; set; }
    public bool IfExists { get; set; }
    public bool Create { get; set; }
    public bool NoOwner { get; set; }
    public bool NoPrivileges { get; set; }
    public bool Inserts { get; set; }
    public bool ColumnInserts { get; set; }
    public bool Verbose { get; set; } = true;
    public List<string> Schemas { get; set; } = new();
    public List<string> ExcludeSchemas { get; set; } = new();
    public List<string> Tables { get; set; } = new();
    public List<string> ExcludeTables { get; set; } = new();
    public List<string> ExcludeTableData { get; set; } = new();
    public string? Encoding { get; set; }
}

public sealed class RestoreOptions
{
    public string File { get; set; } = "";
    public bool Clean { get; set; }
    public bool IfExists { get; set; }
    public bool Create { get; set; }
    public bool NoOwner { get; set; }
    public bool NoPrivileges { get; set; }
    public bool SchemaOnly { get; set; }
    public bool DataOnly { get; set; }
    public bool SingleTransaction { get; set; }
    public bool ExitOnError { get; set; } = true;
    public int Jobs { get; set; } = 1;
    public List<string> Schemas { get; set; } = new();
    public List<string> Tables { get; set; } = new();
    public bool Verbose { get; set; } = true;
}

public static class PgToolRunner
{
    public static List<string> DumpArgs(string database, DumpOptions o)
    {
        var a = new List<string> { "--no-password", "--format=" + o.Format, "--file=" + o.File, "--dbname=" + database };
        if (o.Verbose) a.Add("--verbose");
        if (o.Format == "d" && o.Jobs > 1) a.Add("--jobs=" + o.Jobs);
        if (o.Compression is int z && o.Format != "t") a.Add("--compress=" + z);
        if (o.SchemaOnly) a.Add("--schema-only");
        if (o.DataOnly) a.Add("--data-only");
        if (o.Clean) a.Add("--clean");
        if (o.IfExists && o.Clean) a.Add("--if-exists");
        if (o.Create) a.Add("--create");
        if (o.NoOwner) a.Add("--no-owner");
        if (o.NoPrivileges) a.Add("--no-privileges");
        if (o.ColumnInserts) a.Add("--column-inserts");
        else if (o.Inserts) a.Add("--inserts");
        if (!string.IsNullOrWhiteSpace(o.Encoding)) a.Add("--encoding=" + o.Encoding);
        a.AddRange(o.Schemas.Select(s => "--schema=" + s));
        a.AddRange(o.ExcludeSchemas.Select(s => "--exclude-schema=" + s));
        a.AddRange(o.Tables.Select(s => "--table=" + s));
        a.AddRange(o.ExcludeTables.Select(s => "--exclude-table=" + s));
        a.AddRange(o.ExcludeTableData.Select(s => "--exclude-table-data=" + s));
        return a;
    }

    public static List<string> RestoreArgs(string database, RestoreOptions o)
    {
        var a = new List<string> { "--no-password", "--dbname=" + database };
        if (o.Verbose) a.Add("--verbose");
        if (o.Clean) a.Add("--clean");
        if (o.IfExists && o.Clean) a.Add("--if-exists");
        if (o.Create) a.Add("--create");
        if (o.NoOwner) a.Add("--no-owner");
        if (o.NoPrivileges) a.Add("--no-privileges");
        if (o.SchemaOnly) a.Add("--schema-only");
        if (o.DataOnly) a.Add("--data-only");
        if (o.SingleTransaction) a.Add("--single-transaction");
        else if (o.Jobs > 1) a.Add("--jobs=" + o.Jobs);
        if (o.ExitOnError) a.Add("--exit-on-error");
        a.AddRange(o.Schemas.Select(s => "--schema=" + s));
        a.AddRange(o.Tables.Select(s => "--table=" + s));
        a.Add(o.File);
        return a;
    }

    /// <summary>Formats a command line for display (password is passed through the environment, never shown).</summary>
    public static string Display(string exe, IEnumerable<string> args) =>
        "\"" + exe + "\" " + string.Join(" ", args.Select(x => x.Contains(' ') ? "\"" + x + "\"" : x));

    /// <summary>Runs a tool, streaming stderr/stdout lines to <paramref name="onLine"/>. Cancelling kills the process.</summary>
    public static async Task<int> RunAsync(string exe, IEnumerable<string> args, ServerSession server, Action<string> onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var kv in server.LibpqEnvironment()) psi.Environment[kv.Key] = kv.Value;
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.Start();
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        using var reg = ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch { } });
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        return p.ExitCode;
    }
}
