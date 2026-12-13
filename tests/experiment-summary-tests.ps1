# Run with pwsh -File tests/experiment-summary-tests.ps1. No app, process or capture is needed.
. "$PSScriptRoot\experiment-summary.ps1"

function New-ExperimentRow([string]$Name, [long]$Baseline, [long]$WithApp, [long]$AfterClose, [bool]$Stopped, [bool]$GrewWithApp) {
    $row = [pscustomobject]@{ Name = $Name; Baseline = $Baseline; WithApp = $WithApp; AfterClose = $AfterClose; Stopped = $Stopped }
    if ($PSBoundParameters.ContainsKey('GrewWithApp')) {
        $row | Add-Member -NotePropertyName GrewWithApp -NotePropertyValue $GrewWithApp
    }
    $row
}

# Byte deltas and order from the failed Windows on Arm acceptance check. Gpbm was fourth and kept growing.
$totals = @(
    New-ExperimentRow 'non-paged pool' -905216 27205632 -21250048 $true $true
    New-ExperimentRow 'paged pool' -778240 22372352 -9887744 $true $true
    New-ExperimentRow 'commit' 54304768 101613568 63582208 $false $false
    New-ExperimentRow 'system handles' 680 57996 -54543 $true $false
)
$measured = @(
    New-ExperimentRow 'File' 82400 24079056 -23789888 $true
    New-ExperimentRow 'Ntfc' 15680 9632160 -9569120 $true
    New-ExperimentRow 'IoNm' 17968 8669072 -8554640 $true
    New-ExperimentRow 'Gpbm' -1856352 1849248 3004128 $false
    New-ExperimentRow 'MmSt' 173184 1700768 -875216 $true
)
$stopped = @(
    $measured[0..2]
    New-ExperimentRow 'Gpbm' -1856352 1849248 -3004128 $true
    $measured[4]
)
$twoContinue = @(
    $measured[0]
    New-ExperimentRow 'Ntfc' 15680 9632160 4000000 $false
    $measured[2..4]
)
$sixRows = $stopped + @(New-ExperimentRow 'Six' 0 1258291 2097152 $false)
$allContinue = @($measured | ForEach-Object { New-ExperimentRow $_.Name $_.Baseline $_.WithApp $_.WithApp $false })
$continuingTagLead = @(
    New-ExperimentRow 'File' 82400 24079056 24000000 $false
    $stopped[1..4]
)
$continuingPool = @(
    New-ExperimentRow 'non-paged pool' -905216 27205632 30000000 $false $true
    $totals[1..3]
)
$largerPagedPool = @(
    $totals[0]
    New-ExperimentRow 'paged pool' -778240 30000000 -9887744 $true $true
    $totals[2..3]
)
$tiedPools = @(
    $totals[0]
    New-ExperimentRow 'paged pool' -778240 27205632 -9887744 $true $true
    $totals[2..3]
)
$noEligiblePool = @(
    New-ExperimentRow 'non-paged pool' -905216 905216 -21250048 $true $false
    New-ExperimentRow 'paged pool' -778240 778240 -9887744 $true $false
    $totals[2..3]
)
$eligibleOtherTotals = @(
    $noEligiblePool[0..1]
    New-ExperimentRow 'commit' 0 101613568 63582208 $false $true
    New-ExperimentRow 'system handles' 0 105000000 -54543 $true $true
)
$badStopped = @(
    $stopped[0..3]
    [pscustomobject]@{ Name = 'MmSt'; WithApp = 1700768; Stopped = 'true' }
)
$missingName = @(
    $stopped[0..3]
    [pscustomobject]@{ WithApp = 1700768; Stopped = $true }
)

