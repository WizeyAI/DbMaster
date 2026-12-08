using System.Globalization;
using System.Text;
using DbMaster.Core.Catalog;
using DbMaster.Core.Sql;

namespace DbMaster.Core.Ddl;

/// <summary>SQL generation for create / alter / drop operations. Pure functions: easy to preview and to test.</summary>
public static class DdlBuilder
{
    private static string Q(string s) => Ident.Quote(s);
    private static string L(string? s) => Ident.Literal(s);
    private static string N(long v) => v.ToString(CultureInfo.InvariantCulture);
    private static string N(long? v) => v.HasValue ? N(v.Value) : "";
    /// <summary>A collation as the catalog names it ("C", "en-US-x-icu") is an identifier; one already quoted or schema-qualified is kept.</summary>
    private static string Collation(string c) => c.Contains('"') || c.Contains('.') ? c : Q(c);

    // ------------------------------------------------------------------ tables

    public static string ColumnSql(ColumnDef c, bool inlinePk)
    {
        var sb = new StringBuilder($"{Q(c.Name)} {c.Type}");
        if (!string.IsNullOrWhiteSpace(c.Collation)) sb.Append($" COLLATE {Collation(c.Collation)}");
        if (!string.IsNullOrWhiteSpace(c.Generated)) sb.Append($" GENERATED ALWAYS AS ({c.Generated}) STORED");
        else if (c.Identity is "a" or "d") sb.Append($" GENERATED {(c.Identity == "a" ? "ALWAYS" : "BY DEFAULT")} AS IDENTITY");
        else if (!string.IsNullOrWhiteSpace(c.Default)) sb.Append($" DEFAULT {c.Default}");
        if (c.NotNull && !inlinePk) sb.Append(" NOT NULL");
        if (inlinePk) sb.Append(" PRIMARY KEY");
        else if (c.Unique) sb.Append(" UNIQUE");
        return sb.ToString();
    }

