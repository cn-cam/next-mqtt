param(
    [string]$Path = "TestResults/Coverage",
    [double]$Minimum = 0.60,
    [double]$BrokerMinimum = 0.70,
    [double]$ServerMinimum = 0.20,
    [double]$CoreMinimum = 0.70
)

$ErrorActionPreference = "Stop"

$files = Get-ChildItem -Path $Path -Recurse -Filter coverage.cobertura.xml -ErrorAction SilentlyContinue

if (-not $files) {
    Write-Error "No coverage.cobertura.xml found under $Path"
    exit 1
}

# Merge by source line so overlapping test projects do not double-count.
$lines = @{}

foreach ($file in $files) {
    [xml]$coverage = Get-Content $file.FullName

    foreach ($package in $coverage.coverage.packages.package) {
        $packageName = $package.name

        foreach ($class in $package.classes.class) {
            $source = $class.filename -replace '\\', '/'

            foreach ($line in $class.lines.line) {
                $key = "$packageName|$source|$($line.number)"
                $hits = [int]$line.hits

                if (-not $lines.ContainsKey($key)) {
                    $lines[$key] = @{ Package = $packageName; Hits = $hits }
                }
                elseif ($hits -gt $lines[$key].Hits) {
                    $lines[$key].Hits = $hits
                }
            }
        }
    }
}

$totals = @{}
$overallCovered = 0
$overallValid = 0

foreach ($entry in $lines.Values) {
    if (-not $totals.ContainsKey($entry.Package)) {
        $totals[$entry.Package] = @{ Covered = 0; Valid = 0 }
    }

    $totals[$entry.Package].Valid++
    $overallValid++

    if ($entry.Hits -gt 0) {
        $totals[$entry.Package].Covered++
        $overallCovered++
    }
}

function Format-Rate([int]$covered, [int]$valid) {
    if ($valid -eq 0) { return "n/a" }
    return "{0:P2}" -f ($covered / $valid)
}

$rows = foreach ($name in ($totals.Keys | Sort-Object)) {
    $covered = $totals[$name].Covered
    $valid = $totals[$name].Valid
    [pscustomobject]@{
        Assembly = $name
        Covered = $covered
        Valid = $valid
        Rate = if ($valid -eq 0) { 0 } else { $covered / $valid }
        Text = Format-Rate $covered $valid
    }
}

$overallRate = if ($overallValid -eq 0) { 0 } else { $overallCovered / $overallValid }
$overallText = Format-Rate $overallCovered $overallValid

Write-Host "Line coverage:"
$rows | Format-Table Assembly, Covered, Valid, Text -AutoSize
Write-Host ("Overall: {0} ({1}/{2})" -f $overallText, $overallCovered, $overallValid)

if ($env:GITHUB_STEP_SUMMARY) {
    "## Line coverage" | Add-Content $env:GITHUB_STEP_SUMMARY
    "" | Add-Content $env:GITHUB_STEP_SUMMARY
    "| Assembly | Covered | Valid | Rate |" | Add-Content $env:GITHUB_STEP_SUMMARY
    "| --- | --- | --- | --- |" | Add-Content $env:GITHUB_STEP_SUMMARY

    foreach ($row in $rows) {
        "| $($row.Assembly) | $($row.Covered) | $($row.Valid) | $($row.Text) |" | Add-Content $env:GITHUB_STEP_SUMMARY
    }

    "| **Overall** | **$overallCovered** | **$overallValid** | **$overallText** |" | Add-Content $env:GITHUB_STEP_SUMMARY
}

$failed = $false
$targets = @{
    "NextMqtt.Broker" = $BrokerMinimum
    "NextMqtt.Server" = $ServerMinimum
    "NextMqtt.Core" = $CoreMinimum
}

foreach ($name in $targets.Keys) {
    $row = $rows | Where-Object Assembly -eq $name

    if (-not $row) {
        Write-Host "::warning::No coverage reported for $name"
        continue
    }

    if ($row.Rate -lt $targets[$name]) {
        Write-Host ("::error::{0} line coverage {1} is below {2:P2}" -f $name, $row.Text, $targets[$name])
        $failed = $true
    }
}

if ($overallRate -lt $Minimum) {
    Write-Host ("::error::Overall line coverage {0} is below {1:P2}" -f $overallText, $Minimum)
    $failed = $true
}

if ($failed) {
    exit 1
}

Write-Host "Coverage gate passed."
