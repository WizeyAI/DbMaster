using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Services;
using DbMaster.Core.Connections;
using DbMaster.Core.Storage;

namespace DbMaster.App.ViewModels;

public sealed partial class ConnectionEditorViewModel : ObservableObject
{
    private readonly ConnectionProfile _original;
    public bool IsNew { get; }
    public Action<ConnectionProfile?>? CloseRequested { get; set; }

    [ObservableProperty] private string _name;
    [ObservableProperty] private string? _group;
    [ObservableProperty] private string? _color;
    [ObservableProperty] private EnvironmentTag _environment;
    [ObservableProperty] private string _host;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _database;
    [ObservableProperty] private string _username;
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _savePassword;
    [ObservableProperty] private bool _passwordChanged;
    [ObservableProperty] private SslModeOption _sslMode;
    [ObservableProperty] private string? _rootCertificate;
    [ObservableProperty] private string? _clientCertificate;
    [ObservableProperty] private string? _clientKey;
    [ObservableProperty] private bool _sshEnabled;
    [ObservableProperty] private string _sshHost;
    [ObservableProperty] private string _sshPort;
    [ObservableProperty] private string _sshUser;
    [ObservableProperty] private SshAuthMethod _sshAuth;
    [ObservableProperty] private string? _sshKeyFile;
    [ObservableProperty] private string _sshSecret = "";
    [ObservableProperty] private string _applicationName;
    [ObservableProperty] private string? _searchPath;
    [ObservableProperty] private string _connectTimeout;
    [ObservableProperty] private string _statementTimeout;
    [ObservableProperty] private bool _readOnly;
    [ObservableProperty] private bool _showAllDatabases;
    [ObservableProperty] private bool _showSystemObjects;
    [ObservableProperty] private bool _confirmDestructive;
    [ObservableProperty] private string? _notes;
    [ObservableProperty] private string _url = "";
    [ObservableProperty] private string? _testResult;
    [ObservableProperty] private bool _testOk;
    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private string? _validation;

    public EnvironmentTag[] Environments { get; } = Enum.GetValues<EnvironmentTag>();
    public SslModeOption[] SslModes { get; } = Enum.GetValues<SslModeOption>();
    public SshAuthMethod[] SshAuths { get; } = Enum.GetValues<SshAuthMethod>();
    public string[] Colors { get; } = { "", "#4F8CFF", "#30A46C", "#8B7CF6", "#F5A524", "#E5484D", "#12A594", "#D6409F", "#8A93A3" };
    public string Title => IsNew ? "New connection" : $"Edit connection — {_original.Name}";
    public bool HasSavedPassword => !string.IsNullOrEmpty(_original.PasswordProtected) && !PasswordChanged;

    public ConnectionEditorViewModel(ConnectionProfile? p)
    {
        IsNew = p == null;
        _original = p?.Clone() ?? new ConnectionProfile { Name = "" };
        var o = _original;
        _name = o.Name; _group = o.Group; _color = o.Color ?? ""; _environment = o.Environment;
        _host = o.Host; _port = o.Port.ToString(); _database = o.Database; _username = o.Username; _savePassword = o.SavePassword;
        _sslMode = o.SslMode; _rootCertificate = o.RootCertificate; _clientCertificate = o.ClientCertificate; _clientKey = o.ClientKey;
        _sshEnabled = o.Ssh.Enabled; _sshHost = o.Ssh.Host; _sshPort = o.Ssh.Port.ToString(); _sshUser = o.Ssh.User; _sshAuth = o.Ssh.Auth; _sshKeyFile = o.Ssh.PrivateKeyFile;
        _applicationName = o.ApplicationName; _searchPath = o.SearchPath; _connectTimeout = o.ConnectTimeoutSeconds.ToString(); _statementTimeout = o.StatementTimeoutSeconds.ToString();
        _readOnly = o.ReadOnly; _showAllDatabases = o.ShowAllDatabases; _showSystemObjects = o.ShowSystemObjects; _confirmDestructive = o.ConfirmDestructive; _notes = o.Notes;
    }

    partial void OnPasswordChanged(string value) { PasswordChanged = true; OnPropertyChanged(nameof(HasSavedPassword)); }

