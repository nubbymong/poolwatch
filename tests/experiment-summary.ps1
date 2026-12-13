# CI's acceptance predicate for the Leaker experiment summary.
function Test-LeakerExperimentStatement($Experiment) {
    return ($Experiment.statement -match 'Growth stopped when Leaker closed')
}