$poolDetail = 'non-paged pool grew +25.9 MB with it running and -20.3 MB after it closed (baseline -884 KB).'
$full = "Growth stopped when Leaker closed: $poolDetail"
$partial = "Growth partly stopped when Leaker closed (Gpbm kept growing): $poolDetail"
$cases = @(
    @{ Case = 'full stop'; Totals = $totals; Grew = $stopped; Statement = $full; Expected = $true }
    @{ Case = 'measured rank-four partial stop'; Totals = $totals; Grew = $measured; Statement = $partial; Expected = $true }
    @{ Case = 'all continuing names in order'; Totals = $totals; Grew = $twoContinue; Statement = "Growth partly stopped when Leaker closed (Ntfc, Gpbm kept growing): $poolDetail"; Expected = $true }
    @{ Case = 'sixth continuing row is outside the verdict'; Totals = $totals; Grew = $sixRows; Statement = $full; Expected = $true }
    @{ Case = 'larger paged pool leads'; Totals = $largerPagedPool; Grew = $stopped; Statement = 'Growth stopped when Leaker closed: paged pool grew +28.6 MB.'; Expected = $true }
    @{ Case = 'non-paged pool leads on a tie'; Totals = $tiedPools; Grew = $stopped; Statement = $full; Expected = $true }
    @{ Case = 'first tag leads without an eligible pool'; Totals = $eligibleOtherTotals; Grew = $measured; Statement = 'Growth partly stopped when Leaker closed (Gpbm kept growing): File grew +23 MB.'; Expected = $true }
    @{ Case = 'wrong lead despite a full-stop phrase'; Totals = $largerPagedPool; Grew = $stopped; Statement = $full; Expected = $false }
    @{ Case = 'continuing name omitted'; Totals = $totals; Grew = $twoContinue; Statement = $partial; Expected = $false }
    @{ Case = 'wrong continuing name'; Totals = $totals; Grew = $measured; Statement = "Growth partly stopped when Leaker closed (MmSt kept growing): $poolDetail"; Expected = $false }
    @{ Case = 'continuing names in wrong order'; Totals = $totals; Grew = $twoContinue; Statement = "Growth partly stopped when Leaker closed (Gpbm, Ntfc kept growing): $poolDetail"; Expected = $false }
    @{ Case = 'partial statement without names'; Totals = $totals; Grew = $measured; Statement = "Growth partly stopped when Leaker closed: $poolDetail"; Expected = $false }
    @{ Case = 'full stop contradicts a continuing tag'; Totals = $totals; Grew = $measured; Statement = $full; Expected = $false }
    @{ Case = 'partial stop contradicts stopped tags'; Totals = $totals; Grew = $stopped; Statement = $partial; Expected = $false }
    @{ Case = 'all tags continue'; Totals = $totals; Grew = $allContinue; Statement = "Growth partly stopped when Leaker closed (File, Ntfc, IoNm, Gpbm, MmSt kept growing): $poolDetail"; Expected = $false }
    @{ Case = 'leading pool continues'; Totals = $continuingPool; Grew = $measured; Statement = $partial; Expected = $false }
    @{ Case = 'leading tag continues'; Totals = $noEligiblePool; Grew = $continuingTagLead; Statement = 'Growth partly stopped when Leaker closed (File kept growing): File grew +23 MB.'; Expected = $false }
    @{ Case = 'nothing grew'; Totals = $noEligiblePool; Grew = @(); Statement = 'Nothing grew with Leaker running.'; Expected = $false }
    @{ Case = 'negative stop verdict'; Totals = $totals; Grew = $stopped; Statement = "Growth did not stop when Leaker closed: $poolDetail"; Expected = $false }
    @{ Case = 'positive phrase embedded in unrelated text'; Totals = $totals; Grew = $stopped; Statement = "Earlier result: $full"; Expected = $false }
    @{ Case = 'verdict case differs'; Totals = $totals; Grew = $stopped; Statement = "growth stopped when Leaker closed: $poolDetail"; Expected = $false }
    @{ Case = 'missing pool rows'; Totals = $null; Grew = $stopped; Statement = $full; Expected = $false }
    @{ Case = 'missing grew evidence'; Totals = $totals; Grew = $null; Statement = $full; Expected = $false }
    @{ Case = 'invalid stopped flag'; Totals = $totals; Grew = $badStopped; Statement = $full; Expected = $false }
    @{ Case = 'missing tag name'; Totals = $totals; Grew = $missingName; Statement = $full; Expected = $false }
)

$mismatches = @(
    foreach ($case in $cases) {
        $experiment = [pscustomobject]@{ statement = $case.Statement; totals = $case.Totals; grew = $case.Grew }
        $accepted = Test-LeakerExperimentStatement $experiment
        if ($accepted -ne $case.Expected) {
            "$($case.Case) (expected $($case.Expected), got $accepted)"
        }
    }
)
if ($mismatches.Count -gt 0) {
    throw ('Experiment summary regression cases failed: ' + ($mismatches -join '; '))
}
Write-Host "  [PASS] $($cases.Count) experiment summary regression cases"
