# DbMaster — PostgreSQL Desktop Manager for Windows

**Status:** Proposal for confirmation (no code written yet)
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

## 3. Recommended tech stack

### Primary recommendation: **Tauri 2 + Rust core + React/TypeScript UI**

| Layer | Choice (version as of Oct 2026) | Why |
|---|---|---|
| App shell | **Tauri 2.12** (stable; 3.0 is alpha, migrate later) | ~3–15 MB binaries, ~40–100 MB idle RAM, sub-second start, uses the WebView2 runtime that ships with Windows 11 / most Windows 10. MSI + NSIS installers, auto-updater, sidecars built in. |
| Core engine | **Rust** (stable), `tokio` | All I/O async and off the UI thread by construction. Cancellation, streaming and backpressure are natural. |
| PostgreSQL driver | **`tokio-postgres` 0.7.18** + `tokio-postgres-rustls` (TLS, Windows cert store via `rustls-native-certs`) + `deadpool-postgres` (pooling) | Native async protocol, `CancelToken` for instant query cancel, `COPY` in/out streaming, `LISTEN/NOTIFY`, SCRAM-SHA-256, binary/text formats. |
| SQL parsing | `sqlparser` (pure Rust, PostgreSQL dialect) for statement splitting and statement-type detection; `pg_query` (real PG parser) as an optional upgrade | Correct splitting of `$$` bodies, warnings for `DELETE`/`UPDATE` without `WHERE`. |
| SSH tunnels | `russh` (pure Rust); fallback to Windows' built-in `ssh.exe` | No OpenSSL/C build pain on Windows. |
| Secrets | `keyring` crate → **Windows Credential Manager** | Passwords never in plain files. |
| Local app data | `rusqlite` (SQLite) | Connection profiles, query history, snippets, saved queries, settings. |
| UI framework | **React 19 + TypeScript + Vite** | Largest ecosystem for the two hard widgets below. |
| Styling | **Tailwind CSS v4 + Radix UI primitives (shadcn/ui)**, Lucide icons, Inter + JetBrains Mono bundled | Polished, accessible, themeable, dark/light, density switch. |
| State | Zustand (+ Immer) | Small, fast, no boilerplate. |
| SQL editor | **Monaco Editor** (custom PostgreSQL language + completion provider) | VS Code feel: multi-cursor, find/replace, folding, minimap, snippets. (CodeMirror 6 is the lighter fallback if load time is an issue.) |
| Results grid | **Glide Data Grid 6.x** (canvas-rendered, MIT) wrapped behind our own `ResultGrid` component | Canvas rendering scrolls millions of rows at 60 fps. The wrapper lets us swap to a custom canvas grid if needed. |
| Diagrams | React Flow (xyflow) + ELK auto-layout | ER diagrams, visual explain, query builder. |
| Formatting | `sql-formatter` (postgresql dialect) | Format SQL. |
| Backup/restore | `pg_dump` / `pg_restore` / `pg_dumpall` / `psql` as Tauri **sidecars** (bundled optional component, or auto-detected from an installed PostgreSQL) | Same approach as pgAdmin; version-checked against the server. |
| Testing | `cargo test` + `testcontainers` (PG 13–19), Vitest, Playwright via `tauri-driver`, Criterion benchmarks | Real PG versions in CI. |
| CI / packaging | GitHub Actions (`windows-latest`) → MSI (WiX) + NSIS `.exe` + portable zip; code signing (Azure Trusted Signing); winget manifest | SmartScreen-clean installs, auto-update channels. |

### Why not the alternatives

| | **Tauri 2 + Rust + React** (recommended) | .NET 9 + WPF/Avalonia + Npgsql | Electron + Node + React | C++ + Qt |
|---|---|---|---|---|
| Cold start | ~0.3–0.6 s | ~0.5–1 s (ReadyToRun) | ~1–2 s | ~0.2 s |
| Idle RAM | ~40–100 MB | ~60–120 MB | ~150–300 MB | ~30–60 MB |
| Installer | 5–15 MB (+ WebView2 bootstrapper) | 60–90 MB self-contained | 80–120 MB | 20–40 MB |
| UI polish per hour of work | High | Medium (grids need 3rd-party or custom code) | High | Low |
| PG driver | `tokio-postgres`: good; **no GSSAPI/SSPI** | **Npgsql**: best-in-class, has Windows integrated auth | `pg`: good | `libpq`: complete |
| Non-blocking model | Native to Rust async | Good (async/await) | Worker threads needed | Threads |
| macOS/Linux later | Cheap | Avalonia only | Cheap | Medium |
| Main risk | WebView2 quirks; Rust learning curve | Data-grid performance, heavier payload | "Heavy" perception, memory | Development speed |

**Decision rule:** Tauri wins on weight, start time and UI polish. The one place .NET/Npgsql is clearly better is Windows integrated authentication (Kerberos/SSPI). If your users must log in to PostgreSQL with Active Directory accounts, say so now; that would tip the recommendation to .NET + Avalonia.

---

## 4. Architecture

