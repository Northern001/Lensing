param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Pfx,
    [string]$PfxPassword,
    [string]$Thumbprint,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"

function Find-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $roots = @(
        "${env:ProgramFiles(x86)}\Windows Kits\10\bin",
        "$env:ProgramFiles\Windows Kits\10\bin"
    )
    foreach ($root in $roots) {
        if (-not (Test-Path $root)) { continue }
        $hit = Get-ChildItem -Path $root -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    return $null
}

if (-not (Test-Path $Path)) { throw "file not found: $Path" }
$signtool = Find-SignTool
if (-not $signtool) { throw "signtool.exe not found. Install the Windows SDK." }
Write-Output "signtool: $signtool"

if ($Thumbprint) {
    & $signtool sign /sha1 $Thumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $Path
} elseif ($Pfx) {
    if (-not $PfxPassword) { $PfxPassword = Read-Host "PFX password" }
    & $signtool sign /f $Pfx /p $PfxPassword /fd SHA256 /tr $TimestampUrl /td SHA256 $Path
} else {
    throw "provide -Thumbprint or -Pfx"
}

& $signtool verify /pa /v $Path
Get-AuthenticodeSignature $Path | Format-List Status, SignerCertificate, TimeStamperCertificate
