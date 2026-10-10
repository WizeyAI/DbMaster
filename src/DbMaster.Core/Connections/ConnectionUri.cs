using System.Web;

namespace DbMaster.Core.Connections;

/// <summary>Parses postgres:// / postgresql:// URLs and libpq key=value strings into a profile.</summary>
public static class ConnectionUri
{
    public static bool TryParse(string text, out ConnectionProfile profile, out string? password)
    {
        profile = new ConnectionProfile();
        password = null;
        text = text.Trim();
        try
        {
            if (text.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            {
                var uri = new Uri(text);
                profile.Host = string.IsNullOrEmpty(uri.Host) ? "localhost" : uri.Host.Trim('[', ']');
                if (uri.Port > 0) profile.Port = uri.Port;
                if (!string.IsNullOrEmpty(uri.UserInfo))
                {
                    var parts = uri.UserInfo.Split(':', 2);
                    profile.Username = Uri.UnescapeDataString(parts[0]);
                    if (parts.Length > 1) password = Uri.UnescapeDataString(parts[1]);
                }
                var db = uri.AbsolutePath.Trim('/');
                if (db.Length > 0) profile.Database = Uri.UnescapeDataString(db);
                var q = HttpUtility.ParseQueryString(uri.Query);
                ApplyOption(profile, "sslmode", q["sslmode"]);
                ApplyOption(profile, "application_name", q["application_name"]);
                ApplyOption(profile, "connect_timeout", q["connect_timeout"]);
                profile.Name = $"{profile.Host}/{profile.Database}";
                return true;
            }

            if (text.Contains('='))
            {
                foreach (var kv in SplitKeyValues(text))
                {
                    switch (kv.Key.ToLowerInvariant())
                    {
                        case "host": case "server": profile.Host = kv.Value; break;
                        case "port": profile.Port = int.Parse(kv.Value); break;
                        case "dbname": case "database": profile.Database = kv.Value; break;
                        case "user": case "username": case "user id": profile.Username = kv.Value; break;
                        case "password": password = kv.Value; break;
                        default: ApplyOption(profile, kv.Key.ToLowerInvariant(), kv.Value); break;
                    }
                }
                profile.Name = $"{profile.Host}/{profile.Database}";
                return true;
            }
        }
        catch
        {
            return false;
        }
        return false;
    }

    private static void ApplyOption(ConnectionProfile p, string key, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        switch (key)
        {
            case "sslmode":
                p.SslMode = value.ToLowerInvariant() switch
                {
                    "disable" => SslModeOption.Disable,
                    "allow" => SslModeOption.Allow,
                    "require" => SslModeOption.Require,
                    "verify-ca" => SslModeOption.VerifyCA,
                    "verify-full" => SslModeOption.VerifyFull,
                    _ => SslModeOption.Prefer,
                };
                break;
            case "application_name": p.ApplicationName = value; break;
            case "connect_timeout": p.ConnectTimeoutSeconds = int.Parse(value); break;
        }
    }

    private static IEnumerable<KeyValuePair<string, string>> SplitKeyValues(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ';')) i++;
            int ks = i;
            while (i < s.Length && s[i] != '=') i++;
            if (i >= s.Length) yield break;
            var key = s[ks..i].Trim();
            i++;
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            string value;
            if (i < s.Length && s[i] == '\'')
            {
                i++;
                var sb = new System.Text.StringBuilder();
                while (i < s.Length && s[i] != '\'')
                {
                    if (s[i] == '\\' && i + 1 < s.Length) i++;
                    sb.Append(s[i++]);
                }
                i++;
                value = sb.ToString();
            }
            else
            {
                int vs = i;
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != ';') i++;
                value = s[vs..i];
            }
            yield return new(key, value);
        }
    }
}
