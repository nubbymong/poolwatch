# Milestone 4 acceptance: the tray app starts and every window under review renders, each drawn to a PNG (the
# ui-screenshots artifact) and checked: About and Report an issue first, then the main window's Simple view (the header
# with the next clear, Clear now, the graph, up to three suggestions) and Advanced view (Clear now and Settings; the Pool
# causes, Services and Tasks and startup apps tabs), the plain Settings form and its Advanced grid, each step of setup
# and How AI Dev Companion works, Active changes, the update notice and Storage Watch with a fictional inventory.
# Nothing in them is clipped or overlaps, no internal name shows, everything taken off the window is in the tray menu,
# every window made for the test is closed again, and the app exits cleanly. Runs a small File-handle leak meanwhile so
# Pool causes has content, and beside it a short burst of short commands, a spawn storm, which with Reports only (the
# default, which this run keeps) is found and listed but gets no report folder; and turns one harmless service off first
# so Active changes has a service to list.
param([Parameter(Mandatory)] [string]$Exe, [Parameter(Mandatory)] [string]$Leaker, [Parameter(Mandatory)] [string]$Out)
. "$PSScriptRoot\common.ps1"

New-Item -ItemType Directory -Force $Out | Out-Null
$work = Join-Path $env:RUNNER_TEMP 'leaker-ui'
New-Item -ItemType Directory -Force $work | Out-Null

# A harmless catalogue service on this runner (the candidates ci/diag-e2e.ps1 uses), turned off before the test and put
# back after it.
$service = foreach ($name in 'MapsBroker', 'Fax', 'RetailDemo', 'WMPNetworkSvc', 'WalletService', 'PhoneSvc', 'icssvc') {
    $s = Get-Service $name -ErrorAction SilentlyContinue
    if ($s -and $s.StartType -ne 'Disabled') { $name; break }
}
if ($service) {
    $r = Start-Process -FilePath $Exe -ArgumentList @('--service-off', $service, '--out', $Out, $script:AnyLocation) -Wait -PassThru -NoNewWindow -RedirectStandardOutput "$Out\service-off.txt"
    Assert-True ($r.ExitCode -eq 0) "turned $service off for Active changes (exit $($r.ExitCode))"
} else { Write-Host '  (no harmless catalogue service on this runner: Active changes lists the setting only)' }

# ui-config.json: m2-config.json's thresholds plus the hourly automatic clear; the default 10 s interval.
$pw = Start-PoolWatch $Exe @('--ui-smoke', '80', '--config', "$PSScriptRoot\ui-config.json", '--interval', '10', '--out', $Out)
Start-Sleep -Seconds 15
# 90 short git commands in 20 s from one parent (ci/diag-e2e.ps1's spawn scenario starts 150 in 30 s), beside the leak: a
# spawn storm, past the default 30 in 30 s, that the Reports-only check below must find listed and given no folder.
$burst = Start-Process -FilePath $Leaker -ArgumentList @('spawn', '--dir', (Join-Path $work 'spawn'), '--count', '90', '--seconds', '20') -PassThru -NoNewWindow
& $Leaker leak-handles --dir $work --count 30000 --ramp 30 --hold 40
if (-not $burst.WaitForExit(120000)) { $burst.Kill() }
$code = Wait-PoolWatch $pw 300
Assert-True ($code -eq 0) "UI smoke exit code 0 (got $code)"
Get-Content "$Out\poolwatch.log" | Select-String 'ui smoke|incident|failed' | ForEach-Object { Write-Host "  log: $_" }
if ($service) {
    $r = Start-Process -FilePath $Exe -ArgumentList @('--service-restore', 'all', '--out', $Out, $script:AnyLocation) -Wait -PassThru -NoNewWindow -RedirectStandardOutput "$Out\service-restore.txt"
    Assert-True ($r.ExitCode -eq 0 -and (Get-Service $service).StartType -ne 'Disabled') "put $service back (exit $($r.ExitCode))"
}

