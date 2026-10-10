using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using DbMaster.Core.Completion;

namespace DbMaster.Core.Ai;

public enum AssistantTask { Ask, Explain, Fix, Optimize }

public sealed record AssistantOptions(string ApiKey, string Model = "claude-opus-5-5", string Effort = "medium", string? BaseUrl = null);

/// <summary>Schema description sent with each request. Omitted tables are reported, never dropped silently.</summary>
public sealed record SchemaContext(string Text, int Tables, int OmittedTables);

/// <summary>
/// Opt-in, bring-your-own-key SQL assistant on the Claude API. Streams text; the schema and instructions form a cached
/// prefix so follow-up questions on the same database are cheap.
/// </summary>
public sealed partial class SqlAssistant
{
    private readonly AnthropicClient _client;
    private readonly AssistantOptions _opt;

    public SqlAssistant(AssistantOptions opt)
    {
        _opt = opt;
        _client = string.IsNullOrWhiteSpace(opt.BaseUrl)
            ? new AnthropicClient { ApiKey = opt.ApiKey }
            : new AnthropicClient { ApiKey = opt.ApiKey, BaseUrl = opt.BaseUrl! };
    }

    private const string Instructions = """
You are the SQL assistant inside DbMaster, a PostgreSQL desktop manager. The user is a developer or DBA working against the database described below.

Write PostgreSQL SQL only, using the tables, columns and types that exist in the schema description. Qualify tables with their schema when it is not on the search path. If the request is ambiguous or needs something the schema does not contain, say so briefly and make a reasonable assumption rather than inventing objects.

When you return SQL, put the statement(s) in one ```sql fenced block, followed by at most a few sentences of explanation. Prefer read-only queries unless the user clearly asks to change data or schema; when a statement modifies data, say so in the explanation.
""";

    public static SchemaContext BuildSchemaContext(SchemaCache cache, int maxChars = 120_000)
    {
        var sb = new StringBuilder();
        sb.Append($"Database: {cache.Database}\nSearch path: {string.Join(", ", cache.SearchPath)}\n\n");
        var fks = cache.ForeignKeys.GroupBy(f => f.FromTable).ToDictionary(g => g.Key, g => g.ToList());
        // Tables on the search path first: those are the ones questions are usually about.
        var ordered = cache.Relations.Where(r => r.Schema is not ("pg_catalog" or "information_schema"))
            .OrderBy(r => cache.SearchPath.Contains(r.Schema) ? 0 : 1).ThenBy(r => r.Schema).ThenBy(r => r.Name).ToList();
        int included = 0;
        foreach (var r in ordered)
        {
            var t = new StringBuilder();
            t.Append($"{r.KindName} {r.Schema}.{r.Name}");
            if (!string.IsNullOrWhiteSpace(r.Comment)) t.Append($" -- {r.Comment}");
            t.Append('\n');
            foreach (var c in r.Columns) t.Append($"  {c.Name} {c.Type}\n");
            if (fks.TryGetValue(r.Oid, out var links))
                foreach (var f in links)
                    t.Append($"  FK ({string.Join(", ", f.FromColumns)}) -> {f.ToSchema}.{f.ToName} ({string.Join(", ", f.ToColumns)})\n");
            if (sb.Length + t.Length > maxChars) break;
            sb.Append(t);
            included++;
        }
        var omitted = ordered.Count - included;
        if (omitted > 0) sb.Append($"\n({omitted} more tables are not listed because the schema is large.)\n");
        return new SchemaContext(sb.ToString(), included, omitted);
    }

    public static string Prompt(AssistantTask task, string? question, string? sql, string? error) => task switch
    {
        AssistantTask.Explain => $"Explain what this query does, step by step, and point out anything surprising or risky.\n\n```sql\n{sql}\n```" + (string.IsNullOrWhiteSpace(question) ? "" : $"\n\n{question}"),
        AssistantTask.Fix => $"This statement failed. Explain the cause in a sentence and return a corrected version.\n\n```sql\n{sql}\n```\n\nError:\n{error}" + (string.IsNullOrWhiteSpace(question) ? "" : $"\n\n{question}"),
        AssistantTask.Optimize => $"Suggest how to make this query faster: a rewritten query and any indexes worth creating, with the reasoning.\n\n```sql\n{sql}\n```" + (string.IsNullOrWhiteSpace(question) ? "" : $"\n\n{question}"),
        _ => (question ?? "") + (string.IsNullOrWhiteSpace(sql) ? "" : $"\n\nCurrent editor contents for reference:\n```sql\n{sql}\n```"),
    };

    /// <summary>Streams the answer text. Throws the SDK's typed exceptions on API errors; a refusal is reported in-band.</summary>
    public async IAsyncEnumerable<string> StreamAsync(string prompt, SchemaContext schema, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var parameters = BuildParams(_opt, prompt, schema);
        string? stop = null;
        await foreach (var ev in _client.Beta.Messages.CreateStreaming(parameters, ct))
        {
            if (ev.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text))
                yield return text.Text;
            else if (ev.TryPickDelta(out var md) && md.Delta.StopReason is { } sr)
                stop = sr.ToString();
        }
        if (stop != null && stop.Contains("refusal", StringComparison.OrdinalIgnoreCase))
            yield return "\n\n(The model declined this request.)";
        else if (stop != null && stop.Contains("max_tokens", StringComparison.OrdinalIgnoreCase))
            yield return "\n\n(The answer was cut off at the length limit.)";
    }

    /// <summary>The request: frozen instructions, then the schema as a cached prefix, then the question. Server-side refusal fallback is on.</summary>
    public static MessageCreateParams BuildParams(AssistantOptions opt, string prompt, SchemaContext schema)
    {
        var _opt = opt;
        return new MessageCreateParams
        {
            Model = _opt.Model,
            MaxTokens = 16000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            OutputConfig = new BetaOutputConfig { Effort = _opt.Effort switch { "low" => Effort.Low, "high" => Effort.High, "xhigh" => Effort.Xhigh, "max" => Effort.Max, _ => Effort.Medium } },
            System = new List<BetaTextBlockParam>
            {
                new() { Text = Instructions },
                new() { Text = "Schema:\n" + schema.Text, CacheControl = new BetaCacheControlEphemeral() },
            },
            Messages = [new() { Role = Role.User, Content = prompt }],
        };
    }

    /// <summary>The first ```sql fenced block of an answer, or null.</summary>
    public static string? ExtractSql(string answer)
    {
        var m = SqlBlock().Match(answer);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    [GeneratedRegex(@"```(?:sql|postgresql|pgsql)?[ \t]*\r?\n(.*?)```", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex SqlBlock();
}
