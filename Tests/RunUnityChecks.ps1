# Run from PowerShell 7 on a Silverpine installation. Never load a player save.
[CmdletBinding()]
param([switch]$WithoutSlots, [string]$BenchmarkDll)

$ErrorActionPreference = 'Stop'
$project = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$gameRoot = (Get-Item -LiteralPath (Join-Path $project '../..')).FullName
$plugin = Join-Path $project 'bin/Release/Revealing.dll'
if ($BenchmarkDll) { $plugin = (Get-Item -LiteralPath $BenchmarkDll).FullName }
$checks = Join-Path $PSScriptRoot 'Unity/bin/Release/netstandard2.1/Revealing.Checks.dll'
if (!(Test-Path -LiteralPath $plugin) -or !(Test-Path -LiteralPath $checks)) {
    throw 'Build Revealing and Tests/Unity/Checks.csproj in Release first.'
}
$parent = Join-Path $gameRoot 'artifacts'
$leaf = 'RevealingQA-' + [guid]::NewGuid().ToString('N')
$qa = (New-Item -ItemType Directory -Path (Join-Path $parent $leaf)).FullName
Write-Output "Test player: $qa"

# Link only immutable game data; all plugin, config, cache and log files are private.
function Link-GameFile([IO.FileInfo]$file) {
    $path = Join-Path $qa ([IO.Path]::GetRelativePath($gameRoot, $file.FullName))
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    New-Item -ItemType HardLink -Path $path -Target $file.FullName | Out-Null
}

foreach ($name in 'Silverpine.exe', 'UnityPlayer.dll', 'winhttp.dll', 'doorstop_config.ini') {
    Copy-Item -LiteralPath (Join-Path $gameRoot $name) -Destination $qa
}
foreach ($tree in 'MonoBleedingEdge', 'Silverpine_Data/Managed', 'Silverpine_Data/Plugins', 'Silverpine_Data/Resources') {
    Get-ChildItem -LiteralPath (Join-Path $gameRoot $tree) -Recurse -File | ForEach-Object { Link-GameFile $_ }
}
Get-ChildItem -LiteralPath (Join-Path $gameRoot 'Silverpine_Data') -File | ForEach-Object { Link-GameFile $_ }
$plugins = (New-Item -ItemType Directory -Path (Join-Path $qa 'BepInEx/plugins')).FullName
Copy-Item -LiteralPath (Join-Path $gameRoot 'BepInEx/core') -Destination (Join-Path $qa 'BepInEx') -Recurse
foreach ($name in 'ModdingTools/ModdingTools', 'ModdingTools/Newtonsoft.Json', 'CustomItemLoader/CustomItemLoader') {
    Copy-Item -LiteralPath (Join-Path $gameRoot "BepInEx/plugins/$name.dll") -Destination $plugins
}
if (!$WithoutSlots) {
    Copy-Item -LiteralPath (Join-Path $gameRoot 'BepInEx/plugins/AdditionalEquipmentSlots/AdditionalEquipmentSlots.dll') -Destination $plugins
}
Copy-Item -LiteralPath $checks -Destination $plugins
Copy-Item -LiteralPath $plugin -Destination (Join-Path $plugins 'Revealing.dll')
$fixtures = (New-Item -ItemType Directory -Path (Join-Path $qa 'BepInEx/config/CustomItemLoader/Fixture')).FullName
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixtures/active.json') -Destination (Join-Path $fixtures 'items.json')
$arguments = @('-batchmode', '-nographics', '-logFile', 'unity.log')
if (!$WithoutSlots) { $arguments += '-expect-slots' }
if ($BenchmarkDll) {
    $arguments += '-benchmark-only'
} else {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Fixtures/disabled.json') -Destination (Join-Path $fixtures 'z-disabled.json')
}
New-Item -ItemType File -Path (Join-Path $qa 'revealing-test-only') | Out-Null
$report = Join-Path $qa 'results.log'
$game = Start-Process -WindowStyle Hidden -FilePath (Join-Path $qa 'Silverpine.exe') -ArgumentList $arguments -WorkingDirectory $qa -PassThru
try {
    $deadline = [datetime]::UtcNow.AddSeconds(35)
    while (!$game.HasExited -and !(Test-Path -LiteralPath $report) -and [datetime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 150
    }
} finally {
    if (!$game.HasExited) { $game.Kill() }
    $game.WaitForExit()
}
if (Test-Path -LiteralPath $report) {
    $lines = Get-Content -LiteralPath $report
    Write-Output $lines
}
if (!$lines -or $lines[-1] -ne 'PASS') {
    foreach ($file in 'BepInEx/LogOutput.log', 'unity.log') {
        $log = Join-Path $qa $file
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 24 }
    }
    throw "Checks failed; retained test player: $qa"
}
# Only clean up this invocation's generated directory after a successful run.
$created = Get-Item -LiteralPath $qa
if ($created.Parent.FullName -ne $parent -or $created.Name -ne $leaf -or $created.LinkType -or
    !(Test-Path -LiteralPath (Join-Path $created.FullName 'revealing-test-only'))) {
    throw 'Unexpected test directory; refusing cleanup.'
}
Remove-Item -LiteralPath $created.FullName -Recurse -Force
