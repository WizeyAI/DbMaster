# DbMaster

A fast, lightweight PostgreSQL manager for Windows. Portable: unzip and run, no installer.

Built with C# / .NET 10, WPF and Npgsql. The interface follows Windows 11: the built-in WPF Windows 11 theme, made denser for a desktop tool (compact controls, 13 px text), Fluent System Icons, Segoe UI, the Windows accent colour and a classic menu bar. The SQL editor is AvalonEdit. The results grid is drawn by hand, painting only the visible cells, so it stays fast with very large results. The full plan (features, architecture, phases) is in [docs/PLAN.md](docs/PLAN.md).

## What it does

- **Browse and query:** lazy object explorer, SQL editor with schema-aware completion, streaming results grid that stays smooth with millions of rows, query history, snippets, command palette (Ctrl+K).
- **Edit data and schema:** inline grid editing saved in one transaction, table designer, create / alter / drop forms for every object type with a live SQL preview.
  - **Edit** on any object's page, or **Properties…** in its right-click menu, opens a form for name, schema, owner, tablespace and comment. Only what you change is altered, and the SQL is shown in the form before it runs.
  - Databases: owner, default tablespace (moving it), connection limit, allow connections, template, comment.
  - Tablespaces: create (location, page costs, I/O concurrency) and edit.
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
  - Partitions: a partitioned table shows "partitioned" in the explorer. Expanding it lists its partitions first, and sub-partitioned partitions expand the same way. The table's Structure › Partitions tab shows the whole tree with bounds, sub-partition keys, rows and sizes.
- **Autocomplete (Ctrl+Space):** tables, views, columns, functions, types, aliases and join conditions from your database. Objects are cached in memory, so the list opens instantly. Every minute the app checks for changes made elsewhere with one small catalog query, and reloads in the background only when something changed. You can change the interval in Settings › SQL editor.
- **Value helpers when editing (F4, Alt+Down, the button in the cell editor, or right-click › Value helper):**
  - Dates and timestamps: a calendar, time and UTC offset, Now / Today, and Unix time conversion (paste seconds or milliseconds).
  - Integer columns: Unix time ↔ date.
  - Booleans: true / false. UUIDs: generate. JSON: format or minify.
  - Any of them can set NULL.
- **Date help in SQL:** after `created_at =`, `>=` or `BETWEEN`, completion offers "Pick date and time…" (a calendar that inserts a literal), "From Unix time…", `now()`, `current_date`, and ranges like `now() - interval '7 days'`. Integer columns that look like Unix time (`created_ts`, `epoch`…) get "Pick a date as Unix time…".
- **Copy from the grid:** Ctrl+click column headers to pick columns that are not next to each other. Ctrl+click a cell instead to keep only the selected rows. Then right-click › Copy with headers, or press Ctrl+Shift+C. Copy as CSV, Markdown, HTML, JSON or INSERT works the same way.
- **Split editor:** show two tabs side by side or stacked, move tabs between panes, and keep the layout across restarts.
- **Make it yours:** light, dark or follow Windows; Windows accent colour or your own; compact density; tabs that scroll (slim bar below them) or wrap onto rows; editor and grid fonts; NULL display; safety prompts; remappable shortcuts. Every setting applies immediately.

## Run it

Download or build the portable folder, then run `DbMaster.exe`. Settings, connections (passwords encrypted with Windows DPAPI), history and open tabs are kept in `DbMaster.Data` next to the executable.

## Build

Requirements: .NET 10 SDK. The app runs on Windows 10/11.

```powershell
# run from source
dotnet run --project src/DbMaster.Wpf

# portable Windows build -> artifacts\DbMaster-win-x64\DbMaster.exe (+ .zip)
./scripts/publish-portable.ps1
```

From Linux or macOS the same portable Windows build can be produced with `./scripts/publish-portable.sh`. Only a build on Windows stamps the exe's file-properties version and icon resources; the app itself reports its version either way.

## Test

```bash
# Core integration tests use a real PostgreSQL (default: localhost, user postgres, trust auth)
export DBMASTER_TEST_PG="host=127.0.0.1 port=5432 user=postgres password=secret"
dotnet test --project tests/DbMaster.Core.Tests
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
| Copy cells / copy with headers | Ctrl+C / Ctrl+Shift+C |
| Add a column to the grid selection | Ctrl+click header (or cell) |
| Format SQL | Ctrl+Shift+F |
| Toggle comment | Ctrl+/ |
| Duplicate line / move line | Ctrl+D / Alt+Up, Alt+Down |
| Expand snippet | type trigger, then Tab |
| Find / replace | Ctrl+F / Ctrl+H in editor |
| Close tab / reopen closed tab | Ctrl+W / Ctrl+Shift+T |
| Toggle explorer | Ctrl+B |
| Query history | Ctrl+Shift+H |
| Settings | Ctrl+, |
| Split editor right / down (moves the tab when already split) | Ctrl+\ / Ctrl+Shift+\ |
| Focus other pane | F6 |

Window shortcuts can be changed in Settings › Keyboard.