```
┌──────────────────────────────── Tauri window (WebView2) ────────────────────────────────┐
│  React UI: shell · object explorer · Monaco editors · canvas grids · dialogs · panels    │
│  Zustand stores · Web Worker for autocomplete index · no blocking calls                  │
└───────────────▲──────────────────────────────────────────────────────▲───────────────────┘
                │ Tauri commands (async, cancellable)                  │ Tauri Channels (streamed rows,
                │                                                      │ progress, notices, NOTIFY)
┌───────────────┴──────────────────────────────────────────────────────┴───────────────────┐
│  Rust core (crate `dbmaster-core`, no Tauri dependency, unit-testable)                   │
│  ├─ ConnectionManager   profiles · pools · TLS · SSH tunnel · reconnect · keepalive       │
│  ├─ QueryRunner         per-tab connection · streaming · cancel token · tx state         │
│  ├─ Catalog             pg_catalog loader · cache · invalidation · DDL generator          │
│  ├─ DataEditor          change-set → SQL (UPDATE/INSERT/DELETE by PK) · preview · apply  │
│  ├─ Transfer            COPY import/export · file formats · cross-connection copy        │
│  ├─ Admin               stats sampling · activity · locks · settings · roles · maint.    │
│  ├─ Tools               pg_dump/pg_restore/psql process supervision (sidecars)           │
│  └─ LocalStore          SQLite (history, snippets, profiles) · Credential Manager        │
└──────────────────────────────────────────────────────────────────────────────────────────┘
```

### The "never stuck" rules (enforced from day one)
1. **No synchronous IPC.** Every Tauri command is `async`; every long command accepts a cancel token and reports progress.
2. **One connection per job.** Each query tab owns a connection. Object explorer/metadata has its own. Monitoring has its own. Exports run on pool connections. A slow query never blocks browsing.
3. **Stream everything.** Rows go to the UI through a Tauri Channel in batches (~500 rows). The grid paints the first batch while the rest streams. Configurable in-memory cap (default 50k rows) with "load more" / "export all to file" instead of loading everything.
4. **Cancel is instant.** `CancelToken` sends a `CancelRequest` on a fresh socket, so it works even while the connection is busy. Target: under 100 ms from click to server cancel.
5. **Big values are lazy.** Cells over 10 KB are truncated in the grid and fetched in full only when opened in the cell viewer. `bytea` shows a hex/image preview.
6. **Metadata is cached and lazy.** Tree nodes load on expand. Autocomplete index is built in a Web Worker from the cache. Invalidated when DDL is executed through the app, or on manual refresh.
7. **Timeouts everywhere.** Connect timeout 10 s, TCP keepalives, optional `statement_timeout` per connection, automatic reconnect when a connection drops outside a transaction.
8. **Watchdog.** Any command running over 2 s automatically surfaces a progress indicator with a cancel button.

### Safety model
- Connection **environment tags** (dev / staging / production) with colour on tabs and tree (pgAdmin 9.16-style), and a confirmation on destructive statements against production.
- **Read-only connections** (`default_transaction_read_only = on`) toggled per connection.
- **SQL preview before apply** on every dialog and every data edit. The app never runs a change you have not seen.
- Warnings for `UPDATE`/`DELETE` without `WHERE`, `DROP ... CASCADE`, `TRUNCATE`.
- Auto `LIMIT` when browsing tables (default 1 000 rows, adjustable), exact row counts only on demand (`reltuples` estimate shown by default).
- Transaction modes: auto-commit, manual (`BEGIN` on first statement, explicit commit/rollback buttons), and a visible transaction-state indicator.

---

## 5. Performance budgets (acceptance criteria)

| Metric | Target |
|---|---|
| Cold start to interactive | < 1.0 s (warm < 0.5 s) |
| Installer size | < 25 MB without PostgreSQL client tools |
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

### Phase 6 — Polish, productivity and release hardening (≈ 3 weeks, then ongoing)
- Workspaces, pinned/split tabs, multiple windows, global search, themes and keymap editor, snippet library with placeholders, notifications, accessibility pass (ARIA fallback for the canvas grid).
- Optional AI assistant (opt-in, bring-your-own-key).
- Performance regression suite gating releases; opt-in crash reporting; code signing; winget; stable/beta update channels; portable zip; documentation and onboarding tour.

**Exit:** 1.0 release.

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

- Installers: MSI (per-user, WiX) and NSIS `.exe` (with WebView2 evergreen bootstrapper), plus a portable zip.
- Optional component: PostgreSQL client tools (`pg_dump`, `pg_restore`, `psql`) so the base installer stays small.
- Code signing via Azure Trusted Signing to avoid SmartScreen warnings; winget manifest; in-app auto-update with stable and beta channels.
- No telemetry by default; opt-in crash reports only.

---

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

## 12. Decisions needed before development starts

1. **Stack:** Tauri 2 + Rust + React (recommended) — or .NET + Avalonia/WPF + Npgsql if Windows integrated (AD/Kerberos) authentication is a must.
2. **Grid:** Glide Data Grid behind our wrapper (recommended) vs. building our own canvas grid from day one.
3. **Editor:** Monaco (recommended) vs. CodeMirror 6.
4. **PostgreSQL client tools:** optional installer component (recommended) vs. always bundled vs. detect-only.
5. **Licensing:** open source (all proposed libraries are MIT/Apache/BSD) or proprietary — affects nothing technical, but tells us whether to add a licence file and CLA now.
6. **AI assistant:** keep in Phase 6 as opt-in (recommended) or drop it.
7. **Phase order:** backup/restore is in Phase 3; say if it must come before editing (Phase 2).
8. **Team size and target date,** so the estimates can be turned into a dated schedule.
9. **Minimum PostgreSQL version** to support (proposal: 13; 12 is end-of-life).
10. **Product name and branding** for the window title, installer and winget id (working name: DbMaster).

---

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
