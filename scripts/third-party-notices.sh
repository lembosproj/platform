#!/usr/bin/env bash
# Writes THIRD-PARTY-NOTICES.txt, which every image ships beside LICENSE and NOTICE: the notices of the packages the
# five services restore, and of the code and assets copied into this repository. Run it after changing a package.
#
# The licences of what the images include let Lembos redistribute it on one condition: their notices go with the copy.
# The file is written from the restore graphs (scripts/third-party-notices.cs), so the solution is restored first, and
# a package a bump adds brings its notice with it.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

dotnet restore "$root/Lembos.slnx" --verbosity quiet
dotnet run "$root/scripts/third-party-notices.cs" -- "$root"
