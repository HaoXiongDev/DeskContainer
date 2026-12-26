param(
    [string]$OutputDirectory,
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$RuntimeIdentifier = 'win-x64',
    [version]$Version
)

$repository = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repository "build/Publish/$RuntimeIdentifier"
}
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$platform = if ($RuntimeIdentifier -eq 'win-arm64') { 'ARM64' } else { 'x64' }
$publishOptions = @('-c', 'Release', '-r', $RuntimeIdentifier, "-p:Platform=$platform")
if ($Version) {
    $publishOptions += "-p:Version=$Version"
}

Push-Location -LiteralPath $repository
try {
    dotnet publish src/DeskContainer.App/DeskContainer.App.csproj @publishOptions -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw 'DeskContainer 发布失败。' }

    dotnet publish src/DeskContainer.Guardian/DeskContainer.Guardian.csproj @publishOptions -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw 'DeskContainer.Guardian 发布失败。' }

    $settingsDirectory = Join-Path $OutputDirectory 'Settings'
    $stagingDirectory = Join-Path $OutputDirectory ("Settings.publish-" + [guid]::NewGuid())
    $backupDirectory = Join-Path $stagingDirectory 'previous'
    $newDirectory = Join-Path $stagingDirectory 'new'
    $settingsPublished = $false
    try {
        dotnet publish src/DeskContainer.Settings/DeskContainer.Settings.csproj @publishOptions -o $newDirectory
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $newDirectory 'DeskContainer.Settings.exe') -PathType Leaf)) {
            throw 'DeskContainer 设置程序发布失败。'
        }

        if (Test-Path -LiteralPath $settingsDirectory) {
            [IO.Directory]::Move($settingsDirectory, $backupDirectory)
        }
        try {
            [IO.Directory]::Move($newDirectory, $settingsDirectory)
        }
        catch {
            if (Test-Path -LiteralPath $backupDirectory) {
                [IO.Directory]::Move($backupDirectory, $settingsDirectory)
            }
            throw
        }
        $settingsPublished = $true
        # dotnet publish overwrites matching files and leaves obsolete files in place.
        foreach ($legacyName in @('av_libglesv2.dll', 'libHarfBuzzSharp.dll', 'libHarfBuzzSharp.pdb',
                'libSkiaSharp.dll', 'libSkiaSharp.pdb', 'DeskContainer.Guardian.exe',
                'DeskContainer.Guardian.pdb', 'DeskContainer.Guardian.runtimeconfig.json')) {
            $legacyFile = Join-Path $OutputDirectory $legacyName
            if (Test-Path -LiteralPath $legacyFile -PathType Leaf) {
                Remove-Item -LiteralPath $legacyFile -ErrorAction Stop
            }
        }
    }
    finally {
        if ((Test-Path -LiteralPath $stagingDirectory) -and
            ($settingsPublished -or !(Test-Path -LiteralPath $backupDirectory))) {
            Remove-Item -LiteralPath $stagingDirectory -Recurse -Force -ErrorAction Stop
        }
    }
}
finally {
    Pop-Location
}
