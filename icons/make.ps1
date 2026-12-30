# Makes every icon file from one drawing. Uses only what comes with Windows: Microsoft Edge to draw it, .NET to shrink it.
$ErrorActionPreference = 'Stop'; Add-Type -AssemblyName System.Drawing
$web = "$PSScriptRoot\..\server\web"; $edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"; $B = 512
$black = '#1C1917'

# A house that is a wall socket, on black. on: the PopsKYA fade, plugged in and smiling. off: grey and unplugged, with the fade waiting in the plug and cord. bad: bright red with X X eyes and an O mouth.
# Blue and mint for the left 60%; the yellow comes in from the right and stops 40% of the way across. Small ones have a bolder face and cord.
# White: for the tray on a dark taskbar, a white square with deeper colours, because mint and yellow fade away on white.
function Get-Fade($id, $from, $to, $White) { $s = if ($White) { '#0099e0', '#00c295', '#a6c71a', '#ffc400' } else { '#14c8f5', '#7df0c4', '#e3f28a', '#ffe900' }; "<linearGradient id='$id' gradientUnits='userSpaceOnUse' x1='$from' y1='0' x2='$to' y2='0'><stop offset='0' stop-color='$($s[0])'/><stop offset='.6' stop-color='$($s[1])'/><stop offset='.8' stop-color='$($s[2])'/><stop offset='1' stop-color='$($s[3])'/></linearGradient>" }
function Get-Drawing($state, [switch]$Small, [switch]$Square, [switch]$White) {
    $on = $state -eq 'on'; $w = if ($Small) { 5 } else { 4 }; $x = if ($on) { 49 } else { 56 }; $r = if ($Square) { 0 } else { 14 }
    $h = @{ on = 'url(#g)'; off = $(if ($White) { '#858b91' } else { '#8e949a' }); bad = '#ff1f2e' }[$state]; $grey = if ($White) { '#5b6065' } else { '#a9adb3' }; $c = @{ on = $(if ($White) { $grey } else { '#ffffff' }); off = 'url(#p)'; bad = $grey }[$state]
    $fade = @{ on = (Get-Fade 'g' 6 56 $White); off = (Get-Fade 'p' 0 64 $White); bad = '' }[$state]; $back = if ($White) { '#ffffff' } else { $black }; $t = if ($Small) { 5 } else { 4 }
    $face = switch ($state) {
        'on' { "<path d='M19.5 31q4-6 8 0M34.5 31q4-6 8 0' stroke='$black' stroke-width='$w' fill='none' stroke-linecap='round'/><path d='M21.5 38.5q9.5 11 19 0z' fill='$black' stroke='$black' stroke-width='1.5' stroke-linejoin='round'/>" }
        'off' { "<path d='M24 25v8M38 25v8' stroke='$black' stroke-width='$($w + 1)' stroke-linecap='round'/><path d='M26.5 46.5v-2.5a4.5 4.5 0 0 1 9 0v2.5z' fill='$black'/>" }
        'bad' { $m = if ($Small) { "r='3.4' stroke-width='3'" } else { "r='3' stroke-width='2.6'" }
            (23.25, 38.75 | ForEach-Object { "<path transform='translate($_ 28.25) scale(.7)' d='M-3.75-3.75l7.5 7.5M3.75-3.75l-7.5 7.5' stroke='$black' stroke-width='$w' stroke-linecap='round'/>" }) -join ''; "<circle cx='31' cy='42.5' $m fill='none' stroke='$black'/>" }
    }
    $face = $face -join ''; if (-not $on) { $face += "<path d='M52 36.5h6M52 43.5h6' stroke='$c' stroke-width='3.5'/>" }
    $line = if ($on) { "<path d='M57 40c7 0 5 18-6 18H-2' stroke='$c' stroke-width='$t' fill='none'/>" } else { "<path d='M63 40c4 0 0 18-10 18H-2' stroke='$c' stroke-width='$t' fill='none'/>" }
    "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'>$fade<clipPath id='c'><rect width='64' height='64' rx='$r'/></clipPath><g clip-path='url(#c)'><rect width='64' height='64' fill='$back'/>$line<path d='M31 6 7 25h6v27h36V25h6z' fill='$h' stroke='$h' stroke-width='2' stroke-linejoin='round'/>$face<path d='M$x 32h4a6 6 0 0 1 6 6v4a6 6 0 0 1-6 6h-4z' fill='$c'/></g></svg>"
}
function Resize-Picture($from, $size) {
    $b = New-Object System.Drawing.Bitmap $size, $size; $g = [System.Drawing.Graphics]::FromImage($b); $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    # In halves first, so nothing is skipped on the way down to 16 pixels.
    $a = $from; while ($a.Width -gt 2 * $size) { $n = New-Object System.Drawing.Bitmap ([int]($a.Width / 2)), ([int]($a.Height / 2)); $q = [System.Drawing.Graphics]::FromImage($n); $q.InterpolationMode = 'HighQualityBilinear'; $q.PixelOffsetMode = 'HighQuality'; $q.DrawImage($a, 0, 0, $n.Width, $n.Height); $q.Dispose(); $a = $n }
    $g.DrawImage($a, 0, 0, $size, $size); $g.Dispose(); $b
}
function Get-Png($picture) { $m = New-Object System.IO.MemoryStream; $picture.Save($m, [System.Drawing.Imaging.ImageFormat]::Png); , $m.ToArray() }
# The classic icon format: .NET shows small PNG ones as static.
function Get-Dib($picture) {
    $s = $picture.Width; $d = $picture.LockBits((New-Object System.Drawing.Rectangle 0, 0, $s, $s), 'ReadOnly', 'Format32bppArgb'); $px = New-Object byte[] ($s * $s * 4); [System.Runtime.InteropServices.Marshal]::Copy($d.Scan0, $px, 0, $px.Length); $picture.UnlockBits($d)
    $m = New-Object System.IO.MemoryStream; $w = New-Object System.IO.BinaryWriter $m; foreach ($v in 40, $s, (2 * $s)) { $w.Write([int]$v) }; $w.Write([int16]1); $w.Write([int16]32); foreach ($v in 0, $px.Length, 0, 0, 0, 0) { $w.Write([int]$v) }
    for ($y = $s - 1; $y -ge 0; $y--) { $w.Write($px, $y * $s * 4, $s * 4) }; $w.Write((New-Object byte[] ([math]::Ceiling($s / 32) * 4 * $s))); , $m.ToArray()
}
function Save-Icon($path, $small, $large) {
    $sizes = 16, 20, 24, 32, 40, 48, 64, 256; $parts = foreach ($s in $sizes) { $p = Resize-Picture $(if ($s -le 24) { $small } else { $large }) $s; if ($s -eq 256) { , (Get-Png $p) } else { , (Get-Dib $p) } }
    $w = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($path)); foreach ($v in 0, 1, $sizes.Count) { $w.Write([uint16]$v) }; $at = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) { $s = [byte]($sizes[$i] % 256); $w.Write([byte[]]($s, $s, 0, 0)); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$parts[$i].Length); $w.Write([uint32]$at); $at += $parts[$i].Length }
    foreach ($p in $parts) { $w.Write([byte[]]$p) }; $w.Close()
}

