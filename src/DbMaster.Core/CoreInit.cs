using System.Runtime.CompilerServices;

namespace DbMaster.Core;

internal static class CoreInit
{
    /// <summary>
    /// DbMaster splits scripts itself and sends exactly one statement per command, so Npgsql's SQL rewriting
    /// (named parameters, semicolon splitting) is disabled. All internal queries use positional $1 parameters.
    /// </summary>
    [ModuleInitializer]
    internal static void Init()
    {
        AppContext.SetSwitch("Npgsql.EnableSqlRewriting", false);
    }
}
