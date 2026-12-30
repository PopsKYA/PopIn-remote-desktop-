# Builds PopIn.apk with Java and Google's own tools, without Gradle. -Tools holds jdk, android-platform and android-build-tools, unpacked. -Key is the folder with the key that signs it: keep that, because an update must be signed with the same one.
# -Testing makes a separate version that may also use plain http, for trying it out on one PC. Never give that one to anybody.
param([string]$Tools = "$env:USERPROFILE\PopIn Android Tools", [string]$Key = "$env:USERPROFILE\PopIn App Key", [string]$Out = "$PSScriptRoot\..\installers\PopIn.apk", [switch]$Testing)
$ErrorActionPreference = 'Stop'; $here = $PSScriptRoot; $tmp = Join-Path ([IO.Path]::GetTempPath()) "popin-apk-$PID"
function Find($folder, $name) { $f = Get-ChildItem "$Tools\$folder" -Recurse -Filter $name | Select-Object -First 1; if (-not $f) { throw "$name is not in $Tools\$folder" }; $f.FullName }
function Run($exe, $list) { & $exe $list; if ($LASTEXITCODE) { throw "$(Split-Path $exe -Leaf) failed" } }
$java = Find jdk java.exe; $bin = Split-Path $java; $android = Find android-platform android.jar; $aapt = Find android-build-tools aapt2.exe; $align = Find android-build-tools zipalign.exe; $d8 = Find android-build-tools d8.jar; $signer = Find android-build-tools apksigner.jar
$version = [regex]::Match([IO.File]::ReadAllText("$here\..\windows\src\SetupCommon.cs"), 'Version = "([\d.]+)"').Groups[1].Value; $p = $version.Split('.'); $code = [int]$p[0] * 10000 + [int]$p[1] * 100 + [int]$p[2] # the same version as the installers
try {
    New-Item -ItemType Directory -Force "$tmp\gen", "$tmp\classes", "$tmp\dex", $Key | Out-Null
    $manifest = [IO.File]::ReadAllText("$here\AndroidManifest.xml"); if ($Testing) { $manifest = $manifest.Replace('usesCleartextTraffic="false"', 'usesCleartextTraffic="true" android:debuggable="true"').Replace('android:label="PopIn"', 'android:label="PopIn TEST"') }
    [IO.File]::WriteAllText("$tmp\AndroidManifest.xml", $manifest)
    Run $aapt @('compile', '--dir', "$here\res", '-o', "$tmp\res.zip")
    Run $aapt @('link', '-o', "$tmp\1.apk", '-I', $android, '--manifest', "$tmp\AndroidManifest.xml", '--java', "$tmp\gen", '--min-sdk-version', '30', '--target-sdk-version', '37', '--version-code', $code, '--version-name', $version, "$tmp\res.zip")
    Run "$bin\javac.exe" (@('-nowarn', '-Xlint:-options', '-source', '17', '-target', '17', '-encoding', 'UTF-8', '-classpath', $android, '-d', "$tmp\classes") + @(Get-ChildItem "$here\src", "$tmp\gen" -Recurse -Filter *.java | ForEach-Object FullName))
    Run $java (@('-cp', $d8, 'com.android.tools.r8.D8', '--release', '--min-api', '30', '--lib', $android, '--output', "$tmp\dex") + @(Get-ChildItem "$tmp\classes" -Recurse -Filter *.class | ForEach-Object FullName))
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem; $z = [IO.Compression.ZipFile]::Open("$tmp\1.apk", 'Update'); [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, "$tmp\dex\classes.dex", 'classes.dex'); $z.Dispose()
    Run $align @('-f', '4', "$tmp\1.apk", "$tmp\2.apk")
    if (-not (Test-Path "$Key\popin.p12")) { # made once, on this PC
        $b = New-Object byte[] 24; $r = [Security.Cryptography.RandomNumberGenerator]::Create(); $r.GetBytes($b); [IO.File]::WriteAllText("$Key\password.txt", [Convert]::ToBase64String($b).Replace('+', 'x').Replace('/', 'y'))
        Run "$bin\keytool.exe" @('-genkeypair', '-keystore', "$Key\popin.p12", '-storetype', 'PKCS12', '-storepass:file', "$Key\password.txt", '-alias', 'popin', '-keyalg', 'RSA', '-keysize', '3072', '-validity', '20000', '-dname', 'CN=PopIn')
    }
    Run $java @('-jar', $signer, 'sign', '--ks', "$Key\popin.p12", '--ks-pass', "file:$Key\password.txt", '--ks-key-alias', 'popin', '--out', $Out, "$tmp\2.apk")
    Run $java @('-jar', $signer, 'verify', $Out); Remove-Item "$Out.idsig" -ErrorAction Ignore; Get-Item $Out | Select-Object Name, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB) } }, @{ n = 'Version'; e = { $version } }
} finally { Remove-Item -Recurse -Force $tmp -ErrorAction Ignore }
