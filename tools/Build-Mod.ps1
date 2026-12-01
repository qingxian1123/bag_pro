param([Parameter(Mandatory)][string]$GamePath)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$game = (Resolve-Path -LiteralPath $GamePath).Path
$managed = Join-Path $game '7DaysToDie_Data/Managed'
$references = @('mscorlib.dll', 'System.dll', 'System.Core.dll', 'netstandard.dll', 'Assembly-CSharp.dll', 'UnityEngine.CoreModule.dll') |
    ForEach-Object { Join-Path $managed $_ }
$references += Join-Path $game 'Mods/0_TFP_Harmony/0Harmony.dll'
foreach ($reference in $references) {
    if (-not (Test-Path -LiteralPath $reference -PathType Leaf)) { throw "Missing game assembly: $reference" }
}

$dotnet = (Get-Command dotnet -CommandType Application).Source
$sdk = & $dotnet --list-sdks | Select-Object -Last 1
if ($sdk -notmatch '^(\S+) \[(.+)\]$') { throw 'Install a .NET SDK to build the mod.' }
$compiler = Join-Path $Matches[2] "$($Matches[1])/Roslyn/bincore/csc.dll"
$work = Join-Path $root '.work'
$dist = Join-Path $root 'dist'
$null = New-Item -ItemType Directory -Force -Path $work, $dist

& (Join-Path $PSScriptRoot 'Validate-Mod.ps1') -GamePath $game
$dll = Join-Path $work 'BackpackCategories.dll'
$compilerReferences = $references | ForEach-Object { '/reference:' + $_ }
$sources = 'BackpackLayout.cs', 'CategoryMod.cs', 'CategoryView.cs' | ForEach-Object { Join-Path $root ('src/' + $_) }
& $dotnet $compiler /nologo /nostdlib+ /target:library /langversion:latest /optimize+ /deterministic+ "/out:$dll" @compilerReferences @sources
if ($LASTEXITCODE -ne 0) { throw "Mod assembly compilation failed ($LASTEXITCODE)." }

[xml]$info = Get-Content -Raw -LiteralPath (Join-Path $root 'ModInfo.xml')
$name = $info.SelectSingleNode('/xml/Name').GetAttribute('value')
$version = $info.SelectSingleNode('/xml/Version').GetAttribute('value')
if ($name -notmatch '^[a-zA-Z0-9-]+$' -or $version -notmatch '^\d+(\.\d+)+$') { throw 'Invalid mod name or version.' }

$temporaryZip = Join-Path $work ([Guid]::NewGuid().ToString() + '.zip')
$release = Join-Path $dist "$name-v$version.zip"
$files = Get-ChildItem -LiteralPath (Join-Path $root 'Config') -Recurse -File | ForEach-Object FullName
$files = @($files) + (Join-Path $root 'ModInfo.xml')
try {
    $archive = [IO.Compression.ZipFile]::Open($temporaryZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($root, $file).Replace('\', '/')
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, "$name/$relative")
        }
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $dll, "$name/BackpackCategories.dll")
    } finally {
        $archive.Dispose()
    }
    [IO.File]::Move($temporaryZip, $release, $true)
} finally {
    if (Test-Path -LiteralPath $temporaryZip) { Remove-Item -LiteralPath $temporaryZip }
}
Write-Output "Built $release"
