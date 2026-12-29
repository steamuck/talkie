# Fills native/listen with the prebuilt transcribe.cpp (MIT, https://github.com/handy-computer/transcribe.cpp).
# It brings a ggml of its own that must not meet the one of llama.dll in the same process, so ggml.dll and ggml-base.dll
# get the names tgml.dll and tgml-base.dll here, in the file names as well as in the import tables of all files.
#   -Archive   an already downloaded package
param([string]$Archive)
$ErrorActionPreference = 'Stop'
$url = 'https://github.com/handy-computer/transcribe.cpp/releases/download/v0.6.0/transcribe-native-0.6.0-windows-x86_64-cpu-vulkan.tar.gz'
$sha = 'd30604227513b5b6545544940806379b5d4e2349efd47265d4db6611cdab453f'
$root = Split-Path $PSScriptRoot; $out = Join-Path $root 'native\listen'
$work = Join-Path ([IO.Path]::GetTempPath()) ('talkie-listen-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
  if (!$Archive) { $Archive = Join-Path $work 'package.tar.gz'; Invoke-WebRequest $url -OutFile $Archive -UseBasicParsing }
  if ((Get-FileHash $Archive -Algorithm SHA256).Hash -ne $sha) { throw 'The package is not the expected one.' }
  & (Join-Path $env:SystemRoot 'System32\tar.exe') -xzf $Archive -C $work
  if ($LASTEXITCODE) { throw 'The package could not be unpacked.' }
  $from = Get-ChildItem $work -Recurse -Filter transcribe.dll | Select-Object -First 1 -ExpandProperty DirectoryName
  if (Test-Path $out) { Remove-Item $out -Recurse -Force }
  New-Item -ItemType Directory $out | Out-Null
  $latin = [Text.Encoding]::GetEncoding(28591)
  foreach ($f in Get-ChildItem $from -Filter *.dll) {
    $text = $latin.GetString([IO.File]::ReadAllBytes($f.FullName)).Replace("ggml-base.dll`0", "tgml-base.dll`0").Replace("ggml.dll`0", "tgml.dll`0")
    $name = switch ($f.Name) { 'ggml.dll' { 'tgml.dll' } 'ggml-base.dll' { 'tgml-base.dll' } default { $_ } }
    [IO.File]::WriteAllBytes((Join-Path $out $name), $latin.GetBytes($text))
  }
  # The Microsoft runtime for computers that do not have it yet
  foreach ($n in 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll') { Copy-Item (Join-Path $root "native\cpu\$n") $out }
  $licenses = Join-Path $root 'native\licenses\transcribe'
  if (Test-Path $licenses) { Remove-Item $licenses -Recurse -Force }
  Copy-Item (Join-Path $from 'licenses') $licenses -Recurse
} finally { Remove-Item $work -Recurse -Force }
Get-ChildItem $out | Select-Object Name, Length | Format-Table -AutoSize