# Reports only, the default (ui-config.json chooses no record mode), as the run left the data folder: the day's files
# (with --out they would be in $Out itself, under these names), the spawn-storm folders and the incidents' folders, which
# the check where smoke.json is read judges with what Pool causes listed.
$dayFiles = @('totals.csv', 'tags.csv', 'processes.csv', 'events.csv', 'handles.csv', 'services.csv', 'volumes.csv', 'system-handles.csv', 'lag.csv', 'load.csv', 'findings.jsonl' |
    Where-Object { Test-Path -LiteralPath (Join-Path $Out $_) })
$uiFolders = @(if (Test-Path -LiteralPath "$Out\incidents") { Get-ChildItem -LiteralPath "$Out\incidents" -Directory })
$uiStorms = @($uiFolders | Where-Object { $_.Name -clike '*-SpawnStorm-*' })
# An incident's folder is named <yyyyMMdd-HHmmss>-<tag>-<tag in hex> (IncidentManager.IsFolderName).
$uiIncidents = @($uiFolders | Where-Object { $_.Name -cmatch '^[0-9]{8}-[0-9]{6}-[A-Za-z0-9_]{0,4}-[0-9a-f]{8}(-[0-9]+)?$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'report.json')) })

# Setting names and run-together setting-like words never reach the owner (the plain-words rule). $internal adds every
# setting's own name, which the app lists in smoke.json, so a new setting is covered without a change here.
$internal = '\b[A-Z][a-z]+(?:[A-Z][a-z]+)+(Enabled|Hours|Gb|Minutes)\b'
function Assert-Plain([string]$where, $texts) {
    $bad = @(@($texts) | Where-Object { "$_" -cmatch $internal })
    Assert-True ($bad.Count -eq 0) "no internal names in $where$(if ($bad.Count) { ': ' + ($bad -join ' | ') })"
}

$smokeFile = "$Out\screenshots\smoke.json"
Assert-True (Test-Path $smokeFile) "smoke.json written"
if (Test-Path $smokeFile) {
    $s = Get-Content $smokeFile -Raw | ConvertFrom-Json
    Write-Host "  smoke: $($s | ConvertTo-Json -Compress -Depth 8)"
    $settingNames = @($s.settingNames)
    Assert-True ($settingNames.Count -gt 0) "the app listed its setting names ($($settingNames.Count))"
    $internal = (@($internal) + @($settingNames | ForEach-Object { '\b' + [regex]::Escape($_) + '\b' })) -join '|'
    $f = $s.form
    $shots = @($s.screenshots)
    $names = '1-simple-view.png', '2-advanced-view.png', '3-services.png', '3b-tasks-and-startup-apps.png', '4-settings.png', '5-settings-advanced.png',
             '6-setup-1-welcome.png', '6-setup-2-your-pc.png', '6-setup-3-safety.png', '6-setup-4-standby-cache.png', '6-setup-5-fixes.png', '6-setup-6-services.png',
             '6-setup-7-records.png', '6-setup-8-ready.png', '6-setup-how-it-works.png', '6-setup-records-alone.png',
             '7-active-changes.png', '8-report-issue.png', '9-about.png', '10-update-notice.png',
             '11-storage-00-clean-welcome.png', '11-storage-01-welcome.png', '11-storage-02-purpose.png',
             '11-storage-03-memory.png', '11-storage-04-drives.png', '11-storage-05-causes.png',
             '11-storage-06-overview.png', '11-storage-07-invitation.png', '11-storage-08-environment.png',
             '11-storage-09-environmentfacts.png', '11-storage-10-findapps.png', '11-storage-11-installedapps.png',
             '11-storage-13-agentcheck.png', '11-storage-14-review.png',
             '11-storage-15-confirmed.png', '11-storage-13-request-preview.png',
             '11-storage-local-confirmed.png'
    Assert-True ($shots.Count -eq $names.Count) "$($names.Count) screenshots ($($shots -join ', '))"
    # A CHECK-RAN line follows each check the tests pin: CI fails a run that does not print it (ci/expected-checks.txt).
    foreach ($n in $names) {
        Assert-True ($n -in $shots) "screenshot $n taken"
        Write-Host 'CHECK-RAN: ui-screenshots-taken'
    }

    # The status line, the same in both views.
    Assert-True ($f.status -match '^Kernel pool') "the status line reads in plain English: $($f.status)"
    # The words say which way the pool went, so no amount carries a sign ("+708.5 MB", "-1 GB"). Only amounts are checked:
    # a tag or process name may hold a "-8" or a "+" of its own ("UTF-8", "MSb+").
    Assert-True ($f.status -notmatch '[+-]\d[\d.]* [KMG]B|Rising') "the status line never prints a signed amount: $($f.status)"
    # A likely cause is named as people know it, never by its exe or PID ("Leaker", not "Leaker.exe (PID 7716)"). Only the
    # cause sentence's shape is checked: a tag's description may name a driver file of its own.
    Assert-True ($f.status -notmatch '\(PID \d+\)|keeping an eye on \S+\.exe') "the status line names a cause as people know it: $($f.status)"
    Assert-True ([int]$f.chartPoints -ge 2) "the graph has data ($($f.chartPoints) points)"

    # The Simple view opens with Clear now and Settings, the footer, no tabs, the next clear and at most three cards.
    $simple = $f.simple
    Assert-True ((@($simple.watches) -join '|') -eq 'Memory Watch|Storage Watch') "both watches are visible in Simple view"
    Assert-True ((@($f.watches) -join '|') -eq 'Memory Watch|Storage Watch') "both watches are visible in Advanced view"
    Assert-True ((@($simple.buttons) -join '|') -eq 'Clear now|Settings') "the Simple view has two buttons: $(@($simple.buttons) -join ', ')"
    Assert-True ((@($simple.footer) -join '|') -eq 'Active changes|Advanced view') "the footer has Active changes and Advanced view: $(@($simple.footer) -join ', ')"
    Assert-True ($simple.tabsShown -eq $false) "the Simple view shows no tabs"
    Assert-True ($simple.view.nextClear -match '^Next clear (in (under a minute|\d+ (min|h))|at )') "the header's next clear shows the schedule: $($simple.view.nextClear)"
    $cards = @($simple.view.cards)
    Assert-True ($cards.Count -le 3) "at most three suggestions ($($cards.Count): $(@($cards | ForEach-Object { $_.title }) -join ' | '))"
    foreach ($c in $cards) { Assert-True (@($c.buttons).Count -eq 1) "the suggestion '$($c.title)' has one button ($(@($c.buttons) -join ', '))" }
    $simpleProblems = @($simple.layoutProblems) + @($simple.view.layoutProblems)
    Assert-True ($simpleProblems.Count -eq 0) "the Simple view: nothing clipped or overlapping: $($simpleProblems -join '; ')"
    Assert-Plain 'the Simple view' (@($f.status, $simple.view.nextClear) + @($cards | ForEach-Object { $_.title, $_.why }) + @($cards | ForEach-Object { $_.buttons }))

    # The Advanced view on Pool causes: two buttons (Export report is in a row's details), three tabs.
    Assert-True ((@($f.buttons) -join '|') -eq 'Clear now|Settings') "the Advanced view has two buttons: $(@($f.buttons) -join ', ')"
    Assert-True ((@($f.tabs) -join '|') -eq 'Pool causes|Services|Tasks and startup apps') "three tabs: $(@($f.tabs) -join ', ')"
    Write-Host 'CHECK-RAN: ui-three-tabs'

    # Pool causes: the leak's incident is listed, and selecting a row shows its details.
    Assert-True ([int]$f.rows.'Pool causes' -ge 1) "Pool causes lists rows ($($f.rows.'Pool causes'); by kind: $($f.causeKinds | ConvertTo-Json -Compress))"
    Assert-True ([int]$f.causeKinds.Incident -ge 1) "Pool causes lists the leak's incident ($([int]$f.causeKinds.Incident))"
    Assert-True ("$($f.detailsTitle)".Length -gt 0 -and "$($f.details)".Length -gt 0) "selecting the top row shows its details: $($f.detailsTitle)"
    # Every cause cell is a cause, a blank (not ranked yet) or "no clear cause yet": never an instruction to the user.
    Assert-True (@(@($f.likelyCauses) | Where-Object { $_ -match 'select the row|to rank' }).Count -eq 0) "no placeholder in Likely cause: $(@($f.likelyCauses) -join ' | ')"
    Write-Host "  tag rows still without a ranking at the end: $($f.unrankedTagRows)"
    Assert-True ([double]$f.identityKept -ge 0.8) "a refresh updates rows in place: $([math]::Round([double]$f.identityKept * 100))% of row objects kept (no clear-and-rebuild)"
    Assert-True ($f.selectionKept -eq $true) "a refresh keeps the selected row"
    Assert-True ($f.copyMatches -eq $true) "Ctrl+C copies the header and exactly the selected row's cells: $($f.copiedSample)"
    # Reports only: the burst's spawn storm is found and listed in Pool causes with no report folder to open, none of the
    # day's files was written, no spawn-storm folder was made, and the leak's growth incident has its report folder. A
    # storm row missing from an older smoke.json is no row ($null is filtered out, never counted as one).
    $stormRows = @($f.stormRows | Where-Object { $null -ne $_ })
    $stormLinks = @($stormRows | Where-Object { "$($_.folder)" -ne '' })
    Assert-True ($stormRows.Count -ge 1 -and $stormLinks.Count -eq 0 -and $dayFiles.Count -eq 0 -and $uiStorms.Count -eq 0 -and $uiIncidents.Count -ge 1) ("Reports only: the spawn storm listed ({0} rows: {1}) with no folder to open ({2}), none of the day's files ({3}), no spawn-storm folder ({4}), and the leak's incident folder written ({5})" -f $stormRows.Count, (@($stormRows | ForEach-Object { $_.title }) -join ' | '), $stormLinks.Count, ($dayFiles -join ', '), $uiStorms.Count, $uiIncidents.Count)
    Write-Host 'CHECK-RAN: ui-reports-only-writes-no-records'

    # Nothing clipped or overlapping (text that does not fit, controls outside their parent or on their siblings, the
    # chart's labels on its title), checked with each tab selected (Services and Tasks and startup apps once their lists
    # have loaded) and with Settings open.
    Assert-True (@($f.layoutProblems).Count -eq 0) "Pool causes, Services and Tasks and startup apps: nothing clipped or overlapping at $($f.size.width) x $($f.size.height) ($($f.size.dpi) dpi): $(@($f.layoutProblems) -join '; ')"
    Assert-True ([int]$f.rows.Services -ge 1) "the Services tab was checked with its list loaded ($($f.rows.Services) services)"
    Assert-True (@($f.settingsLayoutProblems).Count -eq 0) "Settings and Settings Advanced: nothing clipped or overlapping: $(@($f.settingsLayoutProblems) -join '; ')"
    # The plain Settings form: its six parts in plain words, the lines under the token-leak guard, update notices and
    # Notifications, and Advanced for the full grid. (The layout check above covers the whole form at its own size: it
    # sizes itself.)
    $form = @($f.settingsForm)
    foreach ($item in 'Start at logon', 'Start AI Dev Companion when I sign in', 'Automatic cache clearing', 'Clear the standby cache automatically',
                      'Deeper capture', 'Deeper automatic captures', 'Token-leak guard', 'Guard against a kernel pool leak in Windows 11 24H2 and 25H2',
                      'Update notices', 'Tell me when a new version is out.', 'Release notices check GitHub daily and never download or install app updates. Daily knowledge checks download Storage Watch rules and Memory Watch explanations from GitHub. See Settings → Advanced → Knowledge updates. If release checks were off, knowledge checks start off too.',
                      'Notifications', 'Advanced...', 'Save', 'Close') {
        Assert-True ($item -in $form) "Settings shows '$item'"
    }
    Assert-True (@($form | Where-Object { $_ -like 'While it is on, other programs can bring their windows to the front*until you untick this to end it.' }).Count -eq 1) "Settings says what the token-leak guard does to you and how long it lasts"
    Assert-True (@($form | Where-Object { $_ -like 'Notices about the kernel pool. The token-leak guard''s need your click and always appear.' }).Count -eq 1) "Settings says under Notifications what it is for and that the notices needing a click always appear"
    Assert-True (@($form | Where-Object { $_ -like '*Save puts automatic clearing, the token-leak guard, notifications, update notices, records and their cleanup into effect at once*' }).Count -eq 1) "Settings says what Save applies at once"
    # Records, in the plain form (it is no advanced option): its two choices, the line of the one chosen (Reports only, the
    # default), and the cleanup's select with its 7 days.
    foreach ($item in 'Records', 'Reports only', 'Detailed recording', 'A report each time the pool grows.', 'Clean up reports and records after', '7 days') {
        Assert-True ($item -in $form) "Settings shows '$item'"
    }
    Assert-Plain 'the Settings form' $form
    Assert-True (@($f.layoutProblemsAtMinimumSize).Count -eq 0) "the three tabs at the window's smallest size: nothing clipped or overlapping: $(@($f.layoutProblemsAtMinimumSize) -join '; ')"
    Assert-True ($f.timerWhileVisible -eq $true -and $f.timerWhileHidden -eq $false) "refresh timer runs only while visible (visible=$($f.timerWhileVisible), hidden=$($f.timerWhileHidden))"
    Assert-True ([int]$f.rowsAfterHide -ge 1) "hidden and shown again, Pool causes lists its rows again ($($f.rowsAfterHide))"
    # [int]$null is 0, so a field that is missing from smoke.json must fail here, not pass as 0.
    $hiddenFields = @('chartPointsWhileHidden', 'taskRowsWhileHidden', 'taskListRowsWhileHidden')
    $missingHidden = @($hiddenFields | Where-Object { $null -eq $f.$_ })
    Assert-True ($missingHidden.Count -eq 0) "smoke.json has the hidden window's counts (missing: $($missingHidden -join ', '))"
    Assert-True ($missingHidden.Count -eq 0 -and [int]$f.chartPointsWhileHidden -eq 0 -and [int]$f.taskRowsWhileHidden -eq 0 -and [int]$f.taskListRowsWhileHidden -eq 0) "hidden, the window holds no graph points, no task rows and no rows in the Tasks list (points=$($f.chartPointsWhileHidden), rows=$($f.taskRowsWhileHidden), list=$($f.taskListRowsWhileHidden))"
    Write-Host 'CHECK-RAN: ui-hidden-window-holds-nothing'

    # Setup as on a first run, after it read the PC (no leak check in the test): its own window, whose close button works
    # and asks first, the eight steps of the approved designs, nothing clipped or overlapping, no tour, and "How PoolWatch
    # works"; then its Records step alone, as it opens by itself after an upgrade from 1.0.0-beta.2.
    $g = $s.guide
    Assert-True ($g.ready -eq $true) "setup read the PC"
    Assert-True ($g.window.fits -eq $true) "the setup window fits the working area ($($g.window.width) x $($g.window.height) in $($g.window.area))"
    # closeAsksFirst comes from the closing path: the window was sent its close button's message, the question answered No.
    Assert-True ($g.window.closeButtonEnabled -eq $true -and $g.window.closeAsksFirst -eq $true) "the first-run setup's close button is enabled, and its close asks first and keeps setup open on No (enabled=$($g.window.closeButtonEnabled), asks=$($g.window.closeAsksFirst))"
    Write-Host 'CHECK-RAN: ui-setup-close-button'
    $steps = @($g.steps | ForEach-Object { $_.stats })
    $rail = @($steps | ForEach-Object { $_.rail }) -join '|'
    Assert-True ($rail -eq 'Welcome|Your PC|Safety|Standby cache|Fixes|Services|Records|Ready') "setup has its eight steps: $rail"
    foreach ($st in $steps) {
        Assert-True (@($st.layoutProblems).Count -eq 0) "setup step $($st.number) ($($st.rail)): nothing clipped or overlapping: $(@($st.layoutProblems) -join '; ')"
        Assert-Plain "setup step $($st.number)" (@($st.texts) + @($st.buttons))
    }
    Assert-True ((@($steps[0].choices) -join '|') -eq 'Simple|Advanced') "Welcome offers Simple and Advanced: $(@($steps[0].choices) -join ', ')"
    $impact = @($steps[1].impact)
    Assert-True ($impact.Count -eq 5) "Your PC has a row per known cause ($($impact.Count): $(@($impact | ForEach-Object { $_.title }) -join ' | '))"
    foreach ($r in $impact) {
        Assert-True ($r.level -in 'None', 'Low impact', 'Medium impact', 'High impact', 'Not known', 'Checking...') "'$($r.title)' shows a level on the scale, Not known or Checking...: $($r.level)"
        Assert-True ("$($r.under)" -notmatch 'Fixed') "'$($r.title)' says where it is fixed, never that it is: $($r.under)"
        # A cause PoolWatch could not check (such as the token leak on a build that needs its check, which the UI test never
        # runs) reads Not known, never None, and PoolWatch keeps watching for it.
        Assert-True (($r.level -ne 'Not known') -or ("$($r.under)" -eq 'Still watching')) "'$($r.title)', not known, says Still watching: $($r.under)"
    }
    # The rows are listed by level, the highest first, with Not known (and a check still running) just above None.
    $rank = @{ 'High impact' = 0; 'Medium impact' = 1; 'Low impact' = 2; 'Not known' = 3; 'Checking...' = 3; 'None' = 4 }
    $ranks = @($impact | ForEach-Object { $rank["$($_.level)"] })
    Assert-True ((@($ranks | Sort-Object) -join ',') -eq ($ranks -join ',')) "Your PC lists its rows by level, the highest first: $(@($impact | ForEach-Object { "$($_.title) ($($_.level))" }) -join ' | ')"
    $cache = $steps[3]
    Assert-True ((@($cache.choices) -join '|') -eq 'On a schedule|At a pool size|Whichever comes first|Decide later') "Standby cache has four choices: $(@($cache.choices) -join ', ')"
    Assert-True ("$($cache.recommended)" -eq 'Whichever comes first') "Whichever comes first is the recommended choice, on any PC: $($cache.recommended)"
    Assert-True (($cache.stutter -eq $true) -eq ($cache.chosen -ne 'Decide later')) "the stutter warning shows where clearing is turned on (chosen: $($cache.chosen))"
    # Records: Reports only and Detailed recording, Reports only recommended and chosen (the default), the cleanup's 7 days.
    $records = $steps[6]
    Assert-True ((@($records.choices) -join '|') -eq 'Reports only|Detailed recording') "Records offers Reports only and Detailed recording: $(@($records.choices) -join ', ')"
    Assert-True ("$($records.recommended)" -eq 'Reports only' -and "$($records.chosen)" -eq 'Reports only') "Reports only is recommended and chosen (recommended: $($records.recommended), chosen: $($records.chosen))"
    Assert-True ("$($records.days)" -eq '7 days') "Records cleans up after 7 days by default: $($records.days)"
    Assert-True ('No all-day record is kept.' -in @($records.texts)) "Records says no all-day record is kept with Reports only"
    Assert-True ((@($records.buttons) -join '|') -eq 'Back|Next') "the Records step has Back and Next: $(@($records.buttons) -join ', ')"
    $ready = $steps[7]
    Assert-True ($null -ne $ready.updates) "the Ready step has the update notices tick"
    Assert-True ((@($ready.buttons) -join '|') -eq 'Open AI Dev Companion') "the Ready step ends with Open AI Dev Companion: $(@($ready.buttons) -join ', ')"
    Assert-True (@($ready.summary | Where-Object { $_.key -eq 'Records' -and $_.value -eq 'Reports only, cleaned up after 7 days' }).Count -eq 1) "the Ready step says Records: Reports only, cleaned up after 7 days: $(@($ready.summary | ForEach-Object { "$($_.key): $($_.value)" }) -join ' | ')"
    # The Records step alone, as after an upgrade: the rail lists only it, no Back, and Done.
    $alone = $s.recordsAlone
    Assert-True ($alone.ready -eq $true -and "$($alone.stats.rail)" -eq 'Records') "the Records step alone opens on Records ($($alone.stats.rail))"
    Assert-True ((@($alone.stats.buttons) -join '|') -eq 'Done') "the Records step alone has Done and no Back: $(@($alone.stats.buttons) -join ', ')"
    Assert-True (@($alone.stats.layoutProblems).Count -eq 0) "the Records step alone: nothing clipped or overlapping: $(@($alone.stats.layoutProblems) -join '; ')"
    Assert-True ($alone.window.fits -eq $true -and $alone.window.closeAsksFirst -eq $false) "the Records step alone fits the working area and closes without asking (fits=$($alone.window.fits), asks=$($alone.window.closeAsksFirst))"
    Assert-Plain 'the Records step alone' (@($alone.stats.texts) + @($alone.stats.buttons))
    Assert-True (@($steps | ForEach-Object { $_.texts } | Where-Object { "$_" -match 'Show me around|restore point' }).Count -eq 0) "setup offers no tour and no restore point"
    $how = $g.howItWorks.stats
    Assert-True ($how.fits -eq $true) "How AI Dev Companion works fits the working area"
    Assert-True (@($how.layoutProblems).Count -eq 0) "How AI Dev Companion works: nothing clipped or overlapping: $(@($how.layoutProblems) -join '; ')"
    Assert-True ('Emptying it is safe' -in @($how.texts)) "How AI Dev Companion works says why emptying the cache is safe"
    Assert-Plain 'How AI Dev Companion works' @($how.texts)

    # Active changes: each row with its own button (Turn off, Remove or Put back), Put all back and Close (no restore
    # point), the "Not listed" line and the uninstall note.
    $a = $s.activeChanges
    $rows = @($a.stats.rows)
    Assert-True ($a.loaded -eq $true) "Active changes read its list"
    Assert-True ("$($a.stats.title)" -eq 'Active changes') "the window is called Active changes ($($a.stats.title))"
    Assert-True ($rows.Count -ge $(if ($service) { 2 } else { 1 })) "Active changes lists the changes ($($rows.Count): $(@($rows | ForEach-Object { $_.what }) -join ' | '))"
    Assert-True ([int]$a.stats.undoButtons -eq $rows.Count) "a Turn off, Remove or Put back button per row ($($a.stats.undoButtons))"
    Assert-True ((@($a.stats.buttons) -join '|') -eq 'Put all back|Close') "Active changes has Put all back and Close: $(@($a.stats.buttons) -join ', ')"
    if ($service) { Assert-True (@($rows | Where-Object { $_.group -eq 'TurnedOff' -and $_.button -eq 'Put back' }).Count -ge 1) "the service PoolWatch turned off has Put back" }
    Assert-True ("$($a.stats.notListed)" -like 'Not listed:*') "Active changes says what it does not list"
    Assert-True ("$($a.stats.uninstallNote)" -like 'Uninstalling puts each of these back*') "Active changes says uninstalling puts them back"
    Assert-True (@($a.stats.layoutProblems).Count -eq 0) "Active changes: nothing clipped or overlapping: $(@($a.stats.layoutProblems) -join '; ')"
    Assert-Plain 'Active changes' (@($rows | ForEach-Object { $_.what, $_.title, $_.detail, $_.note }))

    # Report an issue: the preview is redacted, and the address carries only the title, version and Windows.
    $rep = $s.report
    Assert-True (-not [string]::IsNullOrEmpty("$($rep.preview)") -and "$($rep.preview)".IndexOf($env:USERNAME, [StringComparison]::OrdinalIgnoreCase) -lt 0) "the report's preview does not hold the user name"
    Assert-True (-not [string]::IsNullOrEmpty("$($rep.preview)") -and "$($rep.preview)".IndexOf($env:COMPUTERNAME, [StringComparison]::OrdinalIgnoreCase) -lt 0) "the report's preview does not hold the PC's name"
    Assert-True ([int]$rep.urlLength -gt 0 -and [int]$rep.urlLength -le 255) "the issue address is short ($($rep.urlLength) characters)"
    Assert-True (@($rep.layoutProblems).Count -eq 0) "Report an issue: nothing clipped or overlapping: $(@($rep.layoutProblems) -join '; ')"

    # About: the credits, and nothing clipped or overlapping.
    $credits = @($s.about.credits)
    foreach ($name in 'TraceEvent', 'Inno Setup', 'gunrgbcr', 'bentoner', 'RAMMap') {
        Assert-True (@($credits | Where-Object { $_ -like "*$name*" }).Count -ge 1) "About credits $name"
    }
    Assert-True (@($s.about.layoutProblems).Count -eq 0) "About: nothing clipped or overlapping: $(@($s.about.layoutProblems) -join '; ')"
    # About is drawn first, about 80 s after start, in PoolWatch's start-up: it judges no figure against the budget before
    # steady state, which starts 15 minutes after start (DESIGN.md section 3); it says when it will.
    Assert-True ("$($s.about.overhead)" -like 'Overhead: judged over its steady state, from 15 minutes after AI Dev Companion starts, once that has lasted 5 minutes *') "About judges nothing in the start-up: $($s.about.overhead)"

    # The update notice for a sample release, at the bottom of the main window.
    Assert-True ($s.updateNotice.text -eq "AI Dev Companion 1.0.1 is available. See what's new") "the update notice reads: $($s.updateNotice.text)"
    Assert-True (@($s.updateNotice.layoutProblems).Count -eq 0) "the update notice: nothing clipped or overlapping: $(@($s.updateNotice.layoutProblems) -join '; ')"

    # Everything taken off the window is in the tray menu (the clear-task removals show only when there is one to remove).
    $tray = @($s.trayMenu)
    foreach ($item in 'Open AI Dev Companion', 'Settings...', 'Run setup again...', 'Active changes...', 'Capture now', 'Since boot report', 'Open incident folder',
                      'Export vendor bundle...', 'Copy latest incident summary', 'Remove my clear task...', 'Remove old clear-cache tasks...',
                      'Report an issue...', 'About AI Dev Companion', 'Exit') {
        Assert-True ($item -in $tray) "tray menu has '$item'"
        Write-Host 'CHECK-RAN: ui-tray-menu-items'
    }
    # Settings is reachable from the tray in both views: right under Open AI Dev Companion.
    Assert-True ([array]::IndexOf($tray, 'Settings...') -eq [array]::IndexOf($tray, 'Open AI Dev Companion') + 1) "the tray menu's Settings... is right under Open AI Dev Companion: $($tray -join ', ')"
    # Clicked with the main window hidden in the Simple view, it opened Settings on its own: centred on the screen, with a
    # taskbar button, the main window still hidden (UiRunner closed it again).
    $ts = $s.traySettings
    Assert-True ($ts.opened -and $ts.title -eq 'AI Dev Companion settings' -and $ts.showInTaskbar -and $ts.centredOnScreen -and $ts.simpleView -and -not $ts.mainWindowShown) "the tray menu's Settings... opened Settings on its own: $($ts | ConvertTo-Json -Compress)"
    # Every window made for the test was closed again.
    Assert-True ((@($s.openForms) -join '|') -eq 'AI Dev Companion') "only the main window is left open ($(@($s.openForms) -join ', '))"

    # The tray colour follows what decides it, read together: amber or red while an incident is open or a tag holds memory.
    $watched = [int]$s.openIncidents -gt 0 -or [int]$s.retainedTags -gt 0
    Assert-True ($(if ($watched) { $s.trayIcon -in @('Red', 'Amber') } else { $s.trayIcon -eq 'Green' })) "tray icon $($s.trayIcon) with $($s.openIncidents) open incident(s) and $($s.retainedTags) tag(s) holding memory"
    foreach ($n in $shots) {
        $p = Join-Path "$Out\screenshots" $n
        Assert-True ((Test-Path $p) -and (Get-Item $p).Length -gt 10KB) "$n is a real image ($((Get-Item $p -ErrorAction SilentlyContinue).Length) bytes)"
    }
}
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
Complete-Assertions 'M4 UI'
