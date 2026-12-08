namespace DbMaster.Core.Ddl;

public sealed record ColumnDef
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "text";
    public bool NotNull { get; init; }
    public string? Default { get; init; }
    /// <summary>"" none, "a" ALWAYS, "d" BY DEFAULT.</summary>
    public string Identity { get; init; } = "";
    /// <summary>Expression for GENERATED ALWAYS AS (...) STORED.</summary>
    public string? Generated { get; init; }
    public string? Collation { get; init; }
    public string? Comment { get; init; }
    public bool PrimaryKey { get; init; }
    public bool Unique { get; init; }
    /// <summary>Name before editing (null for new columns). Used to detect renames.</summary>
    public string? OriginalName { get; init; }
}

public sealed record ForeignKeyDef
{
    public string? Name { get; init; }
    public List<string> Columns { get; init; } = new();
    public string RefTable { get; init; } = "";
    public List<string> RefColumns { get; init; } = new();
    public string OnDelete { get; init; } = "NO ACTION";
    public string OnUpdate { get; init; } = "NO ACTION";
    public bool Deferrable { get; init; }
    public bool InitiallyDeferred { get; init; }
    public bool NotValid { get; init; }
}

public sealed record TableDef
{
    public string Schema { get; init; } = "public";
    public string Name { get; init; } = "";
    public List<ColumnDef> Columns { get; init; } = new();
    public string? PrimaryKeyName { get; init; }
    public List<string> Checks { get; init; } = new();
    public List<ForeignKeyDef> ForeignKeys { get; init; } = new();
    public string? Comment { get; init; }
    public bool Unlogged { get; init; }
    public bool IfNotExists { get; init; }
    public string? PartitionBy { get; init; }
    public string? Tablespace { get; init; }
    public string? Owner { get; init; }
}

public sealed record IndexDef
{
    public string? Name { get; init; }
    public string Table { get; init; } = "";
    /// <summary>Column names or expressions, optionally with ASC/DESC/NULLS LAST, opclass.</summary>
    public List<string> Keys { get; init; } = new();
    public List<string> Include { get; init; } = new();
    public string Method { get; init; } = "btree";
    public bool Unique { get; init; }
    public bool Concurrently { get; init; }
    public bool IfNotExists { get; init; }
    public bool NullsNotDistinct { get; init; }
    public string? Where { get; init; }
    public string? With { get; init; }
    public string? Tablespace { get; init; }
}

public sealed record SequenceDef
{
    public string Schema { get; init; } = "public";
    public string Name { get; init; } = "";
    public string Type { get; init; } = "bigint";
    public long Increment { get; init; } = 1;
    public long? Min { get; init; }
    public long? Max { get; init; }
    public long? Start { get; init; }
    public long Cache { get; init; } = 1;
    public bool Cycle { get; init; }
    public string? OwnedBy { get; init; }
}

public sealed record RoleDef
{
    public string Name { get; init; } = "";
    public bool Login { get; init; } = true;
    public string? Password { get; init; }
    public bool Superuser { get; init; }
    public bool CreateDb { get; init; }
    public bool CreateRole { get; init; }
    public bool Inherit { get; init; } = true;
    public bool Replication { get; init; }
    public bool BypassRls { get; init; }
    public int ConnectionLimit { get; init; } = -1;
    public string? ValidUntil { get; init; }
    public List<string> MemberOf { get; init; } = new();
    public string? Comment { get; init; }
}

public sealed record DatabaseDef
{
    public string Name { get; init; } = "";
    public string? Owner { get; init; }
    public string? Template { get; init; } = "template1";
    public string? Encoding { get; init; } = "UTF8";
    public string? Collate { get; init; }
    public string? Ctype { get; init; }
    public string? LocaleProvider { get; init; }
    public string? Tablespace { get; init; }
    public int ConnectionLimit { get; init; } = -1;
    public string? Comment { get; init; }
}

public sealed record TriggerDef
{
    public string Name { get; init; } = "";
    public string Table { get; init; } = "";
    public string Timing { get; init; } = "BEFORE";
    /// <summary>INSERT / UPDATE / DELETE / TRUNCATE; empty means INSERT.</summary>
    public List<string> Events { get; init; } = new();
    public List<string> UpdateColumns { get; init; } = new();
    public bool ForEachRow { get; init; } = true;
    public string Function { get; init; } = "";
    public string? When { get; init; }
    public bool OrReplace { get; init; }
}

public sealed record PolicyDef
{
    public string Name { get; init; } = "";
    public string Table { get; init; } = "";
    public bool Permissive { get; init; } = true;
    public string Command { get; init; } = "ALL";
    /// <summary>Empty means PUBLIC.</summary>
    public List<string> Roles { get; init; } = new();
    public string? Using { get; init; }
    public string? WithCheck { get; init; }
}
