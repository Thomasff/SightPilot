# Gets what SightPilot needs and does not build itself: the models that read text and notice speech, and llama.cpp, which runs the
# model for speech. Puts it in .lab\parts, where a program built here looks for it; the installer takes it from there. Run it once,
# and again after a change here. Nothing is taken that is not exactly what is written here.
#   -Have <folder>   first looks there for files that were already downloaded, and links or copies them
param([string]$Have)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # it makes downloads many times slower
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$lab = Join-Path (Split-Path $PSScriptRoot) '.lab'
$parts = Join-Path $lab 'parts'
$cache = Join-Path $lab 'cache\parts'
$ocr = 'https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv6'
$files = @(
    @{ To = 'models\PP-OCRv6_det_small.onnx'; From = "$ocr/det/PP-OCRv6_det_small.onnx"; Hash = '090f04abcd9d9a7498bc4ebf677e4cb9bdce1fe4197ddb7e529f1ef44e1ff94f' }
    @{ To = 'models\PP-OCRv6_rec_small.onnx'; From = "$ocr/rec/PP-OCRv6_rec_small.onnx"; Hash = '6f327246b50388f3c176ae304bd95767ea6dc0c9ae92153ef8cbe210b3c14884' }
    @{ To = 'models\silero_vad.onnx'; From = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx'; Hash = '9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6' }
)
$llama = @{ Name = 'llama-b13368-bin-win-cpu-x64.zip'; Hash = '6ddc1b22f4d41c191097cb1474e6ccc64d76f006c2b178cb04c61e64cddc103f' }
$llama.From = "https://github.com/ggml-org/llama.cpp/releases/download/b13368/$($llama.Name)"
# Of its programs only the server, with a library for each kind of processor.
$needed = '^(llama-server\.exe|(llama-server-impl|llama-common|llama|mtmd|ggml|ggml-base|ggml-cpu-\w+|libomp)\.dll|LICENSE.*)$'

function Test-File($path, $hash) { (Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $hash }

function Get-File($to, $from, $hash) {
    if (Test-File $to $hash) { return }
    New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
    if ($Have) {
        foreach ($f in Get-ChildItem -LiteralPath $Have -Recurse -File -Filter (Split-Path $to -Leaf)) {
            if (-not (Test-File $f.FullName $hash)) { continue }
            if (Test-Path -LiteralPath $to) { Remove-Item -LiteralPath $to }
            try { New-Item -ItemType HardLink -Path $to -Target $f.FullName | Out-Null } catch { Copy-Item -LiteralPath $f.FullName $to }
            Write-Host "have  $to"
            return
        }
    }
    Write-Host "get   $from"
    Invoke-WebRequest $from -OutFile "$to.part" -UseBasicParsing
    if (-not (Test-File "$to.part" $hash)) {
        Remove-Item -LiteralPath "$to.part"
        throw "not the file it should be: $from"
    }
    Move-Item -LiteralPath "$to.part" $to -Force
}

foreach ($f in $files) { Get-File (Join-Path $parts $f.To) $f.From $f.Hash }

$zip = Join-Path $cache $llama.Name
$to = Join-Path $parts 'llama'
$stamp = Join-Path $to 'version.txt'   # written last: without it something is missing
if (-not (Test-Path $stamp) -or (Get-Content $stamp) -ne $llama.Name) {
    Get-File $zip $llama.From $llama.Hash
    if (Test-Path $to) { Remove-Item -Recurse -Force $to }
    New-Item -ItemType Directory $to | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($e in $archive.Entries) {
            if ($e.Name -match $needed) { [IO.Compression.ZipFileExtensions]::ExtractToFile($e, (Join-Path $to $e.Name)) }
        }
    } finally { $archive.Dispose() }
    if (-not (Test-Path (Join-Path $to 'llama-server.exe'))) { throw 'no server in llama.cpp' }
    Set-Content $stamp $llama.Name -Encoding ascii
}
Write-Host "ready $parts"
