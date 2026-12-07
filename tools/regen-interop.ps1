<#
.SYNOPSIS
    Regenera os assemblies de Interop COM (x86) do Crystal Reports 9 RDC na pasta lib\.
.DESCRIPTION
    Executa o TlbImp.exe (.NET Framework 4.8 SDK) sobre craxdrt9.dll e, opcionalmente,
    craxddrt9.dll, gerando lib\Interop.CRAXDRT.dll e lib\Interop.CRAXDDRT.dll.
#>
[CmdletBinding()]
param(
    [string]$RdcDir = "${env:ProgramFiles(x86)}\Crystal Decisions\Report Designer Component",
    [string]$TlbImpPath = "${env:ProgramFiles(x86)}\Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\TlbImp.exe"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$libDir = Join-Path $repoRoot "lib"
New-Item -ItemType Directory -Force -Path $libDir | Out-Null

if (-not (Test-Path $TlbImpPath)) {
    throw "TlbImp.exe nao encontrado em: $TlbImpPath"
}

$targets = @(
    @{ Dll = "craxdrt9.dll";  Out = "Interop.CRAXDRT.dll";  Namespace = "CRAXDRT";  Required = $true },
    @{ Dll = "craxddrt9.dll"; Out = "Interop.CRAXDDRT.dll"; Namespace = "CRAXDDRT"; Required = $false }
)

foreach ($t in $targets) {
    $src = Join-Path $RdcDir $t.Dll
    if (-not (Test-Path $src)) {
        if ($t.Required) { throw "TypeLib obrigatoria nao encontrada: $src" }
        Write-Warning "TypeLib opcional nao encontrada (ignorada): $src"
        continue
    }

    $dst = Join-Path $libDir $t.Out
    Write-Host "Gerando $($t.Out) a partir de $src ..."
    & $TlbImpPath $src "/out:$dst" "/namespace:$($t.Namespace)" "/machine:X86"
    if ($LASTEXITCODE -ne 0) {
        throw "TlbImp falhou para $($t.Dll) (exit code $LASTEXITCODE)"
    }
}

Write-Host "Interops regenerados em $libDir"
