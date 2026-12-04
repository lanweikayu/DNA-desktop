function Get-MsiIconInfo([string]$Msi) {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.OpenDatabase($Msi, 0)
    function Read-Record([string]$Sql) {
        $view = $database.OpenView($Sql)
        try {
            $null = $view.Execute()
            $record = $view.Fetch()
            if (!$record) { throw "Missing MSI record: $Sql" }
            return ,$record
        } finally {
            $null = $view.Close()
        }
    }
    try {
        $arp = Read-Record 'SELECT `Value` FROM `Property` WHERE `Property` = ''ARPPRODUCTICON'''
        $link = Read-Record 'SELECT `Icon_`, `IconIndex` FROM `Shortcut` WHERE `Shortcut` = ''StartMenu'''
        if ($arp.StringData(1) -cne 'DnaIcon.exe' -or $link.StringData(1) -cne $arp.StringData(1) -or $link.StringData(2) -ne '0') {
            throw 'The MSI must use DnaIcon.exe for the app list and index 0 for the Start menu shortcut'
        }
        $icon = Read-Record 'SELECT `Data` FROM `Icon` WHERE `Name` = ''DnaIcon.exe'''
        $size = $icon.DataSize(1)
        # msiReadStreamBytes maps each byte to a Unicode character in the range 0..255.
        $bytes = [Text.Encoding]::GetEncoding(28591).GetBytes($icon.ReadStream(1, $size, 1))
        if (!$size -or $bytes.Length -ne $size) { throw 'Incomplete MSI icon stream' }
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '')
        } finally {
            $sha.Dispose()
        }
        $product = Read-Record 'SELECT `Value` FROM `Property` WHERE `Property` = ''ProductCode'''
        return [PSCustomObject]@{ Hash = $hash; ProductCode = $product.StringData(1) }
    } finally {
        $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($database)
        $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
    }
}

function Get-InstalledIconPaths([string]$ProductCode, [string]$Exe) {
    $key = "HKLM:/SOFTWARE/Microsoft/Windows/CurrentVersion/Uninstall/$ProductCode"
    $displayIcon = (Get-ItemProperty -LiteralPath $key -Name DisplayIcon).DisplayIcon
    if ($displayIcon -notmatch '^\s*"?([^"]+?\.exe)"?\s*(?:,\s*0)?\s*$') {
        throw "Unexpected installed DisplayIcon: $displayIcon"
    }
    $arpIcon = [Environment]::ExpandEnvironmentVariables($Matches[1])
    if ((Get-FileHash -LiteralPath $arpIcon).Hash -ne (Get-FileHash -LiteralPath $Exe).Hash) {
        throw 'The registered app icon differs from DNA.exe'
    }
    $menu = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'DNA-desktop-windows.lnk'
    $arpIcon
    $menu
}

function Test-ShellIconPixels([string]$Logo, [string[]]$Paths) {
    if (!('DnaTest.ShellIcons' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace DnaTest {
    public static class ShellIcons {
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        private struct FileInfo {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Display;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=80)] public string Type;
        }
        [DllImport("shell32", CharSet=CharSet.Unicode)]
        private static extern UIntPtr SHGetFileInfo(string path, uint attributes, out FileInfo info, uint size, uint flags);
        [DllImport("user32")]
        public static extern bool DestroyIcon(IntPtr icon);
        public static IntPtr Get(string path, bool small) {
            FileInfo info;
            if (SHGetFileInfo(path, 0, out info, (uint)Marshal.SizeOf(typeof(FileInfo)), small ? 0x101u : 0x100u) == UIntPtr.Zero)
                throw new InvalidOperationException("Shell could not load icon for " + path);
            return info.Icon;
        }
    }
}
'@
    }
    Add-Type -AssemblyName System.Drawing
    function Get-IconPixels([string]$Path, [bool]$Small) {
        $handle = [DnaTest.ShellIcons]::Get((Resolve-Path -LiteralPath $Path).Path, $Small)
        try {
            $icon = [Drawing.Icon]::FromHandle($handle)
            try { $bitmap = $icon.ToBitmap() } finally { $icon.Dispose() }
            try {
                # Exclude the lower left where Windows may draw the shortcut overlay.
                for ($y = 0; $y -lt $bitmap.Height; $y++) {
                    for ($x = 0; $x -lt $bitmap.Width; $x++) {
                        if ($x -ge $bitmap.Width / 2 -or $y -lt $bitmap.Height / 2) {
                            $bitmap.GetPixel($x, $y).ToArgb()
                        }
                    }
                }
            } finally { $bitmap.Dispose() }
        } finally { $null = [DnaTest.ShellIcons]::DestroyIcon($handle) }
    }
    foreach ($small in $true, $false) {
        $expected = (Get-IconPixels $Logo $small) -join ','
        foreach ($path in $paths) {
            if (((Get-IconPixels $path $small) -join ',') -ne $expected) {
                throw "Shell icon differs from project logo: $path (small=$small)"
            }
        }
    }
}
