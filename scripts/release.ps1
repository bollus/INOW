#Requires -Version 7.0
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$Tag
)

$ErrorActionPreference = 'Stop'
$version = $Tag.Substring(1)
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root "obj/release/$([guid]::NewGuid().ToString('N'))"
$publish = Join-Path $stage 'publish'
$package = Join-Path $stage 'INOW'
$licenses = Join-Path $package 'Licenses'
$artifacts = Join-Path $root "obj/release/$Tag"
$archiveName = 'INOW-Windows-x64.zip'
New-Item -ItemType Directory -Path $licenses, $artifacts -Force | Out-Null

Push-Location $root
try {
    dotnet publish INOW.csproj -c Release -r win-x64 --self-contained true `
        -p:Version=$version -p:PublishSingleFile=true -p:DebugType=None `
        -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $publish
    if ($LASTEXITCODE) { throw 'dotnet publish failed' }

    # Only explicitly listed distribution files enter the public archive.
    Copy-Item -LiteralPath "$publish/INOW.exe", "$PSScriptRoot/使用说明.txt" -Destination $package
    Copy-Item -LiteralPath "$publish/Composition-LICENSE.txt", "$publish/Emoji-LICENSE.txt" -Destination $licenses

    # Read the resolved runtime and dependency versions, not the machine's newest cache entries.
    $assets = Get-Content obj/project.assets.json -Raw | ConvertFrom-Json -AsHashtable
    $packages = $assets.project.restore.packagesPath
    $framework = @($assets.project.frameworks.Values)[0]
    foreach ($id in 'Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64') {
        $dependency = $framework.downloadDependencies | Where-Object name -EQ $id
        if (!$dependency) { throw "Missing runtime $id" }
        $runtime = $dependency.version.TrimStart('[').Split(',')[0]
        $dir = Join-Path $packages "$($id.ToLowerInvariant())/$runtime"
        if ($id -like '*WindowsDesktop*') {
            Copy-Item -LiteralPath "$dir/LICENSE" -Destination "$licenses/WindowsDesktop-LICENSE.txt"
        } else {
            foreach ($file in 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') {
                Copy-Item -LiteralPath "$dir/$file" -Destination "$licenses/DotNet-$file"
            }
        }
    }
    foreach ($entry in $assets.libraries.Values) {
        if ($entry.path -notlike 'system.*/*') { continue }
        $dir = Join-Path $packages $entry.path
        $name = $entry.path.Split('/')[0]
        foreach ($file in 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') {
            Copy-Item -LiteralPath "$dir/$file" -Destination "$licenses/$name-$file"
        }
    }

    $zip = Join-Path $stage $archiveName
    [IO.Compression.ZipFile]::CreateFromDirectory($package, $zip, [IO.Compression.CompressionLevel]::Fastest, $true, [Text.Encoding]::UTF8)
    $verify = Join-Path $stage 'verify'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $verify)
    $exe = Join-Path $verify 'INOW/INOW.exe'
    if ((Get-Item $exe).VersionInfo.ProductVersion.Split('+')[0] -ne $version) {
        throw 'The executable version does not match the tag'
    }
    $proc = Start-Process -FilePath $exe -WindowStyle Hidden -WorkingDirectory $verify `
        -ArgumentList '--check','check.png' -Wait -PassThru
    if ($proc.ExitCode -ne 0) {
        if (Test-Path "$verify/check.png.error.txt") { Get-Content "$verify/check.png.error.txt" }
        throw "Packaged executable failed self-check ($($proc.ExitCode))"
    }
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Copy-Item -LiteralPath $zip -Destination $artifacts -Force
    "$hash  $archiveName" | Set-Content -LiteralPath "$artifacts/$archiveName.sha256" -Encoding ascii
    Write-Host "Verified $Tag in $artifacts ($hash)"
} finally {
    Pop-Location
}
