# Builds native/listen/balbal_ops.dll. Needs the C++ tools of Visual Studio and one build of Talkie before (for the ONNX Runtime headers).
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe') -products * -latest -property installationPath
$version = ([xml](Get-Content (Join-Path $root 'src\Talkie.Core\Talkie.Core.csproj'))).SelectSingleNode("//PackageReference[@Include='Microsoft.ML.OnnxRuntime']").Version
$include = Join-Path $env:USERPROFILE ".nuget\packages\microsoft.ml.onnxruntime\$version\build\native\include"
$work = Join-Path ([IO.Path]::GetTempPath()) ('talkie-ops-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$out = Join-Path $root 'native\listen\balbal_ops.dll'
$line = "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cl /nologo /std:c++17 /O2 /arch:AVX2 /EHsc /MT /LD /W3 /I`"$include`" `"$PSScriptRoot\balbal_ops.cc`" /Fo`"$work\\`" /Fe`"$out`" /link /IMPLIB:`"$work\ops.lib`" /INCREMENTAL:NO"
Set-Content (Join-Path $work 'build.cmd') $line -Encoding ascii
cmd /c (Join-Path $work 'build.cmd')
$failed = $LASTEXITCODE
Remove-Item $work -Recurse -Force
if ($failed) { exit $failed }
Get-Item $out | Select-Object Name, Length
