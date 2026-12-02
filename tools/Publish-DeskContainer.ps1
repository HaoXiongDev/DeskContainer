param([string]$OutputDirectory)

$repository = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repository 'src/DeskContainer.App/bin/Release/net11.0-windows/win-x64/publish'
}
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)

Push-Location -LiteralPath $repository
try {
    dotnet publish src/DeskContainer.App/DeskContainer.App.csproj -c Release -r win-x64 -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw 'DeskContainer 发布失败。' }

    dotnet publish src/DeskContainer.Settings/DeskContainer.Settings.csproj -c Release -r win-x64 -o (Join-Path $OutputDirectory 'Settings')
    if ($LASTEXITCODE -ne 0) { throw 'DeskContainer 设置程序发布失败。' }
}
finally {
    Pop-Location
}
