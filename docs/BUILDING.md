# Building and testing

Run commands from the repository root on Windows. Source lives in `src/JoinAssist`, tests in `tests`, and packaging inputs in `packaging`.

## Core tests without SSMS

Install a .NET SDK able to build `net48` (CI uses .NET SDK 9) and the .NET Framework 4.8 runtime. The reference assemblies and ScriptDOM parser are restored as pinned NuGet dependencies; commit `packages.lock.json` when intentionally updating them.

```powershell
dotnet restore tests/JoinAssist.CoreTests/JoinAssist.CoreTests.csproj --locked-mode
dotnet build tests/JoinAssist.CoreTests/JoinAssist.CoreTests.csproj --configuration Release --no-restore
& ./tests/JoinAssist.CoreTests/bin/Release/net48/JoinAssist.CoreTests.exe
```

The suite includes 168 original core checks, focused completion-enhancement checks and updater checks using synthetic HTTP, with no database or network access. GitHub Actions runs it on pushes to `main` and pull requests. This job does not build the VSIX or validate a live SSMS session.

## Full extension and VSIX

Requirements:

- SSMS 22 x64, including its compiler/MSBuild and editor libraries.
- .NET Framework 4.8 targeting pack at the standard reference assemblies location.
- `Microsoft.VSSDK.BuildTools` **18.9.820**. Obtain it from NuGet and locate its `tools/VSSDK` directory. The build also checks the package using Microsoft's installed extension engine when available.

For example, with the NuGet CLI installed:

```powershell
nuget install Microsoft.VSSDK.BuildTools -Version 18.9.820 -OutputDirectory .packages
./build/Prepare-Release.ps1 -VssdkToolsPath './.packages/Microsoft.VSSDK.BuildTools.18.9.820/tools/VSSDK'
```

The default tools location is `%USERPROFILE%/.nuget/packages/microsoft.vssdk.buildtools/18.9.820/tools/VSSDK`. For a custom SSMS installation, also supply `-SsmsRoot 'D:/SSMS/Release'`. If SSMS does not include `MSBuild/Current/Bin/Roslyn/csc.exe`, pass Visual Studio's `MSBuild/Current/Bin` folder with `-MSBuildBin`; `Prepare-Release.ps1` accepts it too.

The script compiles with warnings treated as errors, runs core, editor/controller and authentication contract checks, builds the package using Microsoft's VSIX tools, and verifies that Microsoft's extension engine accepts it. A regression check deliberately strips required packaging metadata and expects rejection.

The full suite includes 94 insertion checks, seven normal editor commands and 27 SSMS/SqlClient contract checks. Authentication checks use synthetic credentials/tokens, not a real server. Editor checks use a simulated editor: test a real query tab before releasing editor or connection changes. The settings window is laid out and validated without saving user preferences. Cache tests cover scope isolation, expiry, concurrent reads, failures and refresh during an in-flight load. Native-menu tests validate the managed command-table resource, attribute-generated package registration, command callbacks, active-view routing, removal of the margin export, dynamic theme resources and grouped settings. A WPF template check verifies that JOIN rows bind their actual condition and FK name as plain text.

Updater tests cover release/version validation, trusted HTTPS redirects, SHA-256 mismatch, truncated/oversized streams, cancellation and partial-file cleanup. The local WPF smoke check constructs and lays out the update window and verifies its button states without displaying it or contacting GitHub. To explicitly exercise the real public GitHub API and download/checksum path without opening an installer:

```powershell
& ./tests/JoinAssist.CoreTests/bin/Release/net48/JoinAssist.CoreTests.exe --updates-live
```

This opt-in check requires internet access and downloads the latest public VSIX into a temporary test directory, then removes it. It does not install the package. The normal CI suite remains offline after dependency restore.

Outputs are `artifacts/JoinAssist-<version>.vsix` and `artifacts/SHA256SUMS.txt`. Build output is ignored by Git. No Microsoft editor or SQL client binaries are redistributed. The full build uses the ScriptDOM installed with SSMS; core CI uses the separately pinned NuGet parser.

## Architecture

