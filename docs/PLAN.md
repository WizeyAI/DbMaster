# DbMaster — PostgreSQL Desktop Manager for Windows

**Status:** 1.0 — all phases delivered (C# / .NET, portable)
**Date:** 2026-10-10
**Scope:** PostgreSQL only · Windows 10/11 first · "A to Z" management · fast, never blocks, visually smooth

---

## 1. Goals and non-goals

### Goals
1. **Everything pgAdmin does, without the weight.** Cold start under a second, idle memory far below pgAdmin's Python-server-plus-browser model, an installer under ~25 MB.
2. **Never stuck.** No action can freeze the UI. Every query, export, backup and metadata load runs off the UI thread, streams results, shows progress, and can be cancelled.
3. **Comfortable to live in all day.** Keyboard-first, dark/light themes, adjustable density, good typography, multi-tab, session restore, SQL preview before any change touches the database.
4. **PostgreSQL-native depth.** Use `pg_catalog`, `pg_stat_*`, `EXPLAIN (FORMAT JSON)`, `COPY`, `LISTEN/NOTIFY`, cancel requests, partitions, RLS, logical replication, extensions. Not a generic multi-DB tool with a PG adapter.

### Non-goals (for now)
- Other database engines. (The architecture would allow it later, but every design decision is made for PostgreSQL.)
- Web/server deployment. Pure desktop app.
- macOS/Linux builds in the first release. The chosen stack makes them cheap later, but Windows is the only tested target.

---

## 2. What the famous apps do well (and what we borrow)

| App | What it does well | What we take |
|---|---|---|
| **TablePlus** | Native speed, clean UI, inline editing with pending changes and `Ctrl+S` commit, "Open anything" (`Cmd+K`), per-column filters, safe mode, editable JOIN results (v6.4) | The whole data-editing model, speed as a feature, command palette, filter bar |
| **DataGrip** | Best SQL autocomplete, schema-aware navigation, rename refactoring, "execute statement at cursor", transaction control modes, schema compare, PG 18 syntax (2026.1), MCP server for AI agents (2026.1) | Editor behaviour, completion quality, transaction modes, schema compare |
| **DBeaver** | Breadth: ER diagrams, data transfer wizard, visual explain graph (26.1), session/lock manager, mock data, many export formats, AI chat with profiles (26.2) | Admin breadth, data transfer wizard, explain graph |
| **pgAdmin 4 (v9.x)** | PG depth: dashboards, activity/locks, backup/restore/maintenance dialogs, role & privilege UI, config editor, ERD, schema diff, AI reports for security/schema/performance (9.13), server-coloured tabs (9.16) | The PG admin surface, done lightweight |
| **Beekeeper Studio / DbGate** | Lightweight, clean, quick filters, JSON viewer, tab restore, query history, pinned tabs, SSH tunnels, portable builds | Minimal UI chrome, tab restore, portability |
| **Navicat** | Data modelling, data sync/compare, scheduled backups, query builder, data generator | Schema/data compare, visual query builder |
| **Postico** | The most comfortable data editor and row-detail sidebar | Row detail view, comfort details |
| **HeidiSQL** | Tiny native binary, instant start, grid editing | Start-time budget |
| **psql** | `\d`-style quick describe, meta commands | Quick describe panel, optional psql tab |

Takeaway: the 2026 generation of tools (DataGrip 2026.1, DBeaver 26.x, pgAdmin 9.13+) all added AI assistants and MCP. We plan it as an opt-in, bring-your-own-key feature in Phase 6, never in the critical path.

---

## 3. Tech stack (decided: C# / .NET, portable)

The stack was switched from the original Tauri proposal to C#/.NET at the owner's request. The app ships as a **portable** folder: no installer, settings and data live next to the executable.

| Layer | Choice | Why |
|---|---|---|
| Runtime | **.NET 10 (LTS)**, self-contained single-file `win-x64` | No runtime to install; copy the folder and run. |
| UI | **Avalonia 12** with the Fluent theme | Native-feeling Windows UI, GPU-rendered (Skia), fast startup. Unlike WPF it also runs headless, so the UI is covered by automated tests and screenshots in CI. |
| MVVM | CommunityToolkit.Mvvm | Source-generated properties and commands, zero reflection cost. |
| PostgreSQL driver | **Npgsql 10** | Best-in-class driver: binary COPY, cancellation via cancel request, notices, LISTEN/NOTIFY, SCRAM, SSL, Kerberos/SSPI. |
| SSH tunnels | SSH.NET | Pure managed, local port forwarding. |
| Secrets | DPAPI (`ProtectedData`, CurrentUser) | Saved passwords are encrypted for the Windows user; a copied portable folder cannot be decrypted by another account. |
| SQL editor | AvaloniaEdit + TextMate SQL grammar | Syntax highlighting, folding, search/replace, rectangular selection; custom completion, error squiggles and statement highlighting. |
| Results grid | **Custom canvas-drawn grid** (`DataGridView`) | Draws only visible cells with cached text layouts; ~1 ms per frame when scrolling cached rows and ~10 ms for a full page of new rows at 1,000,000 rows. |
| Icons | Material.Icons.Avalonia | 7,000 vector icons, no image assets. |
| Local storage | JSON files (`System.Text.Json`) + JSON-lines history | No native SQLite dependency in the portable build. |
| Tests | xUnit v3, Avalonia.Headless, real PostgreSQL | Core logic against a live server; UI flows rendered headless with screenshots. |

### Portable layout

```
DbMaster\
  DbMaster.exe                 (self-contained, single file)
  DbMaster.Data\               (created on first run)
    connections.json           (passwords DPAPI-encrypted)
    settings.json
    session.json               (open tabs + unsaved editor text)
    history.jsonl
    snippets.json
    error.log
```

If the folder is read-only (for example under Program Files), data falls back to `%LOCALAPPDATA%\DbMaster`. `DBMASTER_DATA_DIR` overrides both.

## 4. Architecture

```
┌──────────────────────────── Avalonia UI (DbMaster.App) ─────────────────────────────┐
│  MainWindow · Explorer (virtualized flat tree) · Documents (kept alive) · Palette    │
│  SqlEditor (AvaloniaEdit) · DataGridView (canvas) · Dialogs · Toasts                 │
│  ViewModels (MVVM) ── never block: every database call is awaited off the UI thread  │
└──────────────▲──────────────────────────────────────────────────────▲────────────────┘
               │ async calls, CancellationToken                       │ batched row streams
┌──────────────┴──────────────────────────────────────────────────────┴────────────────┐
│  DbMaster.Core (no UI dependency, unit-tested against PostgreSQL)                     │
│  ├─ Connections   profiles · ServerSession (pooled data source per DB) · SSH · TLS    │
│  ├─ Query         QuerySession (one connection per tab) · streaming · cancel · tx     │
│  ├─ Sql           lexer · splitter · classifier · formatter · identifier quoting       │
│  ├─ Catalog       catalog reader · DDL generator · dependencies · privileges · stats  │
│  ├─ Completion    schema cache · context-aware completion (aliases, FK joins)         │
│  ├─ Editing       change sets → UPDATE/INSERT/DELETE by key, applied in a transaction │
│  ├─ Ddl           create/alter builders with SQL preview                             │
│  ├─ Transfer      CSV/TSV/JSON/SQL/XLSX writers, COPY import/export, pg_dump runner   │
│  ├─ Admin         activity · locks · statements · settings · roles · maintenance      │
│  └─ Analysis      EXPLAIN plan model · schema compare · data compare · mock data      │
└──────────────────────────────────────────────────────────────────────────────────────┘
```

### The "never stuck" rules (enforced from day one)
1. **No blocking calls on the UI thread.** Every database call is `async` and runs with a `CancellationToken`.
2. **One connection per job.** Each query tab owns a connection; the explorer, autocomplete loader, monitors and exports borrow pooled connections. A slow query never blocks browsing.
3. **Stream everything.** Rows arrive in batches and are appended to the grid while the query is still running. A configurable cap (default 100,000 rows per result) protects memory; table views page with `LIMIT/OFFSET`.
4. **Cancel is instant.** Npgsql sends a PostgreSQL cancel request on a separate socket. Verified under 1 s in tests (typically a few ms).
5. **Results in text mode.** All result columns are read in PostgreSQL's text format, so every type (including extension types, `infinity`, `NaN`, arrays, ranges) displays exactly as `psql` shows it and nothing can fail to decode.
6. **Metadata is cached and lazy.** Explorer nodes load on expand; the autocomplete snapshot loads in the background with three bulk queries per database.
7. **Documents are kept alive.** Switching tabs never rebuilds the editor or grid.

### Safety model
- Environment tags (development / testing / staging / production) with colour on tabs and the explorer, and a confirmation before any write on a production connection.
- Read-only connections (`default_transaction_read_only = on`).
- Confirmation for `DROP`, `TRUNCATE`, and `UPDATE`/`DELETE` without `WHERE`.
- SQL preview before every data edit and DDL change.
- Auto-commit or manual transaction mode per tab, with a visible transaction state and commit/rollback buttons; closing a tab with an open transaction asks first.

## 5. Performance budgets (acceptance criteria)

| Metric | Target |
|---|---|
| Cold start to interactive | < 1.0 s (warm < 0.5 s) |
| Portable package size | < 70 MB self-contained (no runtime install) |
| Idle memory (all processes) | < 120 MB |
| First rows visible | < 50 ms after the server returns the first row |
| Grid scrolling | 60 fps with 1 M rows × 50 columns resident (streamed in pages) |
| Query cancel | < 100 ms to cancel request, UI responsive throughout |
| Object tree | 100 schemas / 10 000 tables: expand < 200 ms, filter < 50 ms |
| Autocomplete | suggestions < 30 ms with 10 000 objects |
| UI thread | never blocked > 16 ms by app code |

These are measured by an automated benchmark suite from Phase 0 onwards and run in CI so regressions fail the build.

---

## 6. UX principles (the "comfortable" part)

- **Layout:** left object explorer (collapsible, `Ctrl+B`), centre tabs (editors, table views, admin pages), bottom panel (results / messages / tasks), status bar (connection, transaction state, row count, timing). All panes resizable and remembered.
- **Keyboard-first:** command palette (`Ctrl+K`: open table, run action, switch connection), `Ctrl+Enter` run statement at cursor, `Ctrl+Shift+Enter` run all, `Esc` cancel, `Ctrl+S` commit data edits, `Ctrl+T` new query tab, `Ctrl+P` go to object. Keymap presets (VS Code, DataGrip) and a keymap editor.
- **Themes:** light, dark, high-contrast, follows Windows setting; accent colour; compact/comfortable density; font family and size for editor and grid.
- **Windows-native feel:** native title bar option with Mica, native dialogs, high-DPI, single instance, `postgres://` URL association, Windows notifications when a long query finishes in the background.
- **No modal hell:** object properties open as tabs, not blocking dialogs. Dialogs that must exist always have a visible "SQL" tab.
- **Restore everything:** tabs, unsaved editor text, layout, scroll positions and filters come back after restart or crash.

---

## 7. Feature list — A to Z

### A. Connections
- Profiles with folders, colours, environment tags, notes; quick connect; paste a connection URL; import from `pgpass` / `pg_service.conf` / pgAdmin / DBeaver exports.
- SSL modes (`disable` → `verify-full`), client certificates, custom CA, Windows certificate store.
- SSH tunnels (key, password, agent), jump hosts.
- Password storage in Windows Credential Manager; "ask every time" option.
- Multiple simultaneous connections and databases; connection health indicator; auto-reconnect.
- Startup parameters (`application_name`, `search_path`, `statement_timeout`, timezone), read-only flag.

### B. Object explorer
- Servers → databases → schemas → tables, views, materialized views, foreign tables, partitions (hierarchy), sequences, functions/procedures/aggregates, triggers, event triggers, types (enum, composite, domain, range), collations, extensions, FDW servers, publications/subscriptions, roles, tablespaces, policies (RLS).
- Lazy loading, filter box per level, show/hide system objects, refresh at any node, drag-to-editor to insert names.
- Right-click actions for every object: open data, open structure, show DDL, select/insert/update script templates, rename, drop (with dependency list), truncate, comment, maintenance, copy name, copy DDL.
- Properties panel per object with tabs: Columns · Indexes · Constraints · Triggers · Policies · Partitions · Dependencies · Statistics · Permissions · DDL.

### C. SQL editor
- Monaco with PostgreSQL grammar, schema-aware autocomplete (schemas, tables, columns, aliases, functions with signatures, keywords, types, settings), hover info, go-to-definition for objects.
- Execute: all / selection / statement at cursor / to cursor; stop; execution plan button; multiple result tabs per editor; messages and notices with error line highlighting from the server's error position.
- Query parameters (`:name` / `$1` prompts), snippets with placeholders, format SQL, comment toggle, uppercase keywords option, bracket matching, multi-cursor, column selection, find/replace with regex.
- Query history (searchable, per connection, with timings), favourites, saved queries (local files or app store), autosave and crash recovery.
- Transaction toolbar (auto-commit toggle, commit, rollback), execution time, rows affected, `NOTIFY` messages panel.
- Open and run large `.sql` files without loading them into the editor (streaming script runner with per-statement error handling).

### D. Results grid
- Canvas grid: millions of rows, column resize/auto-size/reorder, freeze columns, row numbers, type-aware alignment and rendering (NULL, booleans, JSON, arrays, dates with timezone, numeric precision).
- Sort and filter client-side on loaded data; server-side sort/filter for table views.
- Copy as TSV / CSV / JSON / `INSERT` / Markdown / with headers; paste from Excel into editable grids.
- Cell viewer/editor: text, JSON (pretty, tree, validate), hex/binary, image preview, large text, XML.
- Row detail (form) view; text (`psql`-style) view; chart preview for simple numeric results (later).
- Foreign-key navigation: hover shows referenced row, click opens it.
- Export the result set (CSV/JSON/XLSX/SQL) directly from the grid.

### E. Table data browser
- Open table → grid with filter bar (per-column quick filters, raw `WHERE`, saved filters), sort by header, pagination (`LIMIT/OFFSET` and keyset where possible), estimated vs exact count, refresh, auto-refresh.
- Generated `SELECT` visible and editable.

### F. Data editing (TablePlus/Postico model)
- Inline edit, add, duplicate, delete rows; set `NULL` / `DEFAULT`; typed editors (date-time picker, boolean, enum dropdown, UUID generator, JSON editor); FK lookup picker.
- Pending changes highlighted; `Ctrl+S` shows the exact SQL, applies in one transaction; discard individual changes.
- Works on tables with a primary/unique key; falls back to `ctid` with a warning when there is none; editable query results when the source table is resolvable.

### G. Schema design (DDL)
- Dialogs with live SQL preview for: database, schema, table (columns, identity/serial, defaults, NOT NULL, PK, unique, check, FK with actions, partitioning, storage params, comments), column alter, index (method, expressions, `INCLUDE`, `WHERE`, `CONCURRENTLY`), constraint, sequence, view, materialized view, function/procedure (editor with templates), trigger, enum/domain/composite type, extension, tablespace, role, policy, publication/subscription, foreign server/table.
- Rename / drop (with `pg_depend` dependency list and `CASCADE` warning) / truncate / comment on any object.
- Apply in a transaction where PostgreSQL allows; otherwise show which statements are not transactional.

### H. Import / export / transfer
- Import CSV/TSV/JSON/JSONL/XLSX into an existing or new table: column mapping, type inference, delimiter/encoding/quote detection, preview, `COPY FROM STDIN` streaming, skip/abort on error, progress and cancel.
- Export table, query, or selection to CSV/TSV/JSON/JSONL/XLSX/SQL `INSERT`/Markdown/HTML; batch export of many tables; `COPY TO STDOUT` streaming to file.
- Copy table (schema + data) between two connections with streaming.
- Background **Tasks** panel for all long operations.

### I. Backup / restore
- `pg_dump` / `pg_dumpall` / `pg_restore` GUI: format (plain/custom/directory/tar), compression, parallel jobs, schema-only/data-only, object selection, exclusions, `--clean`, `--if-exists`, owners/privileges toggles, command preview, live log, saved presets.
- Client tools auto-detected from installed PostgreSQL or installed as an optional component; version compatibility check against the server.
- Restore with the same option depth; "restore to new database" shortcut.

### J. Server administration & monitoring
- Dashboard: connections, transactions/s, tuples in/out, cache hit ratio, database sizes, longest running query, replication lag, WAL, uptime; low-cost sampling on a dedicated connection.
- Activity: `pg_stat_activity` with filters, wait events, duration, query text; cancel/terminate backend.
- Locks: `pg_locks` with blocking tree.
- Statements: `pg_stat_statements` top queries by total/mean time, calls, rows, I/O; reset.
- Tables and indexes: scans, dead tuples, last vacuum/analyze, bloat estimates, unused/duplicate/invalid indexes, size treemap.
- Maintenance: `VACUUM` / `ANALYZE` / `REINDEX` / `CLUSTER` with options and `pg_stat_progress_*` views.
- Configuration: `pg_settings` browser with categories, search, "needs restart" flags, `ALTER SYSTEM` editing, `pg_reload_conf()`, `pg_hba_file_rules` viewer.
- Roles & privileges: role editor, membership graph, privilege matrix per schema/table/column/function, default privileges, RLS policies, ownership transfer.
- Databases and tablespaces: create/drop/rename/clone, extensions manager (available vs installed, versions, update).
- Replication: `pg_stat_replication`, slots, publications/subscriptions, standby status.
- Logs: server log viewer (`pg_ls_logdir` / `pg_read_file` when permitted, or local file for local servers) with tail and filter.

### K. Visual and analysis tools
- Visual `EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)`: tree and graph, cost/time heat, per-node details, plan comparison, saved plans.
- ER diagrams from schema or selected tables, auto-layout, notes, export PNG/SVG/PDF, click-through; design mode that generates DDL (later).
- Schema compare between two connections/schemas → diff tree and ordered migration script; data compare for tables with keys.
- Visual query builder (tables, joins, conditions → SQL).
- `LISTEN/NOTIFY` console; large-object browser; mock-data generator; pgvector-aware rendering.

### L. Productivity
- Command palette, global object search, favourites, recent objects and queries, pinned tabs, split editors, multiple windows, workspaces per connection, snippet library, keymap editor, themes, notifications.
- Optional AI assistant (bring your own key: Anthropic/OpenAI/local): natural language → SQL, explain errors, optimise a query, describe a schema. Opt-in, consent before any schema or data leaves the machine, as DataGrip 2026.1 and pgAdmin 9.13 now do.

---

## 8. Phases

Estimates assume one full-time developer working with AI assistance; two developers roughly halve the calendar time. Every phase ends with an installable build.

### Phase 0 — Foundation and risk spikes (≈ 1–2 weeks)
**Build**
- Repository scaffold: Tauri 2 + React + TS + Tailwind; Rust workspace with `dbmaster-core` (no Tauri dependency) and `src-tauri`.
- Design system: tokens, light/dark, density, fonts, icons; app shell with resizable panes, tab system, status bar, command palette shell, settings store, i18n scaffolding (English only).
- Connection profiles (CRUD, folders, colours, tags), test connection, TLS modes, Credential Manager storage, SQLite local store.
- Connect/disconnect, error surfaces, logging, crash-safe settings.
- CI: GitHub Actions building MSI/NSIS/portable; updater plumbing; benchmark harness.

**Spikes with pass/fail criteria**
1. Stream 1 M rows × 20 columns into the grid and scroll at 60 fps.
2. Object tree with 10 000 tables expands and filters within budget.
3. Cancel `SELECT pg_sleep(60)` in under 100 ms.
4. Monaco loads under 200 ms warm; autocomplete under 30 ms on 10 000 objects.
5. Glide Data Grid vs a minimal custom canvas grid: decide which one to keep.

**Exit:** install the app, add a connection, connect, see the database list. Spike numbers recorded.

### Phase 1 — Daily driver: browse and query (≈ 4 weeks)
- Object explorer with all object types (read-only), lazy loading, filters, DDL viewer, properties panel (read-only tabs).
- SQL editor with schema-aware autocomplete, run all/selection/statement-at-cursor, cancel, multiple result tabs, messages/notices, error highlighting, history, saved queries, tab restore, format SQL, snippets, find/replace.
- Results grid: streaming, sort/filter, copy formats, cell viewer, row detail, freeze/resize columns, basic CSV/JSON export.
- Table data browser: filter bar, server-side sort, pagination, estimated/exact counts, FK navigation.
- Transactions: auto-commit toggle, commit/rollback, state indicator.
- SSH tunnels.
- Command palette with "go to object"; keyboard shortcuts.

**Exit:** replaces pgAdmin/DBeaver for read and query work. All Phase 0 budgets still green.

### Phase 2 — Editing and schema design (≈ 4 weeks)
- Data editing model (Section 7.F) with SQL preview and transactional apply.
- All DDL dialogs (Section 7.G) with SQL tab; rename/drop/truncate/comment with dependency warnings.
- Basic roles: create/alter/drop, membership, grants on schemas/tables.
- Properties panel becomes editable where it makes sense (comments, defaults, NOT NULL).

**Exit:** full CRUD on data and schema without hand-writing SQL, while always showing the SQL.

### Phase 3 — Data movement, backup and restore (≈ 3 weeks)
- Import and export wizards (Section 7.H) on `COPY` streams; batch export; cross-connection table copy.
- `pg_dump` / `pg_restore` / `pg_dumpall` GUI with presets and log; client tool detection/installation; version checks.
- Streaming SQL script runner; background Tasks panel; optional psql tab.

**Exit:** can move data in and out at `COPY` speed; backups and restores no longer need pgAdmin.

### Phase 4 — Administration and monitoring (≈ 4 weeks)
- Dashboard, activity, locks, statements, table/index statistics, maintenance with progress, configuration editor, full roles & privileges matrix, RLS policies, databases/tablespaces/extensions, replication views, log viewer (Section 7.J).

**Exit:** covers pgAdmin's admin surface, each page sampling on its own connection and never blocking the rest of the app.

### Phase 5 — Visual and advanced tools (≈ 4 weeks)
- Visual explain, ER diagrams, schema compare with migration script, data compare, visual query builder, partition management, FDW, `LISTEN/NOTIFY` console, large objects, mock data (Section 7.K).

**Exit:** parity with the "advanced" tiers of DataGrip/DBeaver/Navicat for PostgreSQL work.

**Delivered:** visual EXPLAIN (tree, graph, text, JSON, run comparison, insights), ER diagram (drag, zoom, PNG/SVG), schema compare with migration script (round-trip tested), data compare with sync script and apply, visual query builder, LISTEN/NOTIFY console, mock data generator (COPY-based, FK-aware), large objects browser, partition create/attach/detach and monthly partitions, foreign server / user mapping / IMPORT FOREIGN SCHEMA forms.

### Phase 6 — Polish, productivity and release hardening (≈ 3 weeks, then ongoing)
- Workspaces, pinned/split tabs, multiple windows, global search, themes and keymap editor, snippet library with placeholders, notifications, accessibility pass (ARIA fallback for the canvas grid).
- Optional AI assistant (opt-in, bring-your-own-key).
- Performance regression suite gating releases; opt-in crash reporting; code signing; winget; stable/beta update channels; portable zip; documentation and onboarding tour.

**Exit:** 1.0 release.

**Delivered:** settings with live apply (theme, accent, density, editor and grid fonts, NULL display, safety, pg tools detection, data folder), remappable window shortcuts with conflict detection, opt-in bring-your-own-key AI assistant on the official Anthropic SDK (natural language to SQL with schema context, explain, fix last error, optimize; streaming; cached schema prefix; server-side refusal fallback), live status bar, screen-reader names for icon buttons and custom-drawn controls, resilience against unexpected UI errors (logged, app keeps running), startup-time check in the test suite, portable 1.0 build. Not done, by decision: installer, code signing, winget and update channels (portable zip only at this stage), workspaces (backlog).

**Added after 1.0:** split editor — two panes side by side or stacked, per-pane tab strips, move tabs between panes without losing editor text or results, F6 to switch panes, layout and ratio restored with the session.

### Backlog (after 1.0)
macOS/Linux builds · ARM64 Windows · plugin API · encrypted team sync of connection profiles · scheduled backups via Windows Task Scheduler · an MCP server so AI agents can use the app's connections with consent.

### Timeline summary

| Phase | Scope | Estimate | Cumulative |
|---|---|---|---|
| 0 | Foundation + spikes | 1–2 wk | 2 wk |
| 1 | Browse and query | 4 wk | 6 wk |
| 2 | Editing and DDL | 4 wk | 10 wk |
| 3 | Import/export/backup | 3 wk | 13 wk |
| 4 | Admin and monitoring | 4 wk | 17 wk |
| 5 | Visual and advanced | 4 wk | 21 wk |
| 6 | Polish and 1.0 | 3 wk | 24 wk |

A usable daily driver exists after Phase 1 (about 6 weeks). Full "A to Z" lands around 6 months for one developer.

---

## 9. Quality and testing

- **PostgreSQL matrix:** 13, 14, 15, 16, 17, 18, and 19 the week it ships (GA scheduled 29 Oct 2026). Hosted variants (RDS/Aurora, Supabase, Neon, Azure, Cloud SQL) tested for connection and catalog differences.
- **Rust core:** unit tests per module; integration tests against `testcontainers` PostgreSQL for catalog loading, DDL generation round-trips, data-edit SQL generation, COPY import/export, cancel behaviour.
- **UI:** Vitest component tests; Playwright end-to-end flows through `tauri-driver` on Windows runners (connect, run query, edit row, create table, export).
- **Performance:** Criterion benchmarks for catalog and streaming; a scripted UI benchmark for start time, grid FPS and tree expand; CI fails on regression beyond 10 %.
- **Windows:** tested on Windows 10 22H2 and Windows 11, 100 %/150 %/200 % DPI, light/dark, with and without an installed PostgreSQL.

---

## 10. Packaging and distribution

- **Portable only (current decision):** `scripts/publish-portable.ps1` (or `.sh`) produces `artifacts/DbMaster-win-x64/` with a single self-contained `DbMaster.exe` (compressed, ~50–60 MB) and a zip of the folder.
- No installer, no registry writes, no admin rights. Data lives in `DbMaster.Data` next to the exe.
- Optional later: code signing, winget manifest, MSI.
- No telemetry.

## 11. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Glide Data Grid maintenance slows (v6.0.3, ~5.4k stars, release cadence unclear) | Wrap it behind our own `ResultGrid` API; Phase 0 spike builds a minimal custom canvas grid as plan B. |
| `tokio-postgres` lacks GSSAPI/SSPI (Windows AD login) | Confirm requirement now; if needed, implement SSPI on the protocol layer or choose the .NET stack. |
| WebView2 rendering quirks or missing runtime on old Windows 10 | Bootstrapper installs the runtime; test on Win 10 22H2; keep DOM small by using canvas for grids. |
| Bundling PostgreSQL client tools inflates installer | Optional component / auto-detect installed tools. |
| Monaco size and load time | Lazy-load the editor; CodeMirror 6 as fallback. |
| Tauri 3.0 arrives mid-project | Stay on 2.x (LTS-style support continues); migrate after 1.0. |
| Rust learning curve for contributors | Core crate kept small and well-documented; UI and most features are TypeScript. |
| Canvas grids and screen readers | ARIA table fallback mode (Phase 6). |

---

## 12. Decisions taken

1. **Stack:** C# / .NET 10 with Avalonia 12 and Npgsql (owner's choice).
2. **Distribution:** portable folder, no installer for now.
3. **Grid:** custom canvas grid (built in Phase 0/1, benchmarked in tests).
4. **Editor:** AvaloniaEdit with TextMate grammar and custom completion.
5. **Delivery:** all phases, one commit per phase.

## Sources consulted

- DataGrip 2026.1 what's new: https://www.jetbrains.com/datagrip/whatsnew/2026-1/
- DBeaver 26.1 / 26.2 release notes: https://dbeaver.com/dbeaver-ultimate-26-1/ · https://dbeaver.com/dbeaver-ultimate-26-2/
- pgAdmin 4 v9.12–v9.18 announcements: https://www.pgadmin.org/news · https://www.postgresql.org/about/news/pgadmin-4-v918-released-3381/ · https://www.postgresql.org/about/news/pgadmin-4-v913-released-3253
- TablePlus changelog: https://tableplus.com/osx/changelog
- DbGate vs Beekeeper comparison: https://www.dbgate.io/alternatives/beekeeper-studio/ · https://www.dbgate.io/news/2026-08-19-database-tools-feature-comparison/
- PostgreSQL 19 schedule: https://www.postgresql.org/about/news/postgresql-19-beta-4-3386/ · https://postgresql.org/developer/roadmap
- Tauri crate versions (2.12.2 stable, 3.0.0-alpha.4): https://crates.io/crates/tauri · Tauri 2.0 announcement: https://v2.tauri.app/blog/
- tokio-postgres 0.7.18: https://crates.io/crates/tokio-postgres
- Glide Data Grid: https://github.com/glideapps/glide-data-grid · https://docs.grid.glideapps.com
- Tauri vs Electron 2026 comparisons: https://betterstack.com/community/guides/scaling-nodejs/tauri-vs-electron-vs-deno-vs-electrobun/ · https://dev.to/devtoolpicks/tauri-vs-electron-for-indie-hackers-in-2026-honest-comparison-o0e
- Monaco vs CodeMirror: https://sourcegraph.com/blog/migrating-monaco-codemirror · https://blog.repl.it/codemirror
