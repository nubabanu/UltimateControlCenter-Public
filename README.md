# Ultimate Control Center

**Standard Edition for Windows x64** · [Download the latest release](https://github.com/nubabanu/UltimateControlCenter-Public/releases/latest) · [Report a problem](https://github.com/nubabanu/UltimateControlCenter-Public/issues)

UCC brings game libraries, media playback, display switching and audio controls into one Windows desktop app. Set up a desk or couch profile, choose the right display and audio output, and open a game or film. The interface supports English, German and Turkish.

## New in v11.0.5

Open a local film to edit your viewing diary, check its audio and subtitle tracks, or review subtitle timing. Language choices can be used once or saved for that film. Creating a dubbed MKV keeps the source files. File removal shows the affected paths before confirmation.

See the [v11.0.5 release notes](releases/v11.0.5.md) for subtitle matching, backups and player limitations.

## New in v11.0.4

Film discovery keeps movie names in their original catalog language. If a cover is missing, UCC checks IMDb for matching artwork and shows a title card when it cannot identify a single film.

Resetting a performance score keeps your A/B recordings available in Benchmark lab. The next score uses only new runs. HUD edits also keep their settings when an older status request finishes late. See the [v11.0.4 release notes](releases/v11.0.4.md).

## New in v11.0.3

The performance overview stays available while UCC saves a snapshot on a busy drive. A newer refresh or a change to the RAM comparison target cancels publication of an older snapshot. See the [v11.0.3 release notes](releases/v11.0.3.md).

## New in v11.0.2

Open **Performance & Benchmarks → Live monitor** to compare process activity, GPU usage and memory readings. In **Games → Benchmark lab**, review recording coverage, compare gameplay sessions and set a per-game HUD. Automatic tests require an eligible installation and confirmation. See the [v11.0.2 release notes](releases/v11.0.2.md) for recording requirements and recovery options.

## Experience in v11.0.0

Open **Experience** in the top bar. Choose Games, Movies, TV Series or Music. Search by title or file, choose a scope and inspect the effective profile. A saved output profile takes precedence over a display profile, followed by title and library defaults. The output scope uses the active display mode and the Windows default audio endpoint.

- New games use foreground detection, hardware and title rules. A frame target is a suggestion until an eligible pacing profile or a reviewed game edit applies it. Use **Picture & sound** for engine previews, backups and restoration.
- Movies and episodes use source colour information and display state in mpv. Unconfigured displays can leave HDR peak selection to the player. Original dynamics is the default. **Voice** lifts the speech band and **Night** compresses peaks. Use **Play here** for local music routing, channel layout and delay. The jukebox supports dynamics and optional system tuning.
- **Performance tests** can wait for a matching process, then collect a timed A or B sample. Keep the panel open. Check the criterion, date, hardware match and saved settings. Playback tests measure advancing video, dropped frames and sampled sync error. A music test checks the Windows audio session. Neither measures perceived sound or picture quality.
- **Devices** shows endpoint formats and input settings. **Companion Tools** reports installed and running tools. Game inspections list relevant local files and CreamAPI configuration metadata without reading out values or changing entitlements. Use official store tools for licensed content.
- **Evidence** exposes technical readings. **Share a goal** exports the selected library and goal without file paths, hardware identifiers or tuned values. Import previews a fresh calculation. Save applies the preview, Undo restores the previous profile and Inherit clears the selected override.

## What UCC can verify

- **Picture and sound** shows the active output and the selected processing. Change devices or display modes and repeat the measurement. A decoded sample confirms that part of the file can be read. Inspect the panel and listen on the selected endpoint to judge the result.
- **Music** keeps the recording identity when you rearrange an album or playlist. A matching playable MP3 can stand in for an unreadable original if the fallback is enabled. The source stays in place.
- **Game updates** compares local installation records with available evidence. A store handoff opens the client for review. Check its Downloads page and refresh UCC to confirm a new build. Review interrupted operations in the Update Center before starting another change to the same folder.
- **Startup** opens a window by default on a fresh installation. Automations shows the Windows registration and offers tray startup or Off. UCC preserves disabled startup entries. Local playback and browsing do not require incoming network access. Enable sharing explicitly in Friends, the phone remote or TV settings when needed.
- **Home scenes** list the enabled actions before they run. A rejected action stops the remaining steps. Undo covers the display, audio and GPU selections that UCC could record. External programs, custom scripts and peripheral changes may require separate reversal.

## Get started

1. Download the **Clean-Friend-Portable.zip** asset and **SHA256SUMS.txt** from the same release. The automatically generated source archives contain the code.
2. In PowerShell, run `Get-FileHash .\UltimateControlCenter-*-Clean-Friend-Portable.zip -Algorithm SHA256` and compare the result with the ZIP entry in the checksum file.
3. Extract the entire ZIP into a new writable folder and run `UltimateControlCenter.exe`. The app includes the .NET runtime and uses Microsoft Edge WebView2 for its interface. If Windows reports a security warning, stop and verify the download.
4. Choose your library folders and devices. Review changes before applying system tuning or enabling network services.

New installations open a window at Windows sign-in. Under Automations, switch to tray startup or turn it off. Fresh installations check this repository for updates. Device control depends on your hardware. Some optional features require a network connection, third-party tools or your own service credentials.

## Games, recovery and updates in v10.51.7
- **v10.51.7** adds transparent input colour estimates for untagged films, per-title foreground scheduling, Unity resolution previews with rollback and clearer mod file evidence in Picture & sound.
- **v10.51.6** adds Picture & sound under Movies and Games. Inspect source and output, set per-title profiles, review game file changes, compare samples and run read-only preflight checks.

Open **Games → Updates & DLC → DLC dashboard** to review add-ons, evidence and launcher options. UCC separates your own ownership notes from local files, store prices and installation requests. Steam handles licenses and downloads. A matching depot number is only a hint. Other stores offer manual download links or launcher instructions. The **Store only** preference blocks Steam download requests from UCC, including AI actions.

**Activity** records requests and local pack changes. Review paths, size and SHA-256 before changing optional packs. UCC backs up the files before renaming them. Close the game, choose **All restorable changes** and review the restore plan to undo a change. Backups use disk space on this PC. UCC cannot reverse purchases or launcher downloads.

In Games, **Merge Duplicates** groups matching launch targets. Use **Split** to keep separate cards or **Undo grouping** to reverse the last change.

Open **Diagnostics & Rollback** for **System Health** and **Update Center**. Create a settings backup before changing devices. If the normal window fails to open, close UCC and run `UltimateControlCenter.exe --safe-mode` to restore settings without starting integrations. See the [release notes](releases/v10.51.5.md) for details.

## Build from source

To test the app and create a portable archive in a new directory, run `pwsh -NoProfile -File ./Build-Standard.ps1 -Destination ../ucc-dist`. The interface tests use Microsoft Edge by default. To use Playwright Chromium, install it and set `$env:PW_CHANNEL = 'chromium'` before running the build.

Use Windows x64 with the .NET 11 SDK, Node.js 24 and PowerShell 7. Run these commands from the repository root.

```powershell
npm.cmd --prefix ui-src ci
npm.cmd --prefix ui-src run lint
npm.cmd --prefix ui-src run build
dotnet test --project tests/UltimateControlCenter.Tests -c Release
dotnet publish src/UltimateControlCenter.csproj -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o dist
pwsh -NoProfile -File scripts/Test-ReleasePurity.ps1 -PublishedDir .\dist
```

The Vue build generates `src/wwwroot`. Rebuild it after changing the interface. The publish command places the executable and its supporting files in `dist`. The optional relay in `cloud-relay` is separate from the desktop build.

## Contributing

Open a small pull request against `main` and describe what you tested. Keep device identifiers, personal settings, API keys, logs and invitation links out of commits and issue reports.

## CodeRabbit reviews

The GitHub App is configured for incremental reviews, including draft pull requests. If the check reports that a manual review is required, comment `@coderabbitai review` on the pull request. A skipped check does not count as a review.

The [commit review workflow](.github/workflows/coderabbit.yml) runs on branch pushes. It needs a repository Actions secret named `CODERABBIT_API_KEY` containing a [CodeRabbit Agentic API key](https://docs.coderabbit.ai/cli/headless-cli-integration). Check the account's seat and usage limits before enabling it. The job reports missing credentials and skips analysis until the secret is configured. Each new commit is compared with its first parent. Empty changes and the initial root snapshot are excluded.

For local review, [install the CodeRabbit CLI](https://docs.coderabbit.ai/cli/windows), run `coderabbit auth login`, and inspect the scripts in `.githooks`. To opt in on a clean clone, run `git config --local core.hooksPath .githooks`. This replaces any hooks path set for that clone. After a commit the CLI reviews the recorded change. Before a push it reviews the checked-out branch update. These local reviews are advisory and report when unavailable.

UCC is distributed under the [MIT license](LICENSE). Third-party dependencies retain their respective licenses.

### Local movie drives and recovery
In the PC profile, `MovieDriveRoots` accepts absolute folders or drive roots. An explicit folder is scanned recursively. At drive level the scanner matches film-style release names and skips hidden, system and linked entries. Add an exact folder for a title without release markers. Keep personal directories outside the selected folders. The sleeping-drive policy still applies. Use Allow Wake for a normal movie drive. Refresh the film library after changing the profile.
UCC records optional session caps before writing them and checks the current cap before recovery. Existing Windows efficiency settings stay in effect. If a Unity restore conflicts with a later edit, Keep current settings archives the old backup and keeps the new values.
