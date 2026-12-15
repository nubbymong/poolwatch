# Knowledge packs

Memory Watch explanations and Storage Watch recognition rules have separate publication paths. The
app ships with both packs and can check GitHub daily for newer versions. In **Settings → Advanced →
Knowledge updates**, see each revision and check status, check now or disable automatic checks.
A failure in one channel leaves the other usable. Neither check runs a tool, starts discovery, changes
a saved result or applies a fix. Publishing a pack needs no app release.

## Storage Watch

The [installation catalogue](../knowledge/storage/installation-catalogue.json) is the source of truth for
what the app can recognise. Storage Watch reads it as data. Its contents can change without releasing the
app. The catalogue shipped with the installer works offline. Knowledge checks have a separate setting
from release notices.

### Research and evidence

The [research register](../knowledge/storage/research.json) records the sources we compared and the
product families where names alone would mislead. It is for maintainers. The app does not fetch the
directories, open source links or import their instructions.

- Find candidates in the [ACP registry](https://agentclientprotocol.com/get-started/registry) and
  [Vercel Skills agent definitions](https://github.com/vercel-labs/skills/blob/b14127fc07f7be45a240cc8b3ba0b4fe807707b7/src/agents/definitions.ts).
  ACP indexes protocol integrations, including adapters. A skills directory can survive an uninstall.
  Neither source can tell us which products a person has installed. The two lists overlap.
- Check the vendor's instructions and release or installer source for each variant. Compare them with
  the published package, [WinGet manifests](https://github.com/microsoft/winget-pkgs) and Windows records.
  For example, [GitHub's CLI instructions](https://docs.github.com/en/copilot/how-tos/copilot-cli/set-up-copilot-cli/install-copilot-cli)
  cover multiple routes. Its [desktop app](https://github.com/github/app) needs a separate rule.
  Public issues can reveal a changed path. Look for corroboration before using a report as an identifier.
- Keep each variant's ID stable. Record the brand, product, variant, exact evidence and source URLs.
  A change in branding can use a new identity while a retired rule preserves the previous one.
  A user saying a tool is in use is separate from evidence of installation.
- Test a positive case, a close alternative that must fail, a missing target and relevant older versions.
  Include other accounts, custom locations and links where relevant. Use fictional Windows records.
  Update the research register with the date and gaps when repeating a source comparison.
- For global packages, compare the registry entry for the current version with the same version's
  pinned entry. Save only the package name, version, declared command and relative target alongside
  its variant and source in `npmSamples`. Tests use those recorded facts with synthetic files, including
  a missing command target and a similarly named package. Registry metadata cannot prove an actual
  installation on a user's PC.

### Recognition and limits

| Built-in check | Evidence required | What it establishes |
|---|---|---|
| Windows package | Exact package family and an expected installed file | A registered copy. A package alone cannot prove a Store install. |
| Windows installation record | Name, publisher, installation location and expected program | A matching installed layout. Several installers can create the same record. |
| Known location | A product-specific target under a fixed user folder. Script launchers also need their specified companion file. | A matching location. Custom folders and links can be missed. |
| Global package | Exact package name in a known prefix, declared command and its local target | The layout suggests npm. The app never starts npm or relies on it being on PATH. |

The initial catalogue covers ChatGPT desktop, Codex CLI, Claude desktop, Claude Code CLI, GitHub Copilot
desktop and CLI, OpenCode CLI, Antigravity IDE, Qwen Code CLI, OpenClaw Windows Hub and CLI, Hermes Agent
desktop and CLI, Gemini CLI, Cursor IDE and Cline CLI. A match on one variant never establishes a second one.
For example, [Qwen's installer](https://github.com/QwenLM/qwen-code/blob/v0.29.9/scripts/installation/install-qwen-standalone.bat)
can put the CLI outside npm. A shared Node executable alone would identify neither the product nor the method.

Editor extensions, nonstandard prefixes, portable copies, custom locations, other accounts and guests can
be missed. WSL registration does not establish an installation inside Linux. See the
[technical notes](TECHNICAL.md#storage-watch-in-beta-3) for file and date limits.

The catalogue contains the WSL labels, evidence meanings and recommended model and effort for the
supported review tools. A pack cannot add a new way to read Windows, start a tool, expand the set of
review providers, change the instructions sent to an agent or supply executable commands. Those changes
need application code and separate review.

An optional top-level `metadata` object can hold descriptive information that has no effect on matching.
Keep every behaviour field explicit. Ignoring an unfamiliar condition could otherwise make a rule match
too many copies. A new kind of condition needs an updated reader.

OpenCode desktop has used more than one Windows installation folder.
[Its build configuration](https://github.com/anomalyco/opencode/blob/v2.5.1/packages/desktop/electron-builder.config.ts) also includes a command-line binary.
Finding that bundled binary alone does not establish a separate CLI installation.
[Google distributes Antigravity in several forms](https://antigravity.google/download/?os=windows).
[An older IDE and the later app have shared an installation folder](https://discuss.ai.google.dev/t/antigravity-2-0-installer-breaks-existing-ide-install/145665).
The shared path is labelled **App or earlier IDE**. The standalone IDE and CLI have distinct targets.
These path matches cannot tell us whether a user installed via a store, package manager or downloaded setup.

The compatibility tests compare the deployed file with two test fixtures and reload a saved setup.
They cover the beta 2 development catalogue from commit `0a21670` and the released beta 2 catalogue
from `4189566`. Beta 1 had no Storage Watch catalogue. When preparing a later version, retain compatibility
with the last shipped catalogue and any independently published rules. Use a copy from the previous tag
as the next reference. Keep earlier saved-data tests for formats still supported.

### Publish knowledge independently

1. Edit the catalogue, increment its `YYYY-MM-DD.N` revision and add sources and tests. Use a positive
   decimal sequence with no leading zero. Use `retired: true` to stop checking an old rule while keeping
   its meaning for saved evidence. Keep variant IDs and the sources of past evidence intact. A correction
   can retire an old rule, introduce its replacement, narrow a method to unknown or revise which events
   a timestamp might represent. A pending request keeps the model, effort and evidence guide it started with.
2. Review the data and check the fixtures in CI. Compute SHA-256 over the exact Git blob bytes of
   `knowledge/storage/installation-catalogue.json`. A Windows checkout can have different line endings.
   The owner makes a normal PGP-signed commit containing those bytes. Its entire message must be
   `Approve AI Dev Companion storage knowledge <digest>`, substituting the 64 lowercase hex digits.
   The approval is for this file alone. Keep the signed commit accessible on GitHub.
3. In a reviewed change to main, set `knowledge/storage/approved.json` to the single field
   `{"commit":"<sha>"}`, replacing the placeholder with the approval commit's full 40 lowercase hex
   digits. Use the original signed commit, even when merging by squash. A missing pointer means no
   independent update is published. No tag, installer, release or GitHub Actions change is needed.
4. Verify the older app on a test machine. Check the displayed revision, run the manual update, reopen
   offline, and check the revision and earlier inventory again. Use **Check again** before confirmation
   to try the new rules. To correct an already published pack, release the correction with a higher
   revision. Removing the pointer cannot retract a copy already accepted.

The app checks the pointer on main, then [GitHub's verification record](https://docs.github.com/en/rest/commits/commits#list-commits)
and the file from that exact commit. It requires matching owner identities, the signed digest and a compatible
revision. This trusts GitHub's verification over HTTPS. There is no separate local PGP keyring or automatic
revocation. The parser checks the data even after verification. The entire file is limited to 128 KiB.
There are separate limits for historical entries and active checks. Retired rules consume no discovery reads.

The app keeps the verified bytes in `storage-knowledge.pack` in the protected data folder. A separate
checksum protects the header containing the accepted revision and the catalogue digest. Rejected or
interrupted updates leave the file in place. The bundled copy is available offline.

If a newer app cannot read the saved catalogue, or the body is damaged, the valid header still records
the highest revision it accepted. A verified, compatible update above that revision can replace the file.
If the header itself is unreadable or the path is unsafe, the app refuses replacement. The folder's
Windows access controls protect the file from replacement by a regular user.

## Memory Watch

A knowledge pack describes one known cause of kernel pool growth: what it is, the evidence that shows it on a PC, what
helps, where to read more, and who found it. The packs live in [`knowledge/`](../knowledge), one JSON file per known
issue, and are built into PoolWatch. Anyone can add one with a pull request, or describe one with the
[known-issue form](https://github.com/nubbymong/poolwatch/issues/new?template=known_issue.yml) for someone else to
write.

When the evidence on a PC matches a pack, PoolWatch:

- shows a note in Advanced view, next to the pool tags the evidence is about: what PoolWatch measured, what is going on,
  what helps, what PoolWatch already does or can do about it, the links and the credits;
- gives the matching suggestion in the Simple view its reason, when the pack names one of PoolWatch's built-in actions
  as the workaround and PoolWatch is already suggesting that action.

A pack only explains. It holds plain text, pool tags, program names, numbers and links to read, never a command, a path
or anything PoolWatch would run, and it cannot make PoolWatch suggest or change anything: whether a suggestion appears
is decided by PoolWatch's own rules, the same with or without packs.

### Publish a Memory Watch snapshot

Follow the [storage approval process](#publish-knowledge-independently) with these substitutions.

1. Review the full set of top-level `knowledge/*.json` issue files. Exclude `schema.json` and all
   subdirectories. In ordinal filename order, put the JSON objects in the `issues` array of
   `knowledge/memory/snapshot.json`. The other two fields are `"schemaVersion":1` and a string
   `revision` in `YYYY-MM-DD.N` form, higher than the bundled revision and any prior publication.
   Write UTF-8 without a BOM using LF line endings. Hash the exact staged Git blob. A partial
   list replaces the whole set, so check the issue IDs before approving.
2. The owner signs a commit with the subject
   `Approve AI Dev Companion memory knowledge <digest>`. Use the lowercase SHA-256 of that snapshot.
   Storage approvals cannot authorise Memory Watch updates or vice versa.
3. Publish the signed commit identifier in `knowledge/memory/approved.json` on main, using
   `{"commit":"<sha>"}` with the full 40 lowercase hex digits. Until that pointer exists the
   app uses the last accepted copy or the bundled set. A pointer alone cannot approve new data.
4. Check both revisions and the offline result on a test machine. The protected
   `memory-knowledge.pack` cache is independent of `storage-knowledge.pack`. The complete snapshot
   must fit within 128 KiB and contain at most 100 issues. One invalid issue, repeated ID or
   unsupported rule rejects the entire download. Correct a published mistake with a higher revision.

## The packs that ship

| Pack | What it is | What PoolWatch can do |
|---|---|---|
| `windows-token-leak` | Windows 11 keeps a security token (pool tag `Toke`) for almost every program that starts another | the token-leak guard |
| `ntfc-ai-desktop-apps` | NTFS file records (`NtFC`) pile up in the non-paged pool while the Codex desktop app or a Code-tab session of the Claude desktop app runs | nothing: the note says what helped others, and that only a Restart frees them |
| `codex-gpu-shader-cache` | one cause of the above: the Codex desktop app's GPU shader cache | a shortcut that starts the app without it |
| `ntfc-appdata-links` | one cause of the above: opens through junctions and links under AppData inside the Claude and Codex apps (a bug in `bindflt.sys`); named from 20 MB an hour with the Claude app, as that cause often grows slower | the Links under AppData window: it replaces each such PATH entry, removes one whose link leads nowhere, sets uv's, pnpm's, the Codex command-line tool's and Claude Code's temp folder's variables, and gives steps for the rest |
| `refs-standby-metadata` | ReFS file records (`Reff`, `RefF`, `RLin`, `MSPi`, `MSeb`, `MSb+`) kept in the kernel pool by the file cache | the hourly cache clear |

## Adding a known issue

1. **Start from public evidence.** A pack needs a public report with measurements: which pool tag grows, how fast, on
   which Windows builds, with which programs running, and whether a cache clear frees it. A guess or a single
   unexplained reading is not enough; describe it with the
   [known-issue form](https://github.com/nubbymong/poolwatch/issues/new?template=known_issue.yml) instead.
2. **Copy a pack** to `knowledge/<id>.json`, where `<id>` is the new issue's id. Keep `"$schema": "./schema.json"` at
   the top: editors such as VS Code then check the file against [`knowledge/schema.json`](../knowledge/schema.json) as
   you type.
3. **Fill in the fields** below, in plain words a non-technical reader understands. Say only what the sources show, and
   say plainly when PoolWatch cannot fix the issue.
4. **Add tests** to `tests/PoolWatch.Tests/KnownIssueMatcherTests.cs`: evidence that names your issue, and close
   evidence that must not (another Windows build, slower growth, the other pool, the program not running). Add the id to
   the list in `KnowledgePackTests.TheShippedPacksAreBuiltInAndLoadCleanly`, and any new pool tag a `tagGrowth` rule
   names to the tag list in the same test.
5. **Build and test** as [CONTRIBUTING.md](../CONTRIBUTING.md) describes. The tests load every pack exactly as
   PoolWatch does, so a pack PoolWatch would refuse fails them, with the reason.
6. **Open a pull request** that links the sources and says how you checked the thresholds.

## The fields

| Field | Required | What it holds |
|---|---|---|
| `format` | yes | `1` |
| `id` | yes | lower-case letters and digits, words joined by hyphens, up to 64 characters; the file's name |
| `title` | yes | the issue's name, up to 60 characters |
| `explanation` | yes | what is going on, up to 600 characters |
| `workaround` | yes | what helps, up to 400 characters |
| `actions` | no | up to 3 built-in action ids (below) |
| `suggestion` | with `actions` | the sentence after the evidence on the action's suggestion, up to 160 characters |
| `evidence` | yes | 1 to 8 rules (below); the issue applies when any one of them holds |
| `links` | yes | 1 to 8 pages to read more on: `title` (up to 100 characters) and `url` |
| `credits` | no | up to 8 people: `name` (up to 40 characters), `what` (up to 200), and an optional `url` |

Texts are plain, on one line, with no spaces at the start or end and no control or invisible characters. A credit's
`what` reads on from the name: "documented the leak and its cause".

### Evidence rules

Every condition in a rule must hold. Each rule needs a measurement, `tagGrowth` or `clearFreed`, so an issue is never
named on a PC where PoolWatch measured nothing; the other conditions narrow it down.

| Condition | Holds when |
|---|---|
| `tagGrowth` | the listed pool tags (`tags`, case matters) together grew at least `minMBPerHour` MB an hour, in the `pool` given (`any`, `paged` or `nonPaged`; default `any`) |
| `clearFreed` | a cache clear in the last day freed at least `minMB` MB of the listed tags together; PoolWatch names the newest such clear |
| `running` | any one of the listed programs is running: by `image` (the file name, "ChatGPT.exe") or by `storePackage` (the start of its Microsoft Store package's name, "OpenAI.Codex"), never both |
| `windowsBuild` | the Windows build number is from `min` to `max`, both included (26100 is Windows 11 24H2); either may be left out |
| `fileSystems` | a fixed drive uses one of the listed file systems ("ReFS") |

`tagGrowth` and `clearFreed` each have a `name`: what the tags hold, in plain words, as written in the middle of a
sentence ("security tokens"). PoolWatch builds its sentences from it, such as "Security tokens grew 120 MB in the last
hour." Programs have a `name` too ("Codex desktop"). 1 MB is 1,048,576 bytes, as PoolWatch shows sizes.

Growth is measured from what PoolWatch already holds in memory: over the last hour, and only over at least 10 minutes.
PoolWatch's own cache clears are measured across, as its detector measures them: a clear's drop never counts as a
fall, its refill in the 2 minutes before it is measured never counts as growth, growth after it counts from the level
it left, and growth before it still counts. A `minMBPerHour` is never lowered by a clear. What a tag does inside a
clear's 2 minutes is the clear's, so for a tag the clear dropped its growth there is not counted: a tag growing just over
a pack's rate that the clears keep trimming can read under it. At the default 10-second sampling that is up to about 4%
over the rate with hourly clears and about 8% with clears every 30 minutes (or in an hour where a light clear is
followed by a full one); a longer sampling interval makes a clear's 2 minutes longer on the samples, so more (up to
about 20% at the 300-second maximum). While a clear is being measured, no growth is known.

### Built-in actions

| Id | What PoolWatch does | The suggestion it explains |
|---|---|---|
| `auto-clear` | clears the cache every hour and shows what each clear freed | "Clear the cache every hour" |
| `token-guard` | turns on its token-leak guard, which sets, each time PoolWatch starts, the Windows setting that stops the leak (Windows resets it at each sign-in) | "Protect this PC from the Windows token leak" |
| `chatgpt-shortcut` | creates a desktop shortcut that starts the Codex desktop app (its program is ChatGPT.exe) without its GPU shader disk cache | "Start Codex without its shader cache" (setup's Fixes step and Settings offer the shortcut; the Simple view shows no card for it) |
| `appdata-links` | shows the junctions and links under AppData it finds (only with the Claude or Codex desktop app installed), replaces each such PATH entry with the folder it leads to or removes one whose link leads nowhere, and sets uv's, pnpm's, the Codex command-line tool's and Claude Code's temp folder's variables, each on your click; in effect once one of those changes is listed in Active changes, and it does not stop the issue (another link can come back) | "Stop the leak through links under AppData" (the Simple view, while a look found something to fix) |

The note says what PoolWatch already does about the issue, or names the suggestion while PoolWatch offers it, and
otherwise says nothing of the action. The Windows setting the token-leak guard turns on stops its issue outright: while
that setting is on, set by the guard or by something else, the token-leak issue is not named, because growth of its tag
then has another cause. The guard being on is not enough, since Windows can refuse the setting. The hourly clear only
keeps its issue down, so the ReFS issue is still named while it is on.

A new kind of action is a code change with its own review, not a pack.

### Links

Links point at `https://github.com/`, `https://learn.microsoft.com/` or `https://support.microsoft.com/`, written
plainly (a lower-case site name, no user name or port) with letters, digits and `- . _ ~ : / ? # = & % +` only. Ask in
your pull request if a source lives elsewhere.

## How PoolWatch reads a pack

PoolWatch runs as administrator, so it reads each pack as untrusted, even though every pack is reviewed here:

- a pack is at most 32 KB, strict JSON (no comments, no trailing commas, no field given twice), nested at most 8 deep;
- every field is checked against the limits above; at most 100 known issues are kept, each id once;
- fields PoolWatch does not know are ignored, so a pack written for a newer version still loads in an older one. That
  holds inside evidence rules too, so a new kind of condition needs a new `format`: an older PoolWatch would drop the
  condition and match on the rest of the rule alone;
- a pack that fails a check is left out whole, with the reason in the log; the other packs are not affected.

The rules above describe the embedded fallback. Downloaded snapshots also reject unsupported fields
and conditions as a unit. The app controls which actions it offers.
