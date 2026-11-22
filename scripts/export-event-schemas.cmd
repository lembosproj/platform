@echo off
rem Exports the webhook event catalog's JSON schemas to contracts\events\, one file per type and version.
rem
rem Those files are the contract with every receiver of a group's webhooks: each event's dataschema names the published
rem copy, and a receiver validates against it. They are committed, and pr-validation re-runs this and fails if the working
rem tree moves — the same protection the exported GraphQL schema has. A type the catalog no longer has loses its file.
rem
rem The records are the whole input, so the Orchestrator writes them and exits before composing anything: no
rem configuration, no database.

setlocal

rem Get the root directory (one level up from where this script lives)
for %%I in ("%~dp0..") do set "ROOT_DIR=%%~fI"

rem Set output directory (uses first argument if provided, otherwise defaults to root\contracts\events)
set "OUTPUT=%~1"
if "%OUTPUT%"=="" set "OUTPUT=%ROOT_DIR%\contracts\events"

dotnet run --project "%ROOT_DIR%\src\Orchestrator\Lembos.Orchestrator.Api" --no-launch-profile -- event-schemas export --output "%OUTPUT%"
if %ERRORLEVEL% neq 0 (
    echo Error: Dotnet execution failed.
    exit /b %ERRORLEVEL%
)

endlocal
