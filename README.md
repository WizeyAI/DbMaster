# DbMaster

A fast, lightweight PostgreSQL manager for Windows. Portable: unzip and run, no installer.

Built with C# / .NET 10, Avalonia 12 and Npgsql. The full plan (features, architecture, phases) is in [docs/PLAN.md](docs/PLAN.md).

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
