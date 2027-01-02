@echo off
rem Builds the images the Helm chart deploys: the five services and the setup job, from the Dockerfile in each project.
rem
rem   scripts\build-images.cmd                        ghcr.io/lembosproj/<component>:dev, this machine's arch
rem   scripts\build-images.cmd --tag 0.1.0 --push     and push them
rem
rem The context is always the repository root: every project references its siblings under src\, and the
rem GraphQL client is generated from contracts\ at build time.
rem
rem The names are the defaults of the chart in lembosproj/deploy (global.image.registry plus each component's
rem image.repository), so a tag is the only value an install of these needs to override.
setlocal EnableExtensions EnableDelayedExpansion

for %%I in ("%~dp0..") do set "root=%%~fI"

set "registry=ghcr.io/lembosproj"
set "tag=dev"
set "push=false"
set "platform="
set "built="

:parse
if "%~1"=="" goto :parsed
if /i "%~1"=="--registry" goto :opt_registry
if /i "%~1"=="--tag"      goto :opt_tag
if /i "%~1"=="--platform" goto :opt_platform
if /i "%~1"=="--push"     goto :opt_push
echo Unknown option: %~1 1>&2
exit /b 2

:opt_registry
if "%~2"=="" goto :missing
set "registry=%~2"
shift
shift
goto :parse

:opt_tag
if "%~2"=="" goto :missing
set "tag=%~2"
shift
shift
goto :parse

:opt_platform
if "%~2"=="" goto :missing
set "platform=%~2"
shift
shift
goto :parse

:opt_push
set "push=true"
shift
goto :parse

:missing
echo Missing value for %~1 1>&2
exit /b 2

:parsed
rem Image name, then the project it is built from, under src\.
call :build identity     Identity\Lembos.Identity.Server     || exit /b 1
call :build orchestrator Orchestrator\Lembos.Orchestrator.Api || exit /b 1
call :build mcp          Mcp\Lembos.Mcp.Server                 || exit /b 1
call :build portal       Portal\Lembos.Portal.WebApp         || exit /b 1
call :build worker       Worker\Lembos.Platform.Worker       || exit /b 1
call :build setup        Setup\Lembos.Setup                  || exit /b 1

echo Built:
for %%I in (!built!) do echo   %%I
exit /b 0

:build
set "image=%registry%/platform/%~1:%tag%"
set "args=--file "%root%\src\%~2\Dockerfile" --tag "!image!""

rem A tag that is a version is the version the build says it is, as a release's is. Any other, dev included, is
rem no version .NET accepts, and the Dockerfile's own 0.0.0-dev stands.
echo %tag%| findstr /r "^[0-9]" >nul && set "args=!args! --build-arg "VERSION=%tag%""
if defined platform set "args=!args! --platform !platform!"

rem --load for a local build, --push for a published one: a multi-platform build cannot be loaded into
rem the local image store, so the two are alternatives rather than steps.
if "%push%"=="true" (set "args=!args! --push") else (set "args=!args! --load")

echo ==^> !image!
docker buildx build !args! "%root%" || exit /b 1
set "built=!built! !image!"
exit /b 0
