using Renci.SshNet;
using DbMaster.Core.Storage;

namespace DbMaster.Core.Connections;

/// <summary>Local port forward through an SSH server: 127.0.0.1:(random) -> remoteHost:remotePort.</summary>
public sealed class SshTunnel : IDisposable
{
    private readonly SshClient _client;
    private readonly ForwardedPortLocal _port;

    public int LocalPort => (int)_port.BoundPort;

    private SshTunnel(SshClient client, ForwardedPortLocal port)
    {
        _client = client;
        _port = port;
    }

    public static Task<SshTunnel> OpenAsync(SshSettings ssh, string remoteHost, int remotePort, string? secretOverride, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var secret = secretOverride ?? SecretProtector.Unprotect(ssh.SecretProtected);
            AuthenticationMethod auth = ssh.Auth == SshAuthMethod.Password
                ? new PasswordAuthenticationMethod(ssh.User, secret ?? "")
                : new PrivateKeyAuthenticationMethod(ssh.User,
                    string.IsNullOrEmpty(secret) ? new PrivateKeyFile(ssh.PrivateKeyFile!) : new PrivateKeyFile(ssh.PrivateKeyFile!, secret));
            var info = new Renci.SshNet.ConnectionInfo(ssh.Host, ssh.Port, ssh.User, auth) { Timeout = TimeSpan.FromSeconds(15) };
            var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
            try
            {
                client.Connect();
                ct.ThrowIfCancellationRequested();
                var port = new ForwardedPortLocal("127.0.0.1", 0, remoteHost, (uint)remotePort);
                client.AddForwardedPort(port);
                port.Start();
                return new SshTunnel(client, port);
            }
            catch
            {
                try { client.Disconnect(); } catch { /* ignore */ }
                client.Dispose();
                throw;
            }
        }, ct);
    }

    public void Dispose()
    {
        try { _port.Stop(); } catch { /* ignore */ }
        try { _client.Disconnect(); } catch { /* ignore */ }
        _client.Dispose();
    }
}
