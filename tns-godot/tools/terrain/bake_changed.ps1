# Puts every change since the last bake into the packs, redoing only what changed:
#   1. the 1946 edits (terrain era --changed): only the lakes, reservoirs and corrections that
#      changed in era_1946.json, or the towns or farmland if their settings changed;
#   2. the heights (terrain bake --changed): only where the drained valleys changed;
#   3. the ground (terrain surface --changed): only where the land cover, lake levels, copied
#      patches or height tiles changed.
# Each step compares with what the last bake was made from, and does nothing if that's the same.
# If something that applies everywhere changed (a recipe's settings, the colour table), the step
# says so and stops, and the full bake it names is needed instead. Run it from anywhere:
#   powershell -File tools/terrain/bake_changed.ps1
param([string]$Tool = "$PSScriptRoot/TerrainTool/bin/Release/net10.0/terrain.dll")

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $steps = @(
        @('era', 'recipes/era_1946.json'),
        @('bake', 'recipes/base_earth.json'),
        @('surface', 'recipes/base_surface.json')
    )
    foreach ($step in $steps) {
        Write-Host "== terrain $($step[0]) --changed"
        & dotnet $Tool $step[0] $step[1] --changed
        if ($LASTEXITCODE -ne 0) { throw "terrain $($step[0]) --changed stopped (exit $LASTEXITCODE); see above." }
    }
}
finally {
    Pop-Location
}
