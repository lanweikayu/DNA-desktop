[CmdletBinding(DefaultParameterSetName = 'Installer')]
param(
    [Parameter(ParameterSetName = 'Installed', Mandatory)]
    [string]$AppDir,
    [Parameter(ParameterSetName = 'Installed')]
    [switch]$VerifyInstalledIcons,
    [string]$Dotnet = 'dotnet',
    [string]$Msi = (Join-Path $PSScriptRoot '../artifacts/DNA-desktop-windows-x64.msi')
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$Dotnet = (Get-Command $Dotnet -ErrorAction Stop).Source
. "$PSScriptRoot/windows_msi_icons.ps1"
if ($AppDir) {
    $AppDir = (Resolve-Path -LiteralPath $AppDir).Path
}
if (!$AppDir -or $VerifyInstalledIcons -or $PSBoundParameters.ContainsKey('Msi')) {
    $Msi = (Resolve-Path -LiteralPath $Msi).Path
    $msiIcon = Get-MsiIconInfo $Msi
}
$scratch = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) ("dna-win-tests-" + [guid]::NewGuid()))
$envNames = 'DNA_TEST_APP_DIR', 'DNA_PYTHON', 'DNA_TOOLS_DIR', 'DNA_HOME', 'DNA_ENGINE', 'DNA_MCP_SERVER', 'PYTHONUTF8', 'PYTHONIOENCODING', 'PATH'
$previous = @{}
foreach ($key in $envNames) { $previous[$key] = [Environment]::GetEnvironmentVariable($key) }

function Invoke-Test([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Test failed ($LASTEXITCODE): $Executable $Arguments" }
}

Push-Location -LiteralPath $repo
try {
    if (!$AppDir) {
        $image = Join-Path $scratch.FullName 'MSI image'
        $log = Join-Path $scratch.FullName 'msiexec.log'
        $arguments = '/a "{0}" /qn /norestart TARGETDIR="{1}" /l*v "{2}"' -f $Msi, $image, $log
        $process = Start-Process msiexec.exe -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
        if ($process.ExitCode -ne 0) {
            if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 30 | Out-Host }
            throw "MSI administrative installation failed ($($process.ExitCode)): $Msi"
        }
        $AppDir = Join-Path $image 'PFiles64/DNA Desktop'
    }
    $app = (Resolve-Path -LiteralPath $AppDir).Path
    $exe = Join-Path $app 'DNA.exe'
    if ($msiIcon -and (Get-FileHash -LiteralPath $exe).Hash -ne $msiIcon.Hash) {
        throw 'MSI Icon.Data differs from the packaged DNA.exe'
    }
    $iconPaths = @($exe)
    if ($VerifyInstalledIcons) {
        $iconPaths += Get-InstalledIconPaths $msiIcon.ProductCode $exe
    }
    Test-ShellIconPixels "$repo/src/DnaLinuxDesktop/Assets/dna-logo.ico" $iconPaths
    $python = Join-Path $app 'python/python.exe'
    $env:DNA_PYTHON = $python
    $env:DNA_TOOLS_DIR = Join-Path $app tools
    $env:DNA_TEST_APP_DIR = $app
    $env:DNA_HOME = Join-Path $scratch.FullName home
    $env:DNA_ENGINE = $null
    $env:DNA_MCP_SERVER = $null
    $env:PYTHONUTF8 = '1'
    $env:PYTHONIOENCODING = 'utf-8'
    $env:PATH = "$app/git/cmd;$env:PATH"
    foreach ($document in 'README.md', 'docs/DEVELOPMENT.md', 'docs/PLUGIN_GUIDE.md', 'docs/MCP_GUIDE.md') {
        if ((Get-FileHash -LiteralPath "$app/$document").Hash -ne (Get-FileHash -LiteralPath "$repo/$document").Hash) {
            throw "Packaged document differs from source: $document"
        }
    }
    $reply = '{"jsonrpc":"2.0","id":1,"method":"ping"}' | & "$app/dna-mcp.cmd"
    $response = $reply | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $response.id -ne 1 -or $null -eq $response.result) {
        throw "Packaged dna-mcp.cmd failed its stdio check: $reply"
    }
    Invoke-Test $python @('-B', '-s', '-m', 'unittest', 'discover', '-s', 'tests')
    Invoke-Test $python @('-B', '-s', 'tests/test_version_package.py', $app)
    Invoke-Test $python @('-B', '-s', 'tests/run_e2e_tests.py')
    Invoke-Test $python @('-B', '-s', 'tests/test_mcp_server.py')
    Invoke-Test $Dotnet @('run', '--project', 'tests/DnaServiceTests', '-c', 'Release')
    Invoke-Test $Dotnet @('run', '--project', 'tests/EditorCutTests', '-c', 'Release')
} finally {
    Pop-Location
    foreach ($key in $envNames) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    $actual = (Resolve-Path -LiteralPath $scratch.FullName).Path
    if ([IO.Path]::GetDirectoryName($actual) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        (Split-Path $actual -Leaf) -match '^dna-win-tests-[0-9a-f-]{36}$') {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
