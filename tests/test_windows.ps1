param(
    [string]$AppDir,
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$Dotnet = (Get-Command $Dotnet -ErrorAction Stop).Source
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
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $AppDir = Join-Path $scratch.FullName 'app'
        [IO.Compression.ZipFile]::ExtractToDirectory("$repo/artifacts/DNA-desktop-windows-x64.zip", $AppDir)
    }
    $app = (Resolve-Path -LiteralPath $AppDir).Path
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
