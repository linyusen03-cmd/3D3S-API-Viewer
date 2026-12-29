param([switch]$Release,[switch]$Test)
$ErrorActionPreference='Stop'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if(-not (Test-Path -LiteralPath $compiler)){ throw '缺少 .NET Framework 4.x 的 x64 C# 编译器。' }
$dir=Join-Path $PSScriptRoot 'artifacts'
[void][IO.Directory]::CreateDirectory($dir)
$sourceDir=Join-Path $PSScriptRoot '源码'
$sources=@(Get-ChildItem -LiteralPath $sourceDir -File -Filter '*.cs' | Sort-Object Name | Select-Object -ExpandProperty FullName)
$icon=Join-Path $sourceDir 'viewer.ico'
$filename='3D3S API 请求查看器.exe'
$app=Join-Path $dir $filename
$options=@('/nologo','/codepage:65001','/platform:x64','/optimize+','/r:System.Web.Extensions.dll')
& $compiler @options /target:winexe "/win32icon:$icon" "/out:$app" $sources
if($LASTEXITCODE -ne 0){throw '编译失败。'}
if($Test){
 $tester=Join-Path $dir 'MonitorTests.exe'
 & $compiler @options /target:exe /main:MonitorTests "/out:$tester" $sources (Join-Path $PSScriptRoot '测试\MonitorTests.cs')
 if($LASTEXITCODE -ne 0){throw '测试程序编译失败。'}
 & $tester
 if($LASTEXITCODE -ne 0){throw '检查失败。'}
}
if($Release){
 Copy-Item -LiteralPath $app -Destination (Join-Path $PSScriptRoot $filename)
}
Get-FileHash -LiteralPath $app -Algorithm SHA256 | Format-List Hash,Path