$tmp = Join-Path $env:TEMP "icons$PID"; New-Item -ItemType Directory $tmp | Out-Null
try {
    $states = 'on', 'off', 'bad'; $jobs = @($states | ForEach-Object { Get-Drawing $_ }) + @($states | ForEach-Object { Get-Drawing $_ -Small }) + @(Get-Drawing 'on' -Square) + @($states | ForEach-Object { Get-Drawing $_ -White }) + @($states | ForEach-Object { Get-Drawing $_ -White -Small })
    $html = '<style>body{margin:0;background:transparent}svg{position:absolute;top:0;width:512px;height:512px}</style>'; for ($i = 0; $i -lt $jobs.Count; $i++) { $html += $jobs[$i].Replace('<svg ', "<svg style='left:$($i * $B)px' ").Replace("id='c'", "id='c$i'").Replace('url(#c)', "url(#c$i)").Replace("id='g'", "id='g$i'").Replace('url(#g)', "url(#g$i)").Replace("id='p'", "id='p$i'").Replace('url(#p)', "url(#p$i)") }
    [System.IO.File]::WriteAllText("$tmp\p.html", $html)
    $p = Start-Process $edge "--headless --disable-gpu --hide-scrollbars --default-background-color=00000000 --window-size=$($jobs.Count * $B),$B --user-data-dir=`"$tmp\e`" --screenshot=`"$tmp\p.png`" `"file:///$($tmp.Replace('\', '/'))/p.html`"" -PassThru -WindowStyle Hidden; if (-not $p.WaitForExit(50000)) { $p.Kill(); throw 'Edge took too long' }
    $all = [System.Drawing.Bitmap]::FromFile("$tmp\p.png"); $pic = for ($i = 0; $i -lt $jobs.Count; $i++) { $all.Clone((New-Object System.Drawing.Rectangle ($i * $B), 0, $B, $B), 'Format32bppArgb') }; $all.Dispose()
    for ($i = 0; $i -lt 3; $i++) { Save-Icon "$PSScriptRoot\$($states[$i]).ico" $pic[$i + 3] $pic[$i]; Save-Icon "$PSScriptRoot\$($states[$i])-white.ico" $pic[$i + 10] $pic[$i + 7] }
    [System.IO.File]::WriteAllText("$web\icon.svg", $jobs[0]); foreach ($s in 180, 512) { [System.IO.File]::WriteAllBytes("$web\icon-$s.png", (Get-Png (Resize-Picture $pic[6] $s))) }
    # A sheet to look at: large, then the tray at 16 and 24 pixels, real size and enlarged.
    $sheet = New-Object System.Drawing.Bitmap 900, 500; $g = [System.Drawing.Graphics]::FromImage($sheet); $g.Clear('White')
    for ($i = 0; $i -lt 3; $i++) {
        $g.InterpolationMode = 'HighQualityBicubic'; $g.DrawImage($pic[$i], 20 + $i * 290, 20, 220, 220); $g.InterpolationMode = 'NearestNeighbor'; $g.PixelOffsetMode = 'Half'
        for ($j = 0; $j -lt 2; $j++) { $x = 20 + $i * 290 + $j * 140; $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml(('#2b2b2b', '#dfe6ee')[$j]))), $x, 260, 132, 220); $q = $pic[$i + $(if ($j) { 3 } else { 10 })]; $t = Resize-Picture $q 16; $u = Resize-Picture $q 24; $g.DrawImage($t, $x + 10, 270, 112, 112); $g.DrawImage($t, $x + 20, 420, 16, 16); $g.DrawImage($u, $x + 70, 416, 24, 24) }
    }
    $g.Dispose(); $sheet.Save("$PSScriptRoot\preview.png")
} finally { Start-Sleep 1; Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
