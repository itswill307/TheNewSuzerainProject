# Turns the ECMWF albedo climatology (download_brdf_climatology.ps1) into plain GeoTIFFs that the
# terrain tool can read: one single-band file per layer, Int16 as stored (scale 0.0001, -1 where
# there is no land), tiled and Deflate-compressed, with the grid's real position written in.
#
#   brdf_B1_m07_isotropic.tif     band 1 (red), July, the isotropic part of the reflectance model
#   brdf_B1_m07_volumetric.tif    ... the volumetric part
#   brdf_B1_m07_geometric.tif     ... the geometric part
#   quality_B1_m07_<layer>.tif    each layer of the quality file
#   tif_1km/wsa_B1_m07.tif        with -Pattern: the 1 km white-sky albedo (one layer a file)
#
# The files' own coordinates put the first pixel's centre at 179.9708 W, 89.9708 N, 0.05 degrees
# a pixel, so the grid's north-west corner is 1/240 degree east and south of 180 W, 90 N.
#
#   powershell -ExecutionPolicy Bypass -File prepare_brdf_climatology.ps1
#   powershell -ExecutionPolicy Bypass -File prepare_brdf_climatology.ps1 -Pattern   # the 1 km files too
#
# Safe to run again: files already converted are skipped. Needs GDAL (C:\Program Files\GDAL) with
# its HDF5 plugin.
param(
    [string]$Source = (Join-Path $PSScriptRoot "..\..\..\terrain-sources\brdf_climatology"),
    # Also the 1 km files (wsa and quality).
    [switch]$Pattern,
    [string]$Destination
)

$ErrorActionPreference = "Stop"
if (!$Destination) {
    $Destination = if ($PSBoundParameters.ContainsKey('Source')) { $Source }
        else { Join-Path $PSScriptRoot "..\..\..\terrain-derived\brdf_climatology" }
}
$gdal = 'C:\Program Files\GDAL'
$env:PATH = "$gdal;$env:PATH"
if (-not $env:GDAL_DRIVER_PATH) { $env:GDAL_DRIVER_PATH = "$gdal\gdalplugins" }
$Source = (Resolve-Path $Source).Path

# Folder, output folder, grid size in degrees, corner offset (the grids sit 1/240 degree inside).
$sets = @(@{ In = "0.05deg\brdf"; Out = "tif"; Step = 0.05; Prefix = "brdf" },
          @{ In = "0.05deg\quality"; Out = "tif"; Step = 0.05; Prefix = "quality" })
if ($Pattern) {
    $sets += @{ In = "wsa"; Out = "tif_1km"; Step = 1.0 / 120; Prefix = "wsa" }
    $sets += @{ In = "quality"; Out = "tif_1km"; Step = 1.0 / 120; Prefix = "quality" }
}

$made = 0; $failed = 0
foreach ($set in $sets) {
    $inDir = Join-Path $Source $set.In
    if (-not (Test-Path $inDir)) { "$($set.In): not downloaded, skipped"; continue }
    $outDir = Join-Path $Destination $set.Out
    New-Item -ItemType Directory -Force $outDir | Out-Null
    foreach ($h5 in Get-ChildItem $inDir -Filter *.h5) {
        if (-not (Test-Path "$($h5.FullName).ok")) { "$($h5.Name): not finished downloading, skipped"; continue }
        if ($h5.Name -notmatch '_Band(\d)_mon(\d\d)_') { continue }
        $band = $Matches[1]; $month = $Matches[2]
        # The layers inside the file, from GDAL's list of subdatasets.
        $ErrorActionPreference = "Continue"
        $info = & gdalinfo $h5.FullName 2>$null
        $ErrorActionPreference = "Stop"
        $layers = @($info | Where-Object { $_ -match 'SUBDATASET_\d+_NAME=HDF5:.*://(\w+)$' } | ForEach-Object { $Matches[1] })
        # The 1 km albedo files hold one layer and list none: the file itself is the layer.
        $single = $layers.Count -eq 0 -and ($info -match '^Size is \d+, \d+')
        if ($single) { $layers = @("") }
        if ($layers.Count -eq 0) { "$($h5.Name): FAILED, GDAL lists no layers in it"; $failed++; continue }
        foreach ($layer in $layers) {
            $name = if ($single) { "{0}_B{1}_m{2}.tif" -f $set.Prefix, $band, $month } else { "{0}_B{1}_m{2}_{3}.tif" -f $set.Prefix, $band, $month, $layer }
            $out = Join-Path $outDir $name
            if (Test-Path $out) { continue }
            $sub = if ($single) { $h5.FullName } else { "HDF5:`"$($h5.FullName)`"://$layer" }
            $ErrorActionPreference = "Continue"
            $size = (& gdalinfo $sub 2>$null | Where-Object { $_ -match '^Size is (\d+), (\d+)' } | Select-Object -First 1)
            $ErrorActionPreference = "Stop"
            if ($size -notmatch '^Size is (\d+), (\d+)') { "${out}: FAILED, cannot read the size"; $failed++; continue }
            $w = [int]$Matches[1]; $h = [int]$Matches[2]
            $px = 360.0 / $w; $py = 180.0 / $h
            # GDAL gives no georeferencing for these files, so the corner is written in here. The
            # 0.05 degree grid's first pixel centre is at 179.9708 W, 89.9708 N (the files' own
            # coordinates), so its corner is 1/240 degree east and south of 180 W, 90 N. The 1 km
            # grid's corner is 180 W, 90 N: samples of it line up with Blue Marble's coasts and lakes.
            $ulx = -180.0; $uly = 90.0
            if ($px -gt 0.02) { $ulx = -180.0 + 1.0 / 240; $uly = 90.0 - 1.0 / 240 }
            $tmp = "$out.part"
            $ErrorActionPreference = "Continue"
            & gdal_translate -q -of GTiff -co TILED=YES -co BLOCKXSIZE=512 -co BLOCKYSIZE=512 -co COMPRESS=DEFLATE `
                -a_srs EPSG:4326 -a_ullr $ulx $uly ($ulx + 360.0) ($uly - 180.0) $sub $tmp 2>$null
            $ok = $LASTEXITCODE -eq 0
            $ErrorActionPreference = "Stop"
            if (-not $ok -or -not (Test-Path $tmp)) { "${out}: FAILED"; $failed++; continue }
            Move-Item -Force $tmp $out
            $made++
        }
    }
}
"$made files made" + $(if ($failed) { ", $failed failed; run again to retry them" } else { "" })
