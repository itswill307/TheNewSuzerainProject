# Downloads ECMWF's land surface albedo climatology, version 2.0: the colour of the ground in each
# month of a typical year, without snow, from NASA's MODIS (MCD43GF, gap-filled) averaged over
# 2017-2021. It is the source for the map's timeless colour and, later, for its seasons.
#
# Only MODIS bands 1, 4 and 3 are fetched (red, green, blue), for all 12 months. The file list with
# sizes is in brdf_climatology_files.csv (taken from the server's listing).
#
#   0.05deg/brdf      5.6 km. The fitted model of how each place reflects light (three numbers
#                     per band), so its colour can be worked out looking straight down.    1,181 MB
#   0.05deg/quality   5.6 km. How much of each value was seen and how much was filled in.      32 MB
#   wsa               1 km. Brightness under an even, overcast sky ("white-sky albedo"), only
#                     with -Pattern: the light and dark pattern inside each 5.6 km cell.   10,362 MB
#   quality           1 km quality, only with -Pattern.                                       629 MB
#
#   powershell -ExecutionPolicy Bypass -File download_brdf_climatology.ps1             # 1.2 GB
#   powershell -ExecutionPolicy Bypass -File download_brdf_climatology.ps1 -Pattern    # + 11 GB
#   powershell -ExecutionPolicy Bypass -File download_brdf_climatology.ps1 -Pattern -Months 1,3,5,7,9,11
#       # the 1 km files for six months only, about half the size
#
# Public, no account needed. Safe to stop and run again: finished files are skipped and
# half-finished ones are resumed.
#
# Credit: ECMWF land surface albedo climatology v2.0, derived from NASA MODIS MCD43GF Version 6.1
# (Schaaf and Wang); see https://confluence.ecmwf.int/display/ECRAD/Land+surface+albedo+climatology
param(
    [string]$Destination = (Join-Path $PSScriptRoot "..\..\..\terrain-sources\brdf_climatology"),
    # Also the 1 km files (wsa and quality), about 11 GB for all 12 months.
    [switch]$Pattern,
    # Months of the 1 km files (1-12). The 5.6 km files always come for all 12.
    [string[]]$Months = @("1-12")
)

$ErrorActionPreference = "Stop"
$base = "https://aux.ecmwf.int/ecpds/home/radiation_public/land_surface_brdf_climatology/v2.0"
# Run with -File, a list such as 1,3,5 arrives as one string: split it here.
$Months = @($Months | ForEach-Object { "$_" -split ',' } | Where-Object { $_ } | ForEach-Object { if ($_ -eq "1-12") { 1..12 } else { [int]$_ } })

$list = Import-Csv (Join-Path $PSScriptRoot "brdf_climatology_files.csv") -Header folder, name, mb | Where-Object { $_.folder -notmatch '^#' -and $_.folder -ne 'folder' }
$files = foreach ($f in $list) {
    $fine = $f.folder -in @("wsa", "quality")
    if ($fine -and -not $Pattern) { continue }
    if ($fine -and $f.name -match '_mon(\d\d)_' -and [int]$Matches[1] -notin $Months) { continue }
    $f
}
"{0} files, about {1:N0} MB" -f @($files).Count, (($files | Measure-Object -Property mb -Sum).Sum)

$failed = 0
foreach ($f in $files) {
    $dir = Join-Path $Destination $f.folder
    New-Item -ItemType Directory -Force $dir | Out-Null
    $name = $f.name; $mb = [double]$f.mb
    $file = Join-Path $dir $name
    $done = "$file.ok"
    if (Test-Path $done) { "${name}: already there"; continue }
    # The listing's MB may be 1,000,000 or 1,048,576 bytes; a whole file matches one of them.
    $tol = [Math]::Min(1.0, [Math]::Max(0.02, 0.01 * $mb))
    $whole = { param($bytes) $bytes -gt 0 -and ([Math]::Abs($bytes / 1e6 - $mb) -lt $tol -or [Math]::Abs($bytes / 1MB - $mb) -lt $tol) }
    $have = if (Test-Path $file) { (Get-Item $file).Length } else { 0 }
    if (-not (& $whole $have)) {
        "${name}: downloading about $mb MB"
        # -C - resumes a half-finished file.
        & curl.exe -f -L --retry 3 -C - -o $file "$base/$($f.folder)/$name"
        if ($LASTEXITCODE -ne 0) { "${name}: FAILED (curl exit $LASTEXITCODE)"; $failed++; continue }
        $have = (Get-Item $file).Length
        if (-not (& $whole $have)) { "${name}: FAILED, got {0:0.00} MB, expected $mb" -f ($have / 1MB); $failed++; continue }
    }
    # An HDF5 file starts with these 8 bytes; anything else (an error page) is not the file.
    $head = [byte[]]::new(8)
    $s = [IO.File]::OpenRead($file); [void]$s.Read($head, 0, 8); $s.Close()
    if ([BitConverter]::ToString($head) -ne "89-48-44-46-0D-0A-1A-0A") { "${name}: FAILED, not an HDF5 file"; $failed++; continue }
    Set-Content -Path $done -Value (Get-Date -Format s)
    "${name}: done, {0:0.0} MB" -f ($have / 1MB)
}
if ($failed) { "$failed file(s) failed; run the script again to retry them." } else { "All files are in $Destination" }
