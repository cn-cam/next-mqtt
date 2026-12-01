param(
    [string]$Solution = "NextMqtt.slnx"
)

$ErrorActionPreference = "Stop"

$json = dotnet list $Solution package --vulnerable --include-transitive --format json 2>$null

if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet list package failed"
    exit 1
}

$data = $json | ConvertFrom-Json
$findings = @()

foreach ($project in $data.projects) {
    foreach ($framework in $project.frameworks) {
        foreach ($group in @("topLevelPackages", "transitivePackages")) {
            foreach ($package in $framework.$group) {
                foreach ($vulnerability in $package.vulnerabilities) {
                    $findings += [pscustomobject]@{
                        Project = Split-Path $project.path -Leaf
                        Framework = $framework.framework
                        Package = $package.id
                        Version = $package.resolvedVersion
                        Severity = $vulnerability.severity
                        Advisory = $vulnerability.advisoryUrl
                    }
                }
            }
        }
    }
}

if ($findings.Count -eq 0) {
    Write-Host "Dependency audit: no vulnerable packages."
    exit 0
}

$findings | Format-Table Project, Framework, Package, Version, Severity, Advisory -AutoSize

if ($env:GITHUB_STEP_SUMMARY) {
    "## Vulnerable packages" | Add-Content $env:GITHUB_STEP_SUMMARY
    "" | Add-Content $env:GITHUB_STEP_SUMMARY
    "| Project | Package | Version | Severity | Advisory |" | Add-Content $env:GITHUB_STEP_SUMMARY
    "| --- | --- | --- | --- | --- |" | Add-Content $env:GITHUB_STEP_SUMMARY

    foreach ($finding in $findings) {
        "| $($finding.Project) | $($finding.Package) | $($finding.Version) | $($finding.Severity) | $($finding.Advisory) |" |
            Add-Content $env:GITHUB_STEP_SUMMARY
    }
}

Write-Host ("::error::{0} vulnerable package reference(s) found" -f $findings.Count)
exit 1
