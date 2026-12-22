#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = "Stop"
$root = (Resolve-Path "$PSScriptRoot\..").Path
& node "$root\node_modules\typescript\bin\tsc" -p "$PSScriptRoot\protocol\tsconfig.json"
if ($LASTEXITCODE -ne 0) { throw "Protocol typecheck failed." }
& dotnet restore "$PSScriptRoot\protocol\Compatibility.csproj" --nologo -v:q
if ($LASTEXITCODE -ne 0) { throw "Protocol SDK assets restore failed." }
& node "$root\node_modules\tsx\dist\cli.mjs" --test "$PSScriptRoot\protocol\compatibility.test.ts"
if ($LASTEXITCODE -ne 0) { throw "Protocol compatibility failed." }
