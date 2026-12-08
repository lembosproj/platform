@echo off
rem Exports the Orchestrator's GraphQL schemas (ADR009): the two its clients are generated from, Public\schema.graphql and
rem Internal\schema.graphql in the client project, and the contract, contracts\orchestrator.schema.graphql: the public
rem schema without the fields shaped for the Portal.
rem
rem The contract is the published artifact: consumers generate their clients from it, so it is committed and a change to
rem it has to be a deliberate, reviewable diff. The internal one carries no promise to anybody
rem outside the platform, so it is not published; it is committed and checked the same way so it never drifts from the
rem code. pr-validation re-runs this and fails if the working tree moves.
rem
rem Building the schema needs no database and no workflow engine — it is composition, not execution. The host
rem still binds and validates its configuration on the way there, so the values below stand in for what a
rem deployment would supply. They are deliberately unusable: nothing on this path should be able to reach a
rem real service.
rem
rem The Temporal address is here for the same reason as the connection string, and was missing until the
rem Orchestrator started requiring a Temporal client — at which point this script failed with a configuration
rem error rather than anything about schemas, which is a confusing way to be told to add a variable.

setlocal enabledelayedexpansion

rem Get the root directory (one level up from where this script lives)
for %%I in ("%~dp0..") do set "ROOT_DIR=%%~fI"

set "CLIENT_DIR=%ROOT_DIR%\src\Orchestrator\Lembos.Orchestrator.GraphQL.Client"
set "PUBLISHED=%ROOT_DIR%\contracts\orchestrator.schema.graphql"

rem Set environment variables
set "LEMBOS_SKIP_MIGRATIONS=1"
set "ASPNETCORE_ENVIRONMENT=Development"
set "Identity__ClientSecret=schema-export-only"
set "ConnectionStrings__orchestrator-db=Host=localhost;Port=5432;Database=schema-export-only;Username=none;Password=none"
set "ConnectionStrings__temporal=localhost:7233"

call :export "%CLIENT_DIR%\Public\schema.graphql"
if errorlevel 1 exit /b 1
call :export "%CLIENT_DIR%\Internal\schema.graphql" --schema-name internal
if errorlevel 1 exit /b 1

rem The published contract: the public schema without the fields shaped for the Portal (ADR009).
call :export "%PUBLISHED%" --schema-name contract
if errorlevel 1 exit /b 1

endlocal
exit /b 0

:export
set "TARGET=%~1"

rem Run the dotnet application; any arguments after the output path name the schema
dotnet run --project "%ROOT_DIR%\src\Orchestrator\Lembos.Orchestrator.Api" --no-launch-profile -- schema export --output "%TARGET%" %2 %3
if %ERRORLEVEL% neq 0 (
    echo Error: Dotnet execution failed.
    exit /b %ERRORLEVEL%
)

rem The exporter also writes a settings sidecar naming a localhost transport.
rem This removes the "-settings.json" file if it exists.
set "SETTINGS_FILE=%TARGET:.graphql=-settings.json%"
if exist "%SETTINGS_FILE%" del /f "%SETTINGS_FILE%"

echo Wrote %TARGET%
exit /b 0
