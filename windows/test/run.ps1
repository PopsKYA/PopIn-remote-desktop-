# Tests installing and removing in a made-up PC. Touches only its own work folder and HKCU\Software\MyPCsUninstallTest-*. Needs no administrator.
param([string]$Work = "$env:TEMP\MyPCsTest", [string[]]$Parts = @('AdminFirst', 'UserFirst', 'Trouble', 'Self', 'Choosing', 'Moving', 'Updating', 'Leaving', 'Windows_', 'Settings'), [switch]$Keep) # -Keep leaves the work folder, with pictures of the installer windows
$ErrorActionPreference = 'Stop'; $src = "$PSScriptRoot\..\src"; $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$Work = Join-Path $Work ('run' + $PID); New-Item -ItemType Directory $Work | Out-Null; $failed = 0
try {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    & $csc /nologo /warn:4 "/out:$Work\standin.exe" "$PSScriptRoot\StandIn.cs"; if ($LASTEXITCODE) { throw 'StandIn.cs did not build' }
    $zip = [System.IO.Compression.ZipFile]::Open("$Work\server.zip", 'Create')
    foreach ($n in 'node.exe', 'src/main.js', 'web/page.html', 'node_modules/ws/index.js', 'package.json') { [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$Work\standin.exe", $n) }; $zip.Dispose()
    $code = 'Common.cs', 'SetupCommon.cs', 'Cleanup.cs', 'InstallFolder.cs', 'Tailscale.cs', 'Wake.cs', 'AdminSetup.cs', 'UserSetup.cs', 'Native.cs', 'Files.cs', 'Uninstall.cs' | ForEach-Object { "$src\$_" }
    $inside = @("/resource:$Work\server.zip,server.zip") + ('host.exe', 'online.exe', 'app.exe', 'agent.exe' | ForEach-Object { "/resource:$Work\standin.exe,$_" })
    & $csc /nologo /warn:4 /platform:x64 /define:TEST /main:Tests "/out:$Work\tests.exe" '/r:System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll,System.Security.dll,System.Net.Http.dll,System.IO.Compression.dll,System.IO.Compression.FileSystem.dll' $inside $code "$PSScriptRoot\Tests.cs"; if ($LASTEXITCODE) { throw 'Tests.cs did not build' }
    $runs = foreach ($p in $Parts) {
        $r = "$Work\$p"; New-Item -ItemType Directory "$r\tools", "$r\state" | Out-Null; foreach ($t in 'sc', 'netsh', 'tailscale', 'powercfg') { Copy-Item "$Work\standin.exe" "$r\tools\$t.exe" }
        $run = Start-Process "$Work\tests.exe" "$p `"$r`"" -NoNewWindow -PassThru -RedirectStandardOutput "$Work\$p.txt" -RedirectStandardError "$Work\$p.err"; [void]$run.Handle; [pscustomobject]@{ Name = $p; Run = $run }
    }
    foreach ($r in $runs) { if (-not $r.Run.WaitForExit(100000)) { $r.Run.Kill(); 'took too long' }; "$($r.Name.Trim('_')):"; Get-Content "$Work\$($r.Name).txt", "$Work\$($r.Name).err" -Encoding UTF8; if ($r.Run.ExitCode) { $failed++ } }
} finally { if (-not $Keep) { Start-Sleep 1; Remove-Item -Recurse -Force $Work } }
if ($failed) { "$failed parts failed"; exit 1 } else { 'All parts passed' }
