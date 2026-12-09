param(
    [string]$OutputDirectory,
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$RuntimeIdentifier = 'win-x64',
    [version]$Version
)

$repository = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repository "artifacts/DeskContainer-$RuntimeIdentifier"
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

    dotnet publish src/DeskContainer.Settings/DeskContainer.Settings.csproj @publishOptions -o (Join-Path $OutputDirectory 'Settings')
    if ($LASTEXITCODE -ne 0) { throw 'DeskContainer 设置程序发布失败。' }
}
finally {
    Pop-Location
}
