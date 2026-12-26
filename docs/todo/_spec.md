# Deguffer — specification

> **Status:** 🟢 ACTIVE — the founding specification and the source of truth for the safety model.
> Implementation is underway: `Deguffer.Core` implements the safety model, the planner/executor and
> the providers, `Deguffer.App` implements the WinUI 3 shell and the preview-first flow, and
> [cache-locations.md](../cache-locations.md) is the catalogue of what the providers clean. This
> document describes the intended design in full, not the current state of the code — where they
> differ, the spec is the target.

**Deguffer** is a small Windows utility — **C# 15 / .NET 11 / WinUI 3** — that finds and reclaims
wasted disk space, with a safety model good enough to trust unattended. It recognises what specific
locations on a disk actually are, reports what each one costs to lose, and leaves the decision with
the user. It also shows where the machine's memory goes, and its one action there is to ask a program
to close itself (§7.2), it clears Windows' list of installed programs of entries for programs that
are gone (§7.3), it finds the files that are on the disk more than once and removes the copies a
user marks, never the last one (§7.4), and it lists what starts at sign-in and stops an entry
starting the way Task Manager does, without removing it (§7.5), and it shows what each drive
reports about its own condition, in plain words, without changing anything on it (§7.6).

## The name

**Guff** is British for nonsense, waffle, rubbish — the stuff that accumulates and serves no
purpose. **De-** removes it. *Deguffer*: the thing that takes the guff out.

It is also the domain's noun. Throughout this document, **guff** means "disk contents that can be
reclaimed" — which is deliberately not the same as "files that can be deleted", and §3 is entirely
about the difference.

---

## 1. Why

Windows' built-in Disk Cleanup and Storage Sense understand Windows' own caches. They know nothing
about the things that actually fill a drive: application and package caches, downloaded toolchains
and runtimes, per-workspace editor state, container disk images, search and index databases. Those
are the bulk of the waste, and each needs its own knowledge to clear safely.

Size alone cannot distinguish them, so ranking directories by size and letting the user guess is
not a design this can adopt — §3 is the alternative.

That is a statement about how Deguffer decides what to *offer*, not a refusal to show the user
their own disk. §7.1 adds a view that ranks by size and says so, kept deliberately apart from the
one that classifies, because the failure this paragraph describes is a size ranking presented as a
recommendation.

Memory is the other thing a Windows machine runs short of, and a user who wants to know what is
using theirs should not have to leave for a different program to find out. The subject has the same
trap in another form. Low free memory is Windows working as designed, because it fills memory
nothing else needs with cache. The tools that make a free-memory figure rise do it by trimming
working sets and purging the standby list, and the pages come back as page faults, read from disk
again once they have been purged or reused. The failures a user does feel are commit charge reaching
the commit limit, when allocations start to fail, and sustained hard faulting with the disk load to
match. §7.2 draws where physical memory goes and leads with commit charge, the one of the two a
single figure states. In its first phase it acts on none of it.
[memory-view.md](memory-view.md) records the investigation it rests on.

The evidence below comes from auditing one real workstation (Windows 11, ~330 GB system drive) that
had reached **5.6 GB free**. Targeted cleanup of three package-manager caches recovered **22.9 GB**
in a few minutes, without touching a single piece of user data.

---

## 2. Goals and non-goals

**Goals**

- Attribute disk usage to a *named cause*, not just a path — "Gradle build cache", not `~\.gradle`.
- Classify every candidate by how safe it is to delete, and be explicit about what "safe" means.
- Prefer a tool's own eviction command over deleting its folder.
- Never delete without a preview, and never delete something irreplaceable without saying so.
- Be fast enough to scan a full drive without the user walking away.
- **Show where the space actually went**, as a picture of the whole drive, without implying that
  any of what it shows is safe to remove. See §7.1.
- **Show where memory goes**, as a picture of physical memory led by commit charge against the
  commit limit, without implying that any process, service or part of Windows is safe to close.
  See §7.2.
- **Find the files that are there twice**, across one drive or several, matched on the criteria the
  user chooses, and remove the copies the user marks while at least one copy of every file stays.
  See §7.4.
- **Show what starts at sign-in**, beside the memory each program uses now, and stop an entry
  starting the way Task Manager does, by recording the user's choice and leaving the entry alone.
  See §7.5.
- **Show what each drive reports about its own condition**, in plain words with the numbers behind
  them, reading only. See §7.6.

**Non-goals**

- Not a disk repair or maintenance tool. Health (§7.6) reads what a drive reports. It never starts a
  self-test, changes a SMART setting, or sends a drive anything that could change it. The one
  maintenance step Deguffer takes is Windows' own retrim, offered after a clean and never run unasked
  (§7), because it finishes handing back the space the clean freed and moves no data.

- Not an uninstaller. Installed apps (§7.3) removes entries Windows lists for programs that are
  gone, and for a program that is still there it runs that program's own uninstaller. Deguffer
  itself removes no program's files.
- Not a startup cleaner. Startup (§7.5) stops an entry starting by recording the user's choice
  where Task Manager does, and it never removes an entry, a shortcut or a registry key, or suggests
  stopping anything because of the memory it uses.
- Not a similarity finder. Duplicates (§7.4) finds files that are the same, byte for byte, or that
  share the name, size or date the user chose to match on. It never judges two photographs, two
  recordings or two documents to be "the same" because they look or sound alike.
- Not a general file manager. Explore (§7.1) opens, reveals and removes an individual file or
  folder the user has picked out of the picture, because that is the action a size view leads to.
  It does not browse, move, rename or copy, and it does not aim to replace Explorer.
- No automatic/scheduled deletion in v1. Nothing is removed without explicit confirmation.
- Not a Windows component cleaner by path. Nothing is ever deleted from `WinSxS` or
  `Windows\Installer`. The component store is reclaimed only through DISM's own cleanup, and the
  installer caches not at all (see §9).
- Not a RAM cleaner, in any form. The memory view never trims a working set, never purges or
  flushes the standby list or any other memory list, and never offers any other way to push pages
  out of memory while the programs using them go on running. Windows reclaims those pages when it
  needs them, and pages pushed out early come back as page faults, read from disk again once they
  have been purged or reused.
