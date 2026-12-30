# Builds both installers and both uninstallers with the C# compiler that comes with Windows, into the Admin and User folders. Nothing is downloaded or installed.
param([switch]$Quick, [string]$Out) # -Quick skips repacking the server when nothing in it changed. -Out makes the Admin and User folders somewhere else, for testing
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot; $src = "$here\src"; $tmp = if ($Out) { "$Out\build" } else { "$here\build" }; if (-not $Out) { $Out = "$here\.." }; $server = "$here\..\server"
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force $tmp, "$out\Admin", "$out\User" | Out-Null
Add-Type -AssemblyName System.Drawing, System.IO.Compression, System.IO.Compression.FileSystem

$icons = "$here\..\icons" # made by icons\make.ps1
$tray = 'off', 'bad', 'on-white', 'off-white', 'bad-white' | ForEach-Object { "/resource:$icons\$_.ico,$_.ico" }
$version = [regex]::Match([IO.File]::ReadAllText("$src\SetupCommon.cs"), 'Version = "([\d.]+)"').Groups[1].Value # every file shows the same version as the installers
Set-Content "$tmp\version.cs" "[assembly: System.Reflection.AssemblyFileVersion(`"$version`")]"
function Build-Exe($name, $files, $extra) {
    $refs = 'System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll,System.Security.dll,System.ServiceProcess.dll,System.Net.Http.dll,System.IO.Compression.dll,System.IO.Compression.FileSystem.dll'
    & $csc /nologo /warn:4 /optimize+ /platform:x64 /target:winexe "/win32icon:$icons\on.ico" "/out:$name" "/r:$refs" $extra "$tmp\version.cs" ($files | ForEach-Object { "$src\$_" })
    if ($LASTEXITCODE) { throw "Could not build $name" }
}
$parts = @(Get-ChildItem "$server\src", "$server\web", "$server\node_modules" -Recurse) + (Get-Item "$server\src", "$server\web", "$server\node_modules", "$server\package.json", (Get-Command node).Source) # folders too: they change when a file is added or taken away
if (-not $Quick -or -not (Test-Path "$tmp\server.zip") -or ($parts | Where-Object { $_.LastWriteTime -gt (Get-Item "$tmp\server.zip").LastWriteTime })) {
    Remove-Item "$tmp\server.zip" -ErrorAction Ignore
    $zip = [System.IO.Compression.ZipFile]::Open("$tmp\server.zip", 'Create')
    $add = { param($path, $name) [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $path, $name, 'Optimal') }
    $root = (Resolve-Path $server).Path
    foreach ($d in 'src', 'web', 'node_modules') { Get-ChildItem "$root\$d" -Recurse -File | ForEach-Object { & $add $_.FullName $_.FullName.Substring($root.Length + 1).Replace('\', '/') } }
    & $add "$root\package.json" 'package.json'; & $add (Get-Command node).Source 'node.exe'; $zip.Dispose()
}
Build-Exe "$tmp\agent.exe" @('Common.cs', 'Native.cs', 'Screen.cs', 'Control.cs', 'Files.cs', 'Agent.cs', 'Service.cs', 'StatusUi.cs', 'Wake.cs') (@('/define:AGENT') + $tray)
Build-Exe "$tmp\host.exe" @('AdminHost.cs') @()
Build-Exe "$tmp\app.exe" @('StatusUi.cs', 'AdminApp.cs') (@("/win32manifest:$src\app.manifest") + $tray)
Build-Exe "$tmp\online.exe" @('SetupCommon.cs', 'Tailscale.cs', 'StatusUi.cs', 'OnlineSetup.cs') @("/win32manifest:$src\admin.manifest")
Build-Exe "$out\User\PopIn User Setup.exe" @('Common.cs', 'SetupCommon.cs', 'Cleanup.cs', 'InstallFolder.cs', 'Wake.cs', 'UserSetup.cs') @("/win32manifest:$src\admin.manifest", "/resource:$tmp\agent.exe,agent.exe")
Build-Exe "$out\Admin\PopIn Admin Setup.exe" @('SetupCommon.cs', 'Cleanup.cs', 'InstallFolder.cs', 'Tailscale.cs', 'AdminSetup.cs') @("/win32manifest:$src\admin.manifest", "/resource:$tmp\server.zip,server.zip", "/resource:$tmp\host.exe,host.exe", "/resource:$tmp\online.exe,online.exe", "/resource:$tmp\app.exe,app.exe")
Build-Exe "$out\Admin\PopIn Admin Uninstall.exe" @('Uninstall.cs') @("/win32manifest:$src\app.manifest", '/define:ADMIN') # the same code twice: one file for each program
Build-Exe "$out\User\PopIn User Uninstall.exe" @('Uninstall.cs') @("/win32manifest:$src\app.manifest")
Get-ChildItem "$out\Admin", "$out\User" | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
