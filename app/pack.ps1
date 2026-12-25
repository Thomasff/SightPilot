# Makes the installer: .lab\dist\SightPilot-<version>-Setup.exe. What goes in comes from the sources, from parts.ps1, from the packages
# and from Visual Studio (its C++ runtime). It stops if anything is missing.
# Needs .NET 10, Node, Visual Studio with C++ and Inno Setup 7, in .lab\env or installed.
#   -Have <folder>   see parts.ps1
#   -NoSetup         only the folder with the program, .lab\pack\app
param([string]$Have, [switch]$NoSetup)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$lab = Join-Path $root '.lab'
$pack = Join-Path $lab 'pack'
$app = Join-Path $pack 'app'
$version = ([xml](Get-Content (Join-Path $PSScriptRoot 'Directory.Build.props'))).Project.PropertyGroup.Version

function First([string]$what, [string[]]$paths) {
    foreach ($p in $paths) { if ($p -and (Test-Path -LiteralPath $p)) { return $p } }
    throw "$what is missing. Looked at: $($paths -join ', ')"
}
function Run([string]$program, [string[]]$with) {
    & $program @with
    if ($LASTEXITCODE -ne 0) { throw "$program ended with $LASTEXITCODE" }
}
function Installed([string]$name) { (Get-Command $name -ErrorAction SilentlyContinue | Select-Object -First 1).Source }