- No service control, anywhere. Deguffer never starts, stops, pauses or reconfigures a service, to
  clean a location, to close a program, or for any other reason. A location a running service holds
  open is reclaimed only through a route its owner documents for a running system (§5.1), and where
  there is none it is not offered. A stop, a delete and a start is a step that can fail part-way and
  leave a part of Windows stopped on someone else's machine, which is damage beyond the cache, and
  §5.6 could assert afterwards that the service runs but not that it works as it did. The two disk
  cases that raised the question each have the owner's route instead. The Windows Search index has
  `ISearchCatalogManager::Reset`, which rebuilds the index without a stop, and
  `SoftwareDistribution` stays protected while the superseded part of an update goes through the
  component store (§9). Settled in [#70](https://github.com/BootBlock/Deguffer/issues/70).

---

## 3. The core model: safety tiers

Everything the tool knows about is one of four kinds. **This distinction is the product** — the
sizes are easy to compute, the classification is the part that takes knowledge.

| Tier | Meaning | Deletion consequence | Default |
| --- | --- | --- | --- |
| **1 — Rebuilds itself** | Content that whatever produced it re-creates on demand, byte-for-byte or equivalently. | A slower next use. Nothing is lost. | Offered, pre-selected |
| **2 — Costly to rebuild** | Re-created, but only by re-downloading gigabytes or re-indexing for minutes. | Time and bandwidth. | Offered, not pre-selected |
| **3 — Permanent** | User data: logs, histories, saved sessions. Looks like cache, *is not*. Also anything else whose loss is permanent, such as the means to uninstall updates. | **Gone permanently.** | Shown, never pre-selected, explicit warning |
| **4 — Do not touch** | Config, credentials, live application state, anything the tool cannot prove is idle. | Breakage. | Excluded from the UI entirely |

**Each provider also declares what its rules rest on** (`ProviderBasis`). *Observed* means its
folders, files and processes were seen on a real installation. *Researched* means they come from the
publisher's documentation, the tool's source and users' reports, with no installation seen. The
basis never widens what a provider may do. It narrows the default: a researched provider is never
pre-selected, whatever its tier, and its row says it is researched. A tick the user gave is still
remembered. The declaration is required of every provider, because a default would claim an
observation nobody made.

### The mistake this model exists to prevent

During the audit, ~11 GB of VS Code `workspaceStorage` was initially classified as cache. It is
mostly **AI chat session history** (`chatSessions`, `chatEditingSessions`) — a permanent record of
past conversations, sitting in a directory whose name and location strongly suggest "cache".

Nothing about its path, size or shape distinguishes it from genuinely disposable state. Only
knowing what the subfolder *contains* does. **A size-ranked directory list would have recommended
deleting it, and the user would have silently lost months of history.** Tier 3 exists because that
class of error is invisible until it is irreversible.

---

## 4. Evidence: what actually consumed the space

Observed on one workstation; sizes will vary, but the *shape* generalises. Paths use
`%USERPROFILE%` / `%LOCALAPPDATA%` conventions.

### 4.1 Verified reclaimed — Tier 1 (this cleanup: 22.9 GB)

| Source | Observed | Correct reclaim method | Notes |
| --- | --- | --- | --- |
| NuGet global packages + HTTP cache | ~10 GB | `dotnet nuget locals all --clear` | Also clears `v3-cache`, plugins cache and `NuGetScratch` — more than deleting `.nuget\packages` alone |
| Gradle caches + wrapper distributions | ~7 GB | Delete `.gradle\caches`, `.gradle\wrapper` | **Not** the whole `.gradle` folder — see §5.2 |
| npm cache | ~2.4 GB | `npm cache clean --force` | |

### 4.2 Strong candidates — Tier 1/2, not yet actioned

| Source | Observed | Tier | Notes |
| --- | --- | --- | --- |
| `%LOCALAPPDATA%\Microsoft\vscode-cpptools` | 6.0 GB | 1 | C++ IntelliSense databases; rebuilt on next open |
| `%LOCALAPPDATA%\Android` | 6.7 GB | ~~2~~ | ~~SDK platforms + emulator images. Huge re-download; only offer if the toolchain looks unused~~ **Declined**, see §8 question 1 |
| `%USERPROFILE%\.platformio` | 5.7 GB | 2 | Embedded toolchains; same reasoning |
| `%USERPROFILE%\.cache` | 3.8 GB | 1 | Mixed tool caches; needs per-subfolder rules |
| `%LOCALAPPDATA%\uv` | 3.5 GB | 1 | Python (uv) package cache |
| `%LOCALAPPDATA%\Temp`, `C:\Windows\Temp` | 5.4 GB | 1 | See §5.3 — needs exclusions and an age filter |
| Docker build cache | ~0.9 GB | 1 | `docker builder prune`; see §5.4 for the VHDX trap |

### 4.3 Tier 3 — user data wearing a cache costume

| Source | Observed | What it really is |
| --- | --- | --- |
| `%APPDATA%\Code\User\workspaceStorage` | 11.3 GB | Per-workspace editor state, **dominated by AI chat history**. Largest single workspace ~4 GB, of which ~3.3 GB was `chatSessions` |
| `%APPDATA%\Code\User\History` | 1.1 GB | Local file history (an undo record) |
| Agent/assistant session directories | ~1.7 GB | Conversation history and persistent memory. Deleting loses context permanently |

**Decided ([#430](https://github.com/BootBlock/Deguffer/issues/430)): the download folders of game
mod managers are reported at Tier 3 and never offered.** Vortex and Mod Organizer 2 keep every mod
archive after installing it, and an archive that looks re-downloadable often is not: Nexus Mods can
archive a file so that it cannot be downloaded directly, and reinstalls and collections read the
archives. The row names each manager's own deletion (§5.1), and Explore refuses each folder.
Vortex's staging folders and Mod Organizer 2's `mods`, `profiles` and `overwrite` are never offered.

~~Per-workspace folders can be pruned individually, which makes a good UI: list workspaces by size
and last-modified, let the user drop dormant ones and keep recent ones.~~ §8 question 2 showed a
workspace folder is not a safe identity, so the workspace is not the unit.

**Decided ([#84](https://github.com/BootBlock/Deguffer/issues/84)): a Code - OSS editor's AI chat
history is offered at Tier 3, one conversation at a time, and nothing else in `workspaceStorage` is.**
Re-measured, 11.5 GB of the 11.7 GB directory was chat history and Copilot's data around it, and the
`state.vscdb` files the directory exists for were 106 MB. A later count put 8.6 GB in `chatSessions`
and 2.4 GB in `chatEditingSessions`, across 35 workspaces. Refusing to show that is Deguffer deciding for the user. Claude Code's conversations already
set the shape: each named by its title and dates, never pre-selected, and refused while in use. Built
under [#404](https://github.com/BootBlock/Deguffer/issues/404), to these rules:

- **One conversation is one item:** `chatSessions\<id>.jsonl`, or `<id>.json` before 1.109 and
  wherever `chat.useLogSessionStorage` is off, so both forms are recognised on every version. With it
  go the `chatEditingSessions\<id>` folder and Copilot's `transcripts\<id>.jsonl` of the same id. The editing
  folder holds the snapshots that keep or undo the conversation's edits, the editor does not delete
  it when it deletes the conversation, and nothing reaches it once the conversation is gone.
- **Named as the editor names it:** the custom title, else the first line of the first request, and
  dated by the last request, else the creation date. A file that does not parse is Tier 4.
- **§5.2, one declared level per containing directory** (`CacheLevel`'s rule), built for each pass
  from what it found, as `ClaudeCodeConversationProvider` builds its roots. `User`,
  `workspaceStorage`, each workspace folder and its `GitHub.copilot-chat` recognise nothing.
  `chatSessions`, `chatEditingSessions` and `GitHub.copilot-chat\transcripts` recognise exactly the
  ids the pass offers, so an editing folder whose conversation is already gone is not offered.
  `state.vscdb`, `workspace.json`, every other extension's folder, and Copilot's memory, indexes and
  logs stay Tier 4, and §5.6 asserts them.
- **`state.vscdb` is never written.** The editor's history index is in it, so a removed conversation
  it still lists stays in the editor's history and will not open. The editor tolerates that, and the
  confirmation says so. The index keeps only the newest 400, and the editor never deletes the files of
  the rest, so some conversations here are ones the editor can no longer show.
- **Refused while the editor runs.** It rewrites session state from memory once a minute while a
  window is open, so a removal under it can be silently undone.
- **§5.1 was asked, and the answer is no.** The editor's own "Delete All Local Workspace Chat
  Sessions" has no command-line form, and it deletes only what the index lists.

Visual Studio's `.vs` holds the same material in the same shape, recorded in
[unreached-locations.md](unreached-locations.md) §2. Whichever is built first sets the shape for the
other. Only the Tier 1 caches inside `.vs` are offered today, by their own row, and its chat history
is not.

### 4.4 Tier 4 / out of scope

| Source | Observed | Why excluded |
| --- | --- | --- |
| `C:\Windows\WinSxS` | 16.1 GB | Never safe to delete manually, so no path in it is ever a target. Reclaimed only through `DISM /StartComponentCleanup` (Tier 2), and `/ResetBase`, which blocks uninstalling every existing update, is a Tier 3 row of its own. See §9 |
| `C:\Windows\Installer` | 12.5 GB | Orphaned MSI patches. Deleting the wrong file breaks repair *and* uninstall, permanently |
| `C:\ProgramData\Package Cache` | 6.7 GB | Visual Studio installer cache; removing breaks repair/modify |
| `C:\ProgramData\Microsoft\VisualStudio\Packages` | 7.7 GB | The installer's payload cache, and a different directory from the row above — a machine has both. Removing it breaks an offline repair or modify, and there is no allow-list to be had: the children are one per payload, and the installer's own record of each installed product sits among them. See §9 |
| `pagefile.sys` | 5.0 GB | System-managed |
| Application VM disk images (e.g. `*.vhdx` under a packaged app) | 8.1 GB | Live application state |

---

## 5. Hard-won rules

These are the findings that cost the most to learn. Each should be a design constraint, not a
guideline.

### 5.1 Prefer the tool's own eviction command

`dotnet nuget locals all --clear` cleared four separate locations, two of which were not under
`.nuget` at all. A path-based cleaner would have missed ~3 GB. Where a package manager offers an
official cache command, call it and parse the result; fall back to path deletion only when none
exists.

Every tool Deguffer asks for a location or runs to evict a cache runs in one fixed folder Deguffer
owns, `%LOCALAPPDATA%\Deguffer\tool-working-directory`, never in Deguffer's own working directory. A
step whose folder cannot be made, or is not a full path, fails rather than run anywhere else. pnpm picks its store by the drive it runs on, and NuGet,
npm, uv, Poetry and PlatformIO read project configuration from the directory they run in and its
parents. Run from a shortcut's "Start in" folder or a terminal inside a repository, a row described
as the profile's cache would measure, clean and protect a project's or another drive's instead.

Every tool Deguffer starts has a stated lifetime. A query only reads, so it has a time limit (two
minutes, DISM's analysis thirty), and a cancelled scan or a limit reached ends it and everything it
started, before the scan moves on. An eviction command has no limit, and each one says what a
cancelled clean does to it. It is ended only where a clean stopped part-way leaves nothing worse than
misses: npm's and pnpm's stores check every entry against its hash, pip's entries are single files, restic reads any file missing from its cache from the repository,
and `lms` only asks LM Studio to remove a runtime later. Everything else is left to finish, because
ended part-way it could leave damage rather than a smaller cache: DISM's servicing, `pnputil`'s
driver removal, File History's cleanup, Delivery Optimization's clear and a registry restore in
Windows' own stores, NuGet, conda, PlatformIO, Go, uv and Poetry, which can take a half-removed
package for an installed one, and Hugging Face's `hf cache rm`, which can leave a revision linking to
files that are gone. A clean cancelled during such a command reports it as run, and counts
nothing for it. Every tool that may be ended runs in a job object Deguffer holds for its whole
life, so nothing it started outlives Deguffer. A tool is started by full path only, with nothing on
its standard input, so a tool that stops to ask a question reads the end of its input instead of
waiting.

A tool that Deguffer finds only by looking in a folder every account shares, such as
`C:\ProgramData`, is started only where administrators or the system own it and each folder on the way
to it, none of them is a link, and no other account may change any of them (`MachineWideProgram`).
Windows lets a standard user create folders there, so anything else may be another account's program.
What the tool loads from beside itself is judged with it, and a command that removes anything asks
again immediately before it runs. Where that cannot be confirmed, the row says that the tool was found
and not started.

A tool never gets administrator rights because Deguffer has them (§6.3). It starts with a copy of
Deguffer's own token that has those rights taken out, for the same account, so it answers about the
same folders. Where the desktop itself is elevated, because User Account Control is off or the user is
the built-in Administrator, there are no lesser rights to give. The exceptions are DISM, `pnputil`'s
driver removal and the import of a machine-wide registry backup, which only an administrator may do.
The step or the query says so, and the runner allows it only for a program directly in Windows' own
`System32`. Such a tool runs in that folder, with Windows' own variables and with the
temporary folder that only administrators can open, or the one Windows gives its services where it has
no such folder, because it loads code from all three. A row whose tool needs more rights
than the user has fails and says what the tool said, as it does without elevation.

### 5.2 Config lives next to cache — target subfolders, never roots

- `%USERPROFILE%\.gradle` contains `caches` and `wrapper` (disposable) alongside
  `gradle.properties` (user config, **may contain signing keys and credentials**).
- `%USERPROFILE%\.nuget` may contain `NuGet.Config` beside the `packages` cache. On the audited
  machine the config lived in `%APPDATA%\NuGet` instead — **so its location cannot be assumed**;
  probe both.
- `%LOCALAPPDATA%\Coursier\Cache` holds the artefact cache `v1` beside `arc`, where Coursier 2.1
  and later extract the **Java runtimes `JAVA_HOME` points into**, and `digest`, which holds container
  layers `cs docker build` made locally. `%USERPROFILE%\.ivy2` holds its `cache` beside `local`,
  **what `publishLocal` published, which exists on no remote**. Decided
  ([#88](https://github.com/BootBlock/Deguffer/issues/88)): only `v1`'s `https` and `http` and
  `.ivy2\cache` are offered.

Rule: **never delete a tool's root directory.** Enumerate known-disposable children explicitly, and
treat anything unrecognised as Tier 4.

The same holds for a tool's store inside an approved source folder, such as a repository's `.git`
or `.hg`. A search for build output never enters one, on any route, so nothing inside it can become
a candidate ([#474](https://github.com/BootBlock/Deguffer/issues/474)). A name joins that list
only when all three hold: it is the private store of one tool, nothing below it is ever build
output or holds any, and entering it costs listings. The list and the reason for each name are in
`SourceTreeBoundary`.

### 5.3 Temp is not free real estate

Blanket-clearing `%LOCALAPPDATA%\Temp` is the classic mistake. Observed: an active agent session
held 344 MB of live working files there, and 34 editor processes plus 4 Node processes held open
handles. Requirements:

- Exclude paths belonging to running processes.
- Apply an age filter (default: older than 7 days) rather than deleting everything.
- Treat "access denied" as normal and skip silently — a locked file is the OS protecting live state.

### 5.4 Freeing space inside a virtual disk does not free it on the host

Docker's `docker_data.vhdx` grows but never shrinks on its own. `docker system prune` frees space
*inside* the image while the host file stays the same size. Reclaiming it needs a separate compact
step (`Optimize-VHD`, or the vendor's own disk-cleanup). **Report the two numbers separately** or
the user will prune, see no change, and lose trust in the tool.

### 5.5 Recursive enumeration is too slow to be the scanner

Measuring a handful of profile subtrees with naive recursive directory enumeration **exceeded a
10-minute timeout** during this audit. A full-drive scan on that basis is unusable. The scanner
must:

- Read the **NTFS Master File Table** directly (or the USN journal) rather than walking directories.
- Where a scan asks about a few locations rather than a whole volume, race the walk against the
  table while the table is read, and take whichever answers first. Building the table costs a pass
  over the whole volume, and measured, neither route wins alone (`after-the-scanner.md` item 7).
- Fall back to parallel enumeration with a bounded worker pool only where MFT access is unavailable,
  or where the user chose the walk on the Settings page, and say which. A walk that answered first
  is not a fallback, and says nothing.
- Let the user tune how hard each route drives each kind of drive, with Auto chosen by measurement.
  No value may change what a scan finds.
- Count a hard-linked file once for each name a folder holds, on every route, as a listing shows it
  and as a removal takes it. Which route runs depends on elevation, so the routes must agree. Where
  a figure has to say what an eviction frees, it measures sole-linked bytes instead.
- Cache results with invalidation, so re-opening the tool is instant.
- Stream partial results to the UI — never block on a complete scan.

### 5.6 Verify the negative after acting

After deleting, assert that the things that should have survived *did*: config files, protected
directories, live session state. The audit confirmed six such paths explicitly. This is cheap and
turns "I think it worked" into evidence — and it catches an over-broad rule on the first run rather
than the hundredth.

---

## 6. Platform and architecture

### 6.1 Toolchain (decided)

| Choice | Value |
| --- | --- |
| Language | **C# 15** |
| Runtime | **.NET 11** (STS) |
| UI framework | **WinUI 3**, via the Windows App SDK |
| Target framework | `net11.0-windows10.0.19041.0` (both projects) |
| Deployment | **Unpackaged** — see the note below |
| Minimum OS | Windows 10 1809 / Windows 11 |

`LangVersion` needs no explicit setting: the .NET 11 SDK defaults to C# 15. Pin it only if a
future SDK bump must not silently change language semantics.

`Deguffer.Core` stays free of any UI dependency, but still targets `net11.0-windows` rather than
plain `net11.0` — the scanner P/Invokes Win32 for MFT access, so there is no meaningful portable
subset to preserve. It is testable as an ordinary class library.

### 6.2 Project layout

```
Deguffer.sln
Deguffer.Core/         ← no UI dependency; unit-testable
  Scanning/            MFT reader, size aggregation, cancellation
  Providers/           one class per known cache (NuGet, Gradle, npm, Docker, VS Code, …)
  Safety/              tier classification, process/lock detection, exclusion rules
  Execution/           dry-run planner, executor, post-verification
Deguffer.Core.Tests/   ← provider rules and tier classification
Deguffer.App/          ← WinUI 3 shell, MVVM over Core
```

**Provider model.** Each source implements a common contract. The block below is the original
sketch, and [`ICleanupProvider`](../../Deguffer.Core/Providers/ICleanupProvider.cs) is the contract
as built. The sketch is not its member list. The contract has no `EstimateBytesAsync`, because
`CleanupPlan.EstimatedBytes` already carries that number. Its members take the parameters the safety
model turned out to need, and it adds members the sketch lacked, among them the §5.2 tool-root
declarations (`ToolRoots`, `DiscoverToolRootsAsync`) that Explore reads to refuse what a plan
protects.

```csharp
interface ICleanupProvider {
    string Name { get; }               // "Gradle build cache"
    SafetyTier Tier { get; }
    Task<bool> IsPresentAsync();
    Task<long> EstimateBytesAsync(CancellationToken ct);
    Task<CleanupPlan> PlanAsync(CancellationToken ct);   // exact paths / command, never executed here
    Task<CleanupResult> ExecuteAsync(CleanupPlan plan, IProgress<double> p, CancellationToken ct);
    Task<VerificationResult> VerifyAsync(CleanupPlan plan);  // §5.6 — assert survivors
}
```

Adding support for a new cache is then one class plus tests, and the safety model applies uniformly.

**On naming inside the code.** The whimsy stays in the product name and the user-facing copy; the
API keeps plain, boring identifiers (`ICleanupProvider`, `CleanupPlan`, `SafetyTier`). A contributor
reading `ICleanupProvider` knows what it is immediately, whereas `IGuffProvider` has to be learned
first — and a joke that must be explained in every code review stops being one. Namespaces carry the
brand (`Deguffer.Core.Providers`); types describe what they do.

### 6.3 Platform notes

- WinUI 3 is fine for this, but **unpackaged** deployment is simpler here: a packaged app runs
  virtualised against `%LOCALAPPDATA%` in ways that complicate reading other apps' caches.
- Ship **self-contained** rather than framework-dependent. A disk-cleanup tool is exactly the thing
  someone reaches for on a machine that is too full to install a runtime, so requiring a separate
  .NET 11 install would defeat it at the moment of need. **NativeAOT** *is* supported by WinUI 3
  (Windows App SDK 1.6 and later) and would roughly halve the footprint, but it implies trimming
  and a trimmed build dies at startup inside the XAML runtime — see
  [the evaluation](aot-and-single-file-evaluation.md) for what was measured and tried.
- MFT reading requires **administrator**; the app should run unelevated by default, scan what it
  can, and request elevation only for the fast scanner, for `C:\Windows\Temp`, for the figures
  Windows states only to an administrator about the space no folder holds (§7.1), for listing and
  removing restore points (§9), for measuring and removing another account's profile (§9), and for
  changing a machine-wide entry in Installed apps (§7.3).
- **Administrator rights stay with Deguffer.** What it starts for the user, a tool (§5.1), an
  uninstaller (§7.3) or an item opened or shown from Explore (§7.1), gets the rights the user's own
  programs have. Any of those programs can change the user's tools, their settings and the user's
  registry, so none of what they can change may run with more. An uninstaller or an item starts from
  the desktop itself, as do a link and an item's Windows properties: a second Deguffer, started as a child of the desktop's process, opens the one
  thing and exits with what came of it. Where there is no ordinary desktop to start from, Deguffer
  starts nothing and says so.
- **Elevating can change the account.** A standard user who types an administrator's credentials,
  and Windows' administrator protection, both give the elevated process another account's token,
  profile, registry hive and Recycle Bin. While the account Deguffer runs as is not confirmed as the
  one signed in to the session, every step that reaches that account's folders, its folder in a
  Recycle Bin, or its own state through a call is withheld and proved standing (§5.6); the window
  says so; settings are read from the signed-in user's hive, or from none where Windows will not
  name it; and a refusal read from the registry (a registered WSL disk) is read from every hive
  Deguffer can name, the running account's included. The Startup and Installed apps pages still
  read the running account's own entries, and the window says so. What the whole machine shares is unaffected, and
  is the reason to elevate. Withheld rather than redirected, because a tool's own command (§5.1)
  and Windows' per-account calls act as the process's account, so a redirected row would be split
  between two accounts.
- Enable **long path** support (`\\?\` prefixes or the manifest opt-in). Node and NuGet trees
  routinely exceed `MAX_PATH`, and this is the most likely source of silent partial deletions.
- Deletion should be genuinely parallel — these trees are hundreds of thousands of small files, and
  wall-clock time is dominated by per-file overhead, not bytes.

### 6.4 Engineering gates (mandatory)

The safety model is only as good as the code that carries it, and the rules below exist because a
safety rule buried in a 900-line class stops being enforceable. These are **gates**: a change that
breaks one is not ready, whether or not it compiles and passes tests. `CLAUDE.md` restates them
operationally for contributors and agents.

| Gate | Rule |
| --- | --- |
| **G1** | No monolithic files or objects. One responsibility per type; SOLID where it earns its keep. Soft ceiling ~250 lines per file. |
| **G2** | No god objects. Nothing both decides policy and performs I/O; orchestration and cleanup knowledge never live in the same type. |
| **G3** | No AI-trope or junior-engineer code — no comments restating the code, no ceremonial abstraction, no blanket `catch (Exception)`, no speculative generality. |
| **G4** | High performance, caching, and object reuse. Bounded parallelism, streaming enumeration, cancellation on every async path. |
| **G5** | Never recreate objects unnecessarily. Stateless collaborators are injected singletons; derived values are cached, not recomputed. |
| **G6** | Work in git worktrees — multiple agents may be operating on this repository concurrently. |
| **G7** | Use sub-agents for fan-out work; keep synthesis and final judgement in the main thread. |

Two of these are load-bearing for the safety model rather than merely stylistic:

- **G1/G2 make §5.2 auditable.** Each provider owns its own `DisposableChildSet` and nothing else
  owns any part of it, so "which children may this tool delete?" is answerable by reading one
  declaration. In a god object, that answer is spread across a method body and cannot be tested
  in isolation.
- **G4's bounded parallelism is a safety property, not just a speed one.** Unbounded fan-out over
  a deletion tree makes failure ordering non-deterministic, and §5.6's verification depends on
  knowing what was attempted.

### 6.5 Visual style — Acrylic (decided)

Deguffer uses a **glass-like Acrylic** backdrop for its windows: `DesktopAcrylicBackdrop` set as the
window's `SystemBackdrop`, with `ExtendsContentIntoTitleBar` so the material runs the full height of
the window rather than stopping under a solid title bar. Layout roots stay transparent; surfaces sit
on Fluent layer brushes so the material shows through. The one exception is a surface over moving
decoration, the About page's starfield: its cards take a solid fill, because a layer brush would let a
star pass behind the text, and the page's header sits in a row the starfield does not reach.

Deliberate points, and the traps that come with them:

- **Acrylic, not Mica — a considered departure.** Fluent guidance reserves Acrylic for transient,
  light-dismiss surfaces and suggests Mica for a long-lived window base. Acrylic is the intended look
  here. Two practical consequences follow: it costs more GPU/battery than Mica on a large always-open
  window, and it is the right call for this app's floor anyway, since `MicaBackdrop` requires
  Windows 11 while `DesktopAcrylicBackdrop` reaches back to Windows 10 1809 — matching §6.1.
- **Mica is the fallback, not the choice.** Where the system cannot draw Acrylic in the process but
  can draw Mica, a window takes `MicaBackdrop` rather than going straight to its solid ground. The
  same rule serves every window, the main one and the map appearance window alike, and high
  contrast still takes every material away.
- **The backdrop will sometimes not be there.** Windows drops it under battery saver, with
  *Transparency effects* switched off, over Remote Desktop, and on some virtual machines. The system
  falls back to a solid colour on its own, but **the UI must stay fully legible with no translucency
  at all** — never encode meaning in the material, and never place text where it needs the blur to
  be readable.
- **Contrast is the real risk.** Text and tier colours sit over unpredictable desktop content. Use
  theme brushes (`TextFillColorPrimaryBrush`, `AcrylicBackgroundFillColorDefaultBrush`, the
  `LayerFillColorDefault` family) rather than fixed colours, and verify against a light desktop, a
  dark desktop and a busy photo. **High-contrast mode must disable the backdrop entirely.**
- Respect both **light and dark** themes, and follow the system setting by default.

---

## 7. UX principles

- **Group by cause, sort by size, colour by tier.** The first screen answers "what is eating my
  disk", not "what folders exist". Largest first is the shipped order and the one a new install
  opens in. The user can reorder the list by name, or by tier with the largest first in each, and
  the choice is remembered. Reordering is presentation only: it never changes what is offered,
  ticked or removed, and a row that a kept item or a clean shrinks still stays where it stands.
- **The rows can be ticked or cleared together.** A menu beside the order offers *Select all*, which
  ticks every row on screen with a size, *Select recommended*, which ticks the rows §3 ticks by
  default and clears the rest, and *Select none*. It never ticks a row a filter hides, and it waits
  while a scan or a clean runs. It never ticks a row that already has a tick, because that row may
  hold items the user unticked one by one to keep. *Select all* takes Tier 3 with the rest, because
  the tick is the user's own and not a pre-selection. The row still says what is permanent, and
  whichever confirmation below the user left on still asks.
- **Every row states what happens on next use, and reaches it without a pointer**: "re-downloads on
  next build (~10 GB)" is more useful than a checkbox. The list has two densities, and the shipped
  one is **Standard**, which writes the sentence out under every name, so the first screen says what
  each removal costs without being asked. **Compact** trades the sentence off the row for the whole
  list being on screen at once, and keeps it one activation away: on the row's tooltip for a
  pointer, and inside the row's own disclosure for a keyboard, a screen reader or a finger. What is not negotiable in either is that no
  row may be offered for deletion without its sentence being reachable *from that row*, by whatever
  the reader is using.
- **A row that is absent says which kind of absent it is.** "The tool is not on this machine" and
  "Deguffer has not been told where to look" are opposite in what they ask of the user, and only the
  second is something they can act on. A list that hides the first kind by default must never hide
  the second, because build output is usually the largest thing here and that row is the only place
  the app says so. Those rows all say the same thing, one per provider, so they are folded into one
  group below the list, closed by default. Closed, the group still counts them and offers to add a
  source folder from where it stands, under any filter, and so does each such row's information.
  One folder answers every one of those rows, so approving it plans all of them again in place.
- **A clean is confirmed once, in one dialog.** It lists every row going, grouped by tier, each with
  its size, and totals all of them. Each Tier 2 row carries its own acknowledgement, and each Tier 3
  row its own typed box where the typed phrase is on. Every row that does not rebuild itself states
  what it costs. The primary button names the verb and the figure ("Clean 32.1 GB") and stays
  disabled until every ticked row is answered. The verb is "Delete" only while a permanent loss
  (Tier 3) is ticked, and "Release" where every row only releases local copies of cloud files. A row the user no longer wants is unticked in the
  dialog. Cancel stops the whole clean with nothing removed, and Close stays the default button, so
  Enter is safe. Where a "When complete" action is chosen, the dialog says what will follow the
  clean. A chain of near-identical dialogs, each with a Cancel whose meaning changes, is the gate
  users learn to get past without reading. Settled in [#829](https://github.com/BootBlock/Deguffer/issues/829).
- **Tier 3 says plainly what is unrecoverable**, and by default it is confirmed before deletion.
  *Saying* it is not negotiable. *How hard the confirmation is to give* is the user's to set, and
  the two are separate. Typing a provider's name for every emptied Recycle Bin is transcription
  rather than deliberation, and a gate the user resents is a gate they learn to get past without
  reading it, so the typed phrase is a preference and it is off by default. Switching it off retires
  Tier 3's *own* box rather than the question: the row stays in the clean's one dialog, named, with
  the same "permanent, cannot be undone" sentence and its size in the total. A selection whose rows
  need no answer of their own is still confirmed, unless the user switches that off as well. That is
  a second, separate choice, and what then stands between the user and the deletion is the preview
  below and Tier 3 never being pre-selected. A Tier 2 row is always confirmed. **No preference
  reaches Tier 4**, which stays excluded however the settings are left.
- **Dry run is the default action.** The primary button scans and removes nothing; deleting is the
  second step.
- **A scan can be narrowed to the locations the user chooses.** Scan is a split button: the button
  measures every location, and its drop-down lists them grouped by category, each provider declaring
  its own, with the ones to scan on their own ticked. The ticks are stored. A chosen scan replaces
  the list as a full one does, so nothing on screen was measured by an older scan, and its sentence
  says how many locations it measured. A location the last scan found not installed is marked in the
  list and can still be ticked. Elevating repeats whichever of the two scans was last run.
- **Show free space before and after**, prominently. It is the only number the user came for.
- **A large clean offers Windows' own retrim, and never runs it unasked.** On a thinly provisioned
  volume, in a virtual disk or on solid state, the storage behind the drive learns that the clusters
  a clean freed are free only when Windows trims the volume, and Windows trims on a schedule, so a
  virtual machine's host or a thin pool can go on counting the space as used for days. A clean that
  freed more than 1 GiB on such a fixed volume offers a retrim on the card. Thin is the disk's own
  provisioning answer, and a disk that will not say is not taken to be thin. The route is
  `MSFT_Volume.Optimize` with `ReTrim` alone, the step Optimize Drives takes, so Windows decides what
  a retrim means for each kind of storage (§5.1). Every other switch is passed as off, and Deguffer
  never defragments, on any medium. Windows retrims only for an administrator, so an unelevated
  offer restarts as one, and the new instance judges each volume again before it asks. Each result
  is Windows' own answer. Settled in [#725](https://github.com/BootBlock/Deguffer/issues/725).
- **What follows a clean is the user's choice, and it can always be stopped.** Beside Clean, a
  "When complete" box offers to exit Deguffer, lock the PC, log off, sleep, hibernate, restart or
  shut down once a clean has finished. Sleep and hibernate are offered only where Windows says the
  machine can do them. The choice is stored, so it can be carried out days after it was made, and it
  is therefore never carried out without a 30-second countdown that names it and can be cancelled.
  The countdown starts again while anything else in Deguffer is changing the machine, because ending
  the process under a run loses its §5.6 check. Locking, sleeping and hibernating come back to the
  page, so their countdown starts once the rows the run changed are planned again. The other actions
  leave no page to read, so their countdown starts as soon as the run's figures and its §5.6 verdict
  are on the page, and the action ends that planning. Nothing follows a clean that was cancelled,
  declined or failed, or one whose §5.6 verification failed, because that verdict must be read before
  the next run. Logging off, restarting and shutting down ask Windows to do it, which asks every program to
  close and lets any of them refuse. Deguffer never forces it. That is the one call outside §7.2.1
  that ends other programs, and a test holds it to that one file and to those flags. The tools
  Deguffer starts itself (§5.1) are not other programs: ending one ends a job object Deguffer made
  for it, which holds that tool and what it started and nothing else, and a test holds that call to
  the one type that makes such jobs.
- **The taskbar button says when Deguffer is working.** While a scan, a search, a clean or a removal
  runs on any page, the button shows a bar: filled where the work can say how far it has got, and
  moving where it cannot. The bar goes when the page's own busy indicator does, however the work
  ended. Work that ends while the user is in another program flashes the button, and work that
  failed then, including a §5.6 verification, leaves the bar red until the window is next activated.
  A failure in front of the user is the page's to show, so it turns nothing red.
- **A clean is called one thing, and "Delete" is kept for a permanent loss.** Every sentence about
  the Storage page's action calls it *clean*, and what a clean does to files *remove*. Deguffer
  never says "reclaim" for it: a first-time reader takes four verbs for four strengths of action,
  in a tool whose risk is deletion. *Delete* is said only where the loss is permanent (Tier 3), so
  the word carries weight where it appears. The only "reclaim" left is in the tools' own words that
  Deguffer matches when it reads their output. In the same way, the user is told *scan* where
  the code says *preview*, because the code names the plan, which is still a preview of a clean
  that has not happened. The tiers (§3) are named in everyday words for what removing a row costs:
  *Rebuilds itself*, *Costly to rebuild*, *Permanent* and *Do not touch*. The code keeps
  `RegenerableCache`, `RegenerableWithCost`, `UserData` and `DoNotTouch`. A Storage row, its
  dialogs and the About page all read the name from one place. Settled in
  [#880](https://github.com/BootBlock/Deguffer/issues/880).
- **Age is a first-class column** for per-workspace and per-project data — "last touched 5 months
  ago" drives the decision more than size does.
- **The Acrylic backdrop (§6.5) is decoration, never information.** Tier, risk and selection state
  must all read correctly on a flat solid background, because on plenty of machines that is exactly
  what the user will see.

### 7.1 Explore — the other question

Storage answers **"what is safe to remove"**. Explore answers **"where did the space go"**. §1 says
plainly that the second question cannot be allowed to answer the first: size alone cannot tell a
package cache from eleven gigabytes of chat history, and §3 exists because a size-ranked list would
have recommended deleting the second.

Both questions are real, and a tool that answers only the first sends the user to a different
program the moment its providers do not recognise what filled the disk. So Explore is a separate
destination, and the separation is the design.

As with the rest of this document, what follows is the target rather than a description of the code.
Explore draws, navigates, and acts on one selection at a time: it opens an item, shows it in
Explorer, puts the Windows properties sheet on it, and removes it to the Recycle Bin or, as a
deliberate second choice, outright. What it refuses is decided in `ExploreActionPolicy` and decided
again in `ExploreRemover` immediately before anything is deleted, so the rules below hold whether or
not the shell asked.

- **Explore never classifies.** It reports a name and a number. It never says a thing is safe, never
  pre-selects anything, and never orders anything by how removable it is.
- **Explore never pre-selects and never acts on more than the user picked out by hand.** Storage
  offers a plan; Explore acts on one selection at a time, and there is no "clean everything here".
  A selection may hold more than one item, because the user picked each of them out by hand; what it
  may never hold is anything they did not.
- **Explore refuses whatever the tier model would call Tier 4**, and it does not get to decide what
  that is. §5.2 is unconditional and is not scoped to a page: an unrecognised child of a tool's root
  *is* Tier 4, so `gradle.properties` beside `.gradle\caches` is refused here exactly as it is
  refused there. So are the §9 exclusions, `C:\Windows`, `Program Files`, and every path a provider
  names as protected. That includes what a provider can only name once it has asked the machine: a
  location a tool reports in place of its documented default, and a path a plan holds back because a
  program is using it, or because it could not tell whether one is. Explore reads all of that afresh when it is first opened and again whenever a
  scan starts, including whether each tool can be found on the `PATH` — which is re-read from the
  machine and user environment keys at that moment, because Windows never pushes an installer's
  change into a running process — so between scans it answers from the machine as it was at the last
  of those. What a scan reads is scoped to the scan: an application-data root the scan listed is
  searched in the scan's own listing rather than walked again, so the answer is complete once the scan
  has ended, and a root the scan cannot reach is not searched and is refused whole until a scan that
  reaches it. A scan that ends without a listing searches everywhere, because the page may still show
  any drive.
  `%LOCALAPPDATA%`, `%APPDATA%`, `LocalLow` and `%TEMP%` are refused as folders
  and are ordinary inside, as the profile is. So is `%SystemDrive%\inetpub`, whose existence and
  permissions are part of a Windows Update security fix. **A folder holding any refused path is refused too**,
  because removing a folder removes what is in it — but only while that path is on disk, so the
  folder a tool leaves behind once its protected contents are gone stays removable.
  **Every rule is asked where the removal really acts.** A link on the way to the item is followed,
  so a junction in the profile leading into `C:\Windows` takes the refusal with it, and a refused
  folder or a tool's root moved by a junction is refused at the link's far side as it is at its own
  name. The item itself is not followed, because removing a link removes only the link. A folder
  above the item that Windows will not open, that leads to a volume with no name, or that leads to
  a network share, which can be this computer's own disk under a second name, is refused, because
  Deguffer cannot tell where the removal would act. Nothing on a share, a network drive or a drive
  that keeps its files in the cloud is opened to follow a link. What is on a share or a network
  drive is refused for the same reason: `\\localhost\C$\Windows`, or a letter mapped to
  `\\localhost\C$`, is `C:\Windows`, and recognising every name this computer answers to and every
  folder it shares is a list that fails open when it misses one. What is on a cloud drive, which
  holds no link, is judged by its path.
- **What Explore shows and what Explore will act on are different sets**, and the second is much
  smaller. Drawing a rectangle for a path says only that the bytes are there. It is not a
  classification, it is not an offer, and the UI must never let a user read it as one — which is why
  Explore has no bulk action and no pre-selection, and why the refusals above are stated with their
  reason rather than by greying something out.
- **A drive scanned before is drawn as it was while it is scanned again.** From the moment the last
  kept scan of the whole drive is found until the new scan has a picture of its own, the map draws
  that kept scan and says over it when it was taken. It answers nothing about it: nothing on it can
  be picked, opened or removed, and the removal verdict reads only a scanned tree and the disk,
  never a kept scan. A cancelled or failed scan takes it away.
- **Removal from Explore goes to the Recycle Bin by default.** §8's fourth question concludes that
  undo is impossible at cache sizes, and that is true of a ten-gigabyte tree. It is not true of the
  one file a user picked out of a picture, and where recovery is available it is not optional.
  Removing permanently stays available as a deliberate second choice, and says what it is. An item
  the bin will not take fails, and is never deleted outright in its place. Windows deletes outright,
  and says it succeeded, an item whose path, or any path inside it, is too long for the bin, one
  larger than the bin can hold, and anything sent to a bin set to keep nothing, so such an item is
  never handed to it, and nor is one whose bin Windows will not describe. The bin is asked before
  the user is, so the confirmation offers the bin only for what it will take, and an item it will
  not take is reported with why, never asked about. One Windows deleted outright all the same is
  reported as gone, never as in the bin.
- **§5.6 still applies.** Every removal asserts afterwards that what should have survived did.
- **Explore's numbers may be lower bounds, and must say so.** The measurement rules differ from
  Storage's on purpose: a total that is short is unacceptable where it decides a deletion, and
  acceptable where it draws a picture — provided the picture states which it is.
- **Explore draws space on disk, not length**, because the question is where the space went. A file
  held only in the cloud is its full length and occupies nothing here, and drawn by length it would
  be the largest block on a drive it takes none of. The page says which figure it draws, keeps the
  length beside it where the two differ, and says why: online-only, compressed or sparse. Both routes
  draw the same file alike. The walk learns lengths alone, so it asks the file system only about a
  file whose attributes mark it, and it counts a CompactOS file, whose mark the filter hides, at its
  length. A finished scan puts no sentence of its own under the map: the readout and the rows state
  each figure, and a lower bound is marked on the figure it qualifies. The one exception is a scan
  that could not list the place it was pointed at, which says that nothing was measured, because an
  empty map reads as an empty drive.
- **A link whose target is gone is a fact, and only a gone target is offered.** The Files layout can
  list, below the folder on screen, the shortcuts, symbolic links and junctions whose target is not
  there, by path, and a panel beside it reads the Start menu, desktop and Startup folders, this
  account's and every account's, without a scan. A target is gone only where it is on a fixed local
  disk that is mounted and ready, Windows answers that nothing is at the path, and no link or
  undescribed folder stands between the disk's mount point and the path. A target on a drive that is
  not there, on a removable drive, on a share or a network drive, on a volume named only by its GUID
  that is not attached, behind a link, or one Windows would not describe, is unreachable: it is
  counted, never listed and never offered, because a refusal is never absence, Windows reads a share
  that does not answer as empty, and the drive may come back. A shortcut is read through the shell's
  own reader and never resolved, and a link from its reparse data and never followed; a relative link
  is resolved from where its folder really is. Either is removed as the link itself, by Explore's own
  removal, and the panel's removal goes to the Recycle Bin. From either list, its target is asked
  about again after the user agrees, and a link whose target has come back is left where it is with
  the reason.
- **Explore draws a network share by walking it.** The drive box offers each drive letter mapped to a
  share, named as a network drive rather than by its space, which is not read, and never opened on
  by default while a local drive will scan. A path typed into the page reaches a share the folder
  picker has not found, and the page points there only once Windows says it is a folder. A share has
  no file table, so the walk reads it, bounded and cancellable as on a disk, and the page states how
  much it has read as it goes. No file's content is read. The elevated scan is not offered for a
  share: an elevated process does not see the letters this one mapped. Nothing on a share is removed
  (above), and a share's scans are not kept to compare growth, because Windows names no volume that
  tells one share from another.
- **A share is reached without knowing its whole name.** The Path… box suggests as it is typed: while
  empty, the mapped, connected and remembered shares, the folders Explore scanned recently, and the
  computers in the shell's Network folder and those added by hand; then computers, a computer's
  shares asked of it directly so discovery need not find it, and a share's folders one level in.
  Administrative, hidden and printer shares are left out. A chevron opens a network browser, a tree
  of the same places listed only as each is opened, where a computer is added by name or address and
  kept, and a share that refuses offers the Windows credentials prompt, so Deguffer never sees a
  password. Every lookup runs off the UI thread with a time limit, a few at once, kept for the box's
  or the browser's session, and reads names alone. A place chosen only fills the box: the box's own
  check still confirms the folder, and nothing about removal changes.

### 7.2 Memory — where the memory goes

Storage answers **"what is safe to remove"**, and Explore answers **"where did the space go"**. Memory
answers **"where is the memory going"**, for physical memory rather than a drive, and it is a
destination of its own for the reason Explore is. [memory-view.md](memory-view.md) is the
investigation behind every rule here, with what was measured and what was not.

As with the rest of this document, what follows is the target.
[done/memory-view-plan.md](done/memory-view-plan.md) states the order it was built in: a read-only
view first, and §7.2.1's one action after it.

- **Memory carries §7.1's discipline.** It never classifies: it reports a name and a number, and
  never says that a process, a service or a part of Windows is unneeded, idle or safe to close. It
  never pre-selects anything, and never orders anything by how closable it is. What it shows and what
  it would act on are different sets, and the second is far smaller than the first.
- **The headline is commit charge against the commit limit, with available memory beside it.** Low
  free memory is normal: Windows fills memory nothing else needs with cache, and standby pages are
  available the moment something asks for them. Of the two failures a user feels, commit charge
  reaching the commit limit is the one a single figure states, and the one closing a program
  measurably relieves. The other, sustained hard faulting, shows in disk activity rather than in any
  figure here. A headline that led with memory "in use" would present a cache as a problem.
- **The picture is sized by private working set, and its numbers are lower bounds that say so.** The
  private working set is the closest single figure to what closing a program would return, and it is
  not exact. Compressed pages are held by the compression store rather than by their owner, shared
  pages outlive the process, a working set shrinks under pressure, and memory the kernel, drivers or
  the compositor hold on a process's behalf is not in it.
- **The tree has three parts.** *Applications* follows the process tree and holds every process that
  hosts no service, including one a service host started: Windows starts packaged applications and
  brokers that way, and they are not memory a service holds. *Services* is grouped by host process and
  names what each host holds: a host of one service reads as that service, and a host of several
  reads as how many and names them all where the reader points at it, because a shape's label is
  trimmed to the width of the shape. Memory in a shared host cannot be divided between its services,
  so the host is the smallest part the picture sizes, and nothing is drawn under a host. *Windows*
  holds the compression store, the non-paged pool, the free, modified and standby lists where those
  could be checked or the system cache where they could not, and the memory no figure attributes.
- **A parent link counts only where the creation times allow it.** Windows reuses process
  identifiers, so a "parent" created after its child is not its parent. A process whose parent has
  exited, or whose parent's identifier now belongs to a later process, sits at the top of its part. A
  process with children holds memory of its own as well as theirs, so its own share is drawn as a
  child of its own, as a folder's loose files are.
- **Services this account may not query may be missing, and the view says so.** Windows leaves them
  out of the service list without an error, so their hosts are drawn as ordinary processes.
- **Memory no figure attributes is drawn and labelled, never hidden.** A picture of only what
  processes hold accounts for part of physical memory, and a reader takes the rest for a leak, though
  most of it is cache that is already available. So the rest is one labelled part of Windows.
- **No page is drawn twice.** Where one figure already contains part of another, the second is not
  drawn as a part of its own, and hover text says where its pages are counted instead. The kernel's
  paged pool is one of those: the part of it in memory is inside the system working set, and the figure
  counts what is paged out as well, so it is not a part of its own. Where figures
  read a moment apart add up to more than physical memory, the view says so, rather than drawing a
  remainder below zero.
- **An undocumented figure is used only once it has been checked.** A process's private working set
  and its creation time sit in a part of the process table that Windows does not document. Before
  either is used, it is checked against Deguffer's own process, whose answer a documented call gives:
  the creation time exactly, and the private working set against the documented counter, with a
  documented fallback on a Windows too old to have that counter. The two sit in the same undocumented
  part of each record, so a check that fails for either turns both off. The view then draws no
  process at all, because it has no size to draw one by, no parent link it can trust and no identity
  to keep across a refresh. It says so, and still draws the figures Windows documents. It never shows
  zero in place of a figure, because zero reads as a process holding nothing.
- **Unelevated, the picture is incomplete, and it says which way.** The investigation measured
  nothing elevated. The exact breakdown of physical pages probably needs administrator rights, which
  is an inference that was not tested, so the unelevated picture draws what it can separate and puts
  the rest in the remainder.
- **A snapshot is stale as soon as it is read.** The view refreshes on a bounded cadence, never
  starts a read while one is still running, and keeps what the user is looking at across a refresh by
  process identifier and creation time, never by name. The user can turn the cadence off with a
  *Live update* box, which is stored. Off, the view reads only when the user presses *Refresh*, and
  says when the figures on screen were read.
- **Hover text says what one of Windows' own parts is, and why the size it is drawn at is normal.**
  A reader meets one of these when it is the largest shape on screen, which is where a "RAM cleaner"
  would offer to act, so a bare label is the one thing it cannot be. It never says that anything is
  safe to close, and it never suggests closing anything. The sentence is reachable from the thing it
  is about by whatever the reader is using, as §7.1's is, and it never resizes the picture it is
  about: text that reflows under the drawing moves the shape out from under the pointer.
- **Memory is not a RAM cleaner, in any phase, and never controls a service** (§2).
- **Memory has one action, and §7.2.1 below specifies it.** The investigation found exactly one
  that fits this model: the program's own close, and nothing stronger.

#### 7.2.1 Closing a program

Memory's one action, and the one §7.2 says is specified here before any of it is built. Sections 6
and 7 of [memory-view.md](memory-view.md) are the investigation behind every rule below, and its
refusal table is restated here rather than pointed at, because a refusal that lives only in a
finished investigation is a refusal a refactor drops.

Deguffer exists because a cleaner that removes the wrong thing loses data that cannot be recovered.
Closing a program can lose exactly as much — an unsaved document, a build half-way through, a
download — and unlike a deletion it has no Recycle Bin behind it. So Memory asks a program to close
itself, the way the close button on its own window does, and it does nothing the program cannot
refuse. **There is one verb here, and it does not grow a second.**

**What is sent**

- **The action is `WM_CLOSE`, and nothing else.** Windows documents it as the signal "that a window
  or an application should terminate", whose default handling destroys the window, and which an
  application "can prompt the user for confirmation" about first
  ([WM_CLOSE](https://learn.microsoft.com/en-us/windows/win32/winmsg/wm-close)). Unsaved work is
  therefore the program's own question, asked in its own words, in its own dialog. This is §5.1 for
  a subject that is not a file: the program's own close beats anything Deguffer could do to it from
  outside.
- **It is posted, never sent.** `SendMessage` "does not return until the window procedure has
  processed the message"
  ([SendMessage](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendmessage)),
  so a program already busy behind a modal dialog would hold Deguffer there with it. Posting
  "returns without waiting"
  ([PostMessage](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-postmessagew)),
  which is also what makes the watch below honest: the program has been asked, and what it does next
  is its own.
- **It goes to every window that qualifies, in the order Windows enumerates them.** Closing one
  window of a program that has several does not close the program, and a program with three
  documents open asks about each in its own words. The count is named in the confirmation, so three
  dialogs are not a surprise. The confirmation's windows are also the limit: the second reading can
  remove a window that no longer qualifies, never add one the program opened while the dialog was
  up, and where none of the confirmed windows is left, nothing is sent.
- **Nothing is sent twice, and nothing is chased.** One pass, no retry, no escalation, and no
  attention paid to a window the program opens afterwards. A program still running when the watch
  ends is reported as still running, and the user may pick it again.

**Which windows qualify**

A window qualifies only where all of these hold, and a process with no window that qualifies is
refused rather than attempted.

- **It is top-level and unowned.** `EnumWindows` enumerates top-level windows, and from Windows 8
  only those of desktop applications
  ([EnumWindows](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-enumwindows)).
  Dialog boxes and message boxes "are owned windows by default"
  ([Owned Windows](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features)), and
  closing a dialog is not closing the program.
- **It is visible, and it is not cloaked.** A cloaked window has "all the trappings of visibility,
  without actually being presented to the user"
  ([The Old New Thing](https://devblogs.microsoft.com/oldnewthing/20200302-00/?p=103507)), which is
  how the shell holds a window on another virtual desktop. Windows documents the three cloaking
  values but never which cause produces which
  ([DWMWINDOWATTRIBUTE](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)),
  so Deguffer reads any cloak as "not on screen" and attaches no meaning to the value. A user whose
  program sits on another desktop is told that, rather than left with a close that appears to do
  nothing.
- **It is not a console host's window.** Closing a console sends `CTRL_CLOSE_EVENT` to every process
  attached to it, and the system ends a process that handles the event when its handler returns or
  after five seconds
  ([HandlerRoutine](https://learn.microsoft.com/en-us/windows/console/handlerroutine)). The console
  host makes one *attached* process the reported owner of its window, so a search for a program's
  own windows finds the console window too, and posting there would end every attached program
  without any of them asking about unsaved work. A graphical program can own a console window too:
  on a workstation checked on 2026-09-13, one program that is not a console program owned an
  invisible `ConsoleWindowClass` window. The visibility rule above would have excluded that window,
  and that is why the refusal below is of the whole process rather than of one window: whether a
  console's window is visible says nothing about which programs share the console.

**A console window is recognised by its class, and that is not a documented contract.** Microsoft
uses the name `ConsoleWindowClass` in a sample without ever documenting it as the console's class
([client-side UI Automation provider](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/create-a-client-side-ui-automation-provider)),
and the terminal's own source is where both it and `PseudoConsoleWindow` are defined
([window.cpp](https://github.com/microsoft/terminal/blob/main/src/interactivity/win32/window.cpp),
[InteractivityFactory.cpp](https://github.com/microsoft/terminal/blob/main/src/interactivity/base/InteractivityFactory.cpp)).
No documented call asks whether a window belongs to a console. So the refusal is of the whole process
rather than of the one window, and the residual risk is stated rather than designed away: were a
class name to change, Deguffer would stop recognising that console. The pseudoconsole's window is
caught twice over, because it is owned and never shown, and the alternative to the class check —
attaching to another program's console to ask — is worse than the risk.

**What the target is**

- **A held handle, not a number.** When the user confirms, Deguffer opens the process with
  `PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE`, the pair `ProcessProbe` already established as
  the one an unelevated Deguffer is granted for most processes, and reads the creation time back
  through it. If that time differs from the one in the snapshot the user picked from, the process
  they picked has gone and the number now belongs to another: the action is refused and says so.
- **The handle is held until the action finishes**, and that removes the reuse race rather than
  narrowing it. A process identifier "is valid from the time the process is created until all
  handles to the process are closed and the process object is freed; at this point, the identifier
  may be reused"
  ([PROCESS_INFORMATION](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ns-processthreadsapi-process_information)),
  so while Deguffer holds one, nothing else can take the number it is about to post to.
- **Every window is checked against that handle immediately before its own message.** A window
  handle is recycled too, so the process behind each one is asked again at the moment of posting,
  and a window that has moved to another process receives nothing.
- **Exit is asked by waiting, never by an exit code.** A process may exit with `STILL_ACTIVE`'s own
  value, which both `ProcessProbe` and Windows record
  ([GetExitCodeProcess](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getexitcodeprocess)).

**What is refused, and why**

Every row here is a rule rather than the consequence of an access check failing, because unelevated
the investigation could open none of the twelve system processes it named. Where more than one row
applies, the first in this order is the reason shown, so the same process always gives the same
answer.

| Refused | Why |
| --- | --- |
| Terminating anything, however it is asked for | `TerminateProcess` ends every thread "immediately with no chance to run additional code" ([Terminating a Process](https://learn.microsoft.com/en-us/windows/win32/procthread/terminating-a-process)), so nothing the program holds is written. Memory has no stronger verb, and no preference adds one. |
| A process in another session, or running as another user | A window in another session cannot be reached from this one, and another user's program is not this user's to close. `ProcessIdToSessionId` answers the first and documents the access right it needs ([ProcessIdToSessionId](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-processidtosessionid)), the token's user answers the second, and a process whose session or user will not be read is refused with the rest. |
| Deguffer itself, and anything in its own process tree | Deguffer closing itself leaves the action unwatched, the result unwritten and §5.6 unrun. |
| The process owning the shell window, and any process whose image is `explorer.exe` or `dwm.exe` | Closing the shell or the compositor takes the desktop with it. `GetShellWindow` names one of them exactly ([GetShellWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getshellwindow)), and the shell is only "usually explorer.exe" ([The Old New Thing](https://devblogs.microsoft.com/oldnewthing/20190425-00/?p=102443)), so the names catch the rest. The compositor is expected to be refused by its account as well, and is named outright because the desktop is not a thing to stake on an expectation. |
| A critical process, and a process whose criticality will not be read | Ending a critical process stops the machine with `CRITICAL_PROCESS_DIED` ([0xEF](https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/bug-check-0xef--critical-process-died)). `IsProcessCritical` needs only `PROCESS_QUERY_LIMITED_INFORMATION` ([IsProcessCritical](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-isprocesscritical)), so a process that will not answer it is refusing for a reason. |
| A process at a higher integrity level than Deguffer's own, or whose level will not be read | "The thread of a process can post messages only to message queues of threads in processes of lesser or equal integrity level" ([PostMessage](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-postmessagew)), and Microsoft publishes no list of what passes the filter, only that write-type messages do not ([UIPI](https://learn.microsoft.com/en-us/previous-versions/dotnet/articles/bb625963(v=msdn.10))). The current `PostMessage` page says a blocked post sets the last error to 5, while the archived design note says a blocked call "return[s] success but silently drop[s] the window message". Two Microsoft sources disagree about what the post reports, so Deguffer decides before posting and never by what the post reports. Deguffer therefore reads the level from the token's mandatory label ([TOKEN_MANDATORY_LABEL](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-token_mandatory_label)) and compares its value against Deguffer's own, never by equality and never by named band. Windows states that the levels are an ordered scale of numbers, where "a lower value indicates a lower integrity level", and gives a UIAccess program the medium level "plus an increment of 0x10" ([Windows Integrity Mechanism Design](https://learn.microsoft.com/en-us/previous-versions/dotnet/articles/bb625963(v=msdn.10))). That increment exists to rank such a program above plain medium, so a comparison that grouped both into one band would call them equal and post to a window the filter blocks, while a comparison by value ranks every level between two named ones correctly. The named values are the well-known RIDs ([Well-known SIDs](https://learn.microsoft.com/en-us/windows/win32/secauthz/well-known-sids)). |
| A process hosting any service | §2. Memory never controls a service, and a host's window is every service in it. **This is the one row that cannot be made a rule**, and saying so is better than implying a coverage it has not got: Windows leaves services this account may not query out of the list without an error, so §7.2 already draws a host it did not name as an ordinary process, and this row does not reach that one. Where the service list came back short, the confirmation says so in the same words §7.2's note uses. What stands between the user and such a host is the rest of the table, which refuses another session, another account and a process with no window that qualifies. §2 rules out service control everywhere, so no disk case can reopen this row. |
| A process owning a console window, and any console host | Above. It has no close of its own to send, and the window it appears to own is not its. |
| A packaged application that is not running | Windows keeps a suspended packaged application in memory only while nothing else needs the pages, and reclaims it when something does, so closing one buys nothing a user waited for. `GetPackageFullName` names a packaged process with `PROCESS_QUERY_LIMITED_INFORMATION` ([GetPackageFullName](https://learn.microsoft.com/en-us/windows/win32/api/appmodel/nf-appmodel-getpackagefullname)); `IPackageDebugSettings::GetPackageExecutionState`, a method documented for debuggers, reports a package's state as one of `PACKAGE_EXECUTION_STATE`'s values, `PES_SUSPENDED` among them, and documents no access it needs ([GetPackageExecutionState](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ipackagedebugsettings-getpackageexecutionstate), [PACKAGE_EXECUTION_STATE](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/ne-shobjidl_core-package_execution_state)) and `PSS_PROCESS_FLAGS_FROZEN` reports the same for one process ([PSS_PROCESS_FLAGS](https://learn.microsoft.com/en-us/windows/win32/api/processsnapshot/ne-processsnapshot-pss_process_flags)). Which of the two an unelevated Deguffer may ask is measured before either is relied on, and a packaged process whose state will not be read is refused. |
| A process with no window that qualifies | §5.2's reasoning, for a subject that is not a path: what has no recognised route is not offered, and a route Deguffer had to guess at is not a recognised one. A packaged application whose window belongs to the frame host rather than to itself falls here, which is why there is no rule about frame hosts: `EnumWindows` finds it no window of its own, and Deguffer does not go looking by any other route. |

**Every refusal is decided twice.** `MemoryActionPolicy` decides when the user selects a row, so the
reason is on screen before they try anything, and `ProcessCloser` decides again through the handle it
holds, immediately before the first message. This is §7.1's `ExploreActionPolicy` and
`ExploreRemover` for a subject that changes far faster than a disk does.

**Nothing is asked of Windows for a row nobody selected.** Session, account, integrity, criticality,
package state and window set are read for the one process the user picked, once, and again before the
action. A picture of five hundred processes redrawn every two seconds must not open five hundred
processes to decide what it would refuse, and a verdict nobody asked for is a verdict nobody reads.

**A refusal is a sentence on the row, never a disabled button.** §7.1's rule, unchanged, and the
reason every line of the table above carries a *why*.

**The confirmation is not a preference.** Tier 3's typed phrase is a preference because the preview
and Tier 3 never being pre-selected still stand behind it (§7). Nothing stands behind this one: a posted message
cannot be recalled, and what is at risk is another program's unsaved state. So a close is confirmed
every time, by a dialog that names the program, its identifier, how many windows will be asked, that
the program may ask the user about unsaved work, and that Deguffer will do nothing further whatever
the program decides. The words live in Core as `ExploreRemovalPrompt`'s do, because a sentence that
exists only inside a dialog is a sentence nothing can hold Deguffer to.

**The watch, and what the result says**

- **There is no deadline.** A save prompt waits for a person, so a timer would report "still running"
  about a program doing exactly what it was asked. Deguffer watches the handle it holds and reports
  the moment the process exits. The watch ends when the process exits, when the user dismisses the
  result, or when the user leaves the page: three ends, every one of them an event rather than a
  duration.
- **One close at a time.** While a watch is open, no second close is offered. That keeps one report
  about one action, and it is §7.1's "one selection at a time" for a subject that takes time to
  answer.
- **The result reports commit charge before and after, with available memory beside it**, as Storage
  reports free space (§7) and as §7.2's headline reads the machine. The before figure is taken as the
  first message is posted, and the after figure when the process exits, so a result that is still
  watching shows no after figure at all rather than a difference that means nothing yet. The result
  says in words that the machine went on allocating and freeing throughout, so the difference is what
  happened rather than what this close returned.
- **A program that is still running is reported, not escalated.** It asked, it refused, or it has
  work Deguffer cannot see. The result says so and offers nothing stronger, because there is nothing
  stronger to offer.
- **The report outlives the next reading.** The page redraws every two seconds and clears its reading
  notes each time. §5.6 exists to leave the user evidence, and evidence that disappears inside one
  cadence is not evidence, so a close's report is a surface of its own that the user dismisses.

**§5.6, for a subject that exits on its own**

A disk does not delete itself while Deguffer looks away. Processes exit constantly, and a closed
program's own children are expected to go with it, so "nothing else stopped" is not a claim this
action can make. §5.6 is met here by two assertions that are exact and two lists that assert nothing,
and the result says which of the four each line belongs to rather than smoothing the difference over.

1. **What Deguffer sent.** The action records every process it opened and every window it posted to,
   each of which belonged to the target at the moment of posting, checked through the held handle.
   Nothing was posted anywhere else, and nothing but `WM_CLOSE` was posted at all. That much is
   exact, and it is the assertion a test makes bite.
2. **That what this close could not have ended survived.** The process owning the shell window, and
   the compositor of Deguffer's own session, are looked for again when the watch ends, by identifier
   and creation time. Asking an ordinary program to close cannot end the desktop, and neither of
   those exits by itself while a user is signed in, so this negative is exact, and a run that lost
   one fails and names it. Both are taken from the snapshot before the action, because §7.2.1 does
   not open five hundred processes to build a survivor list either. The compositor is every process
   named `dwm.exe` in that snapshot whose session, as the snapshot records it, is Deguffer's own. The
   session comes from the process table and never from opening the compositor, because the
   compositor refused an unelevated Deguffer where that was measured
   ([memory-view.md](memory-view.md)), and asking that way would keep every other session's
   compositor and fail a run when another user signs out. Where Deguffer's own session will not
   answer, every compositor is kept rather than dropped, because a fact nobody established is not a
   pass.

   **The set is narrower than the refusal table above, and deliberately.** The table refuses
   Deguffer's own process tree and every `explorer.exe` because closing one of those would take the
   desktop or the report with it. Neither belongs in a *survivor* set, because both exit on their own
   in ordinary use: Deguffer starts `explorer.exe` itself to show a folder, a provider runs a tool in
   a process of its own, and a folder window runs in an `explorer.exe` of its own wherever the user
   has asked Windows for that. The watch has no deadline, so a save prompt left overnight would fail
   a run in which nothing went wrong, and a §5.6 alarm that cries wolf is worth less than no alarm.
   They are listed under item 4 instead, and what stands behind them is item 1: every window is
   checked against the held handle immediately before its own message. Deguffer's own process needs
   no line for the same reason a critical process needs none: had this close ended either, Deguffer
   would not be running to report it.
3. **What was expected to go.** The target's descendants, taken from the creation-time-checked parent
   links (§7.2) in the snapshot before the action. A child of a closed program exiting is the program
   closing properly, so they are named as expected rather than counted as failures.
4. **What Deguffer does not claim.** Every other process in the before snapshot and not in the after
   one is listed as an exit Deguffer sent nothing to, beside the sentence that processes exit on
   their own. **A service host is one of those**, as are Deguffer's own tree and an `explorer.exe`
   that is not the shell. A demand-started
   service stops when whatever started it ends, and a shared host exits when its last service stops,
   so closing a program that was a service's only client can end a host without Deguffer having sent
   it anything. Listing that is honest. Failing the run over it would put a false alarm on the one
   surface §5.6 exists to make trustworthy. Memory never reports that nothing else stopped, because
   it cannot know that.

A close's evidence is shown on the §5.6 surface Storage already has, never on a second surface for
the same thing. `VerificationCheck` was keyed by a path and had no outcome for what an action sent,
for an expected exit, or for an exit Deguffer sent nothing to. It is keyed by a *subject* instead —
a path for a clean, and a program's name with its identifier for a close — and carries an outcome for
each of those three. None of the three can fail a run, because none is a claim that could: a result
passes on them and counts only what was asserted, so a close cannot report "all forty survived" about
a watch in which it checked two things.

**What this section does not authorise**

- No termination, in any form, at any tier, under any preference.
- No service control (§2), which includes closing a host's window to reach the services inside it.
- No working-set trim, no standby-list purge, and no memory list touched at all (§2).
- No elevation asked for in order to close something an unelevated Deguffer may not. A refusal here
  is an answer, not an obstacle.
- No bulk close, no pre-selection, and no ordering of anything by how closable it is (§7.2).

### 7.3 Installed apps — the entries Windows lists

Windows lists what is installed from the entries installers write under the `Uninstall` keys, and
an installer that fails, or a program removed by deleting its folder, leaves an entry that names
nothing. Such an entry cannot be removed through Windows: its uninstaller is gone, so the one button
Windows offers fails. **Installed apps finds those entries and removes them from the registry, and
it runs a program's own uninstaller for a program that is still there.** It never deletes a file,
and removing an entry never uninstalls anything, which is why §2 can say Deguffer is not an
uninstaller: where a program is uninstalled here, the program's own uninstaller does it (§5.1).

As with the rest of this document, what follows is the target rather than a description of the
code.

**What is read**

- **The `Uninstall` key under `HKEY_LOCAL_MACHINE`, in both registry views, and under
  `HKEY_CURRENT_USER`.** A 32-bit installer writes the machine-wide key in the 32-bit view
  (`WOW6432Node`), which a 64-bit process reads only by asking for that view, so both views are asked
  for by name and neither is reached through a literal `WOW6432Node` path. Other accounts' hives and
  packaged (MSIX) applications are not read: the second are not registry entries, and the first are
  not this user's to change.
- **Every value is read as the type it is.** A value of an unexpected type is a value that says
  nothing, never a reason to drop the entry. An entry that disappears because one of its values was
  written as a string where a number was expected is the one state nothing downstream can correct.
- **An entry is listed as Windows lists it**: it has a `DisplayName`, `SystemComponent` is not 1,
  and it names no `ParentKeyName` and no update `ReleaseType`, which mark an update of another
  program rather than a program. Every other entry is **hidden**, and a switch on the page shows the
  hidden entries too, each with the sentence that says why Windows does not list it. The switch
  shows; it never offers anything the rules below would refuse.

**Stale or installed: proven absent, or it stays**

Every entry is in one of two lists, and an entry is **stale** only when the machine proves that what
it describes is gone. Anything short of proof is **installed**, because an entry wrongly called stale
is removed, and removing the entry of a program that is still there is the one way this page can
break something.

- **A Windows Installer product is asked about by product code.** Its entry's key name is a braced
  product code and it sets `WindowsInstaller` to 1, or its uninstall command is `MsiExec.exe` naming
  the code. `MsiQueryProductState` answers without elevation for per-machine and per-user products
  alike. Only *neither advertised nor installed* (`INSTALLSTATE_UNKNOWN`) counts toward stale.
  *Installed for a different user* (`INSTALLSTATE_ABSENT`) is **another account's program**: Windows
  files a per-user product's entry under the machine-wide key and shows it only to the account that
  installed it, so the entry is hidden, and it is refused both actions whatever else is true of it.
  WMI's `Win32_Product` is never asked, because asking it runs a consistency check that repairs
  products.
- **Any other entry is asked about by its uninstaller.** The executable is taken from
  `UninstallString`, expanded where the value is `REG_EXPAND_SZ`: the quoted span where the command
  starts with a quote, and otherwise the shortest prefix ending in `.exe` that is a file, so an
  unquoted path with spaces resolves as Windows would read it. A bare name such as `rundll32.exe`
  resolves to a Windows tool that proves nothing about the program, and so does a command Deguffer
  cannot parse. Only an executable Windows says is not there counts toward stale.
- **A Burn bundle is asked about by the packages it installed.** An entry is a bundle's where it
  carries a value only the WiX Burn engine writes (`BundleProviderKey`, `BundleCachePath`,
  `BundleUpgradeCode`, `BundleVersion`, `EngineVersion`), or where a package names it. Each package
  registers a provider under `Software\Classes\Installer\Dependencies` in `HKEY_LOCAL_MACHINE` or
  `HKEY_CURRENT_USER`, names the bundle under `Dependents` by its `Uninstall` key name, and holds its
  product code, a patch code or nothing as its default value. The bundle's own provider is left out.
  A bundle counts toward stale only where at least one package names it, every such package holds a
  product code, and Windows Installer knows none of them. A package with no code or a code that is
  not a braced GUID, a patch Windows Installer still holds, a code that names another entry, and a
  registration Windows would not show all leave it installed. Older WiX packages name their provider
  by their product code and hold no code in it, so a provider with no code is asked about by its key
  name: a product Windows Installer knows proves the package there, and a key it does not know proves
  nothing. Where its command names an uninstaller, that must be gone too, and an uninstaller that
  stands proves the bundle installed even where its packages cannot be judged. A cleaner that empties
  the package cache removes a bundle's uninstaller while its programs stay, often hidden because the
  bundle stood for them, so the uninstaller alone proves nothing about a bundle.
- **`InstallLocation`, where one is set, must be absent too**, as a file or as a folder: some
  installers name the program's executable there. A missing uninstaller beside a standing install
  folder is an install someone broke, not one that is gone. A value that is set but is not a full
  path, or is not text, cannot be checked, and it proves nothing.
- **A refusal is never absence.** Every probe keeps `PathPresence`'s three answers, and a path
  Windows would not describe is not proof of anything, so the entry stays installed.
- **Nor is a drive that is not there, or a link on the way to one.** Windows answers "absent" for
  every path on a drive that is not connected and for every path through a link to one, and a
  program on an unplugged drive is not gone. So absence counts only where the path's own drive or
  share answers, and no folder between it and the path is a link or refuses to say what it is. A
  path that still names an environment variable, as a value written as `REG_SZ` can, proves
  nothing either.
- **Every view of a path is asked.** A 32-bit Deguffer reaches `System32` through the redirection to
  `SysWOW64`, and a 64-bit Deguffer expands a 32-bit entry's `%ProgramFiles%` to the 64-bit folder.
  A path under `System32`, `SysWOW64` or `Sysnative`, or under either `Program Files` folder, is
  absent only where it is absent under every one of them. A path reaching one of them through a
  `subst` letter or a second mount of the volume is under it too.
- **Every row says why it is in its list**, in the words the evidence supports: "The uninstaller
  `C:\...\unins000.exe` and the install folder are both gone", or "Windows Installer does not know
  this product". An installed row whose presence nothing could prove says that instead, so the list
  never implies a check it did not make. A badge beside the name names the standing in a word and
  is the row's disclosure (§7): a click, a tap or the keyboard opens the sentence, with every other
  sentence about the row, a pointer gets it as the badge's tooltip, and a screen reader as the
  row's help text. So a row stays two lines high.
- **An installed row shows the size its installer recorded** in `EstimatedSize`, as Windows
  Settings does, and says it is an estimate. A stale row shows none: its program is proven gone, so
  the figure describes nothing on the disk.

**Removing a stale entry**

- **Only a stale entry is removable**, and the selection is the user's, by hand. Nothing is
  pre-selected, and the installed list has no remove action at all. More than one entry may be
  selected, because the user picked each of them.
- **Every removal is decided twice.** The page decides when an entry is selected, so a refusal is on
  screen before the user tries anything, and the remover reads the key and its evidence again
  immediately before deleting. An entry whose values changed, or which is no longer stale, is refused
  and says so.
- **A machine-wide entry needs administrator rights**, which an unelevated Deguffer has not got
  (§6.3). Its row wears a shield that says so, and the page offers to reopen Deguffer elevated on this page, as Storage
  and Explore do. An entry under `HKEY_CURRENT_USER` needs nothing.
- **Only the entry's own key goes**, with the keys below it. The `Uninstall` key, every other entry,
  the Windows Installer registration and every file stay as they were.
- **A backup is taken first, by default.** A switch on the page, remembered between runs and on until
  the user turns it off, exports each entry with `reg.exe export` (§5.1: Windows' own tool writes
  the format Windows' own tool reads) to `%LOCALAPPDATA%\Deguffer\registry-backups`. The export
  names the key by its physical path in the 64-bit view, so the file restores what it says whether
  it is imported here or opened by hand. **An entry whose backup fails is not removed.** With the
  switch off, the confirmation says the removal cannot be undone from Deguffer.
- **The confirmation is not a preference.** It names every entry, says that nothing is uninstalled
  and no file is touched, and says whether a backup will be kept and where. Its words live in Core.
- **§5.6: after removing, Deguffer asserts that the entry's key is gone, that the `Uninstall` key
  still stands, and that every other entry present before the removal is still present.** An entry
  that went missing beside the one removed fails the run and is named.

**Restoring a backup**

The page lists the backups it kept, newest first. Restoring imports the file with `reg.exe import`,
refuses where the entry already exists (an import merges, and a merge into a live entry is not a
restore), needs administrator rights for a machine-wide entry as removing does, and asserts
afterwards that the entry is back. The file is kept after a restore: it is the record of what was
removed. The backup folder is writable by anything running as the user, so a file is imported only
where every section writes the entry or a key below it, nothing is deleted, and every value is in
a form `reg.exe` writes; and what is imported is a copy of exactly the bytes checked, held open
against writing and deletion until `reg.exe` has read it.

**Deleting a backup**

The user may delete backups from the list, for good, more than one at a time; restoring still takes
one. Only a file the list offers can go: one directly in the backup folder that reads as a backup.
The confirmation names every file by its full path and says that a deleted file does not go to the
Recycle Bin, that Deguffer can no longer restore the entry from it, and that nothing in the
registry changes. Each file is decided again immediately before it is deleted, and one written
since it was listed is left and says so. **§5.6: after deleting, Deguffer asserts that the backup
folder still stands and that every other file in it, backup or not, is still there.** A folder
Windows would not list before the deletion leaves those files unverified, never passed.

**Uninstalling an installed program**

- **One program at a time, with its own uninstaller, shown to the user.** More than one may be
  checked, and their uninstallers run in turn, never together. A Windows Installer product
  is removed by `msiexec.exe /x` with its product code rather than by the command its entry
  records, because `/I` opens a maintenance dialog and Windows itself drives such an entry through
  Windows Installer. Any other program's command runs as Windows would run it, through the shell, so
  an uninstaller that needs administrator rights asks for them itself. This holds in an elevated
  Deguffer too, for a machine-wide program as well, because Windows' own list starts every
  uninstaller with ordinary rights and Deguffer cannot know what an entry's command loads. A command
  that names no folder is looked for in `System32`, the Windows folder and then `PATH`, and never in
  the current folder. The confirmation shows the full path. `QuietUninstallString` is
  never used: an uninstaller's questions are the user's to answer.
- **Refused, with the reason on the row:** an entry that sets `NoRemove`, an entry with no
  uninstaller Deguffer can resolve, another account's program, a program whose uninstaller
  Windows says is not there, which is stale rather than installed, and a program of the running
  account alone where that account is not the one signed in, because the uninstaller would start as
  the wrong one.
- **A machine-wide program wears a shield**, because its uninstaller will usually ask for administrator
  rights, in an elevated Deguffer as well. It wears none where the user's own programs are
  administrators already. A refused program wears none: there is no prompt to warn of.
- **Confirmed every time**, by a dialog that names every program and the command Deguffer will run
  for each.
- **Asked again before each next uninstaller.** An exit does not mean an uninstaller has finished
  (below), and two that overlap can each fail, so only the user can say the last one is done. After
  each exit Deguffer asks, with what the list now says of that program, before it starts the next.
  Cancel, there or while an uninstaller is watched, starts no more; it stops the wait, never the
  uninstaller.
- **Watched with no deadline, and reported without a claim.** Many uninstallers copy themselves
  elsewhere and exit at once, so the process exiting does not mean the program has gone. When it
  exits, Deguffer reads the entry again and reports what the registry now says: the entry is gone,
  the entry is still there, or the entry is now stale. That is the §5.6 evidence this action can
  honestly give, because what the uninstaller removed is the uninstaller's business.

**What this section does not authorise**

- No file deletion, in any form, including an entry's `InstallLocation`.
- No change to Windows Installer's own registration, and nothing in `Windows\Installer` (§9).
- No silent or unattended uninstall, and no uninstaller started without the user's word since the
  last one exited.
- No other account's hive, and no packaged application.
- No removal of an entry the evidence did not prove stale, under any preference.

### 7.4 Duplicates — the files that are there twice

Storage answers **"what is safe to remove"** and Explore answers **"where did the space go"**.
Duplicates answers **"which files are on this disk more than once"**: the photograph copied off a
phone three times, the installer downloaded twice, the folder of music restored over a folder that
was already there. It is a destination of its own for the reason Explore is. It ranks by size and
finds a match, and neither says a copy is safe to remove. The one claim it makes is that two files
match on the criteria the user chose, and the claim it adds before anything is removed is that the
two hold the same bytes.

As with the rest of this document, what follows is the target.
[duplicates.md](done/duplicates.md) is the build plan, and it records the research every rule here rests
on: what the established duplicate finders do, and the ways their users have lost data.

**What is searched**

- **The locations the user chose**: whole drives, folders, or both, on more than one drive in one
  search. A location is on a local disk of this machine, fixed or removable, whose content is stored
  on it. Network drives and shares are not searched, though Explore draws them, because a file
  reached over the network can be a file on this machine under a second name that its identity does
  not reveal. Nor is a drive that a cloud client presents as local while it keeps the content
  elsewhere: its files carry no sign that reading them downloads them, and removing one removes it
  from the cloud.
- **A volume where a file cannot be identified is not searched**, and the page names it. FAT and
  exFAT give a file an ID only for as long as it is not moved, so there it identifies a file for one
  search at most, and never for the checksum cache.
- **Each file is searched once.** Two locations that overlap, or that reach the same folder by two
  names (a junction, a substituted drive, a volume mounted in a folder, a folder named twice), are
  resolved to where they are before anything is enumerated, and a file found twice that way is one
  file. A finder that lists a file as its own duplicate is how fdupes documents losing data.
- **A location can be marked as a reference.** A reference copy is searched and matched, and it is
  never marked and never removed, under any rule or preference. A file's role is its innermost
  location's, so a reference folder inside a searched drive stays a reference, and a folder given in
  both roles is a reference. "Find what in Downloads is already in my Photos" is the search the
  established tools are most asked for.
- **What Explore refuses at and below is not searched by default**: the §9 exclusions,
  `C:\Windows`, the `Program Files` folders, `%PROGRAMDATA%`, other accounts' profiles, every
  `$Recycle.Bin`, and what Windows keeps at the top of a volume (`System Volume Information`, the
  paging and hibernation files, the boot files). **Nor are program folders**: the folder each
  installed program's entry names as where it is installed (the entries §7.3 reads), and
  `%LOCALAPPDATA%\Programs`, where per-user installers put programs. An entry that names a drive's
  top, a profile, a folder Windows keeps for the user such as Documents, a folder that holds one of
  those, or a folder that holds a location the user chose, names nothing usable to pass over, and the page
  says which entry it set aside. One set aside only because it holds a chosen location still names a
  program's folder, and a copy in it is refused (below). Two programs that ship the same
  library each need their own copy, and a search of them finds thousands of matches nobody should
  act on. The page names what it left out, so a search that skipped a place is never read as one
  that found nothing there. The user may include those places; a copy in one is still matched, and
  it is refused (below).
- **Filters the user sets**, all of them stored as preferences: a smallest and a largest size, the
  extensions to search or the extensions to skip, and whether hidden and system files are searched,
  which by default they are not. Empty files are never matched: an empty file's name is its content,
  and placeholder files with meaningful names are what a size match would put side by side.
- **Never through a link.** A symbolic link, a junction or a mount point inside a location is not
  followed, and a link is not a file to match, so a file link and its target are never a group. A
  reparse point that holds a file's own data (a cloud file, a deduplicated file, a file Windows
  compressed) is a file like any other.

**What makes two files a match**

- **The user chooses the criteria, and may combine them**: the name, the size, the last-modified
  time, and the content. At least one is chosen, and content is the default. Names compare ordinally,
  ignoring case. Times compare to the file system's full precision, never rounded. A match on content
  implies a match on size.
- **Content is compared by checksum, and the user chooses which**: xxHash (XXH128, the default),
  SHA-256, SHA-512, SHA-1, MD5 or CRC-32, and SHA3-256 where Windows offers it. A checksum is what
  sorts thousands of files into groups in reasonable time, and naming the algorithm lets a user
  compare a value with one another tool printed. Files are filtered by size first, then by a
  checksum of their first and last blocks, and only the files that still match are read in full.
  A checksum is kept between searches under the file's volume, file ID, size and last-modified and
  change times, never under its path, so a second search reads only what changed. Nothing a cached
  checksum says reaches a removal, which reads the bytes again.
- **A checksum groups; it never licenses a removal.** The real false matches in the established tools
  came from a cache fault and a sampled checksum, not from a collision, and the only test that
  catches all of them is reading both files. So every removal is preceded by a byte-for-byte
  comparison of the copy against a copy the group keeps, made immediately before the removal and
  whatever criteria built the group (below). A group matched on its name or size alone is shown,
  and says plainly that its files may differ; a copy in it can be removed only if those bytes match.
- **A file is more than its main stream.** NTFS lets a file carry named streams beside its content,
  and a copy whose named streams differ from the kept copy's holds data the kept copy does not. The
  comparison before a removal covers every named stream except `Zone.Identifier`, which records only
  where a download came from, and a copy holding a stream the kept copy lacks, or holds differently,
  is not removed.
- **One file is one file, however many names it has.** Every file is known by its volume and its
  file ID (`FILE_ID_INFO`), never by its path. Two hard links to one file are one file listed with
  every one of its names: they are never a group, they are never counted as space that could be
  freed, and no name is offered for removal, because removing one name frees nothing. A path is
  never the key, because NTFS lets a folder be case-sensitive and two different files can then
  differ only in the case of a letter.
- **A file not on this device is never read.** A cloud file that is online-only or partly
  downloaded (`RECALL_ON_DATA_ACCESS`, `RECALL_ON_OPEN` or `OFFLINE`) would be downloaded by reading
  it, so a content match leaves it out and counts it, and a name, size or date match may show it but
  never marks it. The attributes are read again immediately before any read, through a handle that
  reads attributes only and recalls nothing, because Windows can make a file online-only after the
  search saw it and opening such a file for its content can itself download it. Duplicates never
  makes Windows download a file.
- **A read that fails leaves the file out.** A file that is locked, refused, changed while it was
  read or gone is never a match. An error never makes two files the same.

**What it shows**

- **Groups, sorted by the space they could free**: what the copies that could be removed occupy on
  disk, with one copy that can be kept (below) left. A reference copy, a refused copy and a file
  with several names count for nothing. Each group names its files with their folders, their sizes,
  their last-modified times, the criteria that matched them and, for a content match, the checksum
  and its algorithm. Where two paths differ by little, the page shows where they differ, because two
  near-identical folder names are how a user marks the copy they meant to keep. It marks the
  letters that differ only inside one name that shares more with its twin than it differs by, and
  marks whole names otherwise, so that a difference never appears to start in the middle of a word.
- **The space shown is what the copies occupy, a removal may free less, and the page says so.** On
  ReFS, which a Dev Drive uses, two copies may share their clusters, because Windows 11 copies by
  block cloning there, and removing one may free nothing. Windows Server's deduplication behaves the
  same way. A copy moved to the Recycle Bin frees nothing until the bin is emptied.
- **A copy inside a cloud folder says what removing it does there**: OneDrive, Dropbox and the rest
  remove it from the cloud and from every device that syncs it, not only from this disk.
- **Results stream.** Groups appear as each is confirmed, the search reports what stage it has
  reached, and it can be stopped at any point, keeping what it has confirmed.
- **Results can be saved** as a CSV file the user names and places, one row per copy with its group,
  path, size, times and checksum. Deguffer writes no copy of them anywhere else.

**Marking and removing**

- **Nothing is marked when a search finishes.** The user marks copies by hand, or runs a named rule
  that marks them: keep the newest, keep the oldest, keep the copy with the shortest path, keep the
  copy in a chosen folder, or mark every copy in a chosen folder.
- **A rule is the one place Deguffer acts on more than the user picked out by hand, and it says so.**
  §7.1 refuses that for Explore, because a size picture offers no reason to remove anything and a
  bulk action there would be a recommendation by size. A duplicate is different in kind: the reason
  to remove it is the copy that stays, and a search can find forty thousand of them, which no one
  marks by hand. So a rule marks, and it does not remove. Every copy it marked is listed before
  anything goes, any mark can be undone, and every rule obeys the keeping rule below, which no rule
  and no preference can relax.
- **Every group keeps a copy, by construction.** A copy that can be kept is one that is unmarked, on
  this device and not online-only, not refused (below), not in `%TEMP%` and not inside anything a
  Storage provider deletes when it cleans. It must also be on an internal drive and outside a cloud
  folder, unless its location is a reference. A drive attached over USB, SD or FireWire is not
  internal, whatever type Windows gives it, because most USB disks report themselves as fixed. A file
  with several names can be kept where any one of its names could be. Core refuses any mark that would leave a group with no
  copy that can be kept, and it asks again immediately before removal. Each exclusion is a copy that
  can go without anyone choosing it to: a program can remove its own folder, Storage deletes what its
  providers name, a removable drive is unplugged, and a cloud copy can be removed from another
  device. Making a location a reference is how a user says that the copy on a removable drive or in
  a cloud folder is the one they keep; it lifts those two exclusions and no other. Where no copy can
  be kept, every copy stays unmarked, and the page says why. A cloud folder is one Windows lists as a
  sync root, and a program folder is one an installed program's entry names. A folder that neither
  names is not known to be either, and the confirmation's list is where the user sees it.
- **A rule chooses the copy it keeps only from the copies that can be kept.** "Keep the newest"
  keeps the newest copy that can be kept, so a newer copy on a USB drive is marked and the newest
  internal copy stays, and a rule that can keep nothing in a group marks nothing there.
- **No rule marks while a reference went unsearched.** Where a location chosen as a reference was
  not searched, for whatever reason, Deguffer cannot tell which copies it holds: a link on the way
  to it, or a share that names this computer's own disk, can put its copies inside a searched
  location under another name. So the search passes over the place it names, no rule marks any
  copy until it is searched, and the page says why.
- **Some copies are never marked, and some are refused.** A reference copy is never marked, and nor
  is one name of a file with several, because removing it frees nothing; either can still be the
  copy a group keeps. A copy is refused where §7.1's policy would not let Explore remove it: Tier 4,
  a §5.2 tool root's unrecognised child, a §9 exclusion, a protected region, an Outlook data file.
  It is refused too in a program folder, and while it is online-only. A refused copy is never marked
  and never the copy a group keeps. The policy is decided again in the remover immediately before
  each removal, with its reason on the row, not by greying it out.
- **A copy in a cloud folder is marked only by hand.** Removing it removes it from every device that
  syncs the folder, including devices with no other copy, so no rule marks one, and the confirmation
  says that other devices lose it too.
- **Checked again immediately before it goes.** The kept copy is opened and held open, refusing
  anyone else's write or delete, until the removal has finished, and the copy to remove is held open
  refusing anyone else's write. The two must be different files. Both must have the same file ID,
  size, last-modified time and attributes as the search saw, neither may now be online-only, and
  then they must hold the same bytes and the same named streams. A permanent removal deletes through
  the handle that was compared, so nothing put at that path in the meantime is what goes. A copy that
  fails any of those is not removed, and the result says which check failed.
- **To the Recycle Bin by default**, through §7.1's route and with its rule: a copy the bin will not
  take fails, and is never deleted outright in its place. Windows itself deletes outright, and says
  it succeeded, a file whose path is too long for the bin or that is larger than the bin can hold,
  and anything sent to a bin set to keep nothing, so such a copy is never handed to it, and nor is
  one whose bin Windows will not describe. What the bin
  received is checked to be the file that was compared, through the handle it was compared through,
  which follows the file into the bin, and by its file ID where the drive keeps one. Where it is
  not, or cannot be told, the run stops there and says which file went to the bin, where it can
  still be restored, and where Windows deleted it outright the run stops and says so. Where the
  copies bound for one drive's bin are more than it has room for, the confirmation says so, because
  Windows then deletes the bin's oldest items outright to make room, and those include copies
  removed earlier in the same run.
  Removing permanently stays available as a deliberate second choice, and says what it is.
- **Every removal is confirmed** by a dialog that lists every copy that goes, and states how many
  there are, from how many groups, and how much space they occupy. A catalogue such as a photo
  library or a music player can name a copy Deguffer cannot see is in use, and the list is where a
  user can. A marked copy the Recycle Bin cannot take, by the rule above, does not go, so the
  confirmation lists it apart with why rather than among what goes, as on a removable drive, which
  has no bin; where nothing else goes, nothing is asked.
- **§5.6 applies, and adds a question.** Afterwards, every copy a group kept is still there with the
  same file ID, size and last-modified time, every reference copy is untouched, and every sibling of
  a removed copy survived, as Explore asserts. A kept or reference copy is known by its file ID, and
  a sibling by its exact name. Neither is ever found by a path compared without regard to case,
  which in a case-sensitive folder would let a removed `a.txt` stand in for a lost `A.txt`.

**What this section does not authorise**

- No folder removal. Duplicates removes files; a folder whose files all match another's is shown as
  its files.
- No replacement of a copy by a hard link or a symbolic link. A link removes the second copy a user
  may keep as a backup, and a program that saves by writing a new file and renaming it breaks the
  link without saying so.
- No similarity matching, of images, audio or anything else (§2).
- No search of a network drive or share, or of a drive whose content is kept in the cloud.
- No reading of a file that is not on this device, and no removal of a cloud-only file.
- No removal of the last copy that can be kept, or of a reference copy, under any rule or preference.

### 7.5 Startup — what starts at sign-in

Memory answers **"where is the memory going"** for what runs now. It does not say what put a
program there, so a program closed from Memory comes back after the next restart if Windows starts
it at sign-in. **Startup lists what Windows starts at sign-in, from the places Task Manager's Startup
apps page reads, and it stops an entry starting the way Task Manager does: by recording that the user
disabled it, with the entry left as it was.** [startup-apps.md](startup-apps.md) is the investigation
behind every rule here, with what was measured and what was not.

As with the rest of this document, what follows is the target rather than a description of the
code.

**What is read**

- **Six sources, and no others.** The `Run` key under `HKEY_CURRENT_USER`, the `Run` key under
  `HKEY_LOCAL_MACHINE` in both registry views, asked for by name as §7.3 asks for the `Uninstall`
  key, this user's Startup folder, the Startup folder for every user, and the startup tasks that
  packaged applications installed for this user declare. `RunOnce`, the policy `Run` keys, Winlogon,
  scheduled tasks that run at log-on and services are not read. Task Manager lists none of them as a
  startup app, and §2 rules out service control, which this section does not reopen.
- **A packaged application's startup tasks come from its own manifest**, found through the packages
  Windows lists for this user. Both are documented: `PackageManager.FindPackagesForUser` and the
  `windows.startupTask` extension.
- **Every entry is listed once, under the source it came from.** A Startup folder's `desktop.ini` is
  the folder's own settings, not an entry. A `StartupApproved` value naming no entry is not listed,
  as Task Manager does not list one.
- **Each entry shows its program, its publisher, whether it starts, and the memory its program uses
  now if it is running.**
  - The program is the executable a `Run` value's command names, read as §7.3 reads an uninstall
    command, the target of a Startup folder shortcut, the Startup folder item itself where it is not
    a shortcut, and the executable a packaged task names inside its package. A program Windows says
    is not there is reported missing. One Windows would not say about is not reported missing.
  - The publisher is the program's own version information, or the package's publisher. Windows does
    not document where Task Manager's comes from, so the page says where Deguffer's does.
  - The memory is the private working set of every running process whose image is that program,
    compared by full path, from one reading of the process table taken with the list. It is §7.2's
    figure with §7.2's caveat: a lower bound. Only a process whose image *name* matches an entry's
    program is opened, once per reading, to read its full path, because the process table holds the
    name alone. Where §7.2 turned the figure off, the row says so, and it never shows zero in its
    place. A process of that name that will not say which program it runs is never read as "not
    this one": where no process is confirmed, whether the program runs is unknown, and where some
    are, the row says there may be more.
- **The list opens with the entries that start, then the disabled ones, then those whose state is
  unknown, unless the reader chooses another order**: the name, where the entry comes from, or its
  publisher, either way round, with ties in name order and an entry with no known publisher last. A
  new install opens in the first order, because which entries start is the question the page is
  opened to answer. The choice is kept between sessions. Nothing is ordered, marked or offered by how
  much memory it uses (§2). The memory figure answers "what is this costing now", which is Memory's
  question, and it is never a reason the page gives to stop anything starting.

**Whether an entry starts**

- **Windows records the user's choice beside the entry, not in it.** Task Manager and Settings write a
  value under `Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved`, in the entry's
  hive: under `Run` for a `Run` value in the 64-bit view, `Run32` for one in the 32-bit view, and
  `StartupFolder` for a Startup folder item, named by the value's name or the item's file name. **None
  of it is documented**, so Deguffer reads it on the footing the investigation measured: 12 bytes of
  `REG_BINARY`, a four-byte state and the FILETIME at which the entry was disabled.
- **The low bit of the state says the entry is disabled**, and no value at all says it starts. A value
  of any other length or type says nothing, and the entry's state is shown as unknown, never guessed.
- **A packaged task's state is the `State` value Windows keeps for this user**, whose numbers are
  `StartupTaskState`'s documented ones. Where it keeps it is not documented, so a value that is not one
  of those numbers, or no value, is shown as unknown.

**The one action: stop an entry starting, or let it start again**

- **Disabling writes the state `3` and the current time, and enabling writes the state `2` and a
  zero time.** These are the two values Task Manager was measured writing, so an entry Deguffer
  switched reads afterwards exactly as Task Manager would have left it. Nothing else is written: not
  the `Run` value, not the Startup folder item, not any other `StartupApproved` value, and no key is
  created but the `StartupApproved` subkey a first change needs, which Task Manager creates too.
- **Only a value whose every bit Deguffer can account for is replaced**: no value, or the state 0, 1,
  2 or 3 in 12 bytes of `REG_BINARY`. Settings writes 0 and 1, and Task Manager 2 and 3. Any other
  value is Windows' or another program's record in a form nobody has explained, and replacing it would
  throw away what it says. That entry is report-only, and its row says why.
- **A packaged task is report-only.** Windows documents control of a startup task to the application
  itself and to the user, through Settings and Task Manager, and the record beside `State` holds
  values nothing documents. The page offers Windows' own Startup page in Settings
  (`ms-settings:startupapps`), which is the documented route, for every entry and for these in
  particular.
- **A machine-wide entry needs administrator rights.** Unelevated, its row says so before anything is
  tried, the page offers to reopen as administrator as Installed apps does, and nothing is attempted.
  The offer stands only while the list holds such an entry, one rights alone keep from changing: a
  list of the account's own entries has nothing to gain from elevating, so it shows no offer.
- **Every refusal is decided twice.** `StartupChangePolicy` decides when the user selects a row, so the
  reason is on screen before they try anything, and `StartupSwitcher` reads the entry and its value
  again immediately before it writes. An entry that has gone, or whose command, file or value changed
  since the list was read, is refused, and the result says so.
- **One entry at a time, chosen by hand.** No bulk change, no pre-selection and no suggestion. A
  refusal is a sentence on the row, never a disabled button (§7.1).
- **The change is the page's accent button, directly above the list**, named for the change it will
  make to the picked entry. With nothing picked, the sentence beside it says to pick one.
- **No confirmation dialog.** The change removes nothing and the same page undoes it in one step, and
  the result says how. The confirmation §7 asks for exists because a deletion cannot be undone, and
  this is not one.

**The row menu**

- **Every row has a context menu, by right-click, the context-menu key or Shift+F10**, and the row it
  opens on is selected first, so the menu never acts on a row other than the one it was opened on.
  From the keyboard that row is the one holding focus, and a key pressed with focus outside the rows
  does nothing to any of them.
- **It offers the one change and four things that change nothing**: Disable or Enable, as the accent
  button names it and with the same refusals; open the program's file location in File Explorer;
  for a Startup folder entry, show its item in the Startup folder; the program's Windows properties;
  and copy what the entry runs. Task Manager's own menu also offers a web search, which this page
  does not: it would send the entry's name to a search engine the user did not choose here.
- **A file that cannot be shown is a sentence, not a disabled item**, as a refused change is: a
  program Deguffer cannot name, or one Windows says is not there, is reported rather than handed to
  File Explorer, which would open some other folder instead of saying so.

**§5.6, for one value**

After the write, three things are read back, and each is exact:

1. **What Deguffer wrote.** The value reads back as the bytes written, and nothing but that one value
   in that one key was written at all.
2. **That the entry is unchanged.** The `Run` value's data and type, or the Startup folder item's
   presence, size and last-write time, match what was read before the write.
3. **That every other value under the same `StartupApproved` key is unchanged**, by name, type and
   bytes.

A change's evidence is shown on the §5.6 surface the other pages use, keyed by the entry's name and
where it is.

**A link from Memory**

- **A program picked on Memory says whether it starts at sign-in.** The facts §7.2.1 reads for the
  picked process include its image path, read through the same held handle, and where that path is
  the program of a startup entry, the selection says so and links to the entry on Startup. Nothing
  more is asked of Windows for the link, and nothing is asked for a row nobody picked.
- **The startup list Memory compares against is read once each time the page is opened**, not at the
  page's two-second cadence. An entry added while the page is open shows on the next visit.
- **The link states a fact and recommends nothing.** It never says that a program should not start,
  for the reason §7.2 never says that one should close.

**What this section does not authorise**

- No removal of an entry, a file, a shortcut or a registry key. Disabling only.
- No change to `RunOnce`, a policy key, Winlogon, a scheduled task or a service.
- No write to a packaged application's startup state.
- No replacement of a `StartupApproved` value in a form not measured.
- Nothing ordered, offered or recommended by memory use (§2).
- No elevation asked for to read the list. Unelevated, every source here reads.

---

### 7.6 Health — what each drive reports about itself

Every other page asks what is on a drive. **Health answers "what state is the drive in", from what
each drive reports about itself, in plain words, with the numbers behind them.** It reads and
explains. It changes nothing on any drive, and it deletes nothing.

[done/health-page/00-overview.md](done/health-page/00-overview.md) records what was measured.

**What is read**

- **Every physical disk Windows lists and numbers**, found through its disk device interfaces and not by
  counting disk numbers, which can have gaps.
- **NVMe drives:** the health log, Identify Controller and the self-test log.
- **SATA and ATA drives:** the drive's own failure prediction and its attribute table, and with
  administrator rights its failure thresholds, IDENTIFY data, error log count and latest self-test.
- **Any other connection** (USB, RAID, Storage Spaces, virtual): the drive's details and one
  sentence saying Windows does not report its health that way.

**What is never sent**

- Everything Health asks a drive about its condition is a request in `DriveRequests`, and all of them
  read. Which disk holds a volume comes from the existing `StorageQueries`. A test decodes each
  one. Health never starts a self-test, turns SMART on or off, or sends a vendor command.
- A handle with write rights is opened only because Windows demands it before passing an ATA read
  command, and a test holds it to the one type allowed it.

**When it reads**

- Nothing asks a drive anything until the reader opens Health for the first time. The page is then
  kept: its rows and selection survive a move to another page and back, without a second read.
- It reads again only when asked. There is no polling, because a read can wake a sleeping disk.
- Drives are listed first and filled in as each one answers. A drive gets 30 seconds, then reads as
  not answering. The listing and the volumes have the same limit. A device call cannot be interrupted,
  so a drive still being asked is not asked again.
- A read never holds the window open.
- Windows' storage reliability counters (`MSFT_StorageReliabilityCounter`, behind
  `Get-StorageReliabilityCounter`) are not read. Measured unelevated on 2026-11-11, they refused
  every drive that the requests above answer without elevation. What they give elevated was not
  measured. Their `Reset` method is never called.

**What it says**

- Each reading gets one standing, Normal, Watch or Failing, and a sentence saying why. The drive's
  verdict is the worst standing.
- Good needs the drive's own overall signal, its failure prediction or its critical warnings.
  Without that signal, the verdict is Unknown. Good reads "No problems reported" and never "healthy".
- The page always says that drives can fail with no warning, and that backups are still needed.
- An attribute whose meaning differs by manufacturer is shown as reported and judged by nothing
  beyond the drive's own threshold, unless a manufacturer's own document states its meaning for that
  model family. `AtaVendorOverlay` keys each meaning on the families its document names, and cites it.
  A document's threshold codes and the figures it derives from two attributes, such as write
  amplification, apply on the same key. A count in logical sectors is sized by the sector size Windows
  reports, and stays a count of sectors where Windows does not report one.
- Where smartmontools is installed, its drive database (`drivedb-add.h`, then `drivedb.h`, from the
  folder its installer records, or the folder `smartctl` is found in on `PATH`) names and lays out a
  SATA attribute that no manufacturer's document and no catalogue reading common to every drive
  covers ([#751](https://github.com/BootBlock/Deguffer/issues/751)). It is read at run time and never
  shipped, because it is GPL. Only the entry for the drive's own family is used, found as smartctl
  finds it: entries in order, the first whose patterns match the whole model and firmware. The model
  and firmware are IDENTIFY's where an administrator could read them, and else Windows' description
  of the drive. Such a
  reading carries a mark saying so, and is judged by nothing but the drive's own threshold. The
  drive's details name the entry used, or say why none was: no entry, an entry that could not be
  read, a pattern Deguffer cannot translate before the match, or a file that could not be read, in
  which case none of the database is used. Where the entry used gives a warning, such as a firmware
  fault and the update that fixes it, it is shown under the drive's details as the database words
  it ([#1078](https://github.com/BootBlock/Deguffer/issues/1078)), whether or not the entry has a
  firmware pattern, as smartctl shows it. It is not a reading of the drive, so it is never a finding
  and never moves the verdict.
- A serial number appears on the page and nowhere else: no record prints it, and a drive's key is a hash.

**Beside the volumes**

A drive that is filling wants a clean, and a drive that is failing wants a backup first, so a drive
of concern is named where its free space is: the Storage page's free space card, and each row of
the drive pickers in Explore and Duplicates
([#715](https://github.com/BootBlock/Deguffer/issues/715)).

- Only from what Health last read (`HealthByVolume`). Those pages never ask a drive anything, so
  until Health has been opened they say nothing about health at all.
- Only Watch and Failing are named, with Health's own verdict, and never a verdict of their own made
  from raw figures. A drive with no problems reported, or with no report, adds nothing there.
- A volume on several drives is answered for by the worst of them. A drive a later listing no
  longer has stops speaking for its volumes.
- The verdict is a word, beside the icon and the colour (§6.5).

**Elevation**

Elevation is offered only where a drive's reading was refused for want of administrator rights. A
banner says more is shown as administrator, and the page's button is the same "Reopen as
administrator" as the other pages. A machine where elevation would add nothing shows neither.

**Not in scope**

History over time, alerts, USB bridge pass-through, and any control over SMART.

---

## 8. Open questions

1. **Detecting an unused toolchain.** Android SDK and PlatformIO are 12 GB combined and pure waste
   *if* idle. Last-access times are unreliable on NTFS by default — is there a better signal?

   **Answered for PlatformIO, and not with a signal.** `pio system prune --dry-run` reports which
   installed packages no installed development platform still requires. It is free to ask, it is
   non-destructive, and it is the tool's own judgement rather than an inference from a timestamp —
   so the provider offers that figure and nothing else, and offers no row at all where it comes back
   zero. The question narrows to the Android SDK, and to any toolchain whose own tooling will not
   answer it.

   **Answered for the Android SDK by declining it
   ([#237](https://github.com/BootBlock/Deguffer/issues/237)).** Measured, the folder is almost
   entirely installed SDK components rather than cache, so an idle signal would only license
   uninstalling a toolchain. Its one true cache, `.android\cache`, is about 3 MB, and it sits beside
   `debug.keystore`, `adbkey` and `avd`, whose loss costs a debug signing identity, every device's
   trust and emulator data that cannot be downloaded again. The reclaim is not worth that failure
   mode, so no provider offers any of it, and §4.2's row is struck. The reasoning is in
   [cache-locations.md](../cache-locations.md#android-sdk--small-reclaim-catastrophic-failure-mode).
   A narrower target, such as a system image removed through the SDK's own `sdkmanager`, would be a
   new proposal, not this question reopened. The question stays open only for a toolchain whose own
   tooling will not answer it.
2. **Per-workspace attribution for editor state.** `workspaceStorage` folders are opaque hashes;
   the mapping to a real path lives in each folder's `workspace.json`. Worth confirming this is
   stable across editor versions before depending on it.

   **Answered: not safely, as an identity.** The `workspace.json` schema is stable enough, but the mapping
   is not one-to-one. A local workspace's id is `md5(fsPath + birth-time)`, so a re-created,
   restored or re-cloned folder mints a second storage directory with an identical `workspace.json`,
   and several child kinds carry no `workspace.json` at all. The mapping is only safe as a
   best-effort label on a storage folder: sizes summed over a group, deletion targeting the group,
   absent metadata classified Tier 4, and a missing target path never taken as licence to delete.
   The full answer is in
   [after-the-scanner.md, item 5](after-the-scanner.md#5-raised-while-doing-items-2-and-3-not-yet-decided).
   [#84](https://github.com/BootBlock/Deguffer/issues/84) decided what of `workspaceStorage` is
   offered, and §4.3 records the answer: its chat history, one conversation at a time, which needs no
   workspace identity at all.
3. **Should Tier 2 re-download estimates be measured or declared?** Showing "≈10 GB to restore"
   changes decisions, but measuring it accurately is hard.
4. **Undo.** Probably genuinely impossible for these sizes — Recycle Bin is not viable at 10 GB.
   If so, say so in the UI rather than implying reversibility.

   **Answered: impossible for a clean, and kept for what a user picks out by hand.** A clean
   removes files outright, and the confirmation says that it cannot be undone. Removal from Explore
   is the exception §7.1 makes: what a user picked out goes to the Recycle Bin by default, whatever
   its size, and an item the bin cannot take fails rather than being deleted outright.

---

## 9. Deliberately excluded

Windows component cleanup (`WinSxS`, `Windows\Installer`, installer package caches). These are
large and tempting — ~35 GB on the audited machine — but the failure modes are severe (broken
uninstall, unbootable rollback) and the safe operations are already exposed by `DISM` and the
vendors' own tooling. A tool that is trusted to clear caches should not stake that trust on Windows
servicing internals.

**The component store is the one exception, and only through Windows' own command.** Microsoft
ships `DISM /Online /Cleanup-Image /StartComponentCleanup` as the supported way to remove superseded
components, so §5.1 applies: Deguffer runs it, as a Tier 2 row that needs administrator rights, and
never deletes from the store. It is DISM run directly, not Windows' scheduled task, because the task
waits 30 days per component and stops after an hour, so a run through it can free nothing and not
say so. `/ResetBase` removes the means to uninstall every update installed so far, so it is a
Tier 3 row of its own rather than a switch on the first. Both are sized by DISM's
`/AnalyzeComponentStore`, whose actual size counts the store's hard links into Windows once, and
what a clean freed is DISM's figure immediately before and after the command. The planning pass
directly after a clean uses the clean's last analysis where nothing in the clean acted after it. Every
other pass asks DISM again, and so does every clean before its command. The analysis can take a minute or
more and no other row needs it, so an administrator's scan does not wait for it. The preview is ready
once every other row has landed. From then until DISM answers, these two rows say that Windows is
still analysing the store, offer nothing and count as not scanned, and then each lands where it
stands. A clean or another scan that starts first ends the analysis and waits for DISM to exit, the
clean before its first deletion and the scan before it asks DISM again, because the clean would make the reading out of date and DISM keeps the
servicing stack busy. Such a clean runs no command on the store, still proves it standing (§5.6),
and plans both rows again afterwards. Neither is planned or run while an update is unfinished.
Windows starts its servicing stack for Deguffer's own analysis too
and keeps it running for minutes, so a servicing process created while one of Deguffer's DISM calls
ran is not taken for an update, and one of unknown creation time is. For as long as DISM runs,
Windows also keeps the servicing stack's `RebootPending` key, one of the keys that say a restart is
owed. A key carries no owner, so it is Deguffer's own only where it was last written while one of
Deguffer's DISM calls ran and no restart was owed as that call began. Every other restart key, and
this one written at any other time or at an unknown time, holds. A planning pass reads the restart
keys and the servicing processes once, before it starts DISM's analysis, and plans every row the
update hold governs against that one reading, so its own analysis holds none of them, and does
not count a servicing stack an earlier pass's DISM call started. The clean reads both again before
every step the hold governs. A step that is not itself a DISM command waits, for up to ten minutes,
while the only thing holding it is a servicing stack one of Deguffer's DISM calls started, then reads
both again and is held by anything else. The ten minutes are counted once for the clean, so a stack
that outlasts them holds that step and every later one at once. A Disk Cleanup handler, `pnputil` or
System Restore may start the stack too, and Windows does not document whether they do. So a stack
created while a step of the clean handed work to one of them is waited out in the same way by every
later step the hold governs, a DISM command included, and is never excused, because it may be an
update's. A restart key still present once that stack has stopped holds. A clean runs its rows in
groups, each in the order the page gives: rows no update holds, then the held rows that are not DISM
commands, then the DISM commands, and last the rows that only prove what survived. So no row that need
not wait stands behind one that does. Deleting from the store by path, and
everything else in this section, stays excluded.

**Restore points are offered on the component store's terms: only through Windows' own route, and
never by path.** They are kept as shadow copies in `System Volume Information`, which no folder shows
and Explore refuses, and System Protection lets them
grow to a share of the drive. Deguffer offers every restore point but the newest as one Tier 3 row,
because a restore point removed is a way back that is gone for good, and the newest stays so the
machine keeps one. The route is System Restore's own `SRRemoveRestorePoint`, one restore point at a
time, listed through its `SystemRestore` class, both of which answer only an administrator. Disk
Cleanup's "System Restore and Shadow Copies" button keeps the newest too, but it is no handler Windows
registers, and its own text says it also removes file shadow copies and backup images. `vssadmin delete
shadows` names shadow copies rather than restore points, and Windows documents no link from one to the
other, so choosing which to delete would be a guess about another program's data. Deguffer never names
a shadow copy or a path here. The row is sized by Windows' own shadow copy storage, offered as the most
the removal could free, and what a clean freed is Windows' figure immediately before and after. §5.6
is answered without a path: afterwards the newest restore point is still listed, every shadow copy
that cannot be a restore point's is still listed, and System Protection's limit on each volume is
unchanged. A shadow copy is ruled out when it comes from another provider, is not client-accessible,
or was made without writers, because only Windows' own provider makes the kind System Restore keeps.
Nothing can rule one in, so a copy Windows shares between a restore point and its own backup goes with
the restore point, and the row says so. Lowering System Protection's limit is a setting, which
Deguffer names and never changes. Point-in-time restore, in Windows 11 24H2 and later, keeps shadow
copies of the whole system in the same storage under the same limit, and Windows says neither which
copies are its own nor whether System Restore lists them, so they cannot be proved to survive. Where
it records a snapshot, or its record cannot be read, the row offers nothing, and a clean that finds
one recorded since the preview removes nothing. Where Windows has the feature, a changed limit is
unverified rather than failed, because the feature sets that limit itself.

**Other accounts' profiles are offered on the same terms: only through Windows' own route, and only
where the account is proven gone.** A machine more than one person used keeps a profile folder for
every account that ever signed in, and an account deleted, a former member of staff or a test
account can leave gigabytes behind. Windows keeps an entry for each profile in its `ProfileList`, and
a folder deleted without it leaves a profile Windows goes on trying to load, so Deguffer never
deletes a profile folder by path. It is a Storage row, "Other accounts' profiles", built under
[#359](https://github.com/BootBlock/Deguffer/issues/359), to these rules:

- **Every other account's profile is reported**, with its size, when Windows last loaded or unloaded
  it, whether its account exists and whether it is in use, and each profile not offered says why.
  Windows' own accounts' profiles (`systemprofile`, `LocalService`, `NetworkService`, and any other
  identifier outside an account domain) are not reported.
- **Offered, at Tier 3 and one profile at a time, only where every rule holds:** the entry is named
  by a security identifier, the account is a local account of this machine (its identifier is in
  the account domain the Local Security Authority states), `LookupAccountSid` answers
  `ERROR_NONE_MAPPED`, Windows has no hive of it loaded and its `RefCount` is zero, it is not the
  account Deguffer runs as and its folder neither holds nor is inside that account's profile, and the
  folder, as Windows resolves it, is directly inside `ProfilesDirectory`, is neither the Default nor
  the Public profile, neither holds nor is inside any other entry's folder, has no `.bak` entry of
  the same identifier beside it, is there, and is not a link.
- **A refusal is never absence.** A domain account fails to resolve on a machine away from its
  domain controller exactly as a deleted one does, so a domain account's profile, and a Microsoft
  Entra account's, is reported and never offered. Any other lookup error, an unknown load state, a
  folder Windows would not describe, and a machine domain Windows did not state each leave the
  profile reported and not offered.
- **Removed by `DeleteProfileW`** with no path and no computer, so Windows removes the folder its
  own list records. The run judges the profile again on the same rules immediately before, refuses
  where Windows now records another folder, and looks into it for an Outlook data file, because
  Windows removes a profile whole. A profile holding one, or holding a virtual machine's registered
  storage, is withheld at planning too, and its folder counts as part of what the run removes.
- **§5.6 by Windows' own list:** afterwards the removed profile is gone from the list and from the
  disk, and every other profile the preview listed, the running account's included, is still listed
  with the same folder and that folder is still there, as is `ProfilesDirectory`.
- **Measured, removed and verified only as an administrator.** Windows lets only an administrator
  look inside another account's profile, so an unelevated scan reports each profile and offers to
  scan as administrator. Sizes are measured through `LongPath`.
- **A profile folder is often a person's name.** It is shown on screen and never logged, and a
  report redacts every account's profile folder Windows lists, wherever profiles are kept.

**The installer package caches are two directories, and both are named here rather than implied.**
`C:\ProgramData\Package Cache` and `C:\ProgramData\Microsoft\VisualStudio\Packages` sit apart, hold
the same kind of thing, and cost about the same — 6.7 GB in the founding audit, and 7.7 GB measured
on a Windows 11 workstation since, which makes the second the largest single location no provider
reaches. Naming only the first left the larger one excluded by a plural, and a reader could not tell
whether it had been considered.

Deguffer therefore **reports them and never offers them**: `%PROGRAMDATA%` is refused from Explore,
no provider targets either path, and both are named survivors on the one provider that declares that
root, so §5.6 produces evidence about them rather than silence. What the app does say is what each
one is and what clearing it costs, which is the reader's actual question when a size picture puts
seven gigabytes in front of them.

A Tier 2 provider was the alternative, and two rules rule it out:

- **§5.1's vendor route is not an eviction command.** `vs_installer.exe --nocache`, and the
  `KeepDownloadedPayloads` policy behind it, remove the existing payloads *for one product* as a side
  effect of the next install, modify or repair of that product. Nothing clears the cache on request.
  A step that frees no space when it runs cannot be previewed, cannot be reported against free space
  before and after, and gives §5.6 nothing to verify.
- **§5.2 cannot be satisfied by a path rule.** The measured machine held 1,249 children, one per
  payload, named by component and version and different on every machine and after every update. No
  allow-list can be written, so every child is unrecognised and therefore Tier 4 — and a deny-list is
  the shape §5.2 exists to forbid. `_Instances` makes the point concrete: it holds each installed
  product's own catalogue and state, beside the payloads, which is §5.2's "config lives next to
  cache" exactly.

`InstallCleanup.exe` is not an answer either. Microsoft documents it as a last resort after a repair
or uninstall has already failed, and warns that it can remove features belonging to other products.

**Outlook's data files are never removed, by any route, wherever they are saved.** An offline mailbox (`.ost`)
is routinely the largest single file on a business machine, and advice to delete it is everywhere.
It is not a cache in §3's sense. Microsoft documents a Sync Issues folder inside it that is never
copied to the server, and the one sentence permitting its deletion is conditional on an Exchange
account Deguffer cannot see. Outlook's own route, *Mail to keep offline*, is a shrink that
deliberately leaves the Outbox alone. A personal data file (`.pst`) is not a copy of anything at all:
it is where a POP or IMAP account delivers and where an archive goes.

No provider targets either, and absence from every allow-list is not enough on its own, because a
`.pst` is wherever somebody saved it — a temporary folder, a build directory, a data disk — and a size
picture puts it in front of them. So the rule is a type rather than a place, and every route asks it:

- A removal Deguffer performs itself steps over a store and leaves the folders holding it, and the
  measurement that forecasts it leaves the store out. A file named like a store is left even where it
  carries the mark of a link, because a OneDrive placeholder and a deduplicated file carry it too.
- A step whose removal is not Deguffer's to steer is withheld while a store is inside its reach: a
  tool's own command (§5.1), File History's cleanup, and a Recycle Bin on either route, since a bin's
  deleted items and the records that restore them go together. Immediately before a command runs or a
  bin is emptied, the disk is looked at again. A folder Windows will not list there could hold a
  store, so it withholds the step too: §5.3's skip is for a removal that leaves what it cannot see.
- Every store a plan finds is protected by its path, so §5.6 fails a run that lost one, whether or not
  the store's own row ran.
- Explore refuses a store by extension, together with Outlook's own folder under `%LOCALAPPDATA%` and
  any folder named `Outlook Files`, and refuses to move a folder holding one, or one it cannot look
  inside, to the Recycle Bin.
  Hovering a store says what it is and how Outlook itself makes it smaller.

`docs/cache-locations.md` records the whole argument, and what would change the refusal.
