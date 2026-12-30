param(
    [string]$AutoCADVersion = "2022",
    [string]$AcadDir = ""
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$outDir = Join-Path $scriptDir 'bin'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc"
}

$parsedVersion = 0
if ([string]::IsNullOrWhiteSpace($AcadDir) -and [int]::TryParse($AutoCADVersion, [ref]$parsedVersion) -and $parsedVersion -ge 2025) {
    throw "AutoCAD $AutoCADVersion targets .NET 8 ('dotnet build'), while this script compiles a .NET Framework 4.8 assembly for AutoCAD 2022–2024. Support for AutoCAD 2025+ (.NET 8) is planned for v2.0. Pass -AcadDir only for .NET Framework 4.8 AutoCAD builds (2022–2024)."
}

if ([string]::IsNullOrWhiteSpace($AcadDir)) {
    $acadDir = "C:\Program Files\Autodesk\AutoCAD $AutoCADVersion"
} else {
    $acadDir = $AcadDir
}

$netDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$outDll = Join-Path $outDir 'AutoCADMcpBridge.dll'

# Strictly core AutoCAD managed DLLs — ZERO Civil 3D / AEC dependencies
$refs = @(
    "$acadDir\accoremgd.dll",
    "$acadDir\acdbmgd.dll",
    "$acadDir\acmgd.dll",
    "$netDir\System.dll",
    "$netDir\System.Core.dll",
    "$netDir\System.Drawing.dll",
    "$netDir\System.Windows.Forms.dll",
    "$netDir\System.Web.Extensions.dll"
)

foreach ($r in $refs) {
    if (-not (Test-Path $r)) {
        throw "Required reference assembly missing: $r"
    }
}

$sources = @(
    (Join-Path $scriptDir 'JsonHelper.cs'),
    (Join-Path $scriptDir 'SafetyGuards.cs'),
    (Join-Path $scriptDir 'ActivityOverlay.cs'),
    (Join-Path $scriptDir 'AutoCADMcpBridge.cs'),
    (Join-Path $scriptDir 'DrawingHandlers.cs')
)

$argsList = @(
    '/nologo',
    '/target:library',
    '/platform:x64',
    '/optimize+',
    "/out:$outDll"
)
foreach ($r in $refs) {
    $argsList += "/reference:$r"
}
$argsList += $sources

Write-Host "Compiling AutoCADMcpBridge.dll for AutoCAD $AutoCADVersion (x64, .NET Framework 4.8, pure AutoCAD API) from $acadDir..."
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}

$fi = Get-Item $outDll
Write-Host "SUCCESS: Built $($fi.FullName) ($($fi.Length) bytes)"