    partial void OnUrlChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (ConnectionUri.TryParse(value, out var p, out var pw))
        {
            Host = p.Host; Port = p.Port.ToString(); Database = p.Database; Username = p.Username; SslMode = p.SslMode;
            if (pw != null) Password = pw;
            if (string.IsNullOrWhiteSpace(Name)) Name = p.Name;
            Validation = null;
        }
        else Validation = "Not a valid postgres:// URL or key=value string.";
    }

    public ConnectionProfile? Build(bool forTest)
    {
        if (!int.TryParse(Port, out var port) || port <= 0 || port > 65535) { Validation = "Port must be a number between 1 and 65535."; return null; }
        if (string.IsNullOrWhiteSpace(Host)) { Validation = "Host is required."; return null; }
        if (string.IsNullOrWhiteSpace(Username)) { Validation = "User is required."; return null; }
        int.TryParse(ConnectTimeout, out var ctimeout);
        int.TryParse(StatementTimeout, out var stimeout);
        int.TryParse(SshPort, out var sshPort);
        Validation = null;
        var p = _original.Clone();
        p.Name = string.IsNullOrWhiteSpace(Name) ? $"{Host}/{Database}" : Name.Trim();
        p.Group = string.IsNullOrWhiteSpace(Group) ? null : Group.Trim();
        p.Color = string.IsNullOrWhiteSpace(Color) ? null : Color;
        p.Environment = Environment;
        p.Host = Host.Trim(); p.Port = port; p.Database = string.IsNullOrWhiteSpace(Database) ? "postgres" : Database.Trim(); p.Username = Username.Trim();
        p.SavePassword = SavePassword;
        if (PasswordChanged) p.PasswordProtected = SavePassword ? SecretProtector.Protect(Password) : null;
        if (!SavePassword) p.PasswordProtected = null;
        p.SslMode = SslMode; p.RootCertificate = RootCertificate; p.ClientCertificate = ClientCertificate; p.ClientKey = ClientKey;
        p.Ssh = new SshSettings
        {
            Enabled = SshEnabled, Host = SshHost?.Trim() ?? "", Port = sshPort <= 0 ? 22 : sshPort, User = SshUser?.Trim() ?? "", Auth = SshAuth, PrivateKeyFile = SshKeyFile,
            SecretProtected = string.IsNullOrEmpty(SshSecret) ? _original.Ssh.SecretProtected : SecretProtector.Protect(SshSecret),
        };
        p.ApplicationName = string.IsNullOrWhiteSpace(ApplicationName) ? "DbMaster" : ApplicationName;
        p.SearchPath = string.IsNullOrWhiteSpace(SearchPath) ? null : SearchPath;
        p.ConnectTimeoutSeconds = ctimeout <= 0 ? 10 : ctimeout;
        p.StatementTimeoutSeconds = Math.Max(0, stimeout);
        p.ReadOnly = ReadOnly; p.ShowAllDatabases = ShowAllDatabases; p.ShowSystemObjects = ShowSystemObjects; p.ConfirmDestructive = ConfirmDestructive; p.Notes = Notes;
        return p;
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        var p = Build(true);
        if (p == null) return;
        IsTesting = true;
        TestResult = "Connecting…";
        TestOk = false;
        var pw = PasswordChanged ? Password : SecretProtector.Unprotect(_original.PasswordProtected);
        var sw = Stopwatch.StartNew();
        try
        {
            await using var s = await Task.Run(() => ServerSession.OpenAsync(p, pw, string.IsNullOrEmpty(SshSecret) ? null : SshSecret));
            sw.Stop();
            TestOk = true;
            var ver = s.ServerVersionText.Split(" on ")[0].Split(',')[0];
            TestResult = $"Connected in {sw.ElapsedMilliseconds} ms · {ver} · user {s.CurrentUser}{(s.IsSuperuser ? " (superuser)" : "")}";
        }
        catch (Exception ex)
        {
            TestOk = false;
            TestResult = (ex.InnerException?.Message ?? ex.Message).Trim();
        }
        finally { IsTesting = false; }
    }

    [RelayCommand]
    private void Save()
    {
        var p = Build(false);
        if (p == null) return;
        CloseRequested?.Invoke(p);
    }

    [RelayCommand] private void Cancel() => CloseRequested?.Invoke(null);

    [RelayCommand]
    private async Task BrowseAsync(string which)
    {
        var path = await Dialogs.OpenFileAsync("Choose file", ("Certificates and keys", new[] { "*.crt", "*.pem", "*.key", "*.pfx", "*.p12", "*" }));
        if (path == null) return;
        switch (which)
        {
            case "root": RootCertificate = path; break;
            case "cert": ClientCertificate = path; break;
            case "key": ClientKey = path; break;
            case "ssh": SshKeyFile = path; break;
        }
    }

    [RelayCommand] private void PickColor(string c) => Color = c;

    public static async Task<ConnectionProfile?> ShowAsync(ConnectionProfile? p)
    {
        var vm = new ConnectionEditorViewModel(p);
        var w = new Views.ConnectionDialog { DataContext = vm };
        vm.CloseRequested = result => { w.Tag = result; w.Close(result); };
        return await Dialogs.ShowAsync<ConnectionProfile>(w);
    }
}
