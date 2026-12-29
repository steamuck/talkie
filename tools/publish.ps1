# Builds dist/Talkie: a folder that runs on any 64-bit Windows 10/11 without installing anything.
#   -Models   also puts the downloaded models in (as hard links, so they take no extra space on this disk)
#   -Zip      only makes dist/Talkie-VERSION-win-x64.zip for a release: no models (Talkie downloads them) and never anybody's settings
param([switch]$Models, [switch]$Zip, [string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot; $out = Join-Path $root 'dist\Talkie'; $new = Join-Path $root 'dist\new'
if (Test-Path $new) { Remove-Item $new -Recurse -Force }
& $Dotnet publish (Join-Path $root 'src\Talkie') -c Release -o $new --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:GenerateDocumentationFile=false -v q
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Remove-Item (Join-Path $new '*.lib')
foreach ($d in 'native', 'assets') { Copy-Item (Join-Path $root $d) $new -Recurse }
Copy-Item (Join-Path $root 'KULLANIM.md'), (Join-Path $root 'GUIDE.md'), (Join-Path $root 'LISANSLAR.md') $new

if ($Zip) {
  $version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
  $file = Join-Path $root "dist\Talkie-$version-win-x64.zip"; $stage = Join-Path $root 'dist\zip'
  if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
  New-Item -ItemType Directory $stage | Out-Null
  Move-Item $new (Join-Path $stage 'Talkie')
  if (Test-Path $file) { Remove-Item $file }
  & (Join-Path $env:SystemRoot 'System32\tar.exe') -a -c -f $file -C $stage Talkie
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
  Remove-Item $stage -Recurse -Force
  Get-FileHash $file -Algorithm SHA256 | Format-List Hash, Path
  exit
}

# Everything is ready; only now is the old version replaced. A running Talkie keeps its files under another name until it is closed.
New-Item -ItemType Directory -Force $out | Out-Null
foreach ($old in Get-ChildItem $out -Exclude data, models) {
  try { Remove-Item $old.FullName -Recurse -Force }
  catch { Get-ChildItem $old.FullName -Recurse -File | Where-Object Extension -ne '.old' | ForEach-Object { Move-Item $_.FullName ($_.FullName + '.old') -Force } }
}
Copy-Item (Join-Path $new '*') $out -Recurse -Force
Remove-Item $new -Recurse -Force
if ($Models) {
  $from = Join-Path $root 'models'
  foreach ($f in Get-ChildItem $from -Recurse -File) {
    $to = Join-Path (Join-Path $out 'models') $f.FullName.Substring($from.Length + 1)
    if (Test-Path $to) { continue }
    New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
    New-Item -ItemType HardLink -Path $to -Target $f.FullName | Out-Null
  }
}
Get-ChildItem $out | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($(if ($_.PSIsContainer) { (Get-ChildItem $_.FullName -Recurse -File | Measure-Object Length -Sum).Sum } else { $_.Length }) / 1MB, 1) } } | Format-Table -AutoSize
