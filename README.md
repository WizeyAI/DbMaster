# DbMaster

A fast, lightweight PostgreSQL manager for Windows. Portable: unzip and run, no installer.

Built with C# / .NET 10, Avalonia 12 and Npgsql. The full plan (features, architecture, phases) is in [docs/PLAN.md](docs/PLAN.md).

## What it does

- **Browse and query:** lazy object explorer, SQL editor with schema-aware completion, streaming results grid that stays smooth with millions of rows, query history, snippets, command palette (Ctrl+K).
- **Edit data and schema:** inline grid editing saved in one transaction, table designer, create / alter / drop forms for every object type with a live SQL preview.
- **Move data:** import CSV/JSON/Excel with column mapping, export to CSV/JSON/Excel/SQL/Markdown/HTML/XML, copy tables between databases, backup and restore through pg_dump / pg_restore, run large script files.
- **Administer:** live server dashboard, sessions and locks (cancel / terminate), top statements, table and index health, vacuum / analyze / reindex, configuration editor, roles and privileges, replication, server logs.
- **Visual and advanced tools:**
  - Visual EXPLAIN: heat-coloured plan tree and graph, node details, insights, side-by-side comparison of runs.
  - ER diagrams with drag, zoom, PNG and SVG export.
  - Schema compare with an ordered migration script.
  - Data compare by key with a sync script or one-click synchronize.
  - Visual query builder with automatic joins along foreign keys.
  - LISTEN / NOTIFY console, mock data generator, large object browser.
  - Partition management and foreign data (servers, user mappings, IMPORT FOREIGN SCHEMA).

## Run it

Download or build the portable folder, then run `DbMaster.exe`. Settings, connections (passwords encrypted with Windows DPAPI), history and open tabs are kept in `DbMaster.Data` next to the executable.

## Build

Requirements: .NET 10 SDK.

```powershell
# run from source
dotnet run --project src/DbMaster.App

# portable Windows build -> artifacts\DbMaster-win-x64\DbMaster.exe (+ .zip)
./scripts/publish-portable.ps1
```

From Linux or macOS the same portable Windows build can be produced with `./scripts/publish-portable.sh`.

## Test

```bash
# Integration and UI tests use a real PostgreSQL (default: localhost, user postgres, trust auth)
export DBMASTER_TEST_PG="host=127.0.0.1 port=5432 user=postgres password=secret"
dotnet test

# Save UI screenshots from the headless UI tests
DBMASTER_SCREENSHOTS=./screenshots dotnet test
```

## Keyboard

| Action | Keys |
|---|---|
| Go to anything (tables, views, functions, commands) | Ctrl+K |
| New query tab | Ctrl+T |
| Run statement at cursor / selection | Ctrl+Enter |
| Run whole script | Ctrl+Shift+Enter or F5 |
| Cancel running query | Shift+Esc |
| Explain | Ctrl+E |
| Autocomplete | Ctrl+Space |
| Format SQL | Ctrl+Shift+F |
| Toggle comment | Ctrl+/ |
| Duplicate line / move line | Ctrl+D / Alt+Up, Alt+Down |
| Expand snippet | type trigger, then Tab |
| Find / replace | Ctrl+F / Ctrl+H in editor |
| Close tab / reopen closed tab | Ctrl+W / Ctrl+Shift+T |
| Toggle explorer | Ctrl+B |
| Query history | Ctrl+H |
