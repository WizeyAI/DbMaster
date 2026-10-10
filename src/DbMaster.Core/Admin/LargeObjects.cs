using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using Npgsql;

namespace DbMaster.Core.Admin;

public sealed record LargeObjectInfo(uint Oid, string Owner, long? SizeBytes, string? Comment);

/// <summary>Browse, import, export and unlink large objects (pg_largeobject) using the server-side lo_* functions.</summary>
public static class LargeObjects
{
    public static async Task<List<LargeObjectInfo>> ListAsync(ServerSession server, string database, bool withSizes = true, int limit = 5000, CancellationToken ct = default)
    {
        await using var c = await server.OpenConnectionAsync(database, ct).ConfigureAwait(false);
        // lo_get on every object would read it entirely; seek to the end of each one instead.
        var size = withSizes ? "(select pg_catalog.lo_lseek64(fd, 0, 2) from (select pg_catalog.lo_open(m.oid, 262144) fd) x)" : "null::bigint";
        var sql = $"select m.oid, pg_get_userbyid(m.lomowner), {size}, obj_description(m.oid, 'pg_largeobject') from pg_largeobject_metadata m order by m.oid limit {limit}";
        await using var tx = await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var list = await Db.QueryAsync(c, sql, r => new LargeObjectInfo(r.U(0), r.S(1), r.IsDBNull(2) ? null : r.L(2), r.Str(3)), ct);
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            return list;
        }
        catch (PostgresException) when (withSizes)
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return await ListAsync(server, database, false, limit, ct);
        }
    }

    public static async Task<byte[]> ReadAsync(ServerSession server, string database, uint oid, CancellationToken ct = default)
    {
        await using var c = await server.OpenConnectionAsync(database, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand("select lo_get($1)", c);
        Db.AddArgs(cmd, new object?[] { oid });
        return (byte[])(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    public static async Task ExportAsync(ServerSession server, string database, uint oid, string path, CancellationToken ct = default) =>
        await File.WriteAllBytesAsync(path, await ReadAsync(server, database, oid, ct), ct).ConfigureAwait(false);

    public static async Task<uint> ImportAsync(ServerSession server, string database, string path, string? comment = null, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        await using var c = await server.OpenConnectionAsync(database, ct).ConfigureAwait(false);
        await using var tx = await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        uint oid;
        await using (var cmd = new NpgsqlCommand("select lo_from_bytea(0, $1)", c, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = bytes });
            oid = Convert.ToUInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }
        if (!string.IsNullOrWhiteSpace(comment))
            await using (var cmd = new NpgsqlCommand($"COMMENT ON LARGE OBJECT {oid} IS {Sql.Ident.Literal(comment)}", c, tx))
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return oid;
    }

    public static async Task UnlinkAsync(ServerSession server, string database, IEnumerable<uint> oids, CancellationToken ct = default)
    {
        await using var c = await server.OpenConnectionAsync(database, ct).ConfigureAwait(false);
        await using var tx = await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var oid in oids)
            await Db.ExecAsync(c, "select lo_unlink($1)", ct, oid);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
}
