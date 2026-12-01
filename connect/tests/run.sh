#!/bin/sh
# Extracts the <core> block of the plugin into Core.g.cs and runs the checks. Needs the .NET 8 SDK:
#   docker run --rm -v "$PWD/..":/src -w /src/tests mcr.microsoft.com/dotnet/sdk:8.0 sh run.sh
set -e
cd "$(dirname "$0")"
{
  echo "using System; using System.Collections.Generic; using System.Globalization; using System.Linq;"
  echo "using System.Security.Cryptography; using System.Text; using Newtonsoft.Json; using Newtonsoft.Json.Linq;"
  sed -n '/\/\/ <core>/,/\/\/ <\/core>/p' ../FluteRustConnect.cs
} > Core.g.cs
dotnet run -c Release --nologo
