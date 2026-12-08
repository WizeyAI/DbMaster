namespace DbMaster.Core.Connections;

public enum EnvironmentTag { None, Development, Testing, Staging, Production }

public enum SslModeOption { Disable, Allow, Prefer, Require, VerifyCA, VerifyFull }

public enum SshAuthMethod { Password, PrivateKey }

public sealed class SshSettings
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    public SshAuthMethod Auth { get; set; } = SshAuthMethod.PrivateKey;
    public string? PrivateKeyFile { get; set; }
    /// <summary>Encrypted SSH password or key passphrase.</summary>
    public string? SecretProtected { get; set; }

    public SshSettings Clone() => (SshSettings)MemberwiseClone();
}

public sealed class ConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New connection";
    public string? Group { get; set; }
    /// <summary>Hex colour such as #3B82F6, shown on tabs and the explorer.</summary>
    public string? Color { get; set; }
    public EnvironmentTag Environment { get; set; }

    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5432;
    public string Database { get; set; } = "postgres";
    public string Username { get; set; } = "postgres";
    public bool SavePassword { get; set; } = true;
    public string? PasswordProtected { get; set; }

    public SslModeOption SslMode { get; set; } = SslModeOption.Prefer;
    public string? RootCertificate { get; set; }
    public string? ClientCertificate { get; set; }
    public string? ClientKey { get; set; }

    public string ApplicationName { get; set; } = "DbMaster";
    public string? SearchPath { get; set; }
    public int ConnectTimeoutSeconds { get; set; } = 10;
    /// <summary>0 = no limit.</summary>
    public int StatementTimeoutSeconds { get; set; }
    public bool ReadOnly { get; set; }
    public bool ShowAllDatabases { get; set; } = true;
    public bool ShowSystemObjects { get; set; }
    /// <summary>Confirm destructive statements (DROP, TRUNCATE, DELETE/UPDATE without WHERE) before running.</summary>
    public bool ConfirmDestructive { get; set; } = true;

    public SshSettings Ssh { get; set; } = new();
    public string? Notes { get; set; }
    public DateTime? LastUsedUtc { get; set; }

    public bool IsProduction => Environment == EnvironmentTag.Production;

    public ConnectionProfile Clone()
    {
        var c = (ConnectionProfile)MemberwiseClone();
        c.Ssh = Ssh.Clone();
        return c;
    }

    public string Describe() => $"{Username}@{Host}:{Port}/{Database}";
}
