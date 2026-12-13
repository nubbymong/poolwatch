# CI's acceptance predicate for the Leaker experiment summary.
function Test-LeakerExperimentStatement($Experiment) {
    if ($null -eq $Experiment -or $Experiment.statement -isnot [string] -or
        $Experiment.totals -isnot [array] -or $Experiment.grew -isnot [array]) {
        return $false
    }

    # Check the eligible pools in the app's order so non-paged keeps a tie. Commit and handles cannot lead.
    $lead = $null
    foreach ($name in 'non-paged pool', 'paged pool') {
        $pools = @($Experiment.totals | Where-Object { $_.Name -is [string] -and $_.Name -ceq $name })
        if ($pools.Count -ne 1) { return $false }
        $pool = $pools[0]
        if ($pool.GrewWithApp -isnot [bool] -or $pool.Stopped -isnot [bool] -or
            ($pool.WithApp -isnot [int] -and $pool.WithApp -isnot [long]) -or
            ($pool.GrewWithApp -and $pool.WithApp -le 0)) {
            return $false
        }
        if ($pool.GrewWithApp -and ($null -eq $lead -or $pool.WithApp -gt $lead.WithApp)) {
            $lead = $pool
        }
    }

    # Headless writes up to ten qualifying tags. The statement uses only the first five in that order.
    $tagCount = [Math]::Min(5, $Experiment.grew.Count)
    $still = [System.Collections.Generic.List[string]]::new()
    $previousGrowth = [long]::MaxValue
    for ($i = 0; $i -lt $tagCount; $i++) {
        $tag = $Experiment.grew[$i]
        if ($tag.Name -isnot [string] -or [string]::IsNullOrWhiteSpace($tag.Name) -or $tag.Stopped -isnot [bool] -or
            ($tag.WithApp -isnot [int] -and $tag.WithApp -isnot [long]) -or
            $tag.WithApp -le 0 -or $tag.WithApp -gt $previousGrowth) {
            return $false
        }
        $previousGrowth = $tag.WithApp
        if (-not $tag.Stopped) { $still.Add($tag.Name) }
    }
    if ($null -eq $lead -and $tagCount -gt 0) { $lead = $Experiment.grew[0] }
    if ($null -eq $lead -or -not $lead.Stopped -or ($tagCount -gt 0 -and $still.Count -eq $tagCount)) {
        return $false
    }

    $verdict = if ($still.Count -eq 0) { 'Growth stopped when Leaker closed' }
    else { "Growth partly stopped when Leaker closed ($($still -join ', ') kept growing)" }
    return $Experiment.statement.StartsWith("${verdict}: $($lead.Name) grew ", [StringComparison]::Ordinal)
}
