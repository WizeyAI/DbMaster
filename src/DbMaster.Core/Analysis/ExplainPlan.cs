using System.Globalization;
using System.Text.Json;

namespace DbMaster.Core.Analysis;

public sealed class PlanNode
{
    public string NodeType { get; set; } = "";
    public string? Relation { get; set; }
    public string? Schema { get; set; }
    public string? Alias { get; set; }
    public string? Index { get; set; }
    public string? JoinType { get; set; }
    public string? Strategy { get; set; }
    public string? ParentRelationship { get; set; }
    public string? SubplanName { get; set; }
    public double StartupCost { get; set; }
    public double TotalCost { get; set; }
    public double PlanRows { get; set; }
    public int PlanWidth { get; set; }
    public double? ActualStartup { get; set; }
    public double? ActualTotal { get; set; }
    public double? ActualRows { get; set; }
    public double Loops { get; set; } = 1;
    public bool NeverExecuted { get; set; }
    public long SharedHit { get; set; }
    public long SharedRead { get; set; }
    public long TempRead { get; set; }
    public long TempWritten { get; set; }
    public int? WorkersPlanned { get; set; }
    public int? WorkersLaunched { get; set; }
    public double? RowsRemovedByFilter { get; set; }
    /// <summary>Filter, Index Cond, Hash Cond, Join Filter, Sort Key... as label → text.</summary>
    public List<KeyValuePair<string, string>> Details { get; } = new();
    public List<PlanNode> Children { get; } = new();
    public PlanNode? Parent { get; set; }
    public int Depth { get; set; }

    // computed
    /// <summary>Total time spent in this node across all loops (ms).</summary>
    public double InclusiveMs => (ActualTotal ?? 0) * Loops;
    /// <summary>Time in this node excluding children (ms). CTE scans and init plans are approximations, as in every tool.</summary>
    public double ExclusiveMs { get; set; }
    public double ExclusivePercent { get; set; }
    public double CostPercent { get; set; }
    public double ExclusiveCost { get; set; }
    /// <summary>Actual rows divided by estimated rows (per loop). >1 = underestimated.</summary>
    public double? RowsFactor => ActualRows is double a && PlanRows > 0 ? (a == 0 && PlanRows > 0 ? 1 / Math.Max(PlanRows, 1) : a / PlanRows) : null;
    public bool IsMisestimate => RowsFactor is double f && (f > 10 || f < 0.1) && (ActualRows > 100 || PlanRows > 100) && !(f < 1 && StoppedEarly);
    /// <summary>A LIMIT (or a semi/anti join) above this node stops reading early, so fewer actual rows than estimated is expected.</summary>
    public bool StoppedEarly
    {
        get
        {
            for (var p = Parent; p != null; p = p.Parent)
                if (p.NodeType == "Limit" || p.JoinType is "Semi" or "Anti") return true;
            return false;
        }
    }

    public string Title
    {
        get
        {
            var t = NodeType;
            if (JoinType != null && NodeType.Contains("Join") || NodeType == "Nested Loop") t = (JoinType != null && JoinType != "Inner" ? JoinType + " " : "") + NodeType;
            if (Strategy != null && NodeType == "Aggregate") t = Strategy switch { "Hashed" => "HashAggregate", "Sorted" => "GroupAggregate", "Mixed" => "MixedAggregate", _ => t };
            return t;
        }
    }

    public string Target
    {
        get
        {
            var parts = new List<string>();
            if (Relation != null) parts.Add((Schema != null ? Schema + "." : "") + Relation + (Alias != null && Alias != Relation ? " " + Alias : ""));
            if (Index != null) parts.Add("using " + Index);
            if (SubplanName != null) parts.Add(SubplanName);
            return string.Join(" ", parts);
        }
    }

    public IEnumerable<PlanNode> Walk()
    {
        yield return this;
        foreach (var c in Children) foreach (var d in c.Walk()) yield return d;
    }
}

public sealed class ExplainPlan
{
    public PlanNode Root { get; set; } = new();
    public double? PlanningMs { get; set; }
    public double? ExecutionMs { get; set; }
    public bool Analyzed { get; set; }
    public List<(string Name, double Time, long Calls)> Triggers { get; } = new();
    public string Json { get; set; } = "";
    public IEnumerable<PlanNode> Nodes => Root.Walk();
    public double TotalMs => ExecutionMs ?? Root.InclusiveMs;

