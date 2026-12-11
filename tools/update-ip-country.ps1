# Refreshes the built-in IP-to-country list from DB-IP's free "IP to Country Lite" (CC BY 4.0, https://db-ip.com).
# Usage: pwsh tools\update-ip-country.ps1 [-Csv <already-downloaded .csv.gz>]
# Builds PcWorkbench.Core first, downloads this month's list (or last month's), and writes
# src\PcWorkbench.Core\Connections\ip-country.bin.gz. Commit that file afterwards.
param([string]$Csv)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root "src\PcWorkbench.Core\Connections\ip-country.bin.gz"

if (-not $Csv) {
    $Csv = Join-Path ([IO.Path]::GetTempPath()) "dbip-country-lite.csv.gz"
    $done = $false
    foreach ($month in @((Get-Date), (Get-Date).AddMonths(-1))) {
        $url = "https://download.db-ip.com/free/dbip-country-lite-$($month.ToString('yyyy-MM')).csv.gz"
        try { Invoke-WebRequest $url -OutFile $Csv; "Downloaded $url"; $done = $true; break } catch { "Not available: $url" }
    }
    if (-not $done) { throw "Couldn't download the DB-IP list." }
}

dotnet build (Join-Path $root "src\PcWorkbench.Core") -c Release -v quiet | Out-Null
$dll = Get-ChildItem (Join-Path $root "src\PcWorkbench.Core\bin\Release") -Recurse -Filter PcWorkbench.Core.dll | Select-Object -First 1
Add-Type -Path $dll.FullName

$in = [IO.File]::OpenRead($Csv)
$gz = [IO.Compression.GZipStream]::new($in, [IO.Compression.CompressionMode]::Decompress)
$reader = [IO.StreamReader]::new($gz)
$file = [IO.File]::Create($out)
try { [PcWorkbench.Core.Connections.IpCountryDb]::Convert($reader, $file) }
finally { $file.Dispose(); $reader.Dispose() }
"Wrote $out ($([math]::Round((Get-Item $out).Length / 1MB, 2)) MB)"
