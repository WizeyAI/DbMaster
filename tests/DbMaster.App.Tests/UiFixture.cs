using DbMaster.App.Services;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.App.Tests;

/// <summary>Creates a throwaway database with a sample schema and an app data folder for UI flow tests.</summary>
public static class UiFixture
{
    private static readonly object Gate = new();
    private static ConnectionProfile? _profile;
    private static string? _dataDir;
    public static string? SkipReason { get; private set; }

    /// <summary>
    /// Points the app services back at the fixture's data folder. A test that initialised an empty folder must call
    /// this: outside Windows the saved password is encrypted with a key file in the data folder, so a different
    /// folder cannot decrypt it and every later connection would prompt for a password instead.
    /// </summary>
    public static void Reset()
    {
        lock (Gate)
        {
            if (_dataDir == null || _profile == null) return;
            if (DbMaster.Core.Storage.AppPaths.DataDir != _dataDir) AppServices.InitForTests(_dataDir);
            if (!AppServices.Connections.Profiles.Any(x => x.Id == _profile.Id)) AppServices.Connections.Upsert(_profile);
        }
    }

    public const string Schema = """
create schema shop;
create type shop.order_status as enum ('new', 'paid', 'shipped');
create table shop.customers (id bigint generated always as identity primary key, email text not null unique, name text not null, created_at timestamptz not null default now(), meta jsonb);
comment on table shop.customers is 'People who buy things';
create table shop.orders (id serial primary key, customer_id bigint not null references shop.customers(id), status shop.order_status not null default 'new', total numeric(12,2), note text);
create index orders_customer_idx on shop.orders(customer_id);
create view shop.order_summary as select c.name, count(o.id) as orders, sum(o.total) as total from shop.customers c left join shop.orders o on o.customer_id = c.id group by c.name;
create function shop.add(a int, b int) returns int language sql immutable as $$ select a + b $$;
insert into shop.customers (email, name, meta) select 'user' || g || '@example.com', 'Customer ' || g, jsonb_build_object('tier', g % 3) from generate_series(1, 2500) g;
insert into shop.orders (customer_id, status, total, note) select 1 + (g % 2500), (array['new','paid','shipped'])[1 + g % 3]::shop.order_status, round((random() * 500)::numeric, 2), case when g % 5 = 0 then null else 'note ' || g end from generate_series(1, 20000) g;
analyze;
""";

    public static ConnectionProfile? Profile()
    {
        lock (Gate)
        {
            if (_profile != null || SkipReason != null) return _profile;
            var dir = Path.Combine(Path.GetTempPath(), "dbmaster-ui-tests-" + Environment.ProcessId);
            AppServices.InitForTests(dir);
            _dataDir = dir;
            var spec = Environment.GetEnvironmentVariable("DBMASTER_TEST_PG") ?? "host=127.0.0.1 port=5432 user=postgres dbname=postgres";
            ConnectionUri.TryParse(spec, out var p, out var pw);
            p.SslMode = SslModeOption.Disable;
            var db = "dbm_ui_" + Environment.ProcessId;
            try
            {
                var cs = new NpgsqlConnectionStringBuilder { Host = p.Host, Port = p.Port, Username = p.Username, Password = pw, Database = "postgres", SslMode = SslMode.Disable, Pooling = false }.ConnectionString;
                using (var c = new NpgsqlConnection(cs))
                {
                    c.Open();
                    new NpgsqlCommand($"DROP DATABASE IF EXISTS {db} WITH (FORCE)", c).ExecuteNonQuery();
                    new NpgsqlCommand($"CREATE DATABASE {db}", c).ExecuteNonQuery();
                }
                var cs2 = new NpgsqlConnectionStringBuilder(cs) { Database = db }.ConnectionString;
                using (var c = new NpgsqlConnection(cs2))
                {
                    c.Open();
                    foreach (var st in SqlSplitter.Split(Schema)) new NpgsqlCommand(st.Text, c).ExecuteNonQuery();
                }
                p.Name = "Local test";
                p.Database = db;
                p.Environment = EnvironmentTag.Development;
                p.PasswordProtected = DbMaster.Core.Storage.SecretProtector.Protect(pw);
                AppServices.Connections.Profiles.Clear();
                AppServices.Connections.Upsert(p);
                _profile = p;
            }
            catch (Exception ex)
            {
                SkipReason = "PostgreSQL not available: " + ex.Message;
            }
            return _profile;
        }
    }
}
