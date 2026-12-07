# Downloads NASA's monthly snow cover of the whole world for 2017-2021, the same years as the
# timeless colour (the BRDF climatology): MODIS MOD10CM version 6.1, the share of each 0.05 degree
# (5.6 km) cell seen under snow over the month, with a quality layer saying where it could not be
# seen (polar night, cloud all month, sea). 60 files, one a month, about 1.2 MB each: 75 MB.
# The list of files is snow_cover_files.csv, from NASA's catalogue (CMR).
#
# NASA needs an Earthdata login (free, https://urs.earthdata.nasa.gov). Make a token there under
# "Generate Token", then in the same PowerShell window, before running the script:
#
#   $env:EARTHDATA_TOKEN = '<paste the token here>'
#   powershell -ExecutionPolicy Bypass -File download_snow_cover.ps1
#
# Safe to stop and run again: finished files are skipped. The files are HDF4; the script checks
# that each one opens with GDAL afterwards (its HDF4 reader is a plugin, found through
# GDAL_DRIVER_PATH, which the script sets if it is not set).
#
# Credit: Hall, D. K. and G. A. Riggs. MODIS/Terra Snow Cover Monthly L3 Global 0.05Deg CMG,
# Version 61. NASA National Snow and Ice Data Center Distributed Active Archive Center.
param(
    [string]$Destination = (Join-Path $PSScriptRoot "..\..\..\terrain-sources\snow_cover_mod10cm")
)

$ErrorActionPreference = "Stop"
$token = $env:EARTHDATA_TOKEN
if (-not $token) { throw "Set `$env:EARTHDATA_TOKEN first (see the top of this script)." }

$list = Get-Content (Join-Path $PSScriptRoot "snow_cover_files.csv") | Where-Object { $_ -and -not $_.StartsWith("#") }
New-Item -ItemType Directory -Force $Destination | Out-Null
$Destination = (Resolve-Path $Destination).Path
$gdalinfo = "C:\Program Files\GDAL\gdalinfo.exe"
if (-not $env:GDAL_DRIVER_PATH) { $env:GDAL_DRIVER_PATH = "C:\Program Files\GDAL\gdalplugins" }

$failed = 0
foreach ($line in $list) {
    $month, $name, $mb, $url = $line -split ','
    $file = Join-Path $Destination $name
    $done = "$file.ok"
    if (Test-Path $done) { "${month}: already there"; continue }
    "${month}: downloading $name, about {0:0.0} MB" -f [double]$mb
    # -L follows NASA's redirect to the storage bucket.
    & curl.exe -f -L --retry 3 -s -S -H "Authorization: Bearer $token" -o $file $url
    if ($LASTEXITCODE -ne 0) { "${month}: FAILED (curl exit $LASTEXITCODE)"; $failed++; continue }
    $ErrorActionPreference = "Continue"
    & $gdalinfo $file *> $null
    $opened = $LASTEXITCODE -eq 0
    $ErrorActionPreference = "Stop"
    if (-not $opened) { "${month}: FAILED, GDAL cannot open it (a login page instead of the file?)"; $failed++; continue }
    Set-Content -Path $done -Value (Get-Date -Format s)
}
if ($failed) { "$failed file(s) failed; run the script again to retry them." } else { "All $($list.Count) files are in $Destination" }