$dotnet = First '.NET 10' (Join-Path $lab 'env\dotnet10\dotnet.exe'), (Installed 'dotnet')
$npm = First 'Node' (Installed 'npm.cmd')
if (-not $env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = Join-Path $lab 'cache\nuget' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

& (Join-Path $PSScriptRoot 'parts.ps1') -Have $Have
if (Test-Path -LiteralPath $app) { Remove-Item -Recurse -Force -LiteralPath $app }

# The program with its own .NET. No paths of this computer in it.
Run $dotnet 'publish', (Join-Path $PSScriptRoot 'src\Shell'), '-c', 'Release', '-r', 'win-x64', '--self-contained', '--artifacts-path', (Join-Path $pack 'build'), '-o', $app,
    '-p:DebugType=none', "-p:PathMap=$root\=/", '-p:AllowedReferenceRelatedFileExtensions=none', '-v', 'q', '-nologo'
Get-ChildItem $app -File | Where-Object { $_.Extension -in '.pdb', '.xml' } | Remove-Item

# The pages.
Push-Location (Join-Path $PSScriptRoot 'web')
try { Run $npm 'run', 'build', '--', '--outDir', (Join-Path $app 'web') } finally { Pop-Location }

# What it reads.
foreach ($f in 'skills', 'preinstalled', 'en') { Copy-Item -Recurse (Join-Path $PSScriptRoot "fixtures\$f") (Join-Path $app "fixtures\$f") -Force -Container }
foreach ($f in 'models', 'llama') { Copy-Item -Recurse (Join-Path $lab "parts\$f") (Join-Path $app $f) }
Remove-Item (Join-Path $app 'llama\version.txt')
$where = & (First 'vswhere' (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe')) -latest -products '*' -property installationPath
$crt = Get-ChildItem (Join-Path $where 'VC\Redist\MSVC\*\x64\Microsoft.VC*.CRT') -Directory | Sort-Object { [version]$_.Parent.Parent.Name } | Select-Object -Last 1
if (-not $crt) { throw 'the C++ runtime of Visual Studio is missing' }
foreach ($f in 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll') { Copy-Item (Join-Path $crt.FullName $f) (Join-Path $app 'llama') }

# The licences: those that cannot be found in the packages are in the repository.
$licences = Join-Path $app 'licenses'
Copy-Item -Recurse (Join-Path $PSScriptRoot 'licenses') $licences
Copy-Item (Join-Path $root 'LICENSE') $app
Copy-Item (Join-Path $PSScriptRoot 'src\Agent\LICENSE-Python.txt') $licences
Move-Item (Join-Path $app 'llama\LICENSE-LLVM-OpenMP') (Join-Path $licences 'LICENSE-LLVM-OpenMP.txt')
function Licence([string]$name, [string]$folder) {
    $found = @(Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(licen[sc]e|notice|third-?party-?notices)')
    if (-not $found) { throw "no licence in $folder" }
    foreach ($f in $found) { Copy-Item -LiteralPath $f.FullName (Join-Path $licences ("$($name -replace '[@/]+', '-')-$($f.BaseName).txt".TrimStart('-'))) }
}
$runtime = (Get-Content (Join-Path $app 'SightPilot.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
$packages = @(foreach ($r in $runtime) { , @("$($r.name).Runtime.win-x64".ToLower(), $r.version) })
$packages += @('microsoft.web.webview2', '*'), @('system.numerics.tensors', '*'), @('system.security.cryptography.protecteddata', '*')
foreach ($p in $packages) {
    $at = Get-ChildItem (Join-Path $env:NUGET_PACKAGES $p[0]) -Directory -Filter $p[1] | Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $at) { throw "$($p[0]) $($p[1]) is not in $env:NUGET_PACKAGES" }
    Licence $p[0] $at.FullName
}
foreach ($p in 'preact', '@preact/signals', '@preact/signals-core', 'i18next', 'lucide-preact', 'markdown-it', 'linkify-it', 'mdurl', 'uc.micro', 'punycode.js') {
    Licence $p (Join-Path $PSScriptRoot "web\node_modules\$p")
}
Licence 'entities' (Join-Path $PSScriptRoot 'web\node_modules\markdown-it\node_modules\entities')   # the other one is only for building

# Everything there, and nothing of this computer in our own files.
foreach ($f in 'SightPilot.exe', 'SightPilot.Agent.exe', 'SightPilot.Core.dll', 'en\SightPilot.resources.dll', 'coreclr.dll', 'onnxruntime.dll', 'sherpa-onnx-c-api.dll', 'Work\parse.ps1',
    'web\bar.html', 'web\manager.html', 'fixtures\skills\docx\SKILL.md', 'fixtures\skills\docx\LICENSE.txt', 'fixtures\skills\pdf\LICENSE.txt', 'fixtures\preinstalled\apps',
    'fixtures\en\skills\docx\SKILL.md', 'fixtures\en\preinstalled\apps',
    'models\PP-OCRv6_det_small.onnx', 'models\PP-OCRv6_rec_small.onnx', 'models\silero_vad.onnx', 'llama\llama-server.exe', 'llama\ggml-cpu-x64.dll', 'llama\msvcp140.dll',
    'LICENSE', 'licenses\THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $app $f))) { throw "$f is missing" }
}
$latin = [Text.Encoding]::GetEncoding(28591)
foreach ($f in Get-ChildItem $app -File -Filter 'SightPilot*') {
    $bytes = [IO.File]::ReadAllBytes($f.FullName)
    foreach ($text in $latin.GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes)) {
        if ($text.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0) { throw "$($f.Name) tells where it was built" }
    }
}
$check = Start-Process (Join-Path $app 'SightPilot.exe') '--selftest' -Wait -PassThru -WindowStyle Hidden
if ($check.ExitCode -ne 0) { throw 'the self test failed' }
Write-Host ("ready $app, {0:N0} MB" -f ((Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum / 1MB))
if ($NoSetup) { return }

$iscc = First 'Inno Setup 7' (Join-Path $lab 'env\innosetup\ISCC.exe'), "$env:ProgramFiles\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe"
$dist = Join-Path $lab 'dist'
Run $iscc '/Qp', "/DVersion=$version", "/DFrom=$app", "/O$dist", (Join-Path $PSScriptRoot 'setup.iss')
$setup = Get-Item (Join-Path $dist "SightPilot-$version-Setup.exe")
Write-Host ("ready $($setup.FullName), {0:N0} MB, SHA256 $((Get-FileHash $setup.FullName -Algorithm SHA256).Hash)" -f ($setup.Length / 1MB))
