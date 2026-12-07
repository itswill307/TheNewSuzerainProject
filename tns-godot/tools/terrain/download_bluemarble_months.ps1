# Downloads NASA Blue Marble Next Generation's whole-world 2 km pictures (21600 x 10800, about
# 23 MB each) for other months of 2004 than July, and converts each JPEG to PNG for the
# terrain tool. The winter months show the snow as it looks from above; terrain forestsnow compares
# them with the ground's snow to measure how much of it the trees hide.
#
# NASA no longer serves March at this size; February and April are the useful snowy months.
#
# Needs GDAL (gdal_translate). Safe to stop and run again: finished files are skipped.
#
#   powershell -ExecutionPolicy Bypass -File download_bluemarble_months.ps1
#   powershell -ExecutionPolicy Bypass -File download_bluemarble_months.ps1 -Months january,february
#
# Credit: NASA Earth Observatory, Blue Marble Next Generation (Reto Stockli). Public domain.
param(
    [string]$Destination = (Join-Path $PSScriptRoot "..\..\..\terrain-sources\bluemarble_2km_months"),
    [string[]]$Months = @("february", "april"),
    [string]$Pngs
)

$ErrorActionPreference = "Stop"
if (!$Pngs) {
    $Pngs = if ($PSBoundParameters.ContainsKey('Destination')) { $Destination }
        else { Join-Path $PSScriptRoot "..\..\..\terrain-derived\bluemarble_2km_months" }
}
$numbers = @{ january = "01"; february = "02"; march = "03"; april = "04"; may = "05"; june = "06"; july = "07";
              august = "08"; september = "09"; october = "10"; november = "11"; december = "12" }

$gdal = Get-Command gdal_translate -ErrorAction SilentlyContinue
if ($gdal) { $gdal = $gdal.Source } else { $gdal = "C:\Program Files\GDAL\gdal_translate.exe" }
if (-not (Test-Path $gdal)) { throw "gdal_translate not found. Install GDAL, or add it to the PATH." }

New-Item -ItemType Directory -Force $Destination | Out-Null
New-Item -ItemType Directory -Force $Pngs | Out-Null
$Destination = (Resolve-Path $Destination).Path
$Pngs = (Resolve-Path $Pngs).Path

foreach ($month in $Months) {
    $number = $numbers[$month.ToLowerInvariant()]
    if (-not $number) { throw "Unknown month: $month" }
    $file = "world.2004$number.3x21600x10800.jpg"
    $jpeg = Join-Path $Destination $file
    $png = Join-Path $Pngs ([IO.Path]::ChangeExtension($file, ".png"))
    if (Test-Path $png) { Write-Host "$([IO.Path]::GetFileName($png)) is already there"; continue }
    if (-not (Test-Path $jpeg)) {
        Write-Host "Downloading $file"
        $url = "https://assets.science.nasa.gov/content/dam/science/esd/eo/images/bmng/bmng-base/$($month.ToLowerInvariant())/$file"
        & curl.exe --fail --location --silent --show-error --retry 4 -o "$jpeg.part" $url
        if ($LASTEXITCODE -ne 0) { throw "Download of $file failed (NASA may not have this month at 2 km)." }
        Move-Item -Force "$jpeg.part" $jpeg
    }

    Write-Host "  saving as PNG"
    & $gdal -q -of PNG $jpeg "$png.part"
    if ($LASTEXITCODE -ne 0) { throw "Converting $file failed." }
    Move-Item -Force "$png.part" $png
    Remove-Item -ErrorAction SilentlyContinue "$png.part.aux.xml", "$png.aux.xml"
}

Write-Host "Done: JPEGs in $Destination and PNGs in $Pngs."