    public static string ForeignKeySql(ForeignKeyDef fk)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(fk.Name)) sb.Append($"CONSTRAINT {Q(fk.Name)} ");
        sb.Append($"FOREIGN KEY ({string.Join(", ", fk.Columns.Select(Q))}) REFERENCES {fk.RefTable}");
        if (fk.RefColumns.Count > 0) sb.Append($" ({string.Join(", ", fk.RefColumns.Select(Q))})");
        if (fk.OnUpdate != "NO ACTION") sb.Append($" ON UPDATE {fk.OnUpdate}");
        if (fk.OnDelete != "NO ACTION") sb.Append($" ON DELETE {fk.OnDelete}");
        if (fk.Deferrable) sb.Append(fk.InitiallyDeferred ? " DEFERRABLE INITIALLY DEFERRED" : " DEFERRABLE");
        return sb.ToString();
    }

    public static string CreateTable(TableDef t)
    {
        var name = Ident.Qualified(t.Schema, t.Name);
        var pk = t.Columns.Where(c => c.PrimaryKey).ToList();
        bool inlinePk = pk.Count == 1 && string.IsNullOrWhiteSpace(t.PrimaryKeyName);
        var lines = t.Columns.Select(c => "    " + ColumnSql(c, inlinePk && c.PrimaryKey)).ToList();
        if (pk.Count > 0 && !inlinePk)
            lines.Add($"    {(string.IsNullOrWhiteSpace(t.PrimaryKeyName) ? "" : $"CONSTRAINT {Q(t.PrimaryKeyName)} ")}PRIMARY KEY ({string.Join(", ", pk.Select(c => Q(c.Name)))})");
        foreach (var ch in t.Checks.Where(c => !string.IsNullOrWhiteSpace(c))) lines.Add($"    CHECK ({ch})");
        foreach (var fk in t.ForeignKeys) lines.Add("    " + ForeignKeySql(fk));
        var sb = new StringBuilder($"CREATE {(t.Unlogged ? "UNLOGGED " : "")}TABLE {(t.IfNotExists ? "IF NOT EXISTS " : "")}{name} (\n");
        sb.Append(string.Join(",\n", lines)).Append("\n)");
        if (!string.IsNullOrWhiteSpace(t.PartitionBy)) sb.Append($"\nPARTITION BY {t.PartitionBy}");
        if (!string.IsNullOrWhiteSpace(t.Tablespace)) sb.Append($"\nTABLESPACE {Q(t.Tablespace)}");
        sb.Append(";\n");
        if (!string.IsNullOrWhiteSpace(t.Owner)) sb.Append($"\nALTER TABLE {name} OWNER TO {Q(t.Owner)};\n");
        if (!string.IsNullOrWhiteSpace(t.Comment)) sb.Append($"\nCOMMENT ON TABLE {name} IS {L(t.Comment)};\n");
        foreach (var c in t.Columns.Where(c => !string.IsNullOrWhiteSpace(c.Comment)))
            sb.Append($"COMMENT ON COLUMN {name}.{Q(c.Name)} IS {L(c.Comment)};\n");
        return sb.ToString();
    }

    /// <summary>ALTER statements that turn <paramref name="before"/> into <paramref name="after"/> (columns, PK, comments, rename).</summary>
    public static List<string> AlterTable(TableDef before, TableDef after)
    {
        var list = new List<string>();
        var name = Ident.Qualified(before.Schema, before.Name);
        if (after.Name != before.Name)
        {
            list.Add($"ALTER TABLE {name} RENAME TO {Q(after.Name)}");
            name = Ident.Qualified(before.Schema, after.Name);
        }
        if (after.Schema != before.Schema)
        {
            list.Add($"ALTER TABLE {name} SET SCHEMA {Q(after.Schema)}");
            name = Ident.Qualified(after.Schema, after.Name);
        }
        var oldByName = before.Columns.ToDictionary(c => c.Name);
        var kept = new HashSet<string>(after.Columns.Where(c => c.OriginalName != null).Select(c => c.OriginalName!));
        foreach (var gone in before.Columns.Where(c => !kept.Contains(c.Name)))
            list.Add($"ALTER TABLE {name} DROP COLUMN {Q(gone.Name)}");

        foreach (var c in after.Columns)
        {
            if (c.OriginalName == null || !oldByName.TryGetValue(c.OriginalName, out var o))
            {
                list.Add($"ALTER TABLE {name} ADD COLUMN {ColumnSql(c with { PrimaryKey = false }, false)}");
                if (!string.IsNullOrWhiteSpace(c.Comment)) list.Add($"COMMENT ON COLUMN {name}.{Q(c.Name)} IS {L(c.Comment)}");
                continue;
            }
            var col = Q(c.Name);
            if (c.Name != o.Name) list.Add($"ALTER TABLE {name} RENAME COLUMN {Q(o.Name)} TO {col}");
            if (!string.Equals(Norm(c.Type), Norm(o.Type), StringComparison.OrdinalIgnoreCase))
                list.Add($"ALTER TABLE {name} ALTER COLUMN {col} TYPE {c.Type} USING {col}::{c.Type}");
            if ((c.Collation ?? "") != (o.Collation ?? "") && !string.IsNullOrWhiteSpace(c.Collation))
                list.Add($"ALTER TABLE {name} ALTER COLUMN {col} TYPE {c.Type} COLLATE {Collation(c.Collation)}");
            if (c.Identity != o.Identity)
            {
                if (o.Identity != "" && c.Identity == "") list.Add($"ALTER TABLE {name} ALTER COLUMN {col} DROP IDENTITY IF EXISTS");
                else if (o.Identity == "") list.Add($"ALTER TABLE {name} ALTER COLUMN {col} ADD GENERATED {(c.Identity == "a" ? "ALWAYS" : "BY DEFAULT")} AS IDENTITY");
                else list.Add($"ALTER TABLE {name} ALTER COLUMN {col} SET GENERATED {(c.Identity == "a" ? "ALWAYS" : "BY DEFAULT")}");
            }
            if ((c.Default ?? "") != (o.Default ?? "") && c.Identity == "")
                list.Add(string.IsNullOrWhiteSpace(c.Default) ? $"ALTER TABLE {name} ALTER COLUMN {col} DROP DEFAULT" : $"ALTER TABLE {name} ALTER COLUMN {col} SET DEFAULT {c.Default}");
            if (c.NotNull != o.NotNull && !(c.PrimaryKey && !c.NotNull))
                list.Add($"ALTER TABLE {name} ALTER COLUMN {col} {(c.NotNull ? "SET" : "DROP")} NOT NULL");
            if ((c.Comment ?? "") != (o.Comment ?? ""))
                list.Add($"COMMENT ON COLUMN {name}.{col} IS {(string.IsNullOrWhiteSpace(c.Comment) ? "NULL" : L(c.Comment))}");
        }

        var oldPk = before.Columns.Where(c => c.PrimaryKey).Select(c => c.Name).ToList();
        var newPk = after.Columns.Where(c => c.PrimaryKey).Select(c => c.Name).ToList();
        var renamedOldPk = oldPk.Select(n => after.Columns.FirstOrDefault(c => c.OriginalName == n)?.Name ?? "").ToList();
        if (!renamedOldPk.SequenceEqual(newPk))
        {
            if (oldPk.Count > 0) list.Add($"ALTER TABLE {name} DROP CONSTRAINT {Q(before.PrimaryKeyName ?? before.Name + "_pkey")}");
            if (newPk.Count > 0) list.Add($"ALTER TABLE {name} ADD PRIMARY KEY ({string.Join(", ", newPk.Select(Q))})");
        }
        if ((after.Comment ?? "") != (before.Comment ?? ""))
            list.Add($"COMMENT ON TABLE {name} IS {(string.IsNullOrWhiteSpace(after.Comment) ? "NULL" : L(after.Comment))}");
        return list;
    }

    private static string Norm(string t) => t.Replace(" ", "").ToLowerInvariant() switch
    {
        "int" or "int4" => "integer", "int8" => "bigint", "int2" => "smallint", "bool" => "boolean", "varchar" => "charactervarying",
        "float8" => "doubleprecision", "float4" => "real", "timestamptz" => "timestampwithtimezone", "timestamp" => "timestampwithouttimezone",
        var x => x,
    };

    // ------------------------------------------------------------------ indexes & constraints

    public static string CreateIndex(IndexDef i)
    {
        var sb = new StringBuilder("CREATE ");
        if (i.Unique) sb.Append("UNIQUE ");
        sb.Append("INDEX ");
        if (i.Concurrently) sb.Append("CONCURRENTLY ");
        if (i.IfNotExists) sb.Append("IF NOT EXISTS ");
        if (!string.IsNullOrWhiteSpace(i.Name)) sb.Append(Q(i.Name)).Append(' ');
        sb.Append($"ON {i.Table}");
        if (i.Method != "btree") sb.Append($" USING {i.Method}");
        sb.Append($" ({string.Join(", ", i.Keys)})");
        if (i.Include.Count > 0) sb.Append($" INCLUDE ({string.Join(", ", i.Include.Select(Q))})");
        if (i.NullsNotDistinct && i.Unique) sb.Append(" NULLS NOT DISTINCT");
        if (!string.IsNullOrWhiteSpace(i.With)) sb.Append($" WITH ({i.With})");
        if (!string.IsNullOrWhiteSpace(i.Tablespace)) sb.Append($" TABLESPACE {Q(i.Tablespace)}");
        if (!string.IsNullOrWhiteSpace(i.Where)) sb.Append($" WHERE {i.Where}");
        return sb.Append(';').ToString();
    }

    public static string AddPrimaryKey(string table, string? name, IEnumerable<string> cols) =>
        $"ALTER TABLE {table} ADD {(string.IsNullOrWhiteSpace(name) ? "" : $"CONSTRAINT {Q(name)} ")}PRIMARY KEY ({string.Join(", ", cols.Select(Q))});";

    public static string AddUnique(string table, string? name, IEnumerable<string> cols, bool nullsNotDistinct = false) =>
        $"ALTER TABLE {table} ADD {(string.IsNullOrWhiteSpace(name) ? "" : $"CONSTRAINT {Q(name)} ")}UNIQUE{(nullsNotDistinct ? " NULLS NOT DISTINCT" : "")} ({string.Join(", ", cols.Select(Q))});";

    public static string AddCheck(string table, string? name, string expr, bool notValid = false) =>
        $"ALTER TABLE {table} ADD {(string.IsNullOrWhiteSpace(name) ? "" : $"CONSTRAINT {Q(name)} ")}CHECK ({expr}){(notValid ? " NOT VALID" : "")};";

    public static string AddForeignKey(string table, ForeignKeyDef fk) =>
        $"ALTER TABLE {table} ADD {ForeignKeySql(fk)}{(fk.NotValid ? " NOT VALID" : "")};";

    public static string ValidateConstraint(string table, string name) => $"ALTER TABLE {table} VALIDATE CONSTRAINT {Q(name)};";

    // ------------------------------------------------------------------ other objects

    public static string CreateSchema(string name, string? owner, string? comment, bool ifNotExists = false)
    {
        var sb = new StringBuilder($"CREATE SCHEMA {(ifNotExists ? "IF NOT EXISTS " : "")}{Q(name)}");
        if (!string.IsNullOrWhiteSpace(owner)) sb.Append($" AUTHORIZATION {Q(owner)}");
        sb.Append(';');
        if (!string.IsNullOrWhiteSpace(comment)) sb.Append($"\nCOMMENT ON SCHEMA {Q(name)} IS {L(comment)};");
        return sb.ToString();
    }

    public static string CreateDatabase(DatabaseDef d)
    {
        var opts = new List<string>();
        if (!string.IsNullOrWhiteSpace(d.Owner)) opts.Add($"OWNER = {Q(d.Owner)}");
        if (!string.IsNullOrWhiteSpace(d.Template)) opts.Add($"TEMPLATE = {Q(d.Template)}");
        if (!string.IsNullOrWhiteSpace(d.Encoding)) opts.Add($"ENCODING = {L(d.Encoding)}");
        if (!string.IsNullOrWhiteSpace(d.LocaleProvider)) opts.Add($"LOCALE_PROVIDER = {d.LocaleProvider}");
        if (!string.IsNullOrWhiteSpace(d.Collate)) opts.Add($"LC_COLLATE = {L(d.Collate)}");
        if (!string.IsNullOrWhiteSpace(d.Ctype)) opts.Add($"LC_CTYPE = {L(d.Ctype)}");
        if (!string.IsNullOrWhiteSpace(d.Tablespace)) opts.Add($"TABLESPACE = {Q(d.Tablespace)}");
        if (d.ConnectionLimit >= 0) opts.Add($"CONNECTION LIMIT = {d.ConnectionLimit}");
        var sql = $"CREATE DATABASE {Q(d.Name)}" + (opts.Count > 0 ? "\n    WITH " + string.Join("\n    ", opts) : "") + ";";
        if (!string.IsNullOrWhiteSpace(d.Comment)) sql += $"\nCOMMENT ON DATABASE {Q(d.Name)} IS {L(d.Comment)};";
        return sql;
    }

    public static string CreateRole(RoleDef r) => RoleSql("CREATE", r, null);
    public static string AlterRole(RoleDef r) => RoleSql("ALTER", r, null);

    /// <summary>
    /// ALTER ROLE listing only what differs from <paramref name="current"/>. PostgreSQL rejects an ALTER that merely
    /// mentions SUPERUSER, REPLICATION or BYPASSRLS (even as NO…) unless the executing role is a superuser, so an
    /// unchanged attribute must not appear.
    /// </summary>
    public static string AlterRole(RoleDef r, RoleDef current) => RoleSql("ALTER", r, current);

    private static string RoleSql(string verb, RoleDef r, RoleDef? cur)
    {
        var a = new List<string>();
        void Flag(bool now, bool? was, string on, string off) { if (was == null || was != now) a.Add(now ? on : off); }
        Flag(r.Login, cur?.Login, "LOGIN", "NOLOGIN");
        Flag(r.Superuser, cur?.Superuser, "SUPERUSER", "NOSUPERUSER");
        Flag(r.CreateDb, cur?.CreateDb, "CREATEDB", "NOCREATEDB");
        Flag(r.CreateRole, cur?.CreateRole, "CREATEROLE", "NOCREATEROLE");
        Flag(r.Inherit, cur?.Inherit, "INHERIT", "NOINHERIT");
        Flag(r.Replication, cur?.Replication, "REPLICATION", "NOREPLICATION");
        Flag(r.BypassRls, cur?.BypassRls, "BYPASSRLS", "NOBYPASSRLS");
        if (cur == null || cur.ConnectionLimit != r.ConnectionLimit) a.Add($"CONNECTION LIMIT {N(r.ConnectionLimit)}");
        if (!string.IsNullOrEmpty(r.Password)) a.Add($"PASSWORD {L(r.Password)}");
        var until = string.IsNullOrWhiteSpace(r.ValidUntil) ? null : r.ValidUntil.Trim();
        var wasUntil = cur == null || string.IsNullOrWhiteSpace(cur.ValidUntil) || cur.ValidUntil == "infinity" ? null : cur.ValidUntil.Trim();
        if (cur == null ? until != null : until != wasUntil) a.Add($"VALID UNTIL {L(until ?? "infinity")}");
        var sb = new StringBuilder();
        if (a.Count > 0 || verb == "CREATE") sb.Append($"{verb} ROLE {Q(r.Name)} WITH\n    {string.Join("\n    ", a)};");
        if (verb == "CREATE")
            foreach (var g in r.MemberOf.Where(g => !string.IsNullOrWhiteSpace(g))) sb.Append($"\nGRANT {Q(g)} TO {Q(r.Name)};");
        if (r.Comment != null && (cur == null || (cur.Comment ?? "") != r.Comment))
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append($"COMMENT ON ROLE {Q(r.Name)} IS {(r.Comment == "" ? "NULL" : L(r.Comment))};");
        }
        return sb.Length == 0 ? "-- Nothing changed." : sb.ToString();
    }

    public static string CreateSequence(SequenceDef s)
    {
        var sb = new StringBuilder($"CREATE SEQUENCE {Ident.Qualified(s.Schema, s.Name)}\n    AS {s.Type}\n    INCREMENT BY {N(s.Increment)}");
        sb.Append(s.Min.HasValue ? $"\n    MINVALUE {N(s.Min)}" : "\n    NO MINVALUE");
        sb.Append(s.Max.HasValue ? $"\n    MAXVALUE {N(s.Max)}" : "\n    NO MAXVALUE");
        if (s.Start.HasValue) sb.Append($"\n    START WITH {N(s.Start)}");
        sb.Append($"\n    CACHE {N(Math.Max(1, s.Cache))}\n    {(s.Cycle ? "CYCLE" : "NO CYCLE")}");
        if (!string.IsNullOrWhiteSpace(s.OwnedBy)) sb.Append($"\n    OWNED BY {s.OwnedBy}");
        return sb.Append(';').ToString();
    }

    public static string AlterSequence(SequenceDef s, long? restartWith)
    {
        var sb = new StringBuilder($"ALTER SEQUENCE {Ident.Qualified(s.Schema, s.Name)}\n    AS {s.Type}\n    INCREMENT BY {N(s.Increment)}");
        sb.Append(s.Min.HasValue ? $"\n    MINVALUE {N(s.Min)}" : "\n    NO MINVALUE");
        sb.Append(s.Max.HasValue ? $"\n    MAXVALUE {N(s.Max)}" : "\n    NO MAXVALUE");
        sb.Append($"\n    CACHE {N(Math.Max(1, s.Cache))}\n    {(s.Cycle ? "CYCLE" : "NO CYCLE")}");
        if (restartWith.HasValue) sb.Append($"\n    RESTART WITH {N(restartWith)}");
        return sb.Append(';').ToString();
    }

    public static string CreateView(string qualifiedName, string query, bool orReplace, bool materialized, string? checkOption = null, bool securityBarrier = false, bool withData = true)
    {
        var body = query.Trim().TrimEnd(';');
        if (materialized) return $"CREATE MATERIALIZED VIEW {qualifiedName} AS\n{body}\n{(withData ? "WITH DATA" : "WITH NO DATA")};";
        var sb = new StringBuilder($"CREATE {(orReplace ? "OR REPLACE " : "")}VIEW {qualifiedName}");
        if (securityBarrier) sb.Append(" WITH (security_barrier = true)");
        sb.Append(" AS\n").Append(body);
        if (!string.IsNullOrWhiteSpace(checkOption)) sb.Append($"\nWITH {checkOption} CHECK OPTION");
        return sb.Append(';').ToString();
    }

    public static string CreateEnum(string qualifiedName, IEnumerable<string> labels) =>
        $"CREATE TYPE {qualifiedName} AS ENUM (\n    {string.Join(",\n    ", labels.Select(L))}\n);";

    public static string AddEnumValue(string qualifiedType, string label, string? before = null, string? after = null) =>
        $"ALTER TYPE {qualifiedType} ADD VALUE IF NOT EXISTS {L(label)}" + (before != null ? $" BEFORE {L(before)}" : after != null ? $" AFTER {L(after)}" : "") + ";";

    public static string CreateDomain(string qualifiedName, string baseType, bool notNull, string? @default, string? check) =>
        $"CREATE DOMAIN {qualifiedName} AS {baseType}" + (@default != null ? $"\n    DEFAULT {@default}" : "") + (notNull ? "\n    NOT NULL" : "") + (string.IsNullOrWhiteSpace(check) ? "" : $"\n    CHECK ({check})") + ";";

    public static string CreateFunctionTemplate(string schema, string name, string language = "plpgsql", bool procedure = false)
    {
        var q = Ident.Qualified(schema, name);
        if (procedure)
            return $"CREATE OR REPLACE PROCEDURE {q}()\nLANGUAGE {language}\nAS $$\nBEGIN\n    -- body\nEND;\n$$;";
        return language == "sql"
            ? $"CREATE OR REPLACE FUNCTION {q}()\nRETURNS integer\nLANGUAGE sql\nSTABLE\nAS $$\n    SELECT 1\n$$;"
            : $"CREATE OR REPLACE FUNCTION {q}()\nRETURNS void\nLANGUAGE plpgsql\nAS $$\nBEGIN\n    -- body\nEND;\n$$;";
    }

    public static string CreateTrigger(TriggerDef t)
    {
        var events = string.Join(" OR ", (t.Events.Count == 0 ? new List<string> { "INSERT" } : t.Events.Distinct()).Select(e => e == "UPDATE" && t.UpdateColumns.Count > 0 ? $"UPDATE OF {string.Join(", ", t.UpdateColumns.Select(Q))}" : e));
        var sb = new StringBuilder($"CREATE {(t.OrReplace ? "OR REPLACE " : "")}TRIGGER {Q(t.Name)}\n    {t.Timing} {events}\n    ON {t.Table}\n    FOR EACH {(t.ForEachRow ? "ROW" : "STATEMENT")}");
        if (!string.IsNullOrWhiteSpace(t.When)) sb.Append($"\n    WHEN ({t.When})");
        sb.Append($"\n    EXECUTE FUNCTION {t.Function}();");
        return sb.ToString();
    }

    public static string CreatePolicy(PolicyDef p)
    {
        var sb = new StringBuilder($"CREATE POLICY {Q(p.Name)} ON {p.Table}");
        if (!p.Permissive) sb.Append("\n    AS RESTRICTIVE");
        if (p.Command != "ALL") sb.Append($"\n    FOR {p.Command}");
        if (p.Roles.Count > 0 && !(p.Roles.Count == 1 && p.Roles[0] == "PUBLIC")) sb.Append($"\n    TO {string.Join(", ", p.Roles.Select(r => r is "PUBLIC" or "CURRENT_USER" or "SESSION_USER" ? r : Q(r)))}");
        if (!string.IsNullOrWhiteSpace(p.Using)) sb.Append($"\n    USING ({p.Using})");
        if (!string.IsNullOrWhiteSpace(p.WithCheck)) sb.Append($"\n    WITH CHECK ({p.WithCheck})");
        return sb.Append(';').ToString();
    }

    public static string CreateExtension(string name, string? schema, string? version, bool cascade) =>
        $"CREATE EXTENSION IF NOT EXISTS {Q(name)}" + (schema != null ? $" SCHEMA {Q(schema)}" : "") + (version != null ? $" VERSION {L(version)}" : "") + (cascade ? " CASCADE" : "") + ";";

    // ------------------------------------------------------------------ generic operations

    /// <summary>SQL name used in ALTER/DROP/COMMENT for an object (with signature for routines, ON table for triggers...).</summary>
    public static string ObjectRef(DbObject o) => o.Kind switch
    {
        ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate or ObjectKind.WindowFunction or ObjectKind.TriggerFunction => o.Signature,
        ObjectKind.Schema or ObjectKind.Database or ObjectKind.Role or ObjectKind.Extension or ObjectKind.Tablespace or ObjectKind.EventTrigger
            or ObjectKind.Publication or ObjectKind.Subscription or ObjectKind.ForeignServer or ObjectKind.ForeignDataWrapper or ObjectKind.Language => Q(o.Name),
        ObjectKind.Index => Ident.Qualified(o.Schema, o.Name),
        _ => o.QualifiedName,
    };

    private static string ParentTable(DbObject o) => Ident.Qualified(o.Schema, o.ParentName ?? "");

    public static string KindKeyword(ObjectKind k) => k switch
    {
        ObjectKind.Table or ObjectKind.PartitionedTable => "TABLE",
        ObjectKind.View => "VIEW",
        ObjectKind.MaterializedView => "MATERIALIZED VIEW",
        ObjectKind.ForeignTable => "FOREIGN TABLE",
        ObjectKind.Function or ObjectKind.TriggerFunction or ObjectKind.WindowFunction => "FUNCTION",
        ObjectKind.Procedure => "PROCEDURE",
        ObjectKind.Aggregate => "AGGREGATE",
        ObjectKind.Enum or ObjectKind.Composite or ObjectKind.Range or ObjectKind.Type => "TYPE",
        _ => DbObject.KindSql(k),
    };

    public static string Rename(DbObject o, string newName) => o.Kind switch
    {
        ObjectKind.Column => $"ALTER TABLE {ParentTable(o)} RENAME COLUMN {Q(o.Name)} TO {Q(newName)};",
        ObjectKind.Constraint => $"ALTER TABLE {ParentTable(o)} RENAME CONSTRAINT {Q(o.Name)} TO {Q(newName)};",
        ObjectKind.Trigger => $"ALTER TRIGGER {Q(o.Name)} ON {ParentTable(o)} RENAME TO {Q(newName)};",
        ObjectKind.Policy => $"ALTER POLICY {Q(o.Name)} ON {ParentTable(o)} RENAME TO {Q(newName)};",
        ObjectKind.Index => $"ALTER INDEX {ObjectRef(o)} RENAME TO {Q(newName)};",
        ObjectKind.Rule => $"ALTER RULE {Q(o.Name)} ON {ParentTable(o)} RENAME TO {Q(newName)};",
        _ => $"ALTER {KindKeyword(o.Kind)} {ObjectRef(o)} RENAME TO {Q(newName)};",
    };

    public static string Drop(DbObject o, bool cascade, bool ifExists = true, bool concurrently = false, bool force = false)
    {
        var ie = ifExists ? "IF EXISTS " : "";
        var tail = cascade ? " CASCADE" : "";
        return o.Kind switch
        {
            ObjectKind.Column => $"ALTER TABLE {ParentTable(o)} DROP COLUMN {ie}{Q(o.Name)}{tail};",
            ObjectKind.Constraint => $"ALTER TABLE {ParentTable(o)} DROP CONSTRAINT {ie}{Q(o.Name)}{tail};",
            ObjectKind.Trigger => $"DROP TRIGGER {ie}{Q(o.Name)} ON {ParentTable(o)}{tail};",
            ObjectKind.Policy => $"DROP POLICY {ie}{Q(o.Name)} ON {ParentTable(o)};",
            ObjectKind.Rule => $"DROP RULE {ie}{Q(o.Name)} ON {ParentTable(o)}{tail};",
            ObjectKind.Index => $"DROP INDEX {(concurrently ? "CONCURRENTLY " : "")}{ie}{ObjectRef(o)}{(concurrently ? "" : tail)};",
            ObjectKind.Database => $"DROP DATABASE {ie}{Q(o.Name)}{(force ? " WITH (FORCE)" : "")};",
            ObjectKind.Role or ObjectKind.Tablespace => $"DROP {DbObject.KindSql(o.Kind)} {ie}{Q(o.Name)};",
            _ => $"DROP {KindKeyword(o.Kind)} {ie}{ObjectRef(o)}{tail};",
        };
    }

    public static string Comment(DbObject o, string? text)
    {
        var value = string.IsNullOrEmpty(text) ? "NULL" : L(text);
        return o.Kind switch
        {
            ObjectKind.Column => $"COMMENT ON COLUMN {ParentTable(o)}.{Q(o.Name)} IS {value};",
            ObjectKind.Constraint => $"COMMENT ON CONSTRAINT {Q(o.Name)} ON {ParentTable(o)} IS {value};",
            ObjectKind.Trigger => $"COMMENT ON TRIGGER {Q(o.Name)} ON {ParentTable(o)} IS {value};",
            ObjectKind.Policy => $"COMMENT ON POLICY {Q(o.Name)} ON {ParentTable(o)} IS {value};",
            ObjectKind.PartitionedTable => $"COMMENT ON TABLE {ObjectRef(o)} IS {value};",
            _ => $"COMMENT ON {KindKeyword(o.Kind)} {ObjectRef(o)} IS {value};",
        };
    }

    public static string ChangeOwner(DbObject o, string role) => $"ALTER {KindKeyword(o.Kind)} {ObjectRef(o)} OWNER TO {Q(role)};";
    public static string SetSchema(DbObject o, string schema) => $"ALTER {KindKeyword(o.Kind)} {ObjectRef(o)} SET SCHEMA {Q(schema)};";

    public static string Truncate(IEnumerable<DbObject> tables, bool restartIdentity, bool cascade) =>
        $"TRUNCATE TABLE {string.Join(", ", tables.Select(t => t.QualifiedName))}{(restartIdentity ? " RESTART IDENTITY" : "")}{(cascade ? " CASCADE" : "")};";

    public static string RefreshMaterializedView(DbObject o, bool concurrently, bool withData = true) =>
        $"REFRESH MATERIALIZED VIEW {(concurrently ? "CONCURRENTLY " : "")}{o.QualifiedName}{(withData ? "" : " WITH NO DATA")};";

    public static string SetTriggerEnabled(DbObject trigger, bool enabled) =>
        $"ALTER TABLE {ParentTable(trigger)} {(enabled ? "ENABLE" : "DISABLE")} TRIGGER {Q(trigger.Name)};";

    public static string SetRowLevelSecurity(string table, bool enable, bool force) =>
        $"ALTER TABLE {table} {(enable ? "ENABLE" : "DISABLE")} ROW LEVEL SECURITY;" + (force ? $"\nALTER TABLE {table} FORCE ROW LEVEL SECURITY;" : "");

    public static string GrantObjectType(ObjectKind k) => k switch
    {
        ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable => "TABLE",
        ObjectKind.Sequence => "SEQUENCE",
        ObjectKind.Function or ObjectKind.TriggerFunction or ObjectKind.WindowFunction or ObjectKind.Aggregate => "FUNCTION",
        ObjectKind.Procedure => "PROCEDURE",
        ObjectKind.Schema => "SCHEMA",
        ObjectKind.Database => "DATABASE",
        ObjectKind.Enum or ObjectKind.Domain or ObjectKind.Composite or ObjectKind.Range or ObjectKind.Type => "TYPE",
        ObjectKind.Tablespace => "TABLESPACE",
        ObjectKind.ForeignServer => "FOREIGN SERVER",
        ObjectKind.Language => "LANGUAGE",
        _ => DbObject.KindSql(k),
    };

    public static string[] PrivilegesFor(ObjectKind k) => GrantObjectType(k) switch
    {
        "TABLE" => new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" },
        "SEQUENCE" => new[] { "USAGE", "SELECT", "UPDATE" },
        "FUNCTION" or "PROCEDURE" => new[] { "EXECUTE" },
        "SCHEMA" => new[] { "USAGE", "CREATE" },
        "DATABASE" => new[] { "CONNECT", "CREATE", "TEMPORARY" },
        "TYPE" or "LANGUAGE" or "FOREIGN SERVER" => new[] { "USAGE" },
        "TABLESPACE" => new[] { "CREATE" },
        _ => new[] { "ALL" },
    };

    public static string Grant(DbObject o, IEnumerable<string> privileges, string grantee, bool withGrantOption, IEnumerable<string>? columns = null)
    {
        var cols = columns?.ToList();
        var privs = string.Join(", ", privileges.Select(p => cols is { Count: > 0 } ? $"{p} ({string.Join(", ", cols.Select(Q))})" : p));
        return $"GRANT {privs} ON {GrantObjectType(o.Kind)} {ObjectRef(o)} TO {GranteeSql(grantee)}{(withGrantOption ? " WITH GRANT OPTION" : "")};";
    }

    public static string Revoke(DbObject o, IEnumerable<string> privileges, string grantee, bool cascade) =>
        $"REVOKE {string.Join(", ", privileges)} ON {GrantObjectType(o.Kind)} {ObjectRef(o)} FROM {GranteeSql(grantee)}{(cascade ? " CASCADE" : "")};";

    public static string GrantAllInSchema(string schema, string objectType, IEnumerable<string> privileges, string grantee) =>
        $"GRANT {string.Join(", ", privileges)} ON ALL {objectType} IN SCHEMA {Q(schema)} TO {GranteeSql(grantee)};";

    public static string DefaultPrivileges(string schema, string? forRole, string objectType, IEnumerable<string> privileges, string grantee) =>
        $"ALTER DEFAULT PRIVILEGES{(forRole != null ? $" FOR ROLE {Q(forRole)}" : "")} IN SCHEMA {Q(schema)} GRANT {string.Join(", ", privileges)} ON {objectType} TO {GranteeSql(grantee)};";

    private static string GranteeSql(string g) => g.ToUpperInvariant() is "PUBLIC" or "CURRENT_USER" or "SESSION_USER" or "CURRENT_ROLE" ? g.ToUpperInvariant() : Q(g);
}
