param(
    [string]$Dotnet = 'dotnet',
    [switch]$PortableOnly
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$stage = New-Item -ItemType Directory -Force "$PSScriptRoot/stage"
$build = New-Item -ItemType Directory (Join-Path $stage.FullName ("windows-" + [guid]::NewGuid()))
$app = Join-Path $build.FullName 'app'
$output = New-Item -ItemType Directory -Force "$repo/artifacts"
$project = Join-Path $repo 'src/DnaLinuxDesktop/DnaLinuxDesktop.csproj'
$version = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$Dotnet = (Get-Command $Dotnet -ErrorAction Stop).Source
try {
    & $Dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $app
    if ($LASTEXITCODE -ne 0) { throw 'Windows desktop publish failed' }
    if (!(Test-Path -LiteralPath "$app/DNA.exe")) { throw 'Missing Windows GUI executable DNA.exe' }
    foreach ($folder in 'engine', 'mcp') {
        $target = New-Item -ItemType Directory -Force (Join-Path $app $folder)
        Get-ChildItem -LiteralPath "$repo/src/$folder" -Filter '*.py' | Copy-Item -Destination $target.FullName -Force
    }
    Copy-Item -LiteralPath "$PSScriptRoot/dna-mcp.cmd" -Destination $app
    Copy-Item -LiteralPath "$repo/README.md" -Destination $app
    Copy-Item -LiteralPath "$repo/docs" -Destination $app -Recurse
    Copy-Item -LiteralPath "$repo/examples" -Destination $app -Recurse
    & "$PSScriptRoot/prepare_windows_runtime.ps1" -Destination $app
    & "$PSScriptRoot/prepare_windows_tools.ps1" -Destination (Join-Path $app tools)
    & "$app/python/python.exe" -B -s -X utf8 "$app/engine/dna_cli.py" --help | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Packaged engine failed to start' }
    $name = 'DNA-desktop-windows-x64'
    if (!$PortableOnly) {
        $wixDir = Join-Path $stage.FullName 'wix'
        $wix = Join-Path $wixDir 'wix.exe'
        if (!(Test-Path -LiteralPath $wix)) {
            & $Dotnet tool install wix --version 5.0.2 --tool-path $wixDir
            if ($LASTEXITCODE -ne 0) { throw 'WiX installation failed' }
        }
        & $wix build "$PSScriptRoot/DNA.wxs" -arch x64 -d "Version=$version" -d "AppDir=$app" -intermediateFolder "$build/wix" -pdbtype none -o "$build/$name.msi"
        if ($LASTEXITCODE -ne 0) { throw 'MSI build failed' }
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, "$build/$name.zip")
    $archives = Get-ChildItem -LiteralPath $build.FullName -File
    foreach ($item in $archives) {
        Move-Item -LiteralPath $item.FullName -Destination (Join-Path $output.FullName $item.Name) -Force
        Get-FileHash -LiteralPath (Join-Path $output.FullName $item.Name)
    }
} finally {
    # Only remove the unique build directory created by this invocation.
    $actual = (Resolve-Path -LiteralPath $build.FullName).Path
    if ((Split-Path $actual -Parent) -eq $stage.FullName -and (Split-Path $actual -Leaf) -match '^windows-[0-9a-f-]{36}$') {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
