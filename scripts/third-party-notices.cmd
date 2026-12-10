@echo off
rem Writes THIRD-PARTY-NOTICES.txt, which every image ships beside LICENSE and NOTICE: the notices of the packages the
rem five services restore, and of the code and assets copied into this repository. Run it after changing a package.
rem
rem The licences of what the images include let Lembos redistribute it on one condition: their notices go with the copy.
rem The file is written from the restore graphs (scripts\third-party-notices.cs), so the solution is restored first, and
rem a package a bump adds brings its notice with it.

setlocal

for %%I in ("%~dp0..") do set "ROOT_DIR=%%~fI"

dotnet restore "%ROOT_DIR%\Lembos.slnx" --verbosity quiet
if errorlevel 1 exit /b 1

dotnet run "%ROOT_DIR%\scripts\third-party-notices.cs" -- "%ROOT_DIR%"
if errorlevel 1 exit /b 1
