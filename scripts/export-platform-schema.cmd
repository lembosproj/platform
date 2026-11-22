@echo off
rem Exports the platform contract's JSON schema to contracts\platform-values.schema.json.
rem
rem That file is what the Helm chart in lembosproj/deploy copies into its values.schema.json, so a setting added
rem to PlatformConfig and not to the chart fails the chart's CI rather than being a key the chart silently never
rem sends. It is committed, and pr-validation re-runs this and fails if the working tree moves — the same
rem protection the exported GraphQL schema has.
rem
rem The app host writes it and exits before composing anything: no containers, no dashboard, no secrets made.

setlocal

for %%I in ("%~dp0..") do set "ROOT_DIR=%%~fI"

set "OUTPUT=%~1"
if "%OUTPUT%"=="" set "OUTPUT=%ROOT_DIR%\contracts\platform-values.schema.json"

dotnet run --project "%ROOT_DIR%\src\AppHost\Lembos.AppHost" --no-launch-profile -- platform-schema export --output "%OUTPUT%"
if %ERRORLEVEL% neq 0 (
    echo Error: Dotnet execution failed.
    exit /b %ERRORLEVEL%
)

endlocal
