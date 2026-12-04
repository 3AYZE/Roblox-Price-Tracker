# QA branch only: test the released binary rather than rebuilding it.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Test-ReleasedUgcContinuity.ps1')
