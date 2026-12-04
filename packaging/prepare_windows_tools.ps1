param(
    [Parameter(Mandatory = $true)][string]$Destination,
    [string]$CacheDirectory = (Join-Path $env:LOCALAPPDATA 'DNA-build-cache\tools')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$CacheDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($CacheDirectory)
$null = [IO.Directory]::CreateDirectory($Destination)
$null = [IO.Directory]::CreateDirectory($CacheDirectory)
$tools = Get-Content (Join-Path $PSScriptRoot 'windows-tools.lock.json') -Raw -Encoding UTF8 | ConvertFrom-Json

function Test-Digest([string]$Path, [string]$Expected) {
    (Test-Path -LiteralPath $Path -PathType Leaf) -and ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Expected)
}

function Get-CachedFile([string]$Url, [string]$Digest) {
    $file = Join-Path $CacheDirectory $Digest
    if (Test-Digest $file $Digest) { return $file }
    $download = Join-Path $CacheDirectory ([Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        $urls = @($Url)
        if ($Url.StartsWith('https://mirrors.dotsrc.org/cygwin/')) {
            $urls += $Url.Replace('mirrors.dotsrc.org/cygwin/', 'mirrors.kernel.org/sourceware/cygwin/')
        } elseif ($Url -match '^https://raw\.githubusercontent\.com/([^/]+/[^/]+)/([a-f0-9]{40})/(.+)$') {
            $urls += "https://cdn.jsdelivr.net/gh/$($Matches[1])@$($Matches[2])/$($Matches[3])"
        }
        foreach ($candidate in $urls) {
            try {
                Invoke-WebRequest -UseBasicParsing -Uri $candidate -OutFile $download
                if (!(Test-Digest $download $Digest)) { throw "SHA-256 mismatch for $candidate" }
                Copy-Item -LiteralPath $download -Destination $file -Force
                return $file
            } catch {
                if ($candidate -eq $urls[-1]) { throw }
            }
        }
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download -Force }
    }
}

$scratch = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('dna-tools-' + [Guid]::NewGuid().ToString('N')))).FullName
try {
    foreach ($tool in $tools) {
        $target = Join-Path $Destination $tool.name
        if (Test-Digest $target $tool.sha256) { continue }
        Write-Host "Preparing $($tool.name)"
        if ($tool.local) {
            $source = Join-Path $PSScriptRoot $tool.local
        } elseif ($tool.member) {
            $archive = Get-CachedFile $tool.url $tool.archiveSha256
            # These tools can open ASCII relative names even under a Unicode working directory.
            Copy-Item -LiteralPath $archive -Destination (Join-Path $scratch 'package.bin') -Force
            Push-Location -LiteralPath $scratch
            try {
                $localArchive = 'package.bin'
                if ($tool.url.EndsWith('.tar.zst')) {
                    # Windows 10 tar builds may lack zstd support.
                    & (Join-Path $Destination 'zstd.exe') -q -d -f $localArchive -o package.tar
                    if ($LASTEXITCODE -ne 0) { throw "Cannot decompress $($tool.url)" }
                    $localArchive = 'package.tar'
                }
                & tar.exe -xf $localArchive $tool.member
                if ($LASTEXITCODE -ne 0) { throw "Cannot extract $($tool.member)" }
            } finally {
                Pop-Location
            }
            $source = Join-Path $scratch $tool.member
        } else {
            $source = Get-CachedFile $tool.url $tool.sha256
        }
        if (!(Test-Digest $source $tool.sha256)) { throw "Invalid SHA-256 for $($tool.name)" }
        Copy-Item -LiteralPath $source -Destination $target -Force
    }
    $notices = Join-Path $Destination 'licenses'
    $null = [IO.Directory]::CreateDirectory($notices)
    Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'windows-licenses') -File | Copy-Item -Destination $notices -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'windows-tools.lock.json') -Destination $notices -Force
    Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'windows-f2fs') -File |
        Where-Object Extension -ne '.exe' | Copy-Item -Destination $notices -Force
} finally {
    # Only remove the unique temporary directory created by this invocation.
    $tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    if ((Split-Path -Parent $scratch) -eq $tempParent -and (Split-Path -Leaf $scratch) -match '^dna-tools-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
