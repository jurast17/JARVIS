param(
    [string]$Version = "",
    [switch]$IncludeArm64
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = (Get-Content -Raw (Join-Path $RepoRoot "VERSION")).Trim()
}

Write-Host "=== Building J.A.R.V.I.S v$Version ===" -ForegroundColor Cyan

# 1. Unit tests
dotnet test (Join-Path $RepoRoot "windows\JARVIS.Windows.slnx") -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 2. Prepare output dirs
$OutRoot = Join-Path $RepoRoot "out"
$ReleaseDir = Join-Path $OutRoot "release"
New-Item -ItemType Directory -Force -Path $ReleaseDir | Out-Null

# 3. Publish self-contained win-x64
$AppProj = Join-Path $RepoRoot "windows\src\JARVIS.App\JARVIS.App.csproj"
$X64Dir = Join-Path $OutRoot "win-x64"
if (Test-Path $X64Dir) { Remove-Item -Recurse -Force $X64Dir }
dotnet publish $AppProj -c Release -r win-x64 --self-contained true -p:Version=$Version -o $X64Dir --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$X64Zip = Join-Path $ReleaseDir "JARVIS-win-x64.zip"
if (Test-Path $X64Zip) { Remove-Item -Force $X64Zip }
[IO.Compression.ZipFile]::CreateFromDirectory($X64Dir, $X64Zip)
Write-Host "Created $X64Zip" -ForegroundColor Green

# 4. Optional win-arm64
if ($IncludeArm64) {
    $ArmDir = Join-Path $OutRoot "win-arm64"
    if (Test-Path $ArmDir) { Remove-Item -Recurse -Force $ArmDir }
    dotnet publish $AppProj -c Release -r win-arm64 --self-contained true -p:Version=$Version -o $ArmDir --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $ArmZip = Join-Path $ReleaseDir "JARVIS-win-arm64.zip"
    if (Test-Path $ArmZip) { Remove-Item -Force $ArmZip }
    [IO.Compression.ZipFile]::CreateFromDirectory($ArmDir, $ArmZip)
    Write-Host "Created $ArmZip" -ForegroundColor Green
}

# 5. Build Inno Setup installer if ISCC is available
$Iscc = $null
foreach ($cand in @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)) {
    if ($cand -and (Test-Path $cand)) { $Iscc = $cand; break }
}

if ($Iscc) {
    $Iss = Join-Path $RepoRoot "installer\JARVIS.iss"
    & $Iscc "/DMyAppVersion=$Version" "/DPublishDir=$X64Dir" "/DOutputDir=$ReleaseDir" $Iss
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "Installer created in $ReleaseDir" -ForegroundColor Green
} else {
    Write-Host "Inno Setup 6 not found locally; skipped .exe wizard (CI builds it automatically on tag push)." -ForegroundColor Yellow
}

Get-ChildItem $ReleaseDir | Format-Table Name, Length
