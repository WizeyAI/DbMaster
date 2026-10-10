using DbMaster.Core.Sql;

namespace DbMaster.Core.Catalog;

public enum ObjectKind
{
    Server, Database, Schema, Table, PartitionedTable, View, MaterializedView, ForeignTable, Sequence,
    Function, Procedure, Aggregate, WindowFunction, TriggerFunction,
    Type, Domain, Enum, Composite, Range,
    Extension, Role, Tablespace, Column, Index, Constraint, Trigger, Policy, Rule,
    EventTrigger, Publication, Subscription, ForeignServer, ForeignDataWrapper, Collation, Language, Cast,
}

public sealed record DbObject(ObjectKind Kind, string Schema, string Name, uint Oid)
{
    /// <summary>Function identity arguments, e.g. "a integer, b text".</summary>
    public string? Arguments { get; init; }
    public string? Owner { get; init; }
    public string? Comment { get; init; }
    /// <summary>For child objects (column, index, trigger...): the owning table.</summary>
    public string? ParentName { get; init; }
    public uint ParentOid { get; init; }
    public string? Detail { get; init; }
    public double? EstimatedRows { get; init; }
    public bool IsPartition { get; init; }

    public string QualifiedName => string.IsNullOrEmpty(Schema) ? Ident.Quote(Name) : Ident.Qualified(Schema, Name);
    public string Signature => Arguments == null ? QualifiedName : $"{QualifiedName}({Arguments})";
    public string DisplayName => Arguments == null ? Name : $"{Name}({Arguments})";

    public bool IsRelation => Kind is ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable;
    public bool IsTableLike => Kind is ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.ForeignTable;
    public bool IsRoutine => Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate or ObjectKind.WindowFunction or ObjectKind.TriggerFunction;

    public static string KindSql(ObjectKind k) => k switch
    {
        ObjectKind.PartitionedTable => "TABLE",
        ObjectKind.MaterializedView => "MATERIALIZED VIEW",
        ObjectKind.ForeignTable => "FOREIGN TABLE",
        ObjectKind.TriggerFunction or ObjectKind.WindowFunction => "FUNCTION",
        ObjectKind.Enum or ObjectKind.Composite or ObjectKind.Range => "TYPE",
        ObjectKind.EventTrigger => "EVENT TRIGGER",
        ObjectKind.ForeignServer => "SERVER",
        ObjectKind.ForeignDataWrapper => "FOREIGN DATA WRAPPER",
        _ => k.ToString().ToUpperInvariant(),
    };
}

public sealed record PartitionInfo(string Name, string Schema, int Level, string Parent, string? Bound, bool IsPartitioned, double? EstimatedRows, long SizeBytes, string? PartitionKey, uint Oid);

public sealed record DatabaseInfo(string Name, uint Oid, string Owner, string Encoding, string Collate, string Ctype, bool AllowConnections, bool IsTemplate, string? Comment, int ConnectionLimit, string Tablespace);

public sealed record ColumnInfo
{
    public short Attnum { get; init; }
    public string Name { get; init; } = "";
    public string DataType { get; init; } = "";
    public uint TypeOid { get; init; }
    public bool NotNull { get; init; }
    public string? Default { get; init; }
    /// <summary>'a' = ALWAYS, 'd' = BY DEFAULT, '' = none.</summary>
    public string Identity { get; init; } = "";
    /// <summary>'s' = stored, 'v' = virtual (PG18), '' = none.</summary>
    public string Generated { get; init; } = "";
    public string? Collation { get; init; }
    public string? Comment { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsForeignKey { get; init; }
    public string? EnumValues { get; init; }
    public string? Storage { get; init; }
    public int? StatsTarget { get; init; }
}

public sealed record IndexInfo(string Name, uint Oid, string Definition, bool IsUnique, bool IsPrimary, bool IsValid, string Method, long SizeBytes, string Columns, string? Comment, bool IsConstraint, long Scans);

public sealed record ConstraintInfo(string Name, uint Oid, char Type, string Definition, string Columns, string? RefTable, string? RefColumns, string? Comment, bool Validated, bool Deferrable)
{
    public string TypeName => Type switch
    {
        'p' => "PRIMARY KEY", 'u' => "UNIQUE", 'f' => "FOREIGN KEY", 'c' => "CHECK", 'x' => "EXCLUDE", 't' => "TRIGGER", 'n' => "NOT NULL", _ => Type.ToString(),
    };
}

public sealed record TriggerInfo(string Name, uint Oid, string Definition, bool Enabled, string Function, string Timing, string Events, string? Comment);

public sealed record PolicyInfo(string Name, string Command, bool Permissive, string Roles, string? Using, string? WithCheck);

public sealed record DependencyInfo(string Direction, string ObjectType, string Identity, string DepType);

public sealed record PrivilegeInfo(string Grantee, string Grantor, string Privilege, bool Grantable, string? Column = null);

public sealed record ForeignKeyLink(uint FromTable, string[] FromColumns, uint ToTable, string ToSchema, string ToName, string[] ToColumns, string ConstraintName);

public sealed record KeyValueRow(string Key, string? Value);
