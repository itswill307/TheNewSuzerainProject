# Downloads whole 1 x 1 degree squares of the ESA WorldCover Sentinel-2 yearly picture of 2021
# (CC BY 4.0, public bucket s3://esa-worldcover-s2, no account), for the detail at levels 7 and 8.
# Each square is read from the file's smallest built-in copy, 750 x 750 pixels (148 m, the same
# grid as worldcover_160m), red, green and blue. That copy is the coarsest the files hold, so a
# coarser read would cost the same. About 3 MB is downloaded per square (all four bands come
# down together), and about 2 MB kept, as CODE_r.tif, CODE_g.tif and CODE_b.tif (uint16,
# reflectance x 10000, 0 = no data), the layout terrain's pictures use.
#
# One download at a time manages about 0.3 MB/s (many small requests, each waiting on the
# server); 32 at once measured 0.7 s a square (2026-12-04). Squares already there are skipped, so
# a stopped run can simply be started again. Squares the picture has no file for (open sea,
# Antarctica) are listed in missing.txt.
#
# The list is a CSV with lat,lon columns (the square's south-west corner), such as
# lists/s2_squares.csv from terrain s2rank. Needs GDAL (C:\Program Files\GDAL).
#
# Credit: "Contains modified Copernicus Sentinel data (2021) processed by ESA WorldCover consortium".
param(
    [string]$List = "$PSScriptRoot/lists/s2_squares.csv",
    [string]$Out = "$PSScriptRoot/../../../terrain-sources/sentinel2_squares",
    [int]$Parallel = 32,
    [int]$First = 0
)

$gdal = 'C:\Program Files\GDAL'
$env:PATH = "$gdal;$env:PATH"
$env:GDAL_DISABLE_READDIR_ON_OPEN = 'EMPTY_DIR'
$env:CPL_VSIL_CURL_ALLOWED_EXTENSIONS = '.tif'
$env:GDAL_HTTP_MULTIRANGE = 'YES'
$env:GDAL_HTTP_MAX_RETRY = '5'
$env:GDAL_HTTP_RETRY_DELAY = '2'
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

function Get-Code([int]$la, [int]$lo) {
    '{0}{1:00}{2}{3:000}' -f ($(if ($la -lt 0) { 'S' } else { 'N' })), [Math]::Abs($la), ($(if ($lo -lt 0) { 'W' } else { 'E' })), [Math]::Abs($lo)
}

$rows = Import-Csv $List
if ($First -gt 0) { $rows = $rows | Select-Object -First $First }
$codes = $rows | ForEach-Object { Get-Code ([int]$_.lat) ([int]$_.lon) }
$todo = @($codes | Where-Object { -not (Test-Path "$Out/${_}_b.tif") })
"$($codes.Count) squares listed, $($codes.Count - $todo.Count) already there, $($todo.Count) to download, $Parallel at once"

# Each square: one read of the 750 x 750 copy into a temporary three-band file, then split into
# one file per band locally (terrain's TIFF reader takes the first band of a multi-band file).
$work = {
    param($code, $out)
    $folder = $code.Substring(0, 3)
    $url = "/vsicurl/https://esa-worldcover-s2.s3.eu-central-1.amazonaws.com/rgbnir/2021/$folder/ESA_WorldCover_10m_2021_v200_${code}_S2RGBNIR.tif"
    $temp = "$out/$code.part.tif"
    & gdal_translate -q -ovr 3 -b 1 -b 2 -b 3 -co COMPRESS=DEFLATE $url $temp 2>$null
    if (-not (Test-Path $temp)) { return "missing $code" }
    $n = 1
    foreach ($band in 'r', 'g', 'b') {
        & gdal_translate -q -b $n -co COMPRESS=DEFLATE -co PREDICTOR=2 $temp "$out/${code}_$band.part.tif" 2>$null
        $n++
    }
    foreach ($band in 'r', 'g', 'b') { Move-Item -Force "$out/${code}_$band.part.tif" "$out/${code}_$band.tif" }
    Remove-Item $temp
    "ok $code"
}

$pool = [RunspaceFactory]::CreateRunspacePool(1, $Parallel)
$pool.Open()
$jobs = foreach ($code in $todo) {
    $ps = [PowerShell]::Create().AddScript($work).AddArgument($code).AddArgument($Out)
    $ps.RunspacePool = $pool
    [pscustomobject]@{ Shell = $ps; Handle = $ps.BeginInvoke() }
}

$start = Get-Date
$done = 0; $missing = @()
foreach ($job in $jobs) {
    $result = $job.Shell.EndInvoke($job.Handle)
    $job.Shell.Dispose()
    $done++
    if ("$result" -like 'missing*') { $missing += "$result".Substring(8) }
    if ($done % 50 -eq 0 -or $done -eq $jobs.Count) {
        $seconds = ((Get-Date) - $start).TotalSeconds
        "{0}/{1} squares, {2:N1} min, {3} missing" -f $done, $jobs.Count, ($seconds / 60), $missing.Count
    }
}
$pool.Close()
if ($missing.Count -gt 0) { Add-Content -Path "$Out/missing.txt" -Value $missing }
$kept = Get-ChildItem $Out -Filter *.tif | Measure-Object Length -Sum
"{0:N0} files, {1:N2} GB in {2}" -f $kept.Count, ($kept.Sum / 1GB), $Out
