using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace DbMaster.Core;

internal static class CoreInit
{
    /// <summary>
    /// DbMaster splits scripts itself and sends exactly one statement per command, so Npgsql's SQL rewriting
    /// (named parameters, semicolon splitting) is disabled. All internal queries use positional $1 parameters.
    /// </summary>
    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255", Justification = "The switch must be set before Npgsql builds its first data source, whichever host (app, tests, tools) loads this library first.")]
    internal static void Init()
    {
        AppContext.SetSwitch("Npgsql.EnableSqlRewriting", false);
    }
}
