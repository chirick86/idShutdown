# idShutdown build script — ver. 26.12.6
# Собирает dist\idShutdown\ : idShutdown.exe + App\ (агент, иконка). Data\ создаётся приложением при первом запуске.
param([string]$OutDir = (Join-Path $PSScriptRoot 'dist\idShutdown'))
$ErrorActionPreference = 'Stop'

$src = Join-Path $PSScriptRoot 'src'
$obj = Join-Path $PSScriptRoot 'obj'
$appDir = Join-Path $OutDir 'App'
New-Item -ItemType Directory -Force $obj, $appDir | Out-Null

# --- компилятор: Roslyn из VS Build Tools (C# 7.3), иначе встроенный csc .NET Framework ---
$csc = Get-ChildItem 'C:\Program Files*\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe' -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
if (-not $csc) { throw 'Roslyn csc.exe не найден (нужны Visual Studio Build Tools)' }
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'

# --- иконка (PNG-в-ICO, 16..256) ---
Add-Type -AssemblyName System.Drawing
function New-PowerPng([int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([Drawing.Color]::Transparent)
    $pad = $size * 0.04
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(46, 160, 67))), $pad, $pad, $size - 2 * $pad, $size - 2 * $pad)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), ([Math]::Max(1.6, $size * 0.11))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $r = $size * 0.25; $c = $size / 2
    $g.DrawArc($pen, $c - $r, $c - $r + $size * 0.03, 2 * $r, 2 * $r, -55, 290)
    $g.DrawLine($pen, $c, $size * 0.19, $c, $size * 0.48)
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}
$ico = Join-Path $obj 'idShutdown.ico'
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = $sizes | ForEach-Object { , (New-PowerPng $_) }
$fs = [IO.File]::Create($ico); $bw = New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $pngs[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $bw.Write([byte[]]$d) }
$bw.Close()

# --- манифест (DPI-aware, asInvoker) ---
$manifest = Join-Path $obj 'app.manifest'
@'
<?xml version="1.0" encoding="utf-8"?>
<assembly manifestVersion="1.0" xmlns="urn:schemas-microsoft-com:asm.v1">
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v2">
    <security><requestedPrivileges xmlns="urn:schemas-microsoft-com:asm.v3">
      <requestedExecutionLevel level="asInvoker" uiAccess="false" />
    </requestedPrivileges></security>
  </trustInfo>
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1">
    <application><supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}" /></application>
  </compatibility>
  <application xmlns="urn:schemas-microsoft-com:asm.v3">
    <windowsSettings><dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true</dpiAware></windowsSettings>
  </application>
</assembly>
'@ | Set-Content -Encoding UTF8 $manifest

$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'Microsoft.CSharp.dll' |
    ForEach-Object { "/r:$fw\$_" }
$common = @('/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/langversion:7.3', '/codepage:65001',
    "/win32icon:$ico", "/win32manifest:$manifest") + $refs

function Invoke-Csc($out, $files) {
    & $csc @common "/out:$out" @files
    if ($LASTEXITCODE -ne 0) { throw "Ошибка компиляции $out" }
    Write-Host "OK  $out"
}

# Перед сборкой останавливаем запущенные копии GUI (агент — нет: им управляет служба)
Get-Process idShutdown -ErrorAction SilentlyContinue | Stop-Process -Force
$shared = @("$src\Common.cs", "$src\Theme.cs", "$src\Lang.cs")
Invoke-Csc (Join-Path $OutDir 'idShutdown.exe') ($shared + "$src\Gui.cs")
try { Invoke-Csc (Join-Path $appDir 'idShutdownAgent.exe') ($shared + "$src\Agent.cs") }
catch { Write-Warning "Агент не перезаписан (вероятно, запущен — выключите службу и пересоберите): $_" }
Copy-Item $ico (Join-Path $appDir 'idShutdown.ico') -Force

# --- словари: проверка ключей относительно en.ini и копирование в App\lang ---
function Get-LangKeys($file) { Get-Content $file -Encoding UTF8 | Where-Object { $_ -match '^[^;#].*?=' } | ForEach-Object { ($_ -split '=', 2)[0].Trim() } }
$enKeys = Get-LangKeys "$src\lang\en.ini"
foreach ($lf in Get-ChildItem "$src\lang\*.ini") {
    $k = Get-LangKeys $lf.FullName
    $missing = $enKeys | Where-Object { $_ -notin $k }
    $extra = $k | Where-Object { $_ -notin $enKeys }
    if ($missing -or $extra) { Write-Warning "$($lf.Name): нет [$($missing -join ', ')] лишние [$($extra -join ', ')]" }
}
$langOut = Join-Path $appDir 'lang'
New-Item -ItemType Directory -Force $langOut | Out-Null
Copy-Item "$src\lang\*.ini" $langOut -Force
Write-Host "OK  lang: $((Get-ChildItem $langOut).Count) files"