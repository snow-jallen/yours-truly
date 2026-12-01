# Writes what a test run did to the job's summary page, and above all what it skipped.
#
# A skipped test passes as far as the green tick is concerned. The tests that need a
# real directory skip on every runner, by design, and one that started skipping by
# accident would look exactly the same. Listing them per platform is what makes the
# difference visible.
#
#   pwsh .github/scripts/test-summary.ps1 <results directory> <heading>

param(
    [Parameter(Mandatory)] [string] $ResultsDirectory,
    [Parameter(Mandatory)] [string] $Heading
)

$ErrorActionPreference = 'Stop'
$summary = $env:GITHUB_STEP_SUMMARY
if (-not $summary) { $summary = Join-Path ([IO.Path]::GetTempPath()) 'test-summary.md' }

$files = @(Get-ChildItem -Path $ResultsDirectory -Filter *.trx -Recurse -ErrorAction SilentlyContinue)
if ($files.Count -eq 0) {
    "### $Heading`n`nNo test results were written — the run stopped before the tests did.`n" |
        Out-File -FilePath $summary -Append -Encoding utf8
    exit 0
}

$results = foreach ($file in $files) {
    [xml] $trx = Get-Content -Raw -LiteralPath $file.FullName
    $trx.TestRun.Results.UnitTestResult
}

$passed  = @($results | Where-Object outcome -eq 'Passed')
$failed  = @($results | Where-Object outcome -eq 'Failed')
$skipped = @($results | Where-Object outcome -eq 'NotExecuted')

$lines = @()
$lines += "### $Heading"
$lines += ''
$lines += "$($passed.Count) passed, $($failed.Count) failed, $($skipped.Count) skipped."
$lines += ''

if ($failed.Count -gt 0) {
    $lines += '**Failed**'
    $lines += ''
    foreach ($t in $failed | Sort-Object testName) { $lines += "- ``$($t.testName)``" }
    $lines += ''
}

if ($skipped.Count -gt 0) {
    $lines += '<details><summary>Skipped</summary>'
    $lines += ''
    foreach ($t in $skipped | Sort-Object testName) {
        # xunit's skip reason lands in ErrorInfo; other runners put it in StdOut.
        $reason = "$($t.Output.ErrorInfo.Message) $($t.Output.StdOut)".Trim() -replace '\s+', ' '
        if ($reason) { $lines += "- ``$($t.testName)`` — $reason" }
        else         { $lines += "- ``$($t.testName)``" }
    }
    $lines += ''
    $lines += '</details>'
    $lines += ''
}

$lines -join "`n" | Out-File -FilePath $summary -Append -Encoding utf8
Get-Content -LiteralPath $summary -Tail ($lines.Count)