- `SqlAnalysis.cs`: tolerant SQL context, scopes and source analysis.
- `DeletePlanner.cs`, `DeletePlanDialog.cs`: explicit filtered DELETE request, fresh metadata-only reader, bounded FK planner, frozen key-scope draft and preview. `DeletePlannerTests.cs` tests generated structure without executing DML; `DeleteEditorTests.cs` verifies exact insertion/stale refusal. Live DELETE/locking/cascade execution remains an integration gap, documented in DELETE-PLANNING.md.
- `AnalysisCache.cs`: bounded in-memory token/parse reuse; typing analysis is coalesced off the WPF thread.
- `DmlCompletion.cs`: token-based INSERT/UPDATE assignment context without executing DML.
- `MetadataCache.cs`: session/database-scoped TTL cache, cancellation and refresh.
- `Preferences.cs`, `PreferencesDialog.cs`, `Diagnostics.cs`: validated settings persistence, settings UI and sanitized diagnostics.
- `PersonalRules.cs`, `RulesEditor.cs`: validated local SELECT rules and literal SQL shortcuts, scoped priority, strict SELECT parsing, settings drafts and import/export. Synthetic tests cover binding, preservation, stale refusal, Space application, single editor edits and WPF previews without saving user settings.
- `WorkflowSql.cs`, `WorkflowMetadata.cs`, `WorkflowDialog.cs`: explicit productivity palette, typed literal/range/check generation, bounded metadata-only FK graph, dependency search and modeless preview UI. `QueryLibrary.cs` stores explicit favorites atomically with stale-write protection; `InlineFields.cs` tracks and mirrors named snippet fields. `RuleProbeDialog.cs` tests drafts without mutating active settings. Workflow core/WPF/editor suites use synthetic metadata, temporary test files and simulated buffers, not the production database or installed SSMS UI.
- `JoinPaths.cs`: bounded two-edge FK paths and previews.
- `ContextSql.cs`: analysis-only recovery of an active SELECT when unrelated/incomplete syntax obscures its FROM bindings.
- `LocalTables.cs`: conservative static local-table definitions, source snapshots and invalidation.
- `NameMatching.cs`: deterministic prefix/fragment/abbreviation ranking.
- `Catalog.cs`, `Metadata.cs`: database metadata and direct column lineage.
- `Core.cs`, `CompletionEngine.cs`: SQL formatting and candidate generation/ranking.
- `AutomaticTrigger.cs`, `AutomaticCompletion.cs`: typing context and popup insertion.
- `EditorExtension.cs`: a SQL view-creation listener and per-view controller, with no editor margin.
- `JoinAssistPackage.cs`, `packaging/Commands.vsct`: native grouped menu and active-view command routing.
- `UiTheme.cs`, `DiagnosticDialog.cs`, `JoinDialog.cs`: host-themed surfaces, diagnostics and manual picker.
- `packaging/MenuResources.proj`: Microsoft CTO merge and attribute-based pkgdef generation; generated files are packaged alongside the MEF asset.
- `SsmsConnection.cs`: active SSMS connection discovery and client compatibility.
- `Updates.cs`, `UpdateDialog.cs`: explicit GitHub update checks, verified downloads and the WPF update window.

SSMS connection discovery uses internal details through reflection. Keep failures explicit and test changed versions carefully; these are not a guaranteed public compatibility contract.

## Productivity regressions (0.9.0)

`ProductivityTests.cs` exercises contextual ordering, both orientations of partial FK conditions, composite keys and suffix preservation, normal ON column fallback, computed CTE types and lineage isolation, star expansion and metadata-only object inspection. Incremental lexical results are compared with a fresh ScriptDOM lexer after deterministic edits to comments, quotes and punctuation. Independent-statement AST offsets are compared with a full parse; conservative fallbacks retain parser state.

Native-menu checks simulate the first-run settings store without touching real SSMS settings: other entries remain intact, duplicates are avoided, and subsequent user customization is respected. WPF schema/star windows are laid out and their selection/preview behavior is checked. Set `JOINASSIST_TEST_PREVIEW` to a temporary output directory when running the editor smoke executable to render synthetic tool-window content as PNGs. These checks do not install the plugin or exercise the user's open query tabs.

## Deferred installer (0.10.0)

The build compiles `UpdateInstaller.cs` and `DeferredInstall.cs` as a standalone versioned Windows executable and embeds it as `JoinAssist.UpdateInstaller.exe` in the plugin. It has no SQL Server or Visual Studio assembly dependencies and is extracted only after an explicit scheduling request. It is not a separately uploaded release asset.

`DeferredInstallTests.cs` checks the state machine, immutable fingerprint, checksum/size/path checks, expiry, cancellation and PID/start-time identity. The full local build also compiles `DeferredWorkerHarness.exe` for cross-process tests: it uses synthetic process-presence signal files and writes a marker instead of opening an installer. This harness is never embedded or packaged. Core CI runs the shared state-machine tests; the full local build additionally runs the child-process and WPF/resource checks. No test schedules an actual local update or launches Microsoft's installer. Test installation/launch behavior on a disposable SSMS environment before relying on a particular configuration; live installer behavior remains unverified by these automated checks.
