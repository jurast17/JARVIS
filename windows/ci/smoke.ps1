# Starts the published OsmoDive.exe on a real Windows runner and checks it stays up.
# Proves: the app launches, survives 20 s of idle, keeps one instance, writes no crash log,
# and a second launch exits on its own. Saves a desktop screenshot for review.
param([string]$Exe = "out/win-x64/OsmoDive.exe", [string]$Shots = "out/smoke")
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $Shots | Out-Null
$logDir = Join-Path $env:LOCALAPPDATA "OsmoDive\logs"

function Save-Shot($name) {
  Add-Type -AssemblyName System.Windows.Forms, System.Drawing
  $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
  $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
  $bmp.Save((Join-Path $Shots "$name.png"))
  $g.Dispose(); $bmp.Dispose()
}

$p = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 20
Save-Shot "after-start"
if ($p.HasExited) { throw "OsmoDive exited during start (code $($p.ExitCode))" }

$second = Start-Process -FilePath $Exe -PassThru
if (-not $second.WaitForExit(15000)) { throw "A second launch did not hand over to the first and exit" }
if ($p.HasExited) { throw "The first instance died when a second launch started" }
Start-Sleep -Seconds 3
Save-Shot "after-second-launch"

$crash = $false
if (Test-Path $logDir) {
  Copy-Item -Recurse $logDir (Join-Path $Shots "logs")
  $crash = Select-String -Path (Join-Path $logDir "*") -Pattern "Unhandled|FATAL|crash" -Quiet
}
Stop-Process -Id $p.Id -Force
if ($crash) { throw "The log records an unhandled error. See the logs artifact." }
"Smoke test passed"