    private static readonly string[] DetailKeys =
    {
        "Index Cond", "Recheck Cond", "Filter", "Join Filter", "Hash Cond", "Merge Cond", "Sort Key", "Group Key", "Presorted Key", "Output",
        "Sort Method", "Sort Space Used", "Hash Buckets", "Hash Batches", "Peak Memory Usage", "Cache Key", "Cache Hits", "Cache Misses",
        "Rows Removed by Index Recheck", "Rows Removed by Join Filter", "Heap Fetches", "Exact Heap Blocks", "Lossy Heap Blocks", "Function Name",
        "CTE Name", "Partial Mode", "Scan Direction", "Command", "Conflict Resolution", "Single Copy",
    };

    public static ExplainPlan Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var top = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement[0] : doc.RootElement;
        var plan = new ExplainPlan { Json = json };
        plan.Root = ParseNode(top.GetProperty("Plan"), null, 0);
        if (top.TryGetProperty("Planning Time", out var pt)) plan.PlanningMs = pt.GetDouble();
        if (top.TryGetProperty("Execution Time", out var et)) { plan.ExecutionMs = et.GetDouble(); plan.Analyzed = true; }
        if (top.TryGetProperty("Triggers", out var trg))
            foreach (var t in trg.EnumerateArray())
                plan.Triggers.Add((t.GetProperty("Trigger Name").GetString() ?? "", t.TryGetProperty("Time", out var tt) ? tt.GetDouble() : 0, t.TryGetProperty("Calls", out var tc) ? tc.GetInt64() : 0));
        plan.Analyzed |= plan.Root.ActualTotal != null;
        Compute(plan);
        return plan;
    }

    private static PlanNode ParseNode(JsonElement e, PlanNode? parent, int depth)
    {
        string? S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Array ? string.Join(", ", v.EnumerateArray().Select(x => x.ToString())) : v.ToString()) : null;
        double? D(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        long L(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
        var n = new PlanNode
        {
            Parent = parent, Depth = depth,
            NodeType = S("Node Type") ?? "?", Relation = S("Relation Name"), Schema = S("Schema"), Alias = S("Alias"), Index = S("Index Name"),
            JoinType = S("Join Type"), Strategy = S("Strategy"), ParentRelationship = S("Parent Relationship"), SubplanName = S("Subplan Name"),
            StartupCost = D("Startup Cost") ?? 0, TotalCost = D("Total Cost") ?? 0, PlanRows = D("Plan Rows") ?? 0, PlanWidth = (int)(D("Plan Width") ?? 0),
            ActualStartup = D("Actual Startup Time"), ActualTotal = D("Actual Total Time"), ActualRows = D("Actual Rows"), Loops = D("Actual Loops") ?? 1,
            SharedHit = L("Shared Hit Blocks"), SharedRead = L("Shared Read Blocks"), TempRead = L("Temp Read Blocks"), TempWritten = L("Temp Written Blocks"),
            WorkersPlanned = (int?)D("Workers Planned"), WorkersLaunched = (int?)D("Workers Launched"), RowsRemovedByFilter = D("Rows Removed by Filter"),
        };
        if (n.Loops == 0) { n.NeverExecuted = true; n.Loops = 0; }
        if (n.Strategy != null && n.NodeType != "Aggregate") n.Details.Add(new("Strategy", n.Strategy));
        foreach (var k in DetailKeys) if (S(k) is { } v) n.Details.Add(new(k, v));
        if (n.RowsRemovedByFilter is double rr) n.Details.Add(new("Rows Removed by Filter", rr.ToString("N0", CultureInfo.InvariantCulture)));
        if (e.TryGetProperty("Plans", out var plans))
            foreach (var c in plans.EnumerateArray()) n.Children.Add(ParseNode(c, n, depth + 1));
        return n;
    }

    private static void Compute(ExplainPlan plan)
    {
        double total = Math.Max(plan.Root.InclusiveMs, 0.0001);
        double totalCost = Math.Max(plan.Root.TotalCost, 0.0001);
        foreach (var n in plan.Nodes)
        {
            // children that are InitPlans/CTEs run once and are attributed to their consumer; subtract direct children only
            var childMs = n.Children.Where(c => c.ParentRelationship != "InitPlan").Sum(c => c.InclusiveMs);
            // parallel workers: actual times are per worker average; leader + workers share the wall clock
            n.ExclusiveMs = Math.Max(0, n.InclusiveMs - childMs);
            n.ExclusivePercent = plan.Analyzed ? 100 * n.ExclusiveMs / total : 0;
            n.ExclusiveCost = Math.Max(0, n.TotalCost - n.Children.Sum(c => c.TotalCost));
            n.CostPercent = 100 * n.ExclusiveCost / totalCost;
        }
    }

    /// <summary>Renders the plan like PostgreSQL's TEXT format (without re-running the statement).</summary>
    public string ToText()
    {
        var sb = new System.Text.StringBuilder();
        void Node(PlanNode n, int level)
        {
            var pad = level == 0 ? "" : new string(' ', level * 6 - 4) + "->  ";
            if (n.SubplanName != null && level > 0) sb.Append(new string(' ', level * 6 - 4)).Append(n.SubplanName).Append('\n');
            sb.Append(pad).Append(n.Title);
            if (n.Target.Length > 0) sb.Append(" on ").Append(n.Target);
            sb.Append(CultureInfo.InvariantCulture, $"  (cost={n.StartupCost:0.00}..{n.TotalCost:0.00} rows={n.PlanRows:0} width={n.PlanWidth})");
            if (n.NeverExecuted) sb.Append(" (never executed)");
            else if (n.ActualTotal != null)
                sb.Append(CultureInfo.InvariantCulture, $" (actual time={n.ActualStartup:0.000}..{n.ActualTotal:0.000} rows={n.ActualRows:0} loops={n.Loops:0})");
            sb.Append('\n');
            var detailPad = new string(' ', level == 0 ? 2 : level * 6 + 2);
            foreach (var d in n.Details) sb.Append(detailPad).Append(d.Key).Append(": ").Append(d.Value).Append('\n');
            if (n.SharedHit + n.SharedRead + n.TempRead + n.TempWritten > 0)
            {
                sb.Append(detailPad).Append("Buffers:");
                if (n.SharedHit + n.SharedRead > 0) sb.Append(" shared").Append(n.SharedHit > 0 ? $" hit={n.SharedHit}" : "").Append(n.SharedRead > 0 ? $" read={n.SharedRead}" : "");
                if (n.TempRead + n.TempWritten > 0) sb.Append(" temp").Append(n.TempRead > 0 ? $" read={n.TempRead}" : "").Append(n.TempWritten > 0 ? $" written={n.TempWritten}" : "");
                sb.Append('\n');
            }
            foreach (var c in n.Children) Node(c, level + 1);
        }
        Node(Root, 0);
        if (PlanningMs is double p) sb.Append(CultureInfo.InvariantCulture, $"Planning Time: {p:0.000} ms\n");
        foreach (var t in Triggers) sb.Append(CultureInfo.InvariantCulture, $"Trigger {t.Name}: time={t.Time:0.000} calls={t.Calls}\n");
        if (ExecutionMs is double e) sb.Append(CultureInfo.InvariantCulture, $"Execution Time: {e:0.000} ms\n");
        return sb.ToString();
    }

    /// <summary>Stable path of a node in the tree ("0/1/0"), used to match nodes between two runs of the same query.</summary>
    public static string PathOf(PlanNode n)
    {
        var parts = new List<int>();
        for (var x = n; x.Parent != null; x = x.Parent) parts.Add(x.Parent.Children.IndexOf(x));
        parts.Reverse();
        return string.Join("/", parts);
    }

    /// <summary>One-line suggestions for the slowest / most suspicious nodes.</summary>
    public List<string> Insights()
    {
        var list = new List<string>();
        foreach (var n in Nodes.OrderByDescending(n => Analyzed ? n.ExclusiveMs : n.ExclusiveCost).Take(6))
        {
            var where = n.Target.Length > 0 ? $" on {n.Target}" : "";
            if (n.NodeType == "Seq Scan" && n.RowsRemovedByFilter is double removed && removed > 1000 && removed > (n.ActualRows ?? 0) * 10)
                list.Add($"Seq Scan{where} reads and discards {removed:N0} rows per loop: an index on the filter column(s) may help ({n.Details.FirstOrDefault(d => d.Key == "Filter").Value}).");
            if (n.IsMisestimate)
                list.Add($"{n.Title}{where}: estimated {n.PlanRows:N0} rows, got {n.ActualRows:N0} — run ANALYZE or raise the statistics target.");
            if (n.TempWritten > 0)
                list.Add($"{n.Title}{where} spilled {n.TempWritten * 8 / 1024.0:N1} MB to disk: increase work_mem for this query.");
            if (n.Details.Any(d => d.Key == "Sort Method" && d.Value.Contains("external")))
                list.Add($"Sort{where} used disk (external merge): increase work_mem.");
            if (n.NodeType == "Nested Loop" && n.Loops == 1 && n.Children.Count == 2 && n.Children[1].Loops > 10_000)
                list.Add($"Nested Loop runs its inner side {n.Children[1].Loops:N0} times: check join conditions and indexes on {n.Children[1].Target}.");
            if (n.WorkersPlanned is int wp && n.WorkersLaunched is int wl && wl < wp)
                list.Add($"{n.Title}: {wl} of {wp} parallel workers launched (max_parallel_workers may be exhausted).");
        }
        return list.Distinct().ToList();
    }
}
