#!/bin/sh
# Migration tests on Linux/macOS with mono (mcs), C# 5 like Windows' csc.
set -e
cd "$(dirname "$0")"
mcs -langversion:5 -nologo -out:MigrationTests.exe -r:System.Web.Extensions.dll -r:System.Security.dll ../Migration.cs MigrationTests.cs
mono MigrationTests.exe "$@"
