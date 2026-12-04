param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$lock = Get-Content -Raw -LiteralPath "$PSScriptRoot/windows-runtime.lock.json" | ConvertFrom-Json
$cache = New-Item -ItemType Directory -Force "$PSScriptRoot/stage/downloads"
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Expand-PinnedArchive($Entry, [string]$Target) {
    $name = [IO.Path]::GetFileName(([uri]$Entry.url).AbsolutePath)
    $archive = Join-Path $cache.FullName $name
    if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $Entry.sha256) {
        $tmp = "$archive.$([guid]::NewGuid()).tmp"
        try {
            curl.exe --fail --silent --show-error --location --retry 3 $Entry.url --output $tmp
            if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $tmp).Hash -ne $Entry.sha256) {
                throw "Download or SHA-256 verification failed for $name"
            }
            Move-Item -LiteralPath $tmp -Destination $archive -Force
        } finally {
            if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp }
        }
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $Target)
}

$pyDir = Join-Path $Destination python
Expand-PinnedArchive $lock.python $pyDir
# Use standard script-relative imports for the engine and user-installed plugins.
Remove-Item -LiteralPath "$pyDir/python314._pth"
$site = New-Item -ItemType Directory -Force "$pyDir/Lib/site-packages"
foreach ($wheel in $lock.wheels) {
    Expand-PinnedArchive $wheel $site.FullName
}
Expand-PinnedArchive $lock.git (Join-Path $Destination git)
& "$pyDir/python.exe" -B -s -c "import httpx, sqlite3, compression.zstd, google.protobuf"
if ($LASTEXITCODE -ne 0) { throw 'Packaged Python failed its import check' }
& "$Destination/git/cmd/git.exe" --version
if ($LASTEXITCODE -ne 0) { throw 'Packaged Git failed to start' }
