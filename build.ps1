[CmdletBinding()]
param(
    [string]$GameDir,
    [switch]$Test
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Invoke-EuropaDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE)" }
}

Push-Location $PSScriptRoot
try {
    Invoke-EuropaDotnet build src/Europalogy.Cli -c Release --nologo
    if ($Test) {
        & python -B tests/test_scan.py -v
        if ($LASTEXITCODE -ne 0) { throw 'Scanner tests failed' }
    }
    if (!$GameDir) { return }
    $GameDir = (Resolve-Path -LiteralPath $GameDir).Path
    $buildArgs = @('-c', 'Release', '--nologo', "-p:GameDir=$GameDir")
    if ($Test) {
        Invoke-EuropaDotnet build tests/PluginProbe @buildArgs
    }
    foreach ($plugin in 'BotInspector', 'FireDistance') {
        $folder = Join-Path $PSScriptRoot "plugins/$plugin"
        foreach ($side in 'Server','Client') {
            Invoke-EuropaDotnet build $folder @buildArgs "-p:GameTarget=$side"
            $library = Join-Path $folder "bin/Release/$side/net8.0/Europalogy.$plugin.$side.dll"
            if ($Test) {
                Invoke-EuropaDotnet tests/PluginProbe/bin/Release/net8.0/PluginProbe.dll $GameDir $library
            }
        }
    }
    # Only package our two manifests and our own compiled plugin assemblies.
    $output = Join-Path $PSScriptRoot ('artifacts/plugins-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    foreach ($plugin in 'BotInspector','FireDistance') {
        $folder = Join-Path $PSScriptRoot "plugins/$plugin"
        $dest = Join-Path $output "Europalogy.$plugin"
        $windows = New-Item -ItemType Directory -Path (Join-Path $dest 'Windows') -Force
        foreach ($file in 'filelist.xml','PluginInfo.xml') {
            Copy-Item -LiteralPath (Join-Path $folder $file) -Destination $dest
        }
        foreach ($side in 'Server','Client') {
            Copy-Item -LiteralPath (Join-Path $folder "bin/Release/$side/net8.0/Europalogy.$plugin.$side.dll") -Destination $windows.FullName
        }
    }
    Write-Output "Plugin packages: $output"
}
finally {
    Pop-Location
}
