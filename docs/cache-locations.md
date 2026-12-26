# What Deguffer cleans, and what it costs you

Reference documentation, not a plan: it describes what ships today and is updated whenever a
provider is added, changed, or retired. (The status-banner convention applies to `docs/todo/`,
which tracks work with a beginning and an end; this file has neither.)

This is the plain-language companion to the tier model in
[`docs/todo/_spec.md`](todo/_spec.md) §3. For every location Deguffer knows about it answers the
four questions worth asking before deleting anything:

1. **What is this?** — what actually put the files there.
2. **What is safe to remove**, and what sits next to it that is not.
3. **What it costs you** on the next use.
4. **Why it is in the tier it is in.**

## How to read the tiers

| Tier | Meaning | Deguffer's behaviour |
| --- | --- | --- |
| **1 — Rebuilds itself** | The tool re-creates it automatically on demand. You lose time, never data. | Offered and pre-selected. |
| **2 — Costly to rebuild** | Re-created only by a large re-download, a long rebuild, or an explicit command you must run yourself. | Offered, **not pre-selected**, and needs an extra acknowledgement on every run. A tick you gave it before is remembered. |
| **3 — Permanent** | User data in a cache costume: logs, histories, saved sessions, and anything else whose loss is permanent, such as the means to uninstall updates. Deleting loses it permanently. | Offered, **never pre-selected**, and the confirmation says plainly that the loss is permanent. How hard that confirmation is to give is yours to set: up to typing the item's name out, down to none at all. |
| **4 — Do not touch** | Config, credentials, live state, or anything Deguffer cannot positively identify. | Excluded entirely — not even shown as an option. |

**Tier 4 is the default, not the exception.** Every provider names the children it recognises;
anything it does not recognise stays in Tier 4 and is left alone. If Deguffer finds something
unexpected next to a cache it tells you it is leaving it there rather than guessing.

**Some rows are researched rather than observed.** Most rows were written against folders seen on
a real installation of the tool. The others were written from the publisher's documentation, the
tool's source and reports from its users, because nobody working on Deguffer had those folders: the
tool was not installed, or was installed with nothing in them. Each of
those rows carries a **Researched** chip, and its *What is this?* dialog says so. A researched row
keeps every rule above, but it is **never pre-selected**, whatever its tier: look at what it lists
before you tick it. A tick you gave it before is remembered.

---

## The rule that shapes all of this

Two rules from the spec explain nearly every design decision below:

- **§5.1 — prefer the tool's own eviction command.** Where a package manager can clear its own
  cache, Deguffer calls that command instead of deleting paths. The tool knows about locations
  Deguffer does not; `dotnet nuget locals all --clear` clears four separate directories, two of
  which are not under `.nuget` at all.
- **§5.2 — never delete a tool's root directory.** Configuration lives next to cache, routinely.
  `.gradle` holds disposable `caches` *and* `gradle.properties`, which may contain signing keys.
  Deguffer targets known-disposable children, never the folder that contains them.

---

## NuGet package cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | Wherever `dotnet nuget locals all --list` reports, ordinarily `%USERPROFILE%\.nuget\packages`, `%LOCALAPPDATA%\NuGet\v3-cache`, `%LOCALAPPDATA%\NuGet\plugins-cache` and `NuGetScratch` in the temporary folder |
| **Method** | `dotnet nuget locals all --clear` (the tool's own command) |
| **Typical size** | About 10 GB on the machine the spec was written against |

### What it is

NuGet is the package manager for .NET. It keeps four separate caches, and only one of them is under
`.nuget`:

- **`global-packages`** — every package a restore has extracted, which is the folder each project
  actually builds against.
- **`http-cache`** — the responses from the package feeds NuGet has queried, in `v3-cache`.
- **`plugins-cache`** — what each credential plugin said it can do, so that NuGet need not ask it
  again.
- **`temp`** — `NuGetScratch`, the scratch folder NuGet works in while it restores.

### What Deguffer does

It runs `dotnet nuget locals all --clear` and lets NuGet decide what to remove. This is the case §5.1
was written for: on the machine the spec was written against, that command cleared about 3 GB that
a rule deleting `.nuget\packages` would have missed.

Before that, it asks `dotnet nuget locals all --list` where the four caches are, because
`NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH` and a `NuGet.Config` setting can all move them. The answer
is used only to measure what the command will free. Where NuGet gives no answer, Deguffer measures
the documented defaults, and NuGet's own command still clears wherever its caches really are. A
location it cannot reach is named in the plan and left out of the figure.

Deguffer remembers where NuGet said its caches are until one of these changes, and then asks again:
the `dotnet.exe` it runs, the SDKs installed beside it, a `global.json` or `NuGet.Config` in the
folder Deguffer runs tools in or any folder above it, `%APPDATA%\NuGet\NuGet.Config`, the files in
`%APPDATA%\NuGet\config` and `%ProgramFiles(x86)%\NuGet\Config`, and any environment variable. These
are the sources NuGet's
[configuration guide](https://learn.microsoft.com/nuget/consume-packages/configuring-nuget-behavior)
lists, and the files that choose which SDK answers.

`NuGetScratch` sits in a temporary folder, and this row claims it, so
[Windows temporary folders](#windows-temporary-folders) leaves it to NuGet. For that claim Deguffer
asks NuGet again on every scan, whatever it remembers, because the claim decides what the other row
deletes. The question starts as the scan begins, so the walk of the temporary folders does not wait
for `dotnet` to start, and a scan that has no trusted answer uses the same answer for this row.

A clean that you cancel while this command runs is left to finish. NuGet takes a package folder that
holds its `.nupkg.metadata` file as installed, so a clean stopped part-way could leave a half-removed
package that the next restore trusts.

### What is protected

**`NuGet.Config`**, which can hold credentials for a private feed. Deguffer checks both places it
can be, `%APPDATA%\NuGet` and `.nuget`, because it is not always where you expect. Also **`plugins`**
in `.nuget`, the credential plugins NuGet runs to sign in to those feeds, and the `.nuget` and
`%LOCALAPPDATA%\NuGet` folders themselves. Every other child of those two folders that is not one of
NuGet's caches, a link included, is asserted to have survived the run, along with everything above.
The exception is a child that holds a cache a NuGet setting moved there, because NuGet's command
empties that cache.

In Explore, Deguffer refuses everything in `.nuget` except `packages`, everything in
`%LOCALAPPDATA%\NuGet` except the two caches, and `NuGet.Config`.

Visual Studio, MSBuild and the compiler server can hold packages open, so Deguffer warns you when
one of them is running.

### What it costs you

The next restore of each project downloads its packages again from the feeds you already have
configured, and extracts them. On a slow connection, or a project with many dependencies, that
first restore takes noticeably longer. Your projects and your configuration are untouched.

### Why Tier 1

Every package came from a feed and is still on that feed, and a restore fetches what is missing
without being asked. The one way this can fail is a package that a feed has since removed, and that
is a property of the feed rather than of the cache.

---

## pip package cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\pip\Cache`, unless moved |
| **Method** | `pip cache purge` (the tool's own command) |
| **Typical size** | Tens of MB to several GB, depending on how much you install |

### What it is

pip is Python's package installer. When it downloads a package it keeps a copy so that installing
the same version again — in another virtual environment, or after a reinstall — does not re-fetch it
from the network. The cache holds two distinct things:

- **`http` / `http-v2`** — the downloaded archives exactly as PyPI served them.
- **`wheels`** — wheels pip **built locally** from a source distribution. When a package ships only
  as source, pip compiles it once and keeps the result here.

### What Deguffer does

It asks `pip cache dir` where the cache is rather than assuming, because `PIP_CACHE_DIR`,
`--cache-dir` and the `cache-dir` key in `pip.ini` can all move it. It then runs `pip cache purge`.
Deguffer never deletes the path itself.

Deguffer remembers where pip said its cache is until one of these changes, and then asks again:
the `pip.exe` it runs, the Python interpreter that launcher names, that interpreter's
`pyvenv.cfg`, `pip.ini` and `Lib\site-packages` (an upgrade of pip renames its folder there), your
user site under `%APPDATA%\Python`, the configuration files pip reads
(`C:\ProgramData\pip\pip.ini`, `C:\Users\<user>\pip\pip.ini`, `%APPDATA%\pip\pip.ini` and the
file `PIP_CONFIG_FILE` names), and any environment variable. These are the sources pip's
[configuration guide](https://pip.pypa.io/en/stable/topics/configuration/) lists. A `pip` that is
not a launcher naming its interpreter, such as a `pip.bat`, is asked every time.

pip's purge follows a junction it finds inside the cache, and deletes the files
on the far side. So Deguffer looks through the cache again immediately before the command, and does
not run it while anything inside is a link. That holds for every tool's own command, not only pip's.

### What is protected

`%LOCALAPPDATA%\pip` — the folder *containing* the cache — because reclaiming the cache by removing
its parent folder would take anything else kept there with it. Also the configuration files pip
reads: `C:\ProgramData\pip\pip.ini`, the legacy `C:\Users\<user>\pip\pip.ini` and
`%APPDATA%\pip\pip.ini`. They hold index URLs and can carry credentials for a private package
index. Deguffer asserts that each of these survived the run, and the Explore page will not remove
them. pip reads no configuration from `%LOCALAPPDATA%\pip`.

### What it costs you

The next `pip install` re-downloads packages. Anything pip had built from source is compiled again,
which for a package with C extensions is minutes rather than seconds.

**Your installed packages and virtual environments are not touched.** Those live in each
environment's `site-packages`, not in the cache. Clearing the cache never uninstalls anything.

### Why Tier 1

Nothing here is unique. Every entry is a copy of something obtainable from PyPI or rebuildable from
a source distribution, with no input from you. The rebuild cost is why the wording above is explicit
about compilation rather than promising a uniformly cheap refill — but the cost is time, not data.

---

## Poetry package cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\pypoetry\Cache`, unless moved |
| **Method** | `poetry cache clear <name> --all` for the repository caches; a path deletion for `artifacts` |
| **Typical size** | Hundreds of MB to several GB, depending on how many projects you build |

### What it is

Poetry is a dependency manager and packaging tool for Python. One folder holds three quite
different things:

- **`artifacts`** — the package archives Poetry downloaded, and the wheels it built itself from
  packages that ship only as source.
- **`cache\repositories\<name>`** — the package metadata Poetry resolves dependency versions
  against, one directory per repository it has talked to.
- **`virtualenvs`** — **every virtual environment Poetry has created, for every project on the
  machine.** These are not a cache. Each one is a full dependency install.

### What Deguffer does

It asks `poetry config cache-dir` where the folder is and `poetry config virtualenvs.path` where the
environments are, because both are settings and neither constrains the other. It then clears the two
caches by different routes, because Poetry only ships a command for one of them:

- **The repository caches** go through `poetry cache clear <name> --all`, once per cache
  `poetry cache list` names. The per-name form is used rather than the documented bare
  `poetry cache clear --all` because the cache argument was mandatory until recently, so the short
  form fails outright on an older Poetry.
- **`artifacts`** is removed by path. No Poetry command reaches it — `cache clear` builds a file
  cache over the repository directory and flushes that, and nothing else touches the downloads. It
  is a long-standing gap in Poetry itself, and the reason its users are told to delete the folder by
  hand.

The `Cache` folder itself is never removed, and neither is `virtualenvs`.

Deguffer remembers where Poetry said its two folders are until one of these changes: the
`poetry.exe` it asked; any variable Deguffer starts Poetry with, which covers every `POETRY_<KEY>`
[setting override](https://python-poetry.org/docs/configuration/#using-environment-variables) and
`POETRY_CONFIG_DIR`; `config.toml` or `auth.toml` in Poetry's
[configuration folder](https://python-poetry.org/docs/configuration/#config-directory)
(`%POETRY_CONFIG_DIR%`, or `C:\Users\<user>\AppData\Roaming\pypoetry`); or a `pyproject.toml` or
[`poetry.toml`](https://python-poetry.org/docs/configuration/#local-configuration) in the folder
Deguffer runs its tools in or any folder above it. The plan still asks Poetry afresh every time,
because it removes `artifacts` itself and a missed change must never move that deletion. Only
Explore and the duplicate search read the remembered answer. `poetry cache list` is asked again
every time, because what is cached changes whenever Poetry is used.

### What is protected

`virtualenvs`, first and most importantly — asserted to have survived every run, not merely left out
of the plan. Also the `Cache` folder that contains it, `%LOCALAPPDATA%\pypoetry` above that, and
`%APPDATA%\pypoetry`, which holds `config.toml` and the `auth.toml` that can carry credentials for a
private package repository.

The environments are checked twice over: by the name `virtualenvs`, which is what stops the folder
being offered anywhere in the app, and separately by their **resolved path**. Both settings can be
pointed anywhere, so a `virtualenvs.path` inside a folder Deguffer would otherwise clear takes that
folder off the plan, with the reason shown. The path is compared at every place the folder is
reachable at, so a `virtualenvs.path` that holds the cache, sits inside a folder Deguffer recognises
or overlaps a repository cache through a `subst` letter or a second mount of the volume is seen as
surely as one named at the path it stands for.

Anything else inside the cache folder that Deguffer does not recognise is left alone, named, and
asserted to have survived the run. So is a folder in there that is a link to somewhere else.

### What it costs you

The next `poetry install` re-downloads package archives, re-fetches the metadata Poetry resolves
against, and rebuilds any wheel it had built from a source distribution.

**Your virtual environments, and everything installed into them, are untouched.** That is the whole
reason this provider works the way it does: the default location for those environments is a child
of the folder being cleaned, so a rule that reclaimed the cache by removing the folder would delete
every project's environment on the machine.

### Why Tier 1

Everything removed is a copy of something obtainable from a package repository, or rebuildable from
a source distribution, with no input from you. The rebuild cost is real for a package with C
extensions, but it is time rather than data — and the one thing in the folder that *is* data is
never removed.

---

## pipenv package cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\pipenv\pipenv\Cache`, unless `PIPENV_CACHE_DIR` moves it |
| **Method** | `pip --cache-dir <cache> cache purge` for the part in pip's format; a path deletion for `pipenv-manifests` |
| **Typical size** | Tens of MB to several GB, depending on how many projects you lock and install |

### What it is

pipenv is a dependency manager for Python projects. It keeps its own cache, apart from pip's, and
hands it to pip as pip's cache directory whenever it installs or locks. So the folder holds pip's
layout and pipenv's own:

- **`http` / `http-v2`** — the package archives and index pages pip downloaded for pipenv.
- **`wheels`** — wheels pip built for pipenv from packages that ship only as source.
- **`pipenv-manifests`** — the package index pages and package metadata pipenv's resolver has read.

The folder is `pipenv\pipenv\Cache` rather than the `pipenv\Cache` pipenv's documentation names:
pipenv asks platformdirs for it, and on Windows platformdirs puts the application's name in twice.

### What Deguffer does

It reads `PIPENV_CACHE_DIR`, and uses the default only where that is unset. It then clears the
folder by two routes:

- **pip's layout** goes through `pip --cache-dir <cache> cache purge`. pip reads the directory from
  the option and empties its own three folders in it, and nothing else in the folder.
- **`pipenv-manifests`** is removed by path. No command clears it on its own.

Where pip cannot be found, or one of pip's folders is a link to somewhere else, pip's folders are
removed by path too, and the link is left alone. A link deeper inside pip's folders stops the purge
when the clean runs, because pip would follow it, and `pipenv-manifests` is still removed.

`pipenv --clear` is never used. It deletes the whole of this folder and then the whole of pip's own
cache, which is a different row.

### What is protected

The cache folder itself, and `%LOCALAPPDATA%\pipenv` above it. Anything else inside the cache folder
that Deguffer does not recognise, such as the `pkgs` folder pipenv names to pip for downloads, is left
alone, named, and asserted to have survived the run. A `PIPENV_CACHE_DIR` that names a drive root, a
folder of your own or a temporary folder is not treated as pipenv's at all.

### What it costs you

The next `pipenv install` or `pipenv lock` re-downloads packages and index pages, and rebuilds any
wheel pip had built from source, which for a package with C extensions means compiling it again.

**Your virtual environments, Pipfiles and lock files are untouched.** pipenv keeps its environments
elsewhere, in `~\.virtualenvs` or in each project's `.venv`.

### Why Tier 1

Everything removed is a copy of something obtainable from a package index, or rebuildable from a
source distribution, with no input from you.

---

## uv package cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\uv\cache`, unless moved |
| **Method** | `uv cache clean` (the tool's own command) |
| **Typical size** | About 3.6 GB on the machine the spec was written against |

### What it is

uv is a Python package and project manager. Its cache holds the archives it downloaded and the
wheels it unpacked from them, and every environment uv creates links to or copies from those
wheels. That is why a second environment with the same dependencies costs almost nothing to make.

On Windows uv keeps only its cache under `%LOCALAPPDATA%\uv`. Everything else it owns is in the
roaming profile, and none of it is a cache:

| What | Where | Moved by |
| --- | --- | --- |
| **`tools`**: every command-line tool you installed with `uv tool install` | the state folder | `UV_TOOL_DIR` |
| **`python`**: the Python interpreters uv downloaded and manages | the state folder | `UV_PYTHON_INSTALL_DIR` |
| **`credentials`**: the passwords and tokens `uv auth login` saved, in plain text | the state folder | |
| **`uv.toml`**: your uv settings | `%APPDATA%\uv` | |

The state folder is `%APPDATA%\uv\data` where that folder exists, which is the layout of an install
from before late 2024, and `%APPDATA%\uv` itself otherwise.

### What Deguffer does

It asks `uv cache dir` where the cache is, because `UV_CACHE_DIR`, `--cache-dir` and the `cache-dir`
key in `uv.toml` can all move it. It then runs `uv cache clean`, which removes the cache directory,
and uv makes it again on the next use. Where uv gives no answer, Deguffer measures the default
location, and uv's own command still clears wherever its cache really is.

It asks `uv tool dir` and `uv python dir` in the same pass, because the variables above can move the
tools and interpreters anywhere. Where uv gives no answer, it uses the layout above.

Explore and the duplicate search use what Deguffer remembers uv said, until one of these changes: the
`uv.exe` it runs, a `uv.toml` or `pyproject.toml` in the folder Deguffer runs tools in or any folder
above it, `uv.toml` in `%APPDATA%\uv`, `%SYSTEMDRIVE%\ProgramData\uv\uv.toml`, the file
`UV_CONFIG_FILE` names, whether `%APPDATA%\uv\data` exists, and any environment variable. These are
the sources uv's [configuration guide](https://docs.astral.sh/uv/concepts/configuration-files/)
lists. The plan asks uv again on every scan, because its check of the cache against uv's own folders,
below, decides whether the clean runs at all.

If the cache is set to one of uv's own folders, or to a folder that holds one, Deguffer offers nothing
and says why: uv's clean removes the whole cache directory, so it would take the tools, interpreters,
credentials or settings with it. If the cache is set to a folder inside one of them, Deguffer offers
nothing either, because it removes nothing from those folders.

Deguffer does **not** pass `--force`. That flag tells uv to ignore its own check for a cache in use,
so Deguffer warns you when `uv` or `uvx` is running and leaves the judgement to uv.

A clean that you cancel while this command runs is left to finish. uv's cache links its entries to
one another, and nothing shows that a clean stopped part-way leaves only whole entries behind.

### What is protected

`%LOCALAPPDATA%\uv` itself, the state folder, the **`tools`** and **`python`** folders uv reports,
**`credentials`** and **`uv.toml`**. Deguffer asserts that each survived the run. Where Windows will not
say whether `%APPDATA%\uv\data` exists, Deguffer protects both possible state folders.

In Explore, Deguffer refuses everything in `%LOCALAPPDATA%\uv` except `cache`, all of `%APPDATA%\uv`,
and the tool and interpreter folders uv reports wherever they are. Removing any of them would
uninstall every tool you installed with uv and every interpreter it manages, and break every virtual
environment built on one of those interpreters.

### What it costs you

The next `uv sync`, `uv pip install` or `uvx` run downloads and unpacks its packages again. Your
existing virtual environments, the tools you installed and the interpreters uv manages are
untouched.

### Why Tier 1

Everything removed came from a package index, or was built from something that did, and uv fetches
it again on demand. What uv keeps that is not regenerable on demand is in other folders, and they are
never a candidate.

---

## Cargo crate cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.cargo`, or wherever `CARGO_HOME` points |
| **Method** | Delete `registry\cache`, `registry\src` and `git\checkouts` |
| **Typical size** | 2.16 GB of a 2.76 GB home measured on a machine that builds GPUI applications; reported to reach 50 GB on a working Rust machine |

### What it is

Cargo is Rust's package manager, and everything it downloads for every project on the machine lands
in one shared home. Five directories inside it matter, and they come in pairs of *original* and
*derived*:

- **`registry\cache`** — the `.crate` archives exactly as crates.io served them.
- **`registry\src`** — those archives unpacked, which is what the compiler actually reads.
- **`registry\index`** — the metadata for every published crate, used to resolve versions.
- **`git\db`** — a bare clone of each dependency you pulled straight from a git repository.
- **`git\checkouts`** — a working copy of one revision, checked out from that clone.

`registry\src` is unpacked from `registry\cache`, and `git\checkouts` is checked out from `git\db`.
That relationship is the whole design of what Deguffer removes.

### What Deguffer does

It removes the two derived directories and the archives: `registry\cache`, `registry\src` and
`git\checkouts`. It resolves the home through `CARGO_HOME` before falling back to the default, and
if that variable holds a relative path it offers nothing, because Cargo would resolve it against a
working directory Deguffer is not. It also offers nothing if the variable names the root of a drive,
your profile, one of your own folders such as Documents, or a folder that holds a temporary folder or
a Windows folder: names such as `registry` and `git` are too common to prove that such a folder
belongs to Cargo. Explore still refuses Cargo's configuration files, `bin`, `registry` and `git` in a
folder Deguffer declines, because Cargo writes them there anyway. Where the variable moved the home,
Explore still refuses the `credentials.toml` in the `.cargo` left in your profile. If the home turns out to be a link to somewhere else — a common
way to move Cargo off the system drive — Deguffer says so and leaves it alone, because nothing on
the far side of a link has been classified.

Cargo has no eviction command to call. Its garbage collector is still unstable and reachable only
through a nightly toolchain, and `cargo clean` is a different thing entirely — it empties one
project's `target` directory and never touches the shared home.

### What is protected

**`credentials.toml`**, which holds the registry tokens `cargo login` wrote, and **`config.toml`**,
which is your Cargo configuration and may name private registries. Both sit in the same folder as
the caches. Deguffer asserts both survived the run, along with the home itself.

**`bin`** is left alone. It holds every binary you installed with `cargo install` or rustup, it is
normally on your `PATH`, and nothing re-creates what is in it.

Two more are left alone deliberately, and both are the *originals* the removed directories were
derived from:

- **`git\db`** is the only copy of a git dependency's history on your machine. The checkout beside
  it is rebuilt from it with no network at all, and it can only be fetched again while the remote
  repository still exists, is still reachable, and still carries the revision your lock file names.
- **`registry\index`** can be fetched again, but it is what lets a build resolve versions offline,
  and it is small next to the archives. The reclaim is not worth the cost.

Anything else in the home, at any of the three levels Deguffer looks at, stays in Tier 4 and is
reported as left alone.

### What it costs you

The next `cargo build` downloads the crate archives it needs again and unpacks them, so it spends
longer fetching before it compiles. Nothing has to be re-configured and no command has to be run.

Your git dependencies do not need re-cloning, because their clones stay.

### Why Tier 1

Everything removed comes back on its own the next time Cargo needs it. Cargo's own documentation
draws the same line when it says which parts of the home are worth carrying between CI runs:
`registry\index`, `registry\cache` and `git\db` are, and `registry\src` and `git\checkouts` are not,
precisely because those two are re-derived locally.

The uncomfortable half of the tier is the git clones, and the answer was to *not remove them* rather
than to argue the tier. "Regenerable" is a claim about somebody else's server still being there,
and for a git remote that claim is often false. Splitting the two halves is possible here because
the split runs along a directory boundary, so it was split.

---

## Gradle build cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.gradle`, or wherever `GRADLE_USER_HOME` points |
| **Method** | Delete `caches` and `wrapper` |
| **Typical size** | About 7 GB on the machine the spec was written against |

### What it is

Gradle is the build tool behind Android and many Java and Kotlin projects. Every project on the
machine shares one Gradle user home. It holds the dependencies Gradle downloaded and the outputs of
tasks it already ran, in `caches`, and the Gradle distributions each project's wrapper pins, in
`wrapper`. The same folder holds your Gradle configuration.

### What Deguffer does

It removes `caches` and `wrapper`, and never the folder that holds them. Gradle has no eviction
command to call, so this is the path-based case.

It resolves the home through `GRADLE_USER_HOME` before it falls back to the default, because
developers set that variable to move the cache off the system drive. It offers nothing if the
variable holds a relative path, because Gradle would resolve it against a working directory Deguffer
is not. It also offers nothing if the variable names the root of a drive, your profile, one of your
own folders such as Documents, or a folder that holds a temporary folder or a Windows folder. The
names `caches` and `wrapper` are too common to prove that such a folder belongs to Gradle. If the
home is a link to somewhere else, Deguffer says so and leaves it alone.

### What is protected

**`gradle.properties`** can hold signing keys and repository credentials, and it sits in the same
folder as the caches. Deguffer asserts that it survived the run, along with the init scripts
Gradle runs before every build (**`init.d`**, **`init.gradle`** and **`init.gradle.kts`**),
**`gradle.encrypted.properties`** and the home itself. Every other folder in the home stays in Tier 4,
is reported as left alone, and is asserted to have survived the run. That includes `jdks`, `native` and
`daemon` where they exist, which sit beside the two targets.

In Explore, Deguffer refuses everything in the home except `caches` and `wrapper`. Where
`GRADLE_USER_HOME` moved the home, it refuses the same things in the `.gradle` left in your profile
too, because a `gradle.properties` written before the move is still there. Where Deguffer declines
the folder the variable names, Gradle still writes its configuration there, so Explore refuses
that configuration in that folder and nothing else.

### What it costs you

The next build downloads its dependencies and the wrapper distribution again, and re-runs the tasks
it can no longer find outputs for. That build is slower once. Nothing has to be re-configured.

### Why Tier 1

Everything removed comes back on its own the next time Gradle needs it, from the repositories and
the distribution server a project already names.

---

## Coursier artefact cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Coursier\Cache\v1`, or wherever `COURSIER_CACHE` points |
| **Method** | Delete `https` and `http` inside it |
| **Typical size** | Several GB on a machine with Scala or Java projects on it |

### What it is

Coursier fetches the dependencies of sbt, Scala CLI, Mill and Metals, and every one of those tools on
the machine shares its cache. It files each download under its address, so the cache holds one folder
per scheme, `https` and `http`, with the repository's host and path below each. Nothing prunes it.

### What Deguffer does

It removes `https` and `http`, and never the cache folder that holds them. Coursier has no command
that clears its cache, so this is the path-based case. Anything else in the cache stays in Tier 4.

It reads `COURSIER_CACHE` before it falls back to the default, and that variable names the cache
folder itself. It offers nothing if the variable holds a relative path, or names the root of a drive,
your profile, one of your own folders, or a folder that holds a temporary folder or a Windows folder.
If the cache is a link to somewhere else, Deguffer says so and leaves it alone. Coursier also reads
a `coursier.cache` Java property, which is set on one command's line and recorded nowhere Deguffer
can read. A cache moved only by that is not found, so the failure is a smaller reclaim, never a
wrong target.

### What is protected

The cache folder sits beside folders that are not downloads, and each is asserted to have survived
the run:

- **`arc`** is Coursier's archive cache. Since Coursier 2.1, `cs java` and `cs setup` extract every
  Java runtime they install into it, and `JAVA_HOME` then points there. Deleting it uninstalls Java.
- **`jvm`** is where older Coursier releases installed those runtimes.
- **`digest`** holds container image layers, and the ones `cs docker build` made exist nowhere else.
- **`priv`** holds image layers unpacked with elevated rights, which a running container is built on.

Each of these has its own variable (`COURSIER_ARCHIVE_CACHE`, `COURSIER_JVM_CACHE`,
`COURSIER_DIGEST_BASED_CACHE` and `COURSIER_PRIVILEDGED_ARCHIVE_CACHE`), and Deguffer protects each
wherever its variable puts it. Where a variable puts one of them inside `https` or `http`, or puts the
cache inside one of them, Deguffer offers nothing in the overlap. It compares the folders at every
path they are reachable at, so a `subst` letter or a second mount does not hide an overlap.

In Explore, Deguffer refuses everything in `%LOCALAPPDATA%\Coursier` except the downloads, which
includes the applications `cs install` put on your path in `data`, and it refuses a download folder
that overlaps a kept folder, as the plan does. It also refuses a kept folder that a variable moved.
Where that is a folder Deguffer would not treat as Coursier's, such as your Documents, it refuses only
the `https` and `http` folders Coursier extracts into there, and leaves the rest of the folder to you.
A duplicate search treats only the download folders the plan would remove as cleaned.

### What it costs you

The next build downloads the dependencies it needs again. That build is slower once, and cannot run
offline. The Java runtimes and the installed applications keep working.

### Why Tier 1

Everything removed was downloaded from a repository a build names, and Coursier reads a `file:`
repository where it is rather than copying it, so nothing in the cache was built on this machine.
It is researched rather than observed, so it is not pre-selected.

---

## Ivy dependency cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.ivy2\cache` |
| **Method** | Delete `cache` |
| **Typical size** | Hundreds of MB to a few GB where sbt before 1.3 or Ant builds were used |

### What it is

Apache Ivy resolves dependencies for sbt before 1.3, Ant builds and older Scala tools, and keeps a
copy of each in a cache every project shares. sbt 1.3 and later resolve through Coursier instead, so
on a current machine this folder is often what an older toolchain left behind.

### What Deguffer does

It removes `cache`, and never `.ivy2` itself. Ivy has no command that clears its cache. Only Java
properties (`sbt.ivy.home`, `ivy.home`) move the folder, and those are set per command, so Deguffer
reads the default only. If `.ivy2` is a link to somewhere else, Deguffer says so and leaves it alone.

### What is protected

**`local`** is where `publishLocal` publishes what you built on this computer, and it exists on no
remote. It sits beside the cache, and Deguffer names it Tier 4 and asserts it survived. So is
**`.credentials`**, the repository login sbt's documentation puts in the same folder, and the folder
itself. Every other folder in `.ivy2` stays in Tier 4. In Explore, Deguffer refuses everything in
`.ivy2` except `cache`.

### What it costs you

The next build that resolves through Ivy downloads its dependencies again. What you published
locally keeps resolving.

### Why Tier 1

This is Maven's finding laid out differently. Maven's local repository mixes downloads and local
installs in one tree, so it is Tier 2. Ivy keeps the two in separate folders, so the cache alone
can be offered at Tier 1.

---

## Go build and module caches

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | Whatever `go env GOCACHE` and `go env GOMODCACHE` report |
| **Method** | `go clean -cache` and `go clean -modcache` (the tool's own commands) |
| **Typical size** | Several GB each on a machine building regularly |

### What it is

Go keeps two separate caches, and they hold different kinds of thing:

- **The build cache** holds compiled packages and test results, keyed by content. It is what makes a
  second `go build` fast.
- **The module cache** holds the source of every module version any project on the machine has
  depended on, extracted and read-only.

### What Deguffer does

It asks Go where both are, and clears each with the command Go ships for it. Deguffer deletes no
path here at all.

That matters more than usual for the module cache. Go marks every extracted file read-only so that a
build cannot modify a dependency in place, and a cleaner that deleted the path would be refused file
by file — reclaiming nothing while reporting that it had finished. `go clean -modcache` is what
knows how to take the cache apart.

Each location is a separate row you can tick on its own, so you can clear the build cache and keep
the downloaded modules, or the other way round.

Deguffer remembers where Go said its folders are until one of these changes, and then asks again: the
`go.exe` it runs, the file `go env -w` writes, `go.env` and `VERSION` in Go's own folder, a `go.mod` or
`go.work` in the folder Deguffer runs tools in or any folder above it, and any environment variable.
Go names its settings file, its own folder and the `go.work` in use in the same answer
([Go's environment](https://pkg.go.dev/cmd/go#hdr-Environment_variables)). An answer that leaves out a
cache or Go's own folder is used for that scan and never remembered.

### What is protected

The Go workspace, `GOPATH\bin` and `GOPATH\src`. The module cache is `pkg\mod` *inside* the
workspace by default, so what the command empties has the binaries you installed with `go install`
and your own source as its siblings. Deguffer asserts all three survived.

### What it costs you

The next `go build` downloads the modules it needs again and recompiles every package from source,
so it takes noticeably longer once and then behaves exactly as before. Your own code and the Go
toolchain are untouched.

**One caveat is worth knowing.** A module from a private host — anything matching `GOPRIVATE`, or
behind a proxy that happens to be down — comes back only while that host is available. Nothing on
disk distinguishes those entries from public ones, so Deguffer states the caveat rather than
pretending to sort them.

### Why Tier 1

Both caches refill themselves the next time Go needs them, with no command from you and nothing to
re-configure. The private-module caveat is a reason to say so plainly, not a reason to treat a
regular Go build as a risk.

---

## Zig build cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\zig`, or wherever `ZIG_GLOBAL_CACHE_DIR` points |
| **Method** | Delete `h` and `o` together, the records first, and `z`, `b` and `tmp` on their own |
| **Typical size** | Unbounded: one reported cache held about 45 copies of a single dependency |

### What it is

Every Zig build on the machine shares one global cache, and Zig never removes anything from it. Each
dependency version and each build configuration adds another copy. Six directories sit in it:

- **`o`**: what Zig built. This is the language runtime and the C libraries for each target, and
  programs built outside a project.
- **`h`**: Zig's records of which inputs produced each output in `o`.
- **`z`**: source files Zig has already parsed, kept in its own intermediate form.
- **`b`**: generated files that describe each build's target.
- **`tmp`**: scratch space Zig builds and downloads in before it moves the result into place.
- **`p`**: packages Zig fetched for projects.

A project's own `.zig-cache` and `zig-pkg` folders are inside your source tree. They are not part of
this row.

### What Deguffer does

It removes `o`, `h`, `z`, `b` and `tmp`. Zig has no command that clears its cache, so Deguffer
deletes the paths.

**`o` and `h` are one item, and `h` goes first.** A record in `h` names an output in `o` by its path
and trusts that the file is still there. If `o` went without `h`, every build that found one of
those records would fail on a missing file until somebody cleared the whole cache by hand. So:

- Deguffer removes `o` only after the whole of `h` is gone. If Windows keeps part of `h`, `o` stays.
- The pair stays if a Zig build is running when the clean reaches it, because the build could
  write a new record during the clean.
- If you asked Deguffer to leave recently changed files alone and anything in the pair is recent,
  the pair stays whole. A recent record could name an older output.
- Explore can remove `h`, `z`, `b` or `tmp` on its own, but never `o`.

Deguffer resolves the cache through `ZIG_GLOBAL_CACHE_DIR` before it falls back to the default. It
offers nothing if that variable holds a relative path, is the root of a drive, or holds your profile,
a temporary folder or a Windows folder. Names such as `tmp` are too short to prove that a folder
belongs to Zig. If the cache folder is a link to somewhere else, Deguffer says so and leaves it alone.

### What is protected

**`p`** is left alone. For some packages it is the only copy on your machine. A package fetched from
a web address comes back only while that address still serves it, and one fetched from a local file
is lost once that file is. Launchers such as anyzig also run whole Zig compilers from `p`. Deguffer
asserts that `p` and the cache folder itself survived the run. Anything else in the folder stays in
Tier 4 and is reported as left alone.

### What it costs you

The next Zig build compiles the language runtime and any C libraries it links again, and parses its
source again, so it takes longer once. Your projects, the packages Zig fetched and the Zig compiler
itself are untouched.

### Why Tier 1

Everything removed is compiled from source that is still on your disk, and Zig compiles it again
the next time a build needs it. Keeping `p` is what makes that true: the one directory whose content
could depend on somebody else's server is the one Deguffer does not touch.

---

## Deno cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\deno`, or `DENO_DIR`, or `deno` inside `XDG_CACHE_HOME` |
| **Method** | Delete each child Deno defines as derived, by path. Never `deno clean` |
| **Typical size** | Grows with every module and npm package a Deno program imports |

### What it is

Deno keeps one folder for everything it downloads or works out. Deno's own source
([`deno_dir.rs`](https://github.com/denoland/deno/blob/main/libs/resolver/cache/deno_dir.rs))
defines what is in it:

- **`remote`** and **`npm`**: modules and npm packages downloaded for the programs you ran.
- **`gen`**: Deno's compiled output for the TypeScript it ran.
- **`registries`**: what the language server read from module registries for completions.
- **`dl`**: releases that `deno upgrade` and `deno compile` downloaded.
- **Seven databases** (`dep_analysis_cache_v2`, `fast_check_cache_v2`, `node_analysis_cache_v2`,
  `check_cache_v2`, `v8_code_cache_v2`, `lint_incremental_cache_v2`, `fmt_incremental_cache_v2`),
  each with the `-wal` and `-shm` files SQLite keeps beside it, since Deno opens them in WAL mode.
- **`latest.txt`**: when Deno last checked for a new release.
- **`location_data`**: what Deno programs saved. Each program's `localStorage`, its default
  `Deno.openKv()` database and what it stored with the Cache API are in here.
- **`deno_history.txt`**: what you typed into Deno's interactive shell.

Deno finds the folder through `DENO_DIR`, then `XDG_CACHE_HOME` (Deno honours that on Windows
too), then `%LOCALAPPDATA%\deno`, the default Deno's
[installation page](https://docs.deno.com/runtime/getting_started/installation/) states.

### What Deguffer does

It removes `remote`, `npm`, `gen`, `registries`, `dl`, the seven databases with their `-wal` and
`-shm` files, and `latest.txt`, one item each, by path.

**It does not use `deno clean`.** That command deletes the whole folder
([`clean.rs`](https://github.com/denoland/deno/blob/main/cli/tools/clean.rs)), and with it
`location_data` and your REPL history. Its `--except` form keeps the files at the top level but
still deletes the folders inside `location_data`. A tool's own command is the first choice
everywhere else in Deguffer, and this is the recorded exception, because here the command destroys
your data.

Deno holds its databases open while it runs, and its language server runs for as long as your
editor does. If Deno is running, the plan says so, and each item is checked again just before it
is removed: while Deno runs, nothing is removed.

Deguffer offers nothing if `DENO_DIR` or `XDG_CACHE_HOME` holds a relative path, because Deno joins
that to its own working directory. For `XDG_CACHE_HOME` it examines only the `deno` folder inside,
because a cache home is often a folder in your profile that other tools share. If Deno's folder is a
link to somewhere else, Deguffer says so and leaves it alone.

### What is protected

**`location_data`** and **`deno_history.txt`** are named survivors, and Deguffer asserts that both
survived. Nothing downloads them again. Everything else in the folder is Tier 4 and is reported as
left alone, including folders other Deno tools write (`node_compat_bin`, `tsc`, `task_cache_v1`
and others) and a database at a version Deno no longer reads.

### What it costs you

The next Deno program you run downloads what it imports again and type-checks from scratch, so it
starts more slowly once. A program that imports from an address that no longer serves the module
fails until the import is changed, as it would on any new machine.

### Why Tier 1

Everything removed is a download from a registry or an address that still serves it, or something
Deno works out again from your source. What Deno programs saved is the one part with no other copy,
and it is the part Deguffer leaves.

---

## Electron download cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\electron\Cache`, or wherever `electron_config_cache` points |
| **Method** | Delete each cached download folder, by path |
| **Typical size** | One zip for each Electron version, platform and architecture installed: 150.9 MB for Electron 45 on 64-bit Windows |

### What it is

Each time a project installs Electron, Electron's downloader keeps the zip it fetched, so the next
project that installs the same version does not download it again. Nothing ever removes one.

Each download is in a folder of its own, named by the SHA-256 of the address it came from
([`Cache.ts`](https://github.com/electron/get/blob/main/src/Cache.ts)): 64 lowercase hexadecimal
characters, such as `523ee27feac8b931299c79e78b7ca4f365aa3f7069fff666cae93c7fb9ff2fee` for
Electron 15.3.1. The cache sits in `%LOCALAPPDATA%\electron\Cache`, and the `electron_config_cache`
environment variable moves it
([installation](https://github.com/electron/electron/blob/main/docs/tutorial/installation.md)).

### What Deguffer does

It removes each folder named that way, whole, and lists it by the zip's name, which says the
version. Electron has no command that clears the cache, so Deguffer deletes the paths.

Deguffer offers nothing if `electron_config_cache` holds a relative path, is the root of a drive,
or holds your profile, a temporary folder or a Windows folder. If the cache folder is a link to
somewhere else, Deguffer says so and leaves it alone.

### What is protected

Everything that is not a folder with that name. Older downloaders left other layouts in the same
folder: zips directly in it, folders named after the whole address, checksum files and interrupted
`tmp-` downloads. Deguffer leaves them, and asserts that they and the cache folder itself survived.

### What it costs you

The next time a project installs one of these versions from scratch, it downloads it again.
Projects already installed keep working, because each has its own unpacked copy in its
`node_modules`.

### Why Tier 1

Every download comes from Electron's releases, and the downloader fetches it again by itself when a
project needs it.

---

## TypeScript typings cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Microsoft\TypeScript\<version>` |
| **Method** | Delete each version folder, by path |
| **Typical size** | Tens of megabytes for each TypeScript version an editor has run |

### What it is

When an editor opens a JavaScript project, TypeScript's language service downloads type
declarations for the libraries the project uses, so the editor can offer completions. It keeps them
in one folder per TypeScript version, named by its major and minor version, such as `6.0`, and
never removes a folder. TypeScript's own source puts the folder there
(`getGlobalTypingsCacheLocation` in `src/tsserver/nodeServer.ts`), and nothing moves it.

Each version folder is a small npm project: TypeScript's installer runs `npm install` in it for each
`@types` package a project needs.

### What Deguffer does

It removes each folder named by a version, whole. TypeScript has no command that clears the cache,
so Deguffer deletes the paths.

**A version in use is left alone.** No program is called `tsserver`: VS Code runs the language
service inside its own program, other editors run it under Node, and TypeScript 7 runs as `tsc`. So
Deguffer does not look for a name. It looks for a program working inside a version folder, as the
installer's npm does while it downloads, or holding a file in it open, and leaves that version.

If `%LOCALAPPDATA%\Microsoft` or the cache folder is a link to somewhere else, Deguffer says so and
leaves it alone.

### What is protected

Everything in the folder that is not named by a version, and the folder itself. Deguffer asserts
that they survived.

### What it costs you

The next time an editor opens a JavaScript project with one of these versions, it downloads the
declarations that project needs again, so completions for its libraries take a moment longer to
appear once. Your projects and their own packages are untouched.

### Why Tier 1

Every file is a download from the npm registry, and TypeScript fetches it again by itself when a
project needs it.

---

## Nx task caches

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.nx\<id>\cache`, one for each workspace, and `.nx\cache` in each Nx workspace inside your source folders |
| **Method** | Delete the `cache` folder, by path, as `nx reset --onlyCache` does, only where every Nx that reads its index treats a missing entry as a miss |
| **Typical size** | Up to a tenth of the disk for each workspace, which is the cap Nx sets unless `maxCacheSize` says otherwise. Not measured: no Nx workspace was on the surveyed machine |

### What it is

Nx, the JavaScript monorepo build system, keeps the outputs and terminal logs of every task it runs,
so that a task whose inputs have not changed is restored rather than run again. Each entry is a
folder named by the task's hash, beside a `terminalOutputs` folder holding each task's log. A
SQLite database beside the cache, its index, names each entry.

Everything here was read from Nx's source, at versions 18 to 24.0.3
(`packages/nx/src/utils/cache-directory.ts`, `packages/nx/src/native/cache/cache.rs`,
`packages/nx/src/native/db/mod.rs`, `packages/nx/src/command-line/reset/reset.ts`).

- **Nx 17 to 23.1** keep the cache in `.nx\cache` in the workspace, and from Nx 19 the index in
  `.nx\workspace-data`.
- **From Nx 23.2** a workspace with a git remote or an Nx Cloud id keeps its cache in
  `%USERPROFILE%\.nx\<id>\cache`, and its index in `<id>\databases`, shared by every checkout of
  the workspace. `<id>` is the first 16 hexadecimal characters of a SHA-256 hash of that identity,
  so it cannot be traced back to a workspace. A workspace without an identity, or one that sets
  `cacheDirectory` or `NX_CACHE_DIRECTORY`, keeps using its own folder, and a workspace that moved
  keeps the `.nx\cache` it had.

Nx trims a cache to its cap only when that workspace runs. The cache of a workspace that has been
deleted is never trimmed again, and that is most of what this row is for.

### What Deguffer does

**It deletes the `cache` folder, and nothing beside it.** That is the folder `nx reset --onlyCache`
removes, and Nx makes it again at its next run. In the profile, `.nx` and each workspace's folder
stay, and so do `databases` and anything else in them. In a workspace, `.nx` stays, with
`workspace-data` and the Nx wrapper's `nxw.js` and `installation`, which a workspace commits.

**A cache is recognised by what Nx makes in it, not by its name.** The folder must hold the
`terminalOutputs` folder Nx creates in every cache it opens. In the profile, the workspace's folder
must be named by 16 lower-case hexadecimal characters, as Nx names it. In a workspace, `.nx` must sit
beside an `nx.json`. A cache that git tracks a file in is somebody's fixture and is left alone.

**The index is read where Nx keeps it.** A workspace's index moves where `NX_WORKSPACE_DATA_DIRECTORY`
or, failing that, `NX_PROJECT_GRAPH_CACHE_DIRECTORY` says, resolved against the workspace when it is
relative, and Deguffer reads it there. A variable set only inside one terminal is invisible to
Deguffer, so a workspace whose `.nx\workspace-data` is not there keeps its cache: the index may be
somewhere else. A shared index never moves away from its cache.

**A cache that an older Nx indexes is left alone.** Nx 19 to 23.2 trust the index: when a task's
entry folder is gone, they still report the task as restored from the cache, copy nothing back, and
the build goes on without the task's outputs. Nx's own `nx reset --onlyCache` leaves that state in
those versions too. Nx 23.3.0 added the check that treats such an entry as a miss. Each version
names its database after its schema: Nx 19 to 22 write `<machine>.db`, 23.0 to 23.2 write
`<machine>-v3.db`, and 23.3.0 onwards write `-v4.db` or later. So Deguffer offers a cache only where
every database beside it is `-v4` or later, or where there is no database at all, and says
otherwise to run `nx reset` in the workspace, which clears the cache and its index together. It
reads the databases again when you press Clean, because an older checkout of the same workspace can
write one in between and hold nothing open after.

**§5.1 was asked, and the answer is the path.** `nx reset --onlyCache` runs only inside a workspace,
with that workspace's Nx installed, and a cache in the profile names no workspace to run it in. Where
it could run, under Nx 23.2 or earlier it leaves the broken state above.

**A cache Nx is using is left alone.** Nx holds the index open while it runs a task, and its daemon
holds it for as long as it runs. Deguffer asks Windows whether anything holds the database or its
journal files, and for a workspace whether a program is working in the workspace. It asks again
when you press Clean, and Explore refuses a cache that is held back.

### What is protected

`%USERPROFILE%\.nx`, each workspace's folder in it and everything in that folder except `cache`,
and every folder in `.nx` not named as Nx names a workspace's. In a workspace: the workspace folder,
`nx.json`, `.nx` and everything in it except `cache`. Every cache left alone, with the reason.
Deguffer asserts that they survived.

### What it costs you

The next Nx run in each workspace runs its tasks again rather than restoring them, so it takes longer
once. The task history in the index stays. A workspace that uses Nx Cloud's remote cache restores
from there instead.

### Why Tier 1

Every entry is the output of a task Nx can run again from the workspace's source, and Nx 23.3 and
later run it again by themselves when the entry is missing. Where that cannot be shown, the cache is
not offered.

---

## ccache compiler cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | Wherever ccache reports. By default `%USERPROFILE%\.ccache` if it exists, otherwise `%LOCALAPPDATA%\ccache`. `CCACHE_DIR` moves it |
| **Method** | `ccache --clear` |
| **Typical size** | Up to its size limit, 5 GiB unless it is set otherwise, and it stays there once full |

### What it is

ccache sits in front of a C or C++ compiler and keeps the output of every compile it has seen, so a
file that has not changed is never compiled twice. It removes old entries only when the cache reaches
its size limit, so a machine that has filled it keeps it at that size.

### What Deguffer does

It runs ccache's own `ccache --clear`. Deguffer asks ccache where its cache is with
`ccache --get-config cache_dir`, because the environment, either configuration file and the older
`.ccache` folder can all move it. The clear empties whichever folder those settings name, so
Deguffer offers nothing if ccache does not say, as a ccache older than 4.0 does not.

It does not run the clear where ccache is set to keep its cache in a folder that is not ccache's
own, such as the root of a drive, your profile, a temporary folder or a Windows folder, or where
ccache answers with something other than a full Windows path, as an MSYS2 or Cygwin ccache does.
ccache would clear that folder, so Deguffer says so and leaves it alone.

Explore and the duplicate search use what Deguffer remembers ccache said, until one of these changes:
the `ccache.exe` it runs, whether `%USERPROFILE%\.ccache` exists, any environment variable, or a
`ccache.conf` that ccache can read. Those are the ones in the cache folder, in
`%ALLUSERSPROFILE%\ccache`, `%LOCALAPPDATA%\ccache`, `%APPDATA%\ccache` and `%USERPROFILE%\.ccache`, in
the folder `CCACHE_DIR` names, and in the folder Deguffer runs tools in or any folder above it, and the
file `CCACHE_CONFIGPATH` names ([ccache's configuration](https://ccache.dev/manual/latest.html#_configuration)). The
plan asks ccache again on every scan, because its check of the folder decides whether the clear runs.

### What is protected

**`ccache.conf`** can sit inside the cache folder. It always does where `CCACHE_DIR` moves the
cache. It holds your size limit, your compiler settings and your hashing rules. `ccache --clear`
removes the cached files and keeps that file, while deleting the folder would reset ccache. Deguffer
asserts that the configuration file and the cache folder survived the run.

### What it costs you

The next build that compiles through ccache compiles everything again, so it takes longer once.
ccache's settings and your projects are untouched.

### Why Tier 1

Everything removed is compiler output from source that is still on your disk, and ccache stores it
again the next time a build compiles it.

---

## sccache compiler cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Mozilla\sccache\cache`, or wherever `SCCACHE_DIR` points |
| **Method** | Stop sccache's server with `sccache --stop-server`, then delete the cached entries |
| **Typical size** | Up to its size limit, 10 GiB unless it is set otherwise, and it stays there once full |

### What it is

sccache does for Rust, C and C++ what ccache does for C and C++: it keeps the output of every compile
it has seen. Its cache is split into sixteen folders named `0` to `f`, by the first character of each
entry's hash, and a `preprocessor` folder that records what the preprocessor produced for each source
file.

### What Deguffer does

sccache has no command that empties its cache, so Deguffer deletes the sixteen folders and
`preprocessor`. Anything else in the cache folder stays in Tier 4.

**The server is stopped first.** Compiles go through a background server that keeps the cache's
index in memory, so files removed under it would leave the server counting entries that are gone.
If the server is running when the clean reaches the cache, Deguffer runs `sccache --stop-server`
once and waits a few seconds for the server to exit. If it is still running after that, perhaps
because a build started it again, Deguffer leaves the cache alone and says why. If sccache is not on
your PATH, Deguffer cannot stop the server, and it leaves the cache alone while the server runs.

Deguffer resolves the cache through `SCCACHE_DIR` before it falls back to the default. It offers
nothing if that variable holds a relative path, is the root of a drive, or holds your profile, a
temporary folder or a Windows folder. A one-character folder name proves nothing about whose folder
it is. If the cache folder is a link to somewhere else, Deguffer says so and leaves it alone.

### What is protected

sccache keeps its settings in a different folder, `%APPDATA%\Mozilla\sccache\config`, which Deguffer
never reaches. Deguffer asserts that the cache folder itself, and anything in it that it did not
recognise, survived the run.

### What it costs you

The next build that compiles through sccache compiles everything again, so it takes longer once. If
the server was running, the next compile starts it again. Your projects and sccache's settings are
untouched.

### Why Tier 1

Everything removed is compiler output from source that is still on your disk, and sccache stores it
again the next time a build compiles it.

---

## Debugger symbol caches

Two rows, one for each tier: **Debugger symbol cache** is **Tier 1 — rebuilds itself**,
pre-selected, and **Debugger symbol cache, other servers** is **Tier 2 — costly to rebuild**,
offered but not pre-selected.

| | |
| --- | --- |
| **Location** | Every store `_NT_SYMBOL_PATH` and `_NT_ALT_SYMBOL_PATH` name; `<DBGHELP_HOMEDIR>\sym`; WinDbg's own `%PROGRAMDATA%\Dbg\sym`; Visual Studio's symbol cache, `%TEMP%\SymbolCache` unless a Visual Studio 2026 instance's settings move it |
| **Method** | Delete each downloaded file's folder in the store, whole |
| **Typical size** | 183 MB in WinDbg's store on one workstation; several gigabytes on a machine that debugs regularly |

### What it is

A debugger needs a symbol file for every program and Windows file it looks at. It downloads each one
from a symbol server, Microsoft's or another, and keeps a copy in a local *downstream store* so it
never downloads it twice. WinDbg's store also holds copies of the Windows files themselves. Nothing
removes old copies, so a store grows with every Windows update and every build debugged, and after an
update most of it is for files the machine no longer has.

### What Deguffer does

It finds the stores where the debuggers are told to keep them:

- each downstream store in `_NT_SYMBOL_PATH` and `_NT_ALT_SYMBOL_PATH`, which every Microsoft debugger
  reads and which override Visual Studio's own setting: every store left of the last in a `srv*` or
  `symsrv*` chain, and every `cache*` folder;
- the `sym` folder of `DBGHELP_HOMEDIR`, the default store wherever that variable is set. Where it is
  not, the default store depends on which debugger reads the path, and Deguffer does not guess;
- WinDbg's own store, `%PROGRAMDATA%\Dbg\sym`;
- Visual Studio's "Cache symbols in this directory", read from `debugging.symbols.location.cachePath`
  in each Visual Studio 2026 instance's `settings.json`, and its default folder in the temporary
  folder. An older Visual Studio has no `settings.json`, and nothing documents where it keeps the
  setting, so only its default folder is looked in, and the plan says so.

A folder is left alone, with a note, where it is not a full path, is on a network share that other
computers' debuggers may be reading, is a folder Deguffer never treats as one tool's own (a drive
root, your profile, or a folder holding a temporary folder), or is one the symbol path also reads as
a store of its own.

In each store Deguffer removes only a folder shaped like a downloaded copy: a folder named for a file,
with an extension, whose folders are all hexadecimal index names, each holding only that file, its
compressed form (`ntdll.pd_`) or a `file.ptr` pointer. In a store with `index2.txt`, each such folder
must sit under the first two letters of its name. Nothing is removed from a store while a debugger
that writes to it is running (`windbg`, `DbgX.Shell`, `EngHost`, `cdb`, `kd` or `ntsd` for WinDbg's,
`devenv` for Visual Studio's, and any of them for a store the symbol path names), and the clean asks
again before it removes each folder.

Microsoft's trimming tool, AgeStore, is not used. It ships only with Debugging Tools for Windows,
asks for confirmation on standard input, refuses to run where NTFS does not record when a file was
last read, and deletes the store itself once it is empty. No debugger reports where its store is.

### What is protected

The store itself, its markers (`pingme.txt`, `index2.txt` and `wantsptr.txt`), the two-letter folders
of a two-level store, links, and anything else in the store that is not shaped like a downloaded copy.
Deguffer asserts that each of them survived the run.

**A store holding `000Admin` is left alone whole.** SymStore makes that folder when it builds a store,
so the store is somebody's own symbol store rather than a cache, and a symbol in it may be the only
copy there is.

Visual Studio's default store is in the temporary folder, where the *Temporary files* row would take
its contents by age. The symbol rows claim the whole store instead, so it is offered once, by what it
is, and the temporary-files row leaves it alone.

### What it costs you

The next time a debugger needs a symbol file, it downloads it again, so loading symbols takes longer
once. Your symbol path and debugger settings are untouched.

### Why two tiers

Microsoft says of a downstream store that "you can delete this directory at any time to save disk
space". A store that only Microsoft's public servers fill, `msdl.microsoft.com` and NuGet.org's
`symbols.nuget.org`, is **Tier 1**, because those servers keep every symbol they publish.

A store that any other server, share or folder fills is **Tier 2**: a company's own symbol server may
no longer keep an old build's symbols, and then the copy on this machine is the last one. WinDbg's and
Visual Studio's own stores are Tier 2 as well, because both keep their list of servers where Deguffer
cannot read it, though both use only Microsoft's unless they are told otherwise. A folder two settings
name is one store, on the Tier 2 row if either needs it.

Sources:

- Microsoft, advanced SymSrv use, including "Deleting the cache":
  <https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/advanced-symsrv-use>
- Microsoft, symbol path syntax: <https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/symbol-path>
- Microsoft, the symbol store folder tree:
  <https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/symbol-store-folder-tree>
- Microsoft, using SymStore (`000Admin`, `file.ptr`): <https://learn.microsoft.com/en-us/windows/win32/debug/using-symstore>
- Microsoft, AgeStore: <https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/agestore>
- Microsoft, Visual Studio symbol settings:
  <https://learn.microsoft.com/en-us/visualstudio/debugger/specify-symbol-dot-pdb-and-source-files-in-the-visual-studio-debugger>
- WinDbg's `%PROGRAMDATA%\Dbg\sym` and Visual Studio 2026's `settings.json` key are observed, not
  documented. The WinDbg store is also named in a 2014 Microsoft field engineer's post:
  <https://learn.microsoft.com/en-us/archive/blogs/robertsmith/debugging-with-symbols-a-field-perspective>

---

## npm package cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `_cacache` in `%LOCALAPPDATA%\npm-cache`, unless moved |
| **Method** | `npm cache clean --force` (the tool's own command) |
| **Typical size** | About 2.4 GB on the machine the spec was written against |

### What it is

npm is the package manager that comes with Node.js. Every package archive it downloads goes into one
cache that all your projects share, so installing the same version again is served from disk. The
archives and their index are in `_cacache`. The same folder also holds **`_npx`**, the packages `npx`
ran, and **`_logs`**, npm's own logs.

### What Deguffer does

It asks `npm config get cache userconfig globalconfig prefix` where the cache folder is, because
`npm config set cache` and the `npm_config_cache` environment variable can move it. It then runs
`npm cache clean --force`. Where npm gives no answer, Deguffer measures the default location, and npm's
own command still clears wherever its cache really is.

Deguffer remembers where npm said its cache is until one of these changes, and then asks again: the
npm it runs (usually `npm.cmd`), `node.exe` beside it and the `node` on your `PATH`; the npm bundled
beside it and the one installed under npm's `prefix`, each by its `package.json` and its built-in
`npmrc`; the user and global configuration files npm named (`userconfig`, such as
`C:\Users\<user>\.npmrc`, and `globalconfig`); `.npmrc`, `package.json` and `node_modules` in the folder
npm runs in and in each folder above it, because those decide which `.npmrc` is the project's; and
every environment variable npm is started with, because npm expands any `${VAR}` its configuration
names. An answer that left out any of the three paths is used for that scan and never remembered. See
npm's [`npmrc`](https://docs.npmjs.com/cli/v10/configuring-npm/npmrc) and
[`config`](https://docs.npmjs.com/cli/v10/using-npm/config) documentation.

`--force` does not override a safety check. npm refuses to clean its cache without it, and suggests
`npm cache verify` instead, because the cache checks itself. Deguffer is asked to free the space, so
it answers that refusal.

The command removes `_cacache` and nothing else, so `_cacache` is all Deguffer measures. Measuring the
whole folder would offer bytes that no run frees. If `_cacache` does not exist, the row offers
nothing.

A clean that you cancel while this command runs is ended. npm checks every cache entry against its
hash when it reads it, so a clean stopped part-way leaves entries missing, never a wrong package.

### What is protected

**`.npmrc`** in your profile, which can hold registry authentication tokens, and **`%APPDATA%\npm`**,
which holds the packages you installed globally and the commands that run them. Also the cache folder
itself and `_npx` inside it. Deguffer asserts that all four survived the run, and Explore refuses
`.npmrc` and everything in `%APPDATA%\npm`.

### What it costs you

The next `npm install` downloads its packages from the registry again. Every `node_modules` folder
that is already installed is untouched, and so is everything you installed globally.

### Why Tier 1

Every archive is a copy of something the registry still serves, and npm fetches it again when an
install needs it.

---

## pnpm store

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | Wherever `pnpm store path` reports, ordinarily under `%LOCALAPPDATA%\pnpm\store` |
| **Method** | `pnpm store prune` (the tool's own command) |
| **Typical size** | Several GB on a machine with a few Node projects on it |

### What it is

pnpm installs Node packages differently from npm, and the difference is the whole reason this entry
needs its own explanation.

npm gives every project its own full copy of every dependency. pnpm keeps **one** copy of each
package version in a single store, and then **hard-links** that copy into each project's
`node_modules`. A hard link is not a shortcut or a copy: it is a second name for the same blocks on
disk. Ten projects using the same version of the same library share one set of blocks between them,
which is why pnpm uses far less disk than npm for the same projects.

The store grows because pnpm does not remove anything on its own. Upgrade a dependency and the old
version stays in the store, in case something still wants it.

### What Deguffer does

It asks pnpm where the store is, because a `store-dir` setting moves it, and pnpm keeps a separate
store per drive. It then runs `pnpm store prune`, which removes exactly the packages that **no
project on your machine still references**. Deguffer deletes no path here at all.

Deguffer remembers where pnpm said its store is until one of the things pnpm reads to answer
changes, so a rescan does not start pnpm again for nothing. Those are: the `pnpm` program itself,
the `node.exe` beside it and the one on `PATH`, and `node_modules\pnpm\package.json` beside it;
Corepack's folder (`%COREPACK_HOME%`, or `%LOCALAPPDATA%\node\corepack`) and pnpm's home
(`%PNPM_HOME%`, or `%LOCALAPPDATA%\pnpm`), where the pnpm versions they switch between are kept;
`rc`, `config.yaml` and `auth.ini` in `%LOCALAPPDATA%\pnpm\config` and, when it is set, in
`%XDG_CONFIG_HOME%\pnpm`; `C:\Users\<user>\.npmrc` and the file `%npm_config_userconfig%` names;
the npm global configuration file pnpm reports (`pnpm config get globalconfig`, asked alongside the
store); and `.npmrc`, `pnpm-workspace.yaml` and `package.json` in the folder Deguffer runs tools in
and every folder above it. Any change to the environment Deguffer starts pnpm with counts too,
because pnpm expands variables written in its settings. pnpm documents these sources in its
[`.npmrc` page](https://pnpm.io/npmrc), its [settings page](https://pnpm.io/settings) and its
[`pnpm store` page](https://pnpm.io/cli/store). The plan only runs pnpm's own command, so an answer
remembered past a change nobody could see would misstate the figure, never move what is removed.

That selectivity is why this is a better eviction than npm's. `npm cache clean` empties the lot;
`pnpm store prune` keeps everything in use and takes only the rest.

Deguffer does **not** pass `--force`. To pnpm, force means "also remove alien files" — anything in
the store the package manager did not put there. Deguffer never deletes what no rule can name, so
that flag is left alone.

### The size shown is smaller than the store, deliberately

**This is the one thing worth understanding about this row.** Because the store's files are
hard-linked into every project using them, adding up the file sizes in the store would count each
package once for the store and again for every project that links it. On a machine with several
projects the total can be several times what pruning could ever free.

So Deguffer counts only the files in the store that **nothing outside the store links** — the ones
whose blocks really would come back. That is the number on the row, and it is smaller, and it is
the true one.

It is still shown as an approximation, because it is a prediction. Link counts change every time a
project installs or removes a dependency, and pnpm decides what to prune from its own records
rather than by counting links.

### What is protected

**The store directory itself**, first of all. `pnpm store prune` works *inside* the store, so the
directory has to still be there when it finishes — and a check that watched only its surroundings
would call a run that removed every package on the machine a success.

Around it: the directory holding the store, pnpm's home directory, and **`global`** inside it — the
packages you installed with `pnpm add --global`, which are not a cache. pnpm's own launcher lives in
the home directory too. Deguffer asserts all four survived the run.

Where pnpm reports something that is not a usable directory, or names a drive root, Deguffer offers
nothing rather than guessing. There is no documented default to fall back on: the store directory
carries a layout version in its name, which moves between pnpm releases.

### What it costs you

A later install that needs one of the removed packages downloads it again. Nothing else changes.

**Your projects are untouched.** Anything a project still links stays in the store, so no
`node_modules` breaks and no install has to be re-run. pnpm's own documentation puts it plainly:
pruning the store is not harmful, it may only slow a future install.

### Why Tier 1

Everything removed is, by pnpm's own accounting, referenced by nothing. It refills itself the next
time a project asks for it, with no command from you and nothing to re-configure.

---

## Yarn 1 package cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Yarn\Cache`, unless moved; `yarn cache dir` names the `v6` folder inside it |
| **Method** | `yarn cache clean` (the tool's own command), only where the `yarn` on your PATH is Yarn 1 |
| **Typical size** | Not measured: no Yarn was installed on the machine this was written against |

### What it is

Yarn 1, also called Yarn Classic, is a package manager for Node.js. It keeps an unpacked copy of every
package it downloads in one cache that all your projects share. The cache is a versioned folder,
`v6` for Yarn 1.22, inside a cache root.

Two folders sit beside the cache root and are not cache. **`Data`** holds the packages you installed
with `yarn global add` and the ones you linked with `yarn link`. **`Berry`** holds the global cache of
Yarn 2 and later, which Plug'n'Play projects run from directly.

### What Deguffer does

It first asks the `yarn` on your PATH for its version. A `yarnPath` setting in a `.yarnrc.yml` in your
profile, or a Corepack shim, can make `yarn` run Yarn 4, and Yarn 4's `yarn cache clean` deletes the
cache Plug'n'Play projects run from. So unless the answer is a Yarn 1 version, this row offers
nothing and says which Yarn it found. That cache has its own row, *Yarn global package cache*.

For Yarn 1 it asks `yarn cache dir` where the cache is, because `yarn config set cache-folder` and
`YARN_CACHE_FOLDER` can move it. Yarn 1's `cache clean` deletes the **whole cache root**, the folder
that holds `v6`, and then makes an empty `v6` again
([cache.js](https://github.com/yarnpkg/yarn/blob/v1.22.22/src/cli/commands/cache.js)). So the root
is checked before anything runs:

- It must be a folder Deguffer accepts as a tool's own: not a drive root, your profile, a temporary
  folder or a folder Windows is built from.
- It must not hold Yarn's `Data` folder or Berry's cache, even where they do not exist yet.
- It must hold nothing but Yarn's versioned cache folders. Anything else there, or a link, means
  Deguffer leaves the cache alone and says what it found.

Deguffer then runs `yarn cache clean --cache-folder "<root>" --non-interactive`. Naming the root makes
Yarn 1 delete the folder Deguffer measured, whatever its settings say by then. Yarn 4 refuses both
options before it runs anything, so a setting that changed which Yarn runs between the preview and
the clean stops the command rather than clearing its cache.

A clean that you cancel while this command runs is left to finish. It is one delete of the cache
root, and Yarn 1 reads a package as cached by a file inside its folder, so a folder cut off part-way
could be read as whole.

Deguffer remembers which Yarn answered and where Yarn 1 said its cache is until one of these
changes, and then asks again: the `yarn` it runs (usually `yarn.cmd`), `node.exe` beside it and the
`node` on your `PATH`; `node_modules\yarn\package.json` beside it, and the `package.json` one folder
up, where the Windows installer keeps it; Corepack's home (`%COREPACK_HOME%`, or
`C:\Users\<user>\AppData\Local\node\corepack`) and the releases in it; `package.json` and
`.corepack.env` in the folder Yarn runs in and in each folder above it, which decide what Corepack
runs; `.yarnrc`, `.yarnrc.yml` and `.npmrc` in each of those folders and in your profile;
`C:\Users\<user>\.yarn\config`; whatever is in `C:\Users\<user>\.config\yarn` and in Yarn's own
`Config` folder; the file `%YARN_CONFIG%` names; `etc\yarnrc` and `etc\npmrc` under Node.js and under
`%PREFIX%` (a relative variable here is read from the folder Yarn runs in); the script a `yarn-path` or
`yarnPath` setting hands Yarn to, which Deguffer asks for beside the version, because that script
answers in the program's place, so copying another release over it changes which Yarn runs; and
every environment variable Yarn is started with, because Yarn expands any `${VAR}` its
configuration names. Where Yarn would not say what that setting is, the answers are used for that
scan and never remembered. See Yarn's [`.yarnrc`](https://classic.yarnpkg.com/en/docs/yarnrc)
documentation and [Corepack](https://github.com/nodejs/corepack).

### What is protected

Yarn's **`Data`** and **`Berry`** folders, and **`.yarnrc`** and **`.yarnrc.yml`** in your profile,
which can hold registry authentication tokens. Deguffer asserts that all four survived the run, and
Explore refuses all of them.

### What it costs you

The next `yarn install` downloads its packages from the registry again. Every `node_modules` folder
that is already installed is untouched, and so are your global packages and every Yarn 2 and later
cache.

### Why Tier 1

Every package in the cache is a copy of something the registry still serves, and Yarn fetches it
again when an install needs it.

---

## Yarn global package cache

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Yarn\Berry\cache`, and the `cache` folder in the global folder `yarn config get globalFolder` names |
| **Method** | Delete the `cache` folder whole, by path, only where everything in it is a package archive Yarn named itself. Never `yarn cache clean` |
| **Typical size** | Not measured: no Yarn was installed on the machine this was written against |

### What it is

Yarn 2 and later, also called Yarn Berry, keep every package they download as a zip in one cache
that all your projects share. The cache is the `cache` folder inside Yarn's global folder, which is
`%LOCALAPPDATA%\Yarn\Berry` on Windows
([folderUtils.ts](https://github.com/yarnpkg/berry/blob/75ebe063092f86e47e4afeaf1ae4bdf24402874b/packages/yarnpkg-core/sources/folderUtils.ts#L4-L20)).
Yarn's documentation names `~/.yarn/berry`, which is the location on other systems.

From Yarn 4, `enableGlobalCache` is on by default, and a **Plug'n'Play** project runs its packages
straight from the zips in this cache: its `.pnp.cjs` points into them rather than copying them. In
Yarn 2 and 3 the same folder is a mirror, which each project copies into its own `.yarn\cache`.
Yarn never removes anything from it, and keeps no record of which projects use it
([yarnpkg/berry#2775](https://github.com/yarnpkg/berry/issues/2775)), so it grows with every
package version any project has used.

### What Deguffer does

It looks in the default global folder, and asks the `yarn` on your PATH for its version. Where that
is Yarn 2 or later, it also asks `yarn config get globalFolder`, because `YARN_GLOBAL_FOLDER` and the
`.yarnrc.yml` in your profile can move the folder, and looks there too. A global folder that is a
drive, your profile, a temporary folder or a folder Windows is built from is left alone. Where Yarn
reports `enableCacheClean: false`, Deguffer offers nothing. Where the `yarn` on your PATH is Yarn 1,
which is the usual case where Corepack runs Yarn 4 inside projects, only the default folder is
looked at.

The cache is removed **whole, by path**, and only where every entry in it is a file Yarn writes
there: a package archive named `<package>-<10 hex>-<cache key>.zip`, an archive being written
(`.tmp`) or an archive's lock (`.flock`). A folder, a link, or any other file in it, such as a
`.gitignore`, means Deguffer leaves the whole cache alone and says what it found. So does a global
folder Windows will not list, because what is beside the cache could then not be checked afterwards.
The cache is read again immediately before the clean, and anything that has appeared in it since
the preview holds the clean back.

**It does not use `yarn cache clean`**, and this is a recorded exception to the rule of using a
tool's own command. Yarn 2 and 3 fail on every form of that command outside a project. Yarn 4's
deletes whatever folder its settings name. And a `yarnPath` setting or a Corepack shim can put
Yarn 1 behind the same `yarn` between the preview and the clean: Yarn 1 ignores options it does not
know, so it would clear its own cache instead. Deguffer's removal does what Yarn's command does to
the folder, and cannot reach anything else.

Deguffer remembers where Berry said its global folder is until one of these changes, and then asks
again: the `yarn` it runs and the Node.js and Corepack files Yarn 1's row lists; `.yarnrc.yml` (or
the name `%YARN_RC_FILENAME%` gives) and `yarn.lock` in the folder Yarn runs in and in each folder
above it; `C:\Users\<user>\.yarnrc.yml`; the script a `yarnPath` setting hands Yarn to, which
Deguffer asks for beside the version; and every environment variable Yarn is started with.
The remembered answers only decide what Explore and a duplicate search are told. A preview asks Yarn
which it is and where its global folder is again every time, because this row removes the cache by
path rather than through Yarn's own command. Which Yarn answered is remembered once for both rows,
for everything but this row's preview. While a Yarn 1 `.yarnrc` (or `.yarn\config`, `%YARN_CONFIG%`
or a Yarn 1 config folder) is there, a Berry answer is not remembered at all: Yarn 1 can hand itself
to a Berry script named there, and Berry does not report it, so nothing would notice it replaced. See Yarn's
[`.yarnrc.yml`](https://yarnpkg.com/configuration/yarnrc) documentation and
[Corepack](https://github.com/nodejs/corepack).

### What is protected

The **global folder** itself and everything in it beside the cache: **`store`**, the files
`node_modules` folders are hard-linked from; Yarn 4's **`metadata`** and **`index`**; and
**`telemetry.json`**. Deguffer asserts that each survived the run, and Explore refuses all of them.
A project's own **`.yarn\cache`** is never looked at: a Zero-Installs project commits it to version
control.

### What it costs you

**Every Yarn 4 project that uses Plug'n'Play stops working until you run `yarn install` in it**,
which downloads its packages again. Projects with a `node_modules` folder, and projects that keep
their own `.yarn\cache`, keep working, and their next install downloads what it needs.

### Why Tier 2

The archives are copies of what the registry still serves, but Plug'n'Play projects run from them,
and nothing records which ones. Removing them costs a `yarn install` in each such project before it
runs again, which you have to do yourself.

---

## Bun install cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.bun\install\cache`, unless moved |
| **Method** | `bun pm cache prune --max-age 0` (the tool's own command), Bun 1.4.4 or later only |
| **Typical size** | Not measured: no Bun was installed on the machine this was written against |

### What it is

Bun is a JavaScript runtime and package manager. It extracts every package it installs into one
cache, and links the files from there into each project. On Windows those links are hard links, so
a project's `node_modules` and the cache share the same files on disk.

The cache also holds **`links`**, Bun's global store. With `install.globalStore` on, a project's
`node_modules` are links into it, and removing it breaks each such project until you run
`bun install` in it again ([global store](https://bun.com/docs/pm/global-store)). It also holds git
clones, package listings and Bun's transpiler cache.

### What Deguffer does

Bun has two ways to clear its cache, and only one of them is a cache clean. `bun pm cache rm` deletes
everything, `links` included. `bun pm cache prune` removes the extracted package folders and keeps
`links`, git clones, listings and anything it does not recognise. Deguffer only ever runs `prune`.

`prune` first shipped in **Bun 1.4.4** ([release notes](https://bun.com/blog/bun-v1.4.4)). Deguffer
asks `bun --version` first, and offers nothing for an earlier Bun, saying that `bun upgrade` adds the
command. An earlier Bun has no clean that keeps `links`, which it has had since 1.3.14.

For Bun 1.4.4 or later it asks `bun pm cache` where the cache is, because `BUN_INSTALL_CACHE_DIR`,
`BUN_INSTALL` and `install.cache.dir` in `.bunfig.toml` can move it. It then runs
`bun pm cache prune --max-age 0 --cache-dir "<cache>"`. `--max-age 0` makes every package old enough,
where the default keeps those used in the last 30 days, and `--cache-dir` sends the prune to the cache
Deguffer measured. A cache Deguffer would not accept as a tool's own folder, such as your profile or a
drive root, is left alone, and so is a cache that is a link.

Deguffer remembers Bun's version and cache folder until one of these changes, and then asks again: the
`bun.exe` it runs, the Bun that npm installed beside it, `.bunfig.toml` or `.npmrc` in your profile, in
`%HOME%` or in `%XDG_CONFIG_HOME%`, any environment variable, or a `package.json`, `bunfig.toml`, `.npmrc` or `.env` file in the folder Deguffer runs tools
in or any folder above it ([bunfig.toml](https://bun.com/docs/runtime/bunfig)).

Bun's prune decides by a folder's name, so a cache a setting points at could hold a folder of yours
that only looks like a package, such as `client@acme`. Deguffer leaves the whole cache alone where a
package-shaped folder has no `package.json`, or where one of Bun's index folders holds anything but
links.

Deguffer measures only the package folders `prune` removes, found by the same rule Bun's prune walk
uses, and counts only the files no project still links. That is what the prune frees.

A clean that you cancel while this command runs is left to finish.

### What is protected

**`links`** inside the cache, everything else prune keeps there (git clones, package listings, the
transpiler cache and anything it does not recognise), the cache folder itself, Bun's home `%USERPROFILE%\.bun` (moved by
`BUN_INSTALL`) and **`install\global`**, the packages you installed with `bun add --global`. Deguffer
asserts that each survived the run, and Explore refuses everything in Bun's home except the package
folders at the top of the cache.

### What it costs you

The next `bun install` that needs a removed package downloads it again. Installed projects keep their
own links to the files, so no `node_modules` breaks, and the global store is untouched.

### Why Tier 1

Every package removed is one the registry still serves, and Bun fetches it again when an install
needs it.

---

## Composer package cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Composer`, unless moved |
| **Method** | `composer clear-cache` (the tool's own command) |
| **Typical size** | 30.1 MB on the machine this was written against, with Composer 2.4.4 |

### What it is

Composer is the package manager for PHP. Its cache folder holds **`files`**, the package archives it
downloaded, **`repo`**, the package listings it read from repositories, and **`vcs`**, git mirrors of
packages it installed from source. Composer trims `files` itself past 300 MiB or six months
([config](https://getcomposer.org/doc/06-config.md#cache-files-ttl)), so this cache rarely grows
large.

Composer's **home**, `%APPDATA%\Composer`, is not cache. It holds `config.json`, `auth.json` with the
credentials Composer signs in to package repositories with, and the packages you installed with
`composer global require`. With only `COMPOSER_HOME` set, the cache moves into `cache` inside the home,
next to `auth.json`.

### What Deguffer does

`composer clear-cache` empties every folder that four settings name: `cache-dir`, `cache-files-dir`,
`cache-repo-dir` and `cache-vcs-dir`. It deletes every entry it finds there, and it has no check of
its own against a setting that names some other folder
([ClearCacheCommand.php](https://github.com/composer/composer/blob/2.11.1/src/Composer/Command/ClearCacheCommand.php),
[Cache.php](https://github.com/composer/composer/blob/2.4.4/src/Composer/Cache.php)). So Deguffer asks
Composer for each of the four, and for its home, its data folder and `cache-read-only`, with
`composer config --global --absolute`. It runs the clear only where:

- the cache folder is one Deguffer accepts as a tool's own, and does not hold Composer's home;
- the other three settings are the cache folder's own `files`, `repo` and `vcs`, or are turned off;
- the cache folder holds nothing but those three folders and the `.htaccess` Composer writes, and
  none of them is a link.

Anything else means Deguffer leaves the cache alone and says why. A cache that is turned off or set
read-only is not offered, because the clear would remove nothing. Nor is the cache offered while the
`COMPOSER` environment variable names a project file: Composer 2.11's `clear-cache` takes that
project's cache settings, which the global settings Deguffer asks for never show.

Explore and the duplicate search use what Deguffer remembers Composer said, until one of these changes:
the Composer or the PHP it runs, `config.json` or `auth.json` in Composer's home, a `composer.json` in
the folder Deguffer runs tools in, a `php.ini` PHP reads, or any environment variable
([Composer's configuration](https://getcomposer.org/doc/06-config.md)). The plan asks Composer again on
every scan, because the checks above decide whether the clear runs at all.

Every Composer command runs with `--working-dir` naming Deguffer's own empty folder. Composer 2.11
reads a project's `composer.json` from the working folder before its global settings, and with
`use-parent-dir` set it moves to the nearest parent folder that has one, unless `--working-dir` is
given. Asking Composer for a setting also creates its home and cache folders, and an empty
`config.json` and `auth.json`, where they are missing. Every Composer that has run once has already
made them.

A clean that you cancel while this command runs is left to finish, because `vcs` holds git mirrors,
and nothing found shows that Composer notices a mirror cut off part-way.

### What is protected

The cache folder itself, which `clear-cache` keeps, and Composer's home with **`auth.json`** and
**`config.json`** in it, and its data folder where that is somewhere else. Deguffer asserts that each
survived the run, and Explore refuses the home and everything in it.

### What it costs you

The next `composer install` or `composer update` downloads its packages again. Every project's
`vendor` folder, your global packages and your Composer credentials are untouched.

### Why Tier 1

Everything removed is a download Composer fetches again when an install needs it, and Composer
already deletes the oldest of it on its own.

---

## Arduino downloads and build cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Arduino15\staging` and `%LOCALAPPDATA%\arduino`, unless moved |
| **Method** | `arduino-cli cache clean` (the tool's own command) for the downloads, and path deletion of marked build-cache entries |
| **Typical size** | Not measured: Arduino was not installed on the machine this was written against |

### What it is

Arduino IDE 2 and `arduino-cli` keep two disposable things:

- **Downloaded archives** of boards, tools and libraries, in `staging` inside the data folder, in
  two folders: `packages` and `libraries`. An archive is read again only to reinstall the same
  version. The setting `directories.downloads` in `arduino-cli.yaml`, or `ARDUINO_DOWNLOADS_DIR`,
  moves the folder.
- **The build cache** of compiled cores and sketches, in `cores` and `sketches` inside
  `%LOCALAPPDATA%\arduino` from arduino-cli 1.0.4. The setting `build_cache.path` moves it. The CLI
  writes an empty `.last-used` file into every entry each time it uses it. Its own purge after 30
  days reaches only `%TEMP%\arduino`, where the cache was before 1.0.4
  (`commands/service_compile.go`), so nothing trims the current folder. The old `%TEMP%\arduino` is
  left to the *Temporary files* row, which takes it by age.

The data folder, `%LOCALAPPDATA%\Arduino15`, is not cache. It holds the installed cores and tools in
`packages`, `internal`, the board and library indexes, `inventory.yaml` and `arduino-cli.yaml`. The
sketchbook, `Documents\Arduino`, holds your sketches and libraries.

### What Deguffer does

Deguffer asks the CLI for `directories.data`, `directories.downloads`, `build_cache.path` and
`directories.user` with `arduino-cli config get <key> --json`, so every default, setting and
environment variable is resolved by the CLI itself. It asks twice where Arduino IDE 2 is set up:
once for the CLI's own configuration, and once with `--config-file` naming
`%USERPROFILE%\.arduinoIDE\arduino-cli.yaml`, the file the IDE hands the CLI it bundles. Each
configuration's downloads folder is cleared through the same file. The CLI is found on the `PATH`,
or inside Arduino IDE 2's install folder.

Explore and the duplicate search use what Deguffer remembers each CLI said, until one of these changes:
the CLI it runs, the configuration file that CLI reads, an `arduino-cli.yaml` in the folder Deguffer
runs tools in or any folder above it, where Windows keeps your Documents or local application data
folder, or any environment variable
([the CLI's configuration](https://arduino.github.io/arduino-cli/latest/configuration/)). The plan asks
every CLI again on every scan, because it removes build-cache folders itself.

A CLI Deguffer starts has the environment variables Deguffer started with. Where a variable has
changed on the machine since then, Deguffer asks each configuration again, starting the CLI with
the variables a CLI you start yourself now would have. The clean still runs as the first answer
says, and its folders are the ones measured. The folders the second answer names are protected in
Explore and by the run in the same way, and a clean that would reach one of them is not run. If
that CLI does not answer, or reads a configuration file Deguffer cannot check, Deguffer clears
neither the downloads nor the build cache while that is so. A clean is also not run if, between
the preview and the clean, any `ARDUINO_` variable on the machine changed, or any configuration
file the preview was made from changed, including one a CLI you start yourself reads.

`arduino-cli cache clean` removes the downloads folder outright, with no prompt and no dry run
(`commands/service_cache_clean.go`). So Deguffer runs it only where:

- the downloads folder is one Deguffer accepts as a tool's own;
- it is not, and does not hold, the data folder, the build cache or the sketchbook, and it is
  inside the data folder only as its own `staging`;
- it is not a link, and it holds nothing but the `packages` and `libraries` folders the CLI stages
  archives in.

Anything else means Deguffer leaves the downloads alone and says why.

In the build cache, Deguffer offers each entry of `cores` and `sketches` that carries the CLI's
`.last-used` marker, and dates it by that marker. An entry without one, and anything else in the
cache folder, is left alone.

A clean that you cancel while `cache clean` runs is left to finish. It takes seconds.

### What is protected

The data folder and everything in it beside the downloads folder, the sketchbook, the build cache
folder, and every unmarked or unrecognised entry in it. Deguffer asserts that each survived the
run. Explore may remove `staging` and the build cache's `cores` and `sketches`, and refuses
everything else in the data folder and the IDE's settings folder.

### What it costs you

Installing a board or library version again downloads its archive again, and the next compile of
each sketch builds its core and sketch from scratch. Installed boards, tools and libraries, your
sketches and your settings are untouched.

### Why Tier 1

Everything removed is a download the CLI fetches again, or a build the next compile makes again.

---

## ESP-IDF downloaded tool archives

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `dist` in `%USERPROFILE%\.espressif`, in the folder `IDF_TOOLS_PATH` names, in `C:\Espressif`, and inside and beside each tools folder the ESP-IDF Installation Manager records |
| **Method** | Path deletion of each archive file |
| **Typical size** | Not measured: ESP-IDF was not installed on the machine this was written against |

### What it is

Espressif's ESP-IDF tool installers download an archive for every toolchain, debugger and utility
they install, unpack it into `tools`, and keep the archive in `dist`. Espressif's guide describes
`dist` as the folder "where the archives of the tools are downloaded". An archive is read only while
its tool is installed. Each ESP-IDF version pins its own builds of GCC, OpenOCD and QEMU, so the
archives multiply with every version installed.

- `idf_tools.py` keeps its tools folder in `%USERPROFILE%\.espressif`, or wherever `IDF_TOOLS_PATH`
  points. It saves each download under the file name of its URL, writes it first to the same name
  with `.tmp` added, and renames it into place.
- The ESP-IDF Installation Manager installs its tools into `C:\Espressif\tools` and downloads into
  `C:\Espressif\dist`, which is also where the older ESP-IDF Tools Installer kept its archives. It
  records each ESP-IDF it installs in `C:\Espressif\tools\eim_idf.json`, and the environment it
  activates sets `IDF_TOOLS_PATH` to the tools folder of that record (`idfToolsPath`). An
  `idf_tools.py` run in that environment downloads into the `dist` inside that tools folder. The
  Installation Manager's choice of drive moves its tools and its downloads together, for example to
  `D:\Espressif\tools` and `D:\Espressif\dist`, while the record stays on drive C.

### What Deguffer does

Deguffer offers each file in a `dist` folder whose name ends in a form `idf_tools.py` unpacks:
`.zip`, `.tar.gz`, `.tgz`, `.tar.xz` or `.tar.bz2`. A file of one of those names with `.tmp` added is
a download that did not finish, and is offered too. A folder, a link and a file of any other name in
`dist` are left alone.

`IDF_TOOLS_PATH` and each recorded tools folder are followed only where the folder may be a tool's
own: never the profile, a drive root, Documents or a folder holding a temporary folder, and never a
value that is not a full path. Deguffer says which folder it left alone and why.

A folder that a setting or a record names must also show that it is ESP-IDF's. Deguffer looks for the
tools that ESP-IDF unpacked for that `dist`, each in a folder of its name and version, such as
`tools\xtensa-esp-elf\esp-14.2.0_20241119`. It offers an archive only if its name holds the name and
the version of one of those tools. The `esp` of a version can be absent. The name can also hold the
words that ESP-IDF's archives use for the platform and the build, such as `win64` and `gcc`. It can
hold no other word.
If no such tool is there, Deguffer offers nothing from that folder. An archive of a tool that you
uninstalled, and a download that did not finish, can therefore stay in such a folder. This check does
not apply to `%USERPROFILE%\.espressif` and `C:\Espressif`, which are ESP-IDF's own locations.

For each tools folder the record names, Deguffer examines the `dist` inside it, and, where the
folder is named `tools`, the `dist` beside it. The Installation Manager can also be set to download
into any other folder (`tool_download_folder_name`), and its record keeps only the tools folder.
Deguffer does not search the disk for that folder, and where the Installation Manager is installed,
the row says so.

ESP-IDF's own `idf_tools.py uninstall --remove-archives` is not used. It first removes every
installed tool version the active ESP-IDF does not use, and `tools` is shared by every ESP-IDF
version on the machine, so it breaks the others. The Installation Manager's `--cleanup` runs only
during an install, and its `remove` and `purge` uninstall.

While the Installation Manager is running, nothing is offered: it downloads and unpacks one archive
after another, and Windows lets another program delete a file it is still writing. The clean asks
again before it removes each archive. The Installation Manager runs under the name it was installed
or downloaded as, so Deguffer recognises `eim`, `eim-gui`, and every name that starts with
`eim-cli-windows-` or `eim-gui-windows-`, such as `eim-gui-windows-x64-v0.20.1`. Other names that
start with `eim` do not hold the archives back. An archive `idf_tools.py` is writing or unpacking is open
in Python, and Windows refuses its removal until Python closes it.

### What is protected

Each tools folder, its `dist` folder, and everything in `dist` that is not an archive of
ESP-IDF's. Beside `dist`,
`tools`, `python_env`, `idf-env.json`, `eim_idf.json`, `frameworks`, every ESP-IDF checkout, every
`espidf.constraints.*.txt` and anything unrecognised. Deguffer asserts that each survived the run.
Never `.espressif` or `C:\Espressif` as a unit. Explore may remove only the archives that
Deguffer would offer, and refuses everything else in a tools folder, `dist` itself included.

### What it costs you

Installing a tool version again, for this or another ESP-IDF version, downloads its archive again.
The installed tools, every ESP-IDF version, its Python environments and the installers' records are
untouched.

### Why Tier 1

Everything removed is a download the installer fetches again the next time it needs it.

---

## Scoop download cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\scoop\cache`, unless moved |
| **Method** | `scoop cache rm *` (the tool's own command) |
| **Typical size** | Not measured: no Scoop was installed on the survey machine |

### What it is

Scoop is a command-line installer for Windows. It keeps every installer archive it downloads,
named `<app>#<version>#<url>`, so reinstalling a version needs no download.

### What Deguffer does

Scoop prints no cache location, so Deguffer works it out as Scoop does: `SCOOP_CACHE`, then
`cache_path` in Scoop's settings, then `cache` in Scoop's root. The root is `SCOOP`, then
`root_path`, then the folder the running Scoop is installed in. The settings are a `config.json`
beside that install if one exists, otherwise `scoop\config.json` under `XDG_CONFIG_HOME` or
`%USERPROFILE%\.config`. Where any of these could be read as a different folder (a relative path,
or a character PowerShell takes as a wildcard or its escape: `[`, `]`, `*`, `?` or a backtick),
nothing is offered. Nor is anything offered where the root or the cache is somewhere no tool's
folder may be, such as the profile, Documents or a drive root; a root there is declared to Explore
for only the folders Scoop keeps in it. Scoop is started through the `scoop.cmd` shim it installs,
by full path.

`scoop cache rm *` removes every entry in the folder without reading its name. So Deguffer offers it
only when every entry is a download Scoop made, its partial download or aria2 file, or aria2's
leftover list beside it. Anything else means no offer, and a note names what is there. Scoop lists
the folder only when it runs, so the clean works the cache out and lists it again immediately before
the command, and does not run it if the cache has moved or holds anything else by then. A cancelled
run is ended: each download is removed on its own.

### What is protected

The cache folder itself, `apps`, `persist`, `buckets` and `shims` in Scoop's root, both settings
files (they can hold a GitHub token and a proxy password), and anything in the cache Scoop did not
make. Explore refuses the root and the settings files. `scoop cleanup`, which removes old versions
of installed apps, is never run.

### What it costs you

The next install or update that needs a removed download fetches it again. Installed apps are
untouched.

### Why Tier 1

Every archive is a copy of what the app's manifest URL still serves.

---

## Maven local repository

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.m2\repository`, or the `localRepository` in your `settings.xml` |
| **Method** | Delete the local repository directory |
| **Typical size** | Several GB on a machine with a few Java projects on it |

### What it is

Maven copies every dependency it resolves into one local repository, laid out by group, artifact and
version. It is the folder every Maven build reads from and writes to.

**It is filled from two different places, and that is the whole reason this is Tier 2.** Most of what
is in there was downloaded from Maven Central or another remote. But `mvn install` writes into the
same tree, in the same layout — and what it writes was built on your machine and exists on no remote
at all.

### What Deguffer does

It reads `localRepository` from `%USERPROFILE%\.m2\settings.xml` before falling back to the default,
because that element genuinely moves the repository. `${user.home}` in that value is resolved; any
other property, or a relative path, leaves the value unreadable and Deguffer offers nothing rather
than guessing. A value naming `.m2` itself, anything above it, or one of the things
Deguffer promises to leave alone inside it, is refused outright — that would make the folder holding
your credentials the thing being deleted, and `${user.home}/.m2` is a plausible typo for the correct
`${user.home}/.m2/repository`. The value is compared at every path the folder is reachable at, so
one naming `.m2` or something in it through a `subst` letter or a second mount of the volume is
refused as surely as one naming the path it stands for.

Two other ways of moving it are out of reach, and both fail safe. Maven merges a global
`settings.xml` from its own installation directory, which your file overrides anyway; and
`-Dmaven.repo.local` is chosen per command and is written down nowhere. Where either is in use,
Deguffer measures the directory your user settings name, so the failure is a smaller reclaim rather
than a wrong target.

Maven ships no machine-wide purge. `dependency:purge-local-repository` is a per-project goal that
removes one project's dependencies and immediately resolves them again, which is neither the scope
nor the effect wanted here.

### What is protected

**`settings.xml`**, which holds your server credentials and private repository URLs, and
**`settings-security.xml`**, which holds the master password those are encrypted against. Both sit
in `.m2` beside the repository. Deguffer names the one directory it removes rather than listing the
root that contains them, and asserts both files survived.

`toolchains.xml` and `.m2\wrapper` are protected too. The wrapper folder holds Maven distributions
the wrapper downloaded; they are small, and this provider does not remove them.

### What it costs you

The next Maven build downloads every dependency it needs again, which for a large project is
gigabytes over the network.

**Anything you installed locally with `mvn install` was never on a remote.** A build that depends on
one of those fails to resolve it until you rebuild the project that produced it. If you work on a
multi-module codebase, or on libraries that other local projects consume, that is the cost to weigh.

### Why Tier 2, not Tier 1

Because the two halves cannot be told apart. A downloaded artefact usually carries a
`_remote.repositories` marker naming where it came from, and a locally installed one usually does
not — but that file is a Maven implementation detail rather than a promise, it is missing from older
trees, and a rule that deleted a version directory on the strength of it would be guessing about
exactly the case that cannot be undone.

So the whole is offered at the more cautious tier: not pre-selected, and needing an
acknowledgement. That is the honest form of "some of this is a slower build and some of it is a
broken one".

---

## vcpkg build caches

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\vcpkg\archives`, plus `buildtrees`, `downloads` and `packages` under the vcpkg clone |
| **Method** | Delete the recognised directories |
| **Typical size** | Several GB, and much more on a machine building large libraries |

### What it is

vcpkg builds C and C++ libraries from source. Four directories accumulate as it does:

- **`archives`** — the binary cache. After each port is built, vcpkg keeps the result here so it does
  not have to build it again.
- **`downloads`** — the source archives and the tools it downloaded to build with.
- **`buildtrees`** — intermediate build output, one directory per port.
- **`packages`** — the staging area a built port is assembled in before it is installed.

### What Deguffer does

It removes all four where it can find them, as separate rows you can tick individually.

**It may see one location or four, and it says which.** The binary cache is in your profile, so it is
always findable — Deguffer follows vcpkg's documented search order of `VCPKG_DEFAULT_BINARY_CACHE`,
then `%LOCALAPPDATA%\vcpkg\archives`, then `%APPDATA%\vcpkg\archives`. The other three live inside
the vcpkg clone, which is a git checkout you put wherever you liked, so Deguffer looks for it in
`VCPKG_ROOT`, then in the file `vcpkg integrate install` wrote into your profile, then beside the
`vcpkg` executable on your `PATH`. Whichever route answers, the directory has to carry
`.vcpkg-root` — vcpkg's own marker for its root — before Deguffer looks inside it. That check is
what stops a stray copy of `vcpkg.exe` making your `Downloads` folder a target. If none of the three
answers, the plan says so in as many words rather than quietly reporting a quarter of the subject.

`VCPKG_DOWNLOADS` is honoured where it has moved the downloads directory out of the clone. None of
the three variables can point Deguffer at the clone itself, or at your own vcpkg folder: those say
where a cache is, and they are not a way to ask for the directory holding the tool. Each is asked at
every path the folder is reachable at, so a variable naming the clone, or something protected in
it, through a `subst` letter or a second mount of the volume is declined as surely as one naming
the path it stands for. The same holds the other way: `VCPKG_DOWNLOADS` naming the clone's own
`downloads` through another name has moved nothing, a cache named inside the clone that way is
vcpkg's by where it is, and two variables naming one folder two ways declare it once.

vcpkg ships no cache-eviction command. Its own answer to a cache that has grown is the
`--clean-after-build` family of flags on `vcpkg install`, which cleans as it goes, and its
documentation says outright that `buildtrees`, `downloads` and `packages` under the root are safe to
delete.

### What is protected

**`installed`** — the libraries vcpkg has actually installed, which every project on the machine
links against. It sits in the same folder as the three scratch directories and it is refilled by
exactly the same command, so it looks disposable and is not. `ports`, `triplets`, `versions`,
`scripts` and `vcpkg.exe` are protected beside it, and the clone itself is never a target.

In your profile, `vcpkg.path.txt` and `registries` are protected: one records which clone is
integrated with Visual Studio, and the other holds the registry clones your manifests resolve
against.

### What it costs you

The next `vcpkg install` rebuilds the affected libraries from source instead of unpacking a cached
binary, and downloads their source archives again as it goes. For something the size of Boost or Qt
that is tens of minutes to hours.

Libraries already installed stay installed. Nothing you have already built against stops working.

### Why Tier 2, not Tier 1

Because restoring one of these is a compile rather than a download. Tier 2's definition covers
"re-created, but only by re-downloading gigabytes or re-indexing for minutes", and a from-source
rebuild of a large C++ library is the same cost with the clock running the other way.

Two of the four — `buildtrees` and `packages` — are genuinely scratch and would be Tier 1 on their
own. A plan carries one tier, and the more cautious of the two governs it. You are not denied them:
each directory is its own row, so you can take the scratch and leave the binary cache.

---

## Conan package cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | The package store in Conan's home, `%USERPROFILE%\.conan2\p` unless moved |
| **Method** | `conan cache clean -s -b -t` (the tool's own command) |
| **Typical size** | Not measured: no Conan was installed on the survey machine |

### What it is

Conan is a package manager for C and C++. Beside every recipe and package binary, its store keeps
the source code it fetched (`s`) and the folders it built packages in (`b`), so a package can be
built again without fetching anything. A build that never finished stays behind too.

### What Deguffer does

It works out Conan's home the way Conan does: a `.conanrc` in Deguffer's tool folder or any folder
above it, then `CONAN_HOME`, then `.conan2` in your profile. If that home does not exist, Conan is
never started, because every Conan command creates its home. Every Conan command also makes its
package store and a database in it, so Deguffer first reads `core.cache:storage_path` from the
home's `global.conf` and `global_user.conf` itself. A home or store that a setting puts at your
profile, a drive's root or another folder Deguffer never treats as one tool's is left alone, and
Conan's clean is not run there. Where either file is a template, or sets the store in any way but
one plain folder, nothing is offered and Conan is not started, because only Conan could say which
folder it names. Otherwise it asks `conan config home` and
`conan config show core.cache:storage_path`, and offers nothing unless Conan's answers name the same
home and store. It runs `conan cache clean -s -b -t`. The download and metadata folders (`-d`) and
the backup sources (`-bs`) are never asked for, and `conan remove` is never run. `-t` removes the
temporary folder `t` and every unfinished build in `b` whatever it is called, so the clean is
offered only where everything in `t` and `b` carries the name Conan gives the folders it makes
there, and no recipe or package folder is a link. While a `conan` process is running, nothing is
offered. Just before the clean runs, Deguffer asks again, and also checks that Conan's home,
`global.conf` and `global_user.conf`, and what is in `t` and `b`, are as the preview found them,
because Conan reads its home and configuration afresh when it starts. Any change stops the clean,
and scanning again shows what it would remove now. A clean you cancel while this command runs is
left to finish, because Conan would build from a half-removed source or build folder.

Deguffer remembers Conan's two answers until one of these changes, and then asks again: the Conan it
runs, the Python that runs it and that Python's installed packages, a `.conanrc` in the folder Deguffer
runs tools in or any folder above it, `global.conf` or `global_user.conf` in the home, or any
environment variable. Deguffer still works out the home and store itself on every scan, and holds the
remembered answers to them. A Conan installed as one program, with no Python beside it, is asked on
every scan.

### What is protected

Conan's home and its configuration (`global.conf`, `profiles`, `remotes.json`, `extensions`,
`settings.yml` and the rest), `sources`, the store, `cache.sqlite3`, and in every recipe and package
folder everything except `s` and `b`, including each package built on this machine, and anything in
`t` or `b` that Conan did not make. Explore refuses the home and the store, and in a home or store
it has left alone, only Conan's own files.

### What it costs you

A package built from source again fetches its sources and builds from a fresh folder. Every recipe,
package binary and download is untouched.

### Why Tier 1

Sources and build folders are rebuilt from the recipe on demand. A package's metadata, the one thing
in the store that can exist nowhere else, is never touched.

---

## Conda package cache

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | Every writable package cache `conda info` reports, ordinarily `%PROGRAMDATA%\miniconda3\pkgs` or `%USERPROFILE%\.conda\pkgs` |
| **Method** | `conda clean --index-cache --packages --tarballs --tempfiles` (the tool's own command) |
| **Typical size** | Anaconda's own documentation puts it at tens to hundreds of GB on a machine in daily use |

### What it is

Conda downloads each package once, as an archive, and unpacks it into a shared `pkgs` directory.
Creating an environment then **hard-links** those unpacked files into the environment rather than
copying them, so ten environments using the same version of the same library share one copy on disk.

`pkgs` therefore holds three different things: the downloaded archives, the unpacked packages that
environments link to, and a cache of the channel index conda uses to resolve versions.

### What Deguffer does

It asks conda where its caches are, then asks conda **what its own clean command would remove**, and
shows you that figure. It deletes no path itself.

Conda is not on your `PATH` by default, so Deguffer looks for it in three places: your `PATH`, the
`CONDA_EXE` variable conda's own shell integration sets, and the documented install locations for
Anaconda, Miniconda and Miniforge.

Some of those install locations are in `C:\ProgramData`, where any account on the computer can create
a folder. Deguffer starts a conda from there only if no account other than an administrator can change
it. For that, administrators or Windows must own the `conda.exe`, each folder that holds it, and
every file and folder of the installation. No other account may have the right to change them. None
of them may be a link. Deguffer does not include `pkgs` and `envs` in this check, because conda runs
nothing from them. Deguffer checks again immediately before a clean.

The present all-users installers set their folder up in this way. An older installation can still let
every account add files, and Deguffer does not start it. The row then says where conda is and that
Deguffer did not start it, and nothing is offered. This check does not apply to a conda that is on
your `PATH`, that `CONDA_EXE` names, or that is in your own profile.

Conda runs with your ordinary rights, also when Deguffer runs as administrator. It can therefore
probably not clean a package cache that only administrators can change. This was not tested.

Deguffer remembers where conda said its caches are until one of these changes: the `conda.exe` it
asked; the `conda-meta` folder of the installation, which changes whenever conda or a package in the
base environment is updated; any variable Deguffer starts conda with; or any file on conda's
[configuration search path](https://docs.conda.io/projects/conda/en/latest/user-guide/configuration/use-condarc.html#searching-for-condarc).
That path is a `.condarc`, a `condarc` and a `condarc.d` folder in each of `C:\ProgramData\conda`,
`%CONDA_ROOT%`, `%XDG_CONFIG_HOME%\conda`, `C:\Users\<user>\.config\conda`,
`C:\Users\<user>\.conda`, the installation itself and `%CONDA_PREFIX%`, then
`C:\Users\<user>\.condarc` and whatever `%CONDARC%` names. The dry run is asked again every time,
because what is unused changes whenever an environment does.

Two categories are deliberately left out of the command:

- **`--all` is not used**, because it also removes conda's log files. A log is a record of something
  that already happened, which Deguffer treats as your data rather than as cache.
- **`--force-pkgs-dirs` is never used.** It removes every writable cache whole, and conda's own help
  says outright that it breaks environments whose packages are linked back to the cache.

### The size shown is conda's own figure, not a measurement

Measuring `pkgs` directly would count every package your environments are still using, because they
are all hard-linked out of it. On a machine with a few environments that number is several times
what the clean could free.

Conda already solves this for itself: its clean skips any file with more than one hard link, so what
its dry run reports is exactly what its clean would remove. Deguffer shows that, and adds only its
own measurement of the channel index cache, which conda lists but does not size.

**Where conda will not report, Deguffer offers nothing.** The only other figure available is the one
that counts your environments' packages, and showing it would promise space that cannot be freed.

### What is protected

The conda installation itself, including its base environment; **every environment directory conda
reports**, whose packages hard-link back into the cache being cleaned; each package cache directory
itself; and **`.condarc`**, your conda configuration, which can name private channels with tokens
embedded in the URL. Deguffer asserts they all survived the run.

**One case can raise an alarm over nothing.** `--tempfiles` looks through the whole conda installation,
environments folder included, and deletes conda's leftover temporary files there (names ending in
`.c~` or `.trash`), leaving the folders. If an environments folder inside the installation holds no
environment and nothing but such leftovers, it ends the run holding only empty folders, and Deguffer
reports it as emptied. No environment was in it, so nothing you created is lost.

### What it costs you

The next `conda install` downloads the packages it needs again and re-fetches the channel index,
which for a large environment is gigabytes over the network.

**Your environments keep working.** Conda keeps every package an environment still links, so nothing
you have already created stops functioning.

### Why Tier 2, not Tier 1

Two reasons, and neither is the one you might expect. The command touches no environment at all, so
this is not about environments being expensive to rebuild.

- **The refill is large.** Tier 2 covers what is "re-created, but only by re-downloading gigabytes",
  and conda packages are among the largest a package manager fetches.
- **Conda decides what is unused by counting hard links, and its own documentation warns that this
  does not see an environment linked by symlink instead.** Windows environments use hard links or
  copies unless symlinks were deliberately enabled, so the case is unlikely here — but a rule that
  can be wrong in the destructive direction belongs at the tier that is never ticked for you.

---

## pre-commit hook environments

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.cache\pre-commit`, or `PRE_COMMIT_HOME`, or `pre-commit` inside `XDG_CACHE_HOME` |
| **Method** | `pre-commit gc`. Never `pre-commit clean`, and never a path |
| **Typical size** | Grows with every hook repository and version a project names, each with its own installed environment |

### What it is

[pre-commit](https://pre-commit.com/) runs checks before each Git commit. For every hook repository
a project's `.pre-commit-config.yaml` names, it clones the repository into its store and installs an
environment for it, usually a Python virtual environment or a Node install. Its documentation calls
the store "a cache of installed hook repositories which grows over time". pre-commit's source
([`store.py`](https://github.com/pre-commit/pre-commit/blob/main/pre_commit/store.py)) defines what
is in it:

- **`repo` and eight random characters**: one cloned hook repository and its environment.
- **`db.db`**: which repository and version each folder holds, and which configuration files have
  used the store.
- **`.lock`** and **`README`**: the lock that keeps two pre-commit runs apart, and a note naming the
  folder's owner.
- **`patch<time>-<process>`**: unstaged changes that pre-commit stashed while it checked a commit
  ([`staged_files_only.py`](https://github.com/pre-commit/pre-commit/blob/main/pre_commit/staged_files_only.py)).
  pre-commit never removes these, and one can be the only copy of that work.

pre-commit finds the store through `PRE_COMMIT_HOME`, then `XDG_CACHE_HOME`, then
`%USERPROFILE%\.cache\pre-commit`. An empty variable counts as unset, and a variable of only spaces
is a relative path to pre-commit.

### What Deguffer does

It runs `pre-commit gc`. That command reads every configuration file recorded in `db.db`, keeps each
hook repository one of them still names, forgets each configuration that no longer loads, and removes
the rest, all under the store's own lock
([`gc.py`](https://github.com/pre-commit/pre-commit/blob/main/pre_commit/commands/gc.py)).

**It never runs `pre-commit clean`.** That command deletes the whole store
([`clean.py`](https://github.com/pre-commit/pre-commit/blob/main/pre_commit/commands/clean.py)), and
with it the stashed changes.

**It never removes a repository folder by path.** The folder's row stays in `db.db`, and every
project that uses it then fails until the store is cleaned. Explore refuses everything in the store
for the same reason.

`gc` has no dry run, so the size shown is every hook repository folder in the store, given as
"up to": `gc` keeps those a project still uses. The size reported after the run is measured.

The store is read from the variables as the `pre-commit` Deguffer starts sees them, because that is
the store `gc` acts on. Explore also refuses the store the variables name now, which a `pre-commit`
you start yourself would use. Deguffer offers nothing if a variable holds a relative path, or names a folder
such as your profile, and Explore still refuses pre-commit's files, hook folders and stashed changes
there. If the store is a link to somewhere else, Deguffer says so and leaves it alone.
If no `pre-commit` command is on the PATH, the row says how many hook repositories the store holds and
offers nothing, because only `gc` can tell which ones are unused. A started `gc` is left to finish,
because it records its removals only at the end.

### What is protected

The store, `db.db`, `.lock`, `README`, every stashed `patch` file and everything else that is not a
hook repository folder are named survivors, and Deguffer asserts that each survived. The plan says
how many stashed changes the store holds.

### What it costs you

Nothing for a project whose configuration pre-commit can still read. A project whose configuration
it cannot read, such as one on a drive that is not connected or one that was deleted, installs its
hooks again the next time pre-commit runs there, which pre-commit warns may take a few minutes.

### Why Tier 1

Every hook repository `gc` removes is a clone of a public repository at a fixed version, and
pre-commit installs it again by itself when a project next needs it. The stashed changes are the one
part with no other copy, and they are the part Deguffer leaves.

---

## PlatformIO cache and unused packages

**Tier 2 — costly to rebuild.** Not pre-selected.

| | |
| --- | --- |
| **Location** | `.cache` and `packages` in `%USERPROFILE%\.platformio`, unless moved |
| **Method** | `pio system prune --cache` for the cache. `pio system prune --core-packages --platform-packages` for the installed packages PlatformIO reports that nothing needs, offered only where it reports some |
| **Typical size** | The cache is small: 0.9 MB on one workstation, and about 72 MB on another. Superseded toolchains can be hundreds of MB each |

### What it is

PlatformIO is a build system for embedded development. Its core directory, `.platformio`, holds
everything it installed as well as its cache:

- **`.cache`** — the package archives it downloaded and the registry responses it received.
- **`packages`** — the toolchains, frameworks and tools that the installed development platforms
  use. These are gigabytes, and they are nearly all of the folder's size.
- **`platforms`** — the development platforms you installed.
- **`penv`** and **`python3`** — the Python that PlatformIO itself runs on.
- **`lib`** — the libraries you installed globally.

`packages` is not a package cache, whatever its name suggests. Most of it is required by a platform
you have installed. Part of it can be dead weight: when a platform is upgraded in place, the
toolchain versions it no longer requires stay behind, and nothing removes them.

### What Deguffer does

It asks `pio system info` where the core directory, the cache and the packages are, because
`PLATFORMIO_CORE_DIR` moves the core directory, and on Windows a `.platformio` at the root of your
profile's drive takes priority over the one in your profile. Where PlatformIO does not report a
location, Deguffer uses the default inside the core directory.

The row then offers up to two steps, each one chosen separately:

- **The cache.** Deguffer runs `pio system prune --cache --force`. `--cache` keeps the command to
  the cache alone, so agreeing to the cache never also agrees to the toolchains. `--force` answers
  the command's own prompt, which the confirmation you gave Deguffer has already answered.
- **The unused packages.** Deguffer first runs the same prune for the core and platform packages
  with `--dry-run`, which removes nothing, and offers only what PlatformIO names. The core packages
  it names are superseded versions of PlatformIO's own dependencies. The platform packages are ones
  that no installed platform requires. The step names the first five packages on PlatformIO's list,
  largest first, and counts the rest, so you can check a named package against your own boards
  before you agree. Where PlatformIO names nothing,
  no step appears. Where its answer cannot be read, only the cache is offered.

**The package figure is PlatformIO's own, not a measurement.** Measuring `packages` would count every
toolchain an installed platform still needs. On one workstation that was 5.7 GB, against a true
reclaim of zero. PlatformIO prints its total rounded, so the figure is shown as approximate.

Deguffer never decides for itself which toolchains are unused. That judgement belongs to the tool
that installed them, and no rule based on folder names can reproduce it.

A clean that you cancel while either command runs is left to finish. PlatformIO takes a package
folder that holds its `.piopm` record as installed, so a prune stopped part-way could leave a
half-removed package that the next build uses.

### What is protected

The core directory itself, **`packages`**, **`platforms`**, **`penv`**, **`python3`** and **`lib`**.
Deguffer builds these paths from the core directory PlatformIO reported, not from the default, and
asserts that all six survived the run. `packages` is on the list even though a step may remove
packages inside it. PlatformIO removes individual packages and never the folder, so a missing
`packages` folder afterwards would mean that something went wrong.

In Explore, Deguffer refuses everything in the core directory except `.cache`, and everything in
`packages`. Which packages nothing needs is PlatformIO's answer, and Explore cannot ask it.

### What it costs you

The next build downloads any archive it needs from the cache again. Where you also took the unused
packages, a build that wants one of them again downloads it, and a toolchain can be a download of
several gigabytes. Your installed platforms, every toolchain they require and your global libraries
are untouched.

### Why Tier 2, not Tier 1

Getting either part back is a download, and embedded toolchains are commonly fetched over
connections where that is a real cost.

---

## STM32Cube firmware package downloads

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement. Each zip is an item that can be kept.

| | |
| --- | --- |
| **Location** | The zips in `%USERPROFILE%\STM32Cube\Repository`, and in the repository STM32CubeMX's **Help > Updater Settings** names |
| **Method** | Delete each zip whose package is unpacked beside it, only while STM32CubeMX and STM32CubeIDE are closed |
| **Typical size** | Not measured: neither tool was on the machine this was researched on. One user reported that removing the zips cut a repository of over 40 GB to about a third |

### What it is

STM32CubeMX and STM32CubeIDE download each STM32 firmware package as a zip into a local repository,
unpack it into a folder beside the zip, and keep both:

```
%USERPROFILE%\STM32Cube\Repository\
    stm32cube_fw_f4_v1270.zip          (the download)
    STM32Cube_FW_F4_V1.27.0\           (the package your projects use)
    Packs\                             (packs from ST and other vendors)
```

The updater names a download after its package: the folder's name in lower case, with its dots
removed. STM32CubeIDE's log records it downloading and unpacking `stm32cube_fw_l4_v1180.zip` and then
the patch `stm32cube_fw_l4_v1181.zip`. ST's staff tell users who download a package from ST's website
to rename it the same way before they put it in the repository. The package's own `package.xml`, not
the zip's name, says which package and version it is.

### What Deguffer does

**It deletes a zip only where three things agree.** The zip is named as the updater names a
download, such as `stm32cube_fw_f4_v1270.zip`. The package folder with that name,
`STM32Cube_FW_F4_V1.27.0`, is beside it with its `package.xml`. And the zip, read from its directory
without unpacking it, holds that one folder and nothing else. Deguffer never turns the name back into
a version, because `v1115` reads as 1.11.5 and as 1.1.15. A zip that fails any check stays, and the
plan says why.

**The repository STM32CubeMX names is followed.** Its Updater Settings are saved as the
`RepositoryPath` line of `%USERPROFILE%\.stm32cubemx\plugins\updater\updater.ini`, as an open-source
tool that reads the file parses it. No copy of the file has been seen, so a value written in Java's
escaped form, `C\:\\Users\\...`, is read as well as a plain path, and a value in double quotes as well
as a bare one. Deguffer refuses the folder
if it is not a full path, a drive root, one of your own folders such as Documents, or a folder that
holds a temporary folder. It leaves a repository that is not on a disk in this computer alone,
because another computer may be installing a patch from it.

**A repository only STM32CubeIDE was told to use is not found.** STM32CubeIDE keeps its own copy of
the setting in each workspace, and nothing outside a workspace lists the workspaces. Such a
repository is not reclaimed, and nothing in it is touched.

**While STM32CubeMX or STM32CubeIDE is running, the zips are left alone.** Either can be downloading,
unpacking or patching in the repository, and a patch reads its base zip. So the plan leaves them
alone, Explore refuses them, and the question is asked again when you press Clean. Both process
names are published names, not checked against an installation. STM32CubeMX started with
`java -jar` runs as Java, and is not seen.

**§5.1 has nothing to prefer.** Neither tool has a command that removes a download and keeps its
package.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| The repository | Never a target. Only the zips inside it go |
| `STM32Cube_FW_*` package folders | The packages your projects use and build against. Tier 4 |
| A zip with no package beside it | STM32CubeMX may still need it to install that package |
| A zip that holds anything but its package, or that could not be read | Nothing shows that it is the package's download |
| A zip from ST's website, such as `en.stm32cubef4_v1-27-0.zip` | Not named as the updater names a download, so it was put there by hand |
| `Packs` | Packs from ST and other vendors, such as X-CUBE-AI |
| Anything else in the repository | Not classified, so Tier 4 |

Explore enforces the same rule: in the repository it allows only the zips the plan offers, and none
of them while either tool runs. Deguffer also refuses to look through a link.

### What it costs you

**The next patch needs the base package's zip again.** Your projects and the packages they use are
untouched. STM32CubeIDE was seen unpacking a package's zip again before it applied a patch to it, so
after a clean the next patch needs that zip back. No source says outright that the tools then
download it again, though that is the expected result. Installing a patch offline fails until you put the zip back in
the repository, so keep the zip of any package you patch offline.

### Why Tier 2

The issue that proposed this row said Tier 1, on the strength of an answer on ST's community: "You
should not need the ZIP files once they have been installed/unzipped". That is true of using a
package, and not of patching one. STM32CubeIDE's log shows it unpacking a base zip it already held,
with no download, before it applied the patch, and ST's staff describe the offline patch install as
putting the base zip in the repository first. Getting the zip back costs a download, or an offline
patch install that fails until the zip is put back, which is Tier 2's consequence.

Sources:

- Removing the zips, and the size it saved:
  <https://community.st.com/t5/stm32cubemx-mcus/uncluttering-the-repository/m-p/634809>
- The version in `package.xml`, and unpacking a package into the repository by hand:
  <https://community.st.com/t5/stm32cubemx-mcus/how-to-install-stm32cube-fw-f4-v1-27-0/m-p/51004>
- Renaming a download to `stm32cube_fw_f4_v1270.zip`, and installing a patch offline:
  <https://community.st.com/t5/stm32cubemx-mcus/how-do-i-install-stm32cube-mcu-package-for-stm32f4-series-1-27-1/td-p/90365>
  and <https://community.st.com/t5/stm32cubemx-mcus/how-to-install-a-patch-offline-in-the-stm32cube-ide/td-p/116004>
- STM32CubeIDE unpacking a base zip again before a patch, in a log committed to a public project:
  <https://github.com/jwachlin/Nanosleeper/blob/main/.metadata/.ide.log-2025-05-18.log>
- The `RepositoryPath` line of `updater.ini`, as an open-source tool reads it:
  <https://github.com/BakeSheep/EmberProbe-MCU-Flash-Debug/blob/5c982e622cafa92257acce41773cc9ff902e74f1/src/services/cubemxFirmware.js>
- STM32CubeIDE's own repository setting, stored per workspace:
  <https://github.com/kolod/st-link-loaders>

---

## GPU shader caches

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\NVIDIA\DXCache` and `GLCache`, `%USERPROFILE%\AppData\LocalLow\NVIDIA\DXCache`, `%LOCALAPPDATA%\Packages\<package>\AC\NVIDIA\DXCache` and `GLCache` in every packaged app, `%LOCALAPPDATA%\AMD\DX9Cache`, `DxCache`, `DxcCache`, `OglCache` and `VkCache`, `%LOCALAPPDATA%\Intel\ShaderCache`, `%USERPROFILE%\AppData\LocalLow\Intel\ShaderCache`, `%LOCALAPPDATA%\D3DSCache` |
| **Method** | Delete the recognised cache directories |
| **Typical size** | A few megabytes to several gigabytes. 3.2 GB was measured on one workstation, nearly all of it NVIDIA's `DXCache`. On another, the two NVIDIA folders held 163 MB and 161 MB |

### What it is

A shader is a small program that runs on the graphics card, and it arrives as source that has to be
compiled for the exact card and driver in front of it. Compiling is slow, so the driver keeps the
result. The next time the same shader is wanted it is loaded rather than rebuilt.

These caches are therefore a pure by-product. The driver keys every entry to its own version and
throws the lot away itself whenever it is updated, which is why a folder that has been growing for
a year can vanish on a Tuesday without anybody noticing.

Windows keeps one of its own beside the vendors': `%LOCALAPPDATA%\D3DSCache` is Direct3D's system
shader cache, holding one opaque container per application that has used it.

**NVIDIA keeps two, in two different parts of your profile.** One is under `%LOCALAPPDATA%\NVIDIA`
and the other under `AppData\LocalLow\NVIDIA`, which is where a program running with reduced
privileges writes because it may not write to the first. They are separate folders rather than one
folder seen twice, and on the machine they were measured on they were much the same size as each
other. A tool that clears only the first leaves about half of it behind.

Intel's driver does the same, with `AppData\LocalLow\Intel\ShaderCache`. On the machine it was
measured on, that was the only Intel shader cache: `%LOCALAPPDATA%\Intel` held none.

**NVIDIA's cache also appears inside each packaged app.** Windows runs a Store or packaged app in a
container, and gives it `%LOCALAPPDATA%\Packages\<package>\AC` in place of your local application
data. The driver rendering for that app writes `AC\NVIDIA\DXCache` there, and `AC\NVIDIA\GLCache`
for an app that draws through OpenGL, so there is more cache for each packaged app that has drawn
anything. The `DXCache` folders are small on most machines, about 7 MB across 19 apps on the one
measured, but a packaged game is where one would be large.

### What Deguffer does

It deletes the cache directories it recognises, one step each, so you can keep one vendor's and
clear another's. The two NVIDIA folders are separate steps for the same reason, so clearing one and
keeping the other is your choice to make. No graphics vendor ships a command that clears its own
shader cache, and deleting the directory is what every published instruction says to do.

Windows is the one exception, and it is unresolved rather than ruled out. Disk Cleanup carries a
"DirectX Shader Cache" item, but it runs as code rather than as a list of folders, so what it
actually clears is not something the registration reveals. Deguffer deletes `%LOCALAPPDATA%\D3DSCache`
directly because that is what it can name, offer and check afterwards.

Only `DXCache` is recognised in the LocalLow folder, because that is the only cache that has been
observed there. If NVIDIA writes a `GLCache` there on your machine, Deguffer leaves it alone and
says so, rather than assuming a name it has seen elsewhere applies here too. The same rule holds
in the LocalLow `Intel` folder, which only ever held `ShaderCache`. A packaged app's `AC\NVIDIA`
folder is recognised for both `DXCache` and `GLCache`, because the driver was seen writing each of
them there, and anything else in it is left alone.

The packaged apps' caches are listed under one heading, **NVIDIA, inside packaged apps**, one item
for each app, named by its package.

AMD's driver appears to keep one cache for each graphics interface: `DX9Cache` for Direct3D 9,
`DxCache` for Direct3D 10 and 11, `DxcCache` for Direct3D 12, `OglCache` for OpenGL and `VkCache`
for Vulkan. The five names come from a
[published listing of the folder](https://gist.github.com/ccae7ef1d1446f4450005de139c601c4) on a
Windows machine with AMD graphics, where every file shown in them is one of the driver's hash-named
blobs, and AMD's own Vulkan driver documentation names `VkCache` too. Some cleaners also list a
`GLCache` under `AMD`. That is NVIDIA's name, it was not in the listing, and Deguffer leaves a folder by that
name alone and says so.

AMD's *Reset Shader Cache* button lives inside AMD Software and has no command line, so Deguffer
deletes the folders, as it does for the other vendors.

`%LOCALAPPDATA%\D3DSCache` is the one entry removed whole rather than child by child. It has no
configuration to sit beside: everything in it belongs to Direct3D, arriving as opaque per-application
containers whose names could not be checked against anything. Its parent is your profile's local
application data, which Deguffer never enumerates and never touches.

### What is protected

Each vendor's folder itself, and everything in it Deguffer does not recognise.

**`%LOCALAPPDATA%\NVIDIA\accounts` is the one to know about.** It sits directly beside the two
NVIDIA caches and holds account and sign-in state, not shader blobs — and it is a file rather than a
folder, so the rule that classifies folders never sees it at all. Deguffer names it explicitly and
asserts it survived the run, the same treatment `gradle.properties` gets. The LocalLow `NVIDIA`
folder is protected the same way, by name, whether or not it currently holds one.

**`%LOCALAPPDATA%\AMD\CN` is AMD's equivalent.** AMD Software keeps its settings and per-game
profiles there, beside the caches. Deguffer names it too and asserts it survived the run.

Any other **folder** you find in there gets the same treatment: unrecognised means untouched, and
Deguffer says so and asserts it survived. `%LOCALAPPDATA%\Intel` in particular is a shared Intel
folder holding several unrelated products; Deguffer takes `ShaderCache` from it and tells you what
it is leaving behind. A **file** sitting loose in one of these folders is never a candidate either —
nothing Deguffer deletes here is a file — but only `accounts` is named, so only `accounts` gets the
explicit survival check.

**A packaged app's container is never touched.** `AC` holds the app's own web cache, cookies and
temporary files beside the driver's `NVIDIA` folder. Deguffer removes only the cache inside that
folder, and asserts afterwards that the container and the folder both survived.

Deguffer also refuses to delete through a link. If you have redirected `%LOCALAPPDATA%\D3DSCache` to
another drive with a junction, it removes nothing and tells you why: what the link points at is a
folder it never looked inside.

### What it costs you

A few seconds of stutter. The first time a game or 3D application draws a scene after the cache has
gone, the driver compiles those shaders again and then behaves exactly as before.

### Why Tier 1

Nothing here originated with you, and nothing has to be fetched to replace it. The content is
derived from shaders that are still on your disk, by a compiler that is still installed, and the
driver does the work without being asked. It is the clearest Tier 1 case Deguffer has: the cost is
measured in seconds and there is no path by which anything is lost.

---

## Chromium application caches

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | Any Chromium user-data folder one level under `%APPDATA%` or `%LOCALAPPDATA%`, any WebView2 user-data folder (`EBWebView`) up to six levels under them, each Chromium-based browser's own user-data folder, and the Steam client's and the Battle.net launcher's built-in browsers |
| **Method** | Delete the nine cache directories Chromium writes, per profile |
| **Typical size** | Tens of MB per application. 0.8 GB across ten applications was measured on one workstation, and a single heavily used chat client is reported at 2 to 5 GB. One browser's `Code Cache` alone came to 194 MB on the same workstation |

### What it is

A great many desktop applications are a web application with the Chromium browser engine wrapped
around it — chat clients, editors, note-takers, package-manager front ends. Each one runs a full
browser inside itself, and each one therefore keeps a full browser's caches: downloaded web content,
compiled JavaScript, and compiled graphics pipelines.

Because the engine is the same in all of them, the cache directories have the same nine names in
all of them, sitting in whatever data folder the vendor chose. That is what Deguffer recognises. It does
not need to know the application.

| Directory | What it holds |
| --- | --- |
| `Cache\Cache_Data` | Web content saved so the same thing is not fetched twice |
| `Code Cache` | JavaScript and WebAssembly compiled ahead of time |
| `GPUCache` | Compiled graphics pipelines |
| `GrShaderCache`, `ShaderCache` | Compiled graphics shaders, for the engine's renderer and for the graphics layer beneath it |
| `GraphiteDawnCache` | Compiled graphics pipelines, in a directory of its own beside `DawnGraphiteCache` |
| `DawnGraphiteCache`, `DawnWebGPUCache` | Compiled WebGPU pipelines |
| `DawnCache` | Compiled WebGPU pipelines, under the name older builds of the engine gave that cache. Battle.net's engine still writes it |

What sites' service workers stored for offline use, in `Service Worker\CacheStorage`, is in the same
folders and is not one of the nine. Removing it costs more than a slower start, so it is a Tier 2 row
of its own: [Chromium offline site storage](#chromium-offline-site-storage).

The browsers built on Chromium keep the same nine directories, but further down: under a vendor
folder and a product folder rather than directly in `%APPDATA%` or `%LOCALAPPDATA%`. Deguffer knows
where each of these keeps its folder, including the beta, developer and nightly builds:

| Browser | User-data folder |
| --- | --- |
| Google Chrome | `%LOCALAPPDATA%\Google\Chrome\User Data` (`Chrome Beta`, `Chrome Dev`, `Chrome SxS` and `Chrome for Testing` beside it) |
| Chromium | `%LOCALAPPDATA%\Chromium\User Data` |
| Microsoft Edge | `%LOCALAPPDATA%\Microsoft\Edge\User Data` (`Edge Beta`, `Edge Dev` and `Edge SxS` beside it) |
| Brave | `%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data` (`-Beta` and `-Nightly` beside it) |
| Vivaldi | `%LOCALAPPDATA%\Vivaldi\User Data` |
| Opera, Opera GX | `%APPDATA%\Opera Software\Opera Stable`, `Opera GX Stable` |

The Battle.net launcher is on the same list for the same reason. It embeds the engine through the
Chromium Embedded Framework, and keeps that browser's folder a level below its own, in
`%LOCALAPPDATA%\Battle.net\BrowserCaches`. Inside it the caches sit in a partition the launcher
names itself (`common` on the machine this was measured on, 220 MB), rather than in `Default`. The
launcher's own cache and logs beside that folder are two rows of their own:
[Battle.net launcher cache](#battlenet-launcher-cache) and
[Battle.net launcher logs](#battlenet-launcher-logs).

The Steam client is on the list too. Its built-in browser keeps a browser's whole folder, profile
and sign-in included, at `%LOCALAPPDATA%\Steam\htmlcache`, a level below Steam's own folder, so
the caches sit in `Default` and in the folder itself (120 MB of 129 MB on the machine this was
measured on). Steam's own cache beside the program is a row of its own:
[Steam HTTP cache](#steam-http-cache).

Many Windows applications show web content through Microsoft's WebView2, which is the Edge engine
embedded in another program: Teams, Outlook, OneDrive, Visual Studio, the Windows widgets and
Microsoft Store among them, and a good many applications from other vendors. WebView2 keeps the same
user-data folder as any other Chromium host, always in a directory called `EBWebView`, inside
whichever folder the application chose. One workstation had 19 of them, between two and six levels
under `%APPDATA%` or `%LOCALAPPDATA%`, and five were inside packaged applications' folders under
`%LOCALAPPDATA%\Packages`:

| Application's folder | WebView2 user-data folder |
| --- | --- |
| Directly in the data folder | `%LOCALAPPDATA%\<Product>\EBWebView` |
| A vendor and a product | `%LOCALAPPDATA%\Microsoft\OneDrive\EBWebView` |
| A packaged application | `%LOCALAPPDATA%\Packages\<package>\LocalState\EBWebView` |
| Deeper still | `%LOCALAPPDATA%\Packages\MSTeams_<id>\LocalCache\Microsoft\MSTeams\EBWebView` |

Deguffer lists each one under that folder's path, because `EBWebView` is the same in every
application and says nothing about whose it is.

### What Deguffer does

**It identifies the folder before it looks inside it.** Any directory on your disk may happen to be
called `GPUCache`, so a cache name is never on its own a reason to go in. Deguffer looks for
`Local State`, the file Chromium writes into the user-data folder it owns, and only a folder holding
that file is examined at all. The browser table above only says where to look: a browser's folder
has to hold `Local State` too, and so does a directory called `EBWebView`.

It looks for that file directly inside `%APPDATA%` and `%LOCALAPPDATA%`, and directly inside each
packaged application's redirected copies of them (see [Packaged applications](#packaged-applications)).
To find WebView2's folders, Deguffer looks through the directories under `%APPDATA%` and
`%LOCALAPPDATA%` down to six levels. It does not follow a link, it does not look inside your
temporary folder, and it does not look inside another Chromium user-data folder. Everything in one
of those that Deguffer does not recognise is left alone, so a WebView2 folder inside it is left
alone too. Edge keeps one for signing in, inside its own user data, and that is why.

The framework Battle.net uses writes `LocalPrefs.json` instead, into the folder and into each
partition inside it. Deguffer accepts that file only where Battle.net keeps its folder, because an
application of any kind might give its settings that name. A partition is any directory in the
folder that holds its own `LocalPrefs.json`, so the launcher's choice of name never has to be
guessed, and a directory without the file is not looked inside.

Within such a folder it removes exactly the nine directories above and nothing else, one step each,
so you can clear one application and keep another. Where an application keeps several profiles —
`Default`, `Profile 1` and so on — each profile's caches are their own steps too, so you can clear a
dormant profile and leave the one you use signed in and warm. In a WebView2 folder, a profile the
application named for itself sits in a `WV2Profile_<name>` directory beside `Default`, and it is
treated exactly as `Default` is. Teams keeps all of its cache, and all of its sign-in state, in one
of those.

`Cache` is **not** removed, only `Cache_Data` inside it. It is left standing for the same reason
any unrecognised folder is: Deguffer takes the directory it recognises, never the one holding it. The
plan says so, so you are not left wondering why the folder is still there afterwards. This row
leaves `Service Worker` alone whole.

### What is protected

**Everything else in the folder, and this is the folder where that matters most.** Sitting directly
beside the caches, in the same naming style, are:

| Neighbour | What it really is |
| --- | --- |
| `Local Storage`, `Session Storage` | Application state and drafts |
| `IndexedDB` | Offline application data |
| `Service Worker` | Each site's service worker, and what it stored to work offline, which is [a row of its own](#chromium-offline-site-storage) |
| `Cookies`, `Network\Cookies` | Your sign-in cookies |
| `Login Data` | Saved usernames and passwords |
| `Web Data` | Saved addresses and payment cards |
| `Local State`, or `LocalPrefs.json` in Battle.net's folder and each of its partitions | Application settings, and the key that decrypts the three above |

Nothing outside the nine names is ever a candidate, whatever it is called — a directory named
`SuperCache` stays exactly where it is. Deguffer asserts afterwards that every one of these
survived, the ones that are files rather than folders included — those would otherwise never be
checked at all, because the rule that classifies a folder never sees a file.

Deguffer also refuses to delete through a link. If you have redirected an application's cache to
another drive with a junction, it removes nothing there and tells you why. The same applies to a
browser's folder and every folder above it: if you have moved `%LOCALAPPDATA%\Microsoft` onto
another drive with a link, Deguffer names the link and leaves Edge alone.

### What it costs you

Each application starts more slowly once. It fetches the web content it had cached, recompiles its
scripts, and then behaves exactly as before.

**You stay signed in, and nothing that works offline stops doing so.** Sign-ins, saved passwords,
settings and offline data are all in the neighbouring directories, not in the nine.

Close the applications first if you can. A running one keeps its cache files open, and anything held
open is left in place rather than removed. Edge can keep running in the background after its last
window closes, so check the notification area for it.

Where Deguffer can see that a running program is using a folder, it leaves the whole folder alone and
says which program it is. WebView2 names the folder it is using when it starts, so this is how a
WebView2 application that is open is kept out of the clean. Deguffer asks again just before it
removes each cache, in case the application started after the preview. Some parts of Windows, such
as the widgets and the Start menu search, run WebView2 almost all the time, so their folders are
usually left alone.

### Why Tier 1

Every one of the nine is derived content with an authoritative source elsewhere: web content the
server still has, and compiled output of scripts that are still on your disk. The engine refills all
of it without being asked, and the cost is a slower first launch.

### Packaged applications

An application installed as a package, from the Microsoft Store or from its vendor's own MSIX
installer, does not write to `%APPDATA%` or `%LOCALAPPDATA%`. Windows keeps what it creates there in
"a per-user, per-package private location"
([how packaged desktop apps run](https://learn.microsoft.com/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)),
which is `LocalCache\Roaming` and `LocalCache\Local` inside the package's folder:

| Installed | Where an Electron application keeps its Chromium folder |
| --- | --- |
| Unpackaged | `%APPDATA%\<App>` |
| As a package | `%LOCALAPPDATA%\Packages\<package>\LocalCache\Roaming\<App>` |

So Deguffer looks one level into each package's `LocalCache\Roaming` and `LocalCache\Local` exactly
as it looks one level into `%APPDATA%` and `%LOCALAPPDATA%`, and a folder there needs the same
`Local State` file. On the machine this was measured on, a packaged Electron application kept its
marker, `Cache`, `Code Cache`, `GPUCache` and the two Dawn caches there, beside its sign-in state
and a virtual machine's files. Deguffer lists it under its folder's name followed by `(packaged)`,
because the same application can be installed both ways and each keeps a folder of its own.

**`LocalCache` is not a cache.** Microsoft defines it as files that are left out of backup and
restore, and on the same machine it held a virtual machine's disk and the Python packages the
Microsoft Store edition of Python installed. Nothing is removed for being in it: only the nine
Chromium directories inside an identified folder are, and a folder further down, in `LocalLow`, or
in `LocalCache` itself is not identified. A packaged application's WebView2 folder is found by its
own name, as before.

### Not reached: WebView2 folders further down

A WebView2 folder more than six levels under `%APPDATA%` or `%LOCALAPPDATA%` is not looked for, and
nor is one inside your temporary folder or inside another application's Chromium folder. Nothing in
one of those is removed.

### Not reached: what a browser keeps beside its profiles

Edge keeps `component_crx_cache` and `extensions_crx_cache` in its user-data folder, beside the
profiles, and chat clients built on the engine keep `component_crx_cache` too. That one holds
component updates waiting to be installed rather than a cache. Nothing has established what removing
either of them costs, so both stay in place.

Opera keeps its web cache in `%LOCALAPPDATA%\Opera Software\Opera Stable`, apart from its settings.
That folder holds no `Local State`, so Deguffer does not identify it, and Opera's web cache stays in
place. Any of the nine that Opera keeps beside its settings in `%APPDATA%` is reached.

---

## Chromium offline site storage

**Tier 2 — costly to rebuild.** Not pre-selected.

| | |
| --- | --- |
| **Location** | `Service Worker\CacheStorage` in every profile of every Chromium user-data folder that [Chromium application caches](#chromium-application-caches) reaches |
| **Method** | Delete that one directory, per profile |
| **Typical size** | Not measured separately. Sites that work offline, and web applications installed from the browser, keep the most |

### What it is

A site can install a *service worker*: a script the browser keeps for it, which can answer the
site's requests without the network. The service worker stores pages, scripts, pictures and data in
Cache Storage, so the site loads quickly and works without a connection. A web application you
installed from the browser usually depends on it to work offline.

Chromium counts this storage as site data. Its own "Clear browsing data" removes it with "Cookies and
other site data", not with "Cached images and files". The browser removes it by itself only when the
disk runs short, and then a whole site at a time.

### What Deguffer does

It finds the folders exactly as [Chromium application caches](#chromium-application-caches) does,
and removes only `CacheStorage` from inside each `Service Worker` directory, one step per profile.

### What is protected

Everything that row protects, and the rest of `Service Worker`:

| Neighbour | What it really is |
| --- | --- |
| `Service Worker\Database` | Which service worker is registered for which site |
| `Service Worker\ScriptCache` | The service workers' own scripts |

Both stay, so every service worker stays registered and can fetch what it had stored again. The
nine engine caches beside `Service Worker` belong to the other row. This row leaves them in place,
and does not report them as left alone, because a clean with both rows ticked removes them.

### What it costs you

**A web application that worked offline does not work offline until you next open it online.** It
then fetches what its service worker had stored. Sites that do not work offline only load more
slowly once.

What the server still has comes back. A site can also keep things in this storage that exist nowhere
else, and those do not come back.

Close the browsers and applications first if you can. The in-use rules are the same as for
[Chromium application caches](#chromium-application-caches).

### Why Tier 2

Tier 1 promises a slower next use and nothing else. Here the cost is offline use, until each site is
next opened online, and occasionally something a site kept only here. That is a real cost to someone
who relies on a web application offline, so the row is offered and never selected for you.

VS Code's webview storage and the Epic Games launcher's store keep a `CacheStorage` of their own,
and their rows remove it at Tier 1. There it holds what an editor view or the store's own pages
fetched. Losing it costs those pages a slower load, not a web application you rely on offline: an
editor view loads its content from the editor, and the store sells nothing without a connection.

---

## VS Code editor caches

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | Any Code - OSS editor's folder one level under `%APPDATA%` — `Code`, `Code - Insiders`, `VSCodium`, `Cursor` and the rest |
| **Method** | Delete the four cache directories the editor writes, plus the web cache inside each webview partition |
| **Typical size** | 2.0 GB was measured on one workstation for a single editor |

### What it is

Visual Studio Code is a Chromium application, so [Chromium application
caches](#chromium-application-caches) above already reaches the nine engine cache directories inside
its folder. Those nine are the small part. The editor keeps four more caches of its own, under names
that belong to VS Code rather than to Chromium. On the measured machine the engine caches came to about
15 MB and these four to 2.0 GB.

| Directory | What it holds |
| --- | --- |
| `CachedData` | The editor's own code, compiled ahead of time, in one folder per build. Sixteen builds were present on the measured machine, of which at most one is installed |
| `CachedExtensionVSIXs` | The installer package of every extension the editor downloaded, kept after it installed it. 775.6 MB across 22 files, two of them successive builds of the same extension at 103 MB each |
| `CachedExtensions`, `CachedProfilesData` | The result of the last extension scan, once overall and once per editor profile |
| `WebStorage\<n>\CacheStorage` | Web content one webview saved so it would not fetch the same thing twice. It is the same format as `Service Worker\CacheStorage`, under a different parent, but it holds only what an editor view fetched, so it stays Tier 1 where [a site's offline storage](#chromium-offline-site-storage) is Tier 2 |

Because every editor built on the Code - OSS base writes the same names into its own `%APPDATA%`
folder, one set of rules reaches all of them. Deguffer does not need to know the editor.

### What Deguffer does

**It identifies the folder before it looks inside it.** `CachedData` is a name any directory on your
disk may happen to have, so a cache name is never on its own a reason to go in. A folder is examined
only if it holds *both* Chromium's `Local State`, which says an Electron application owns it, and
`User\globalStorage\state.vscdb`, which the editor's own storage service creates on first run.

Within such a folder it removes exactly the directories above and nothing else, one step each, so
you can clear one editor and keep another, or clear the extension packages and keep the compiled
code.

`WebStorage` is **not** removed, and neither is any of the numbered folders inside it. Each of those
is one webview's storage, holding what that view *saved* beside what it merely cached, so Deguffer
takes the one recognised cache inside each and leaves the folder standing. The plan says so, so you
are not left wondering why those folders are still there afterwards.

**`CachedData` goes whole, including the folder for the build you are running.** The editor names
each folder after the build that wrote it, and a folder for a build you no longer have can never be
used again — but nothing inside the editor's folder records which build is installed, so Deguffer
cannot tell them apart without guessing, and guessing is the one thing it will not do. Keeping the
live build's folder would save you very little in any case: it is compiled output of code still on
your disk, so the whole cost of removing it is one slower start.

The installed extensions are in a separate folder, `%USERPROFILE%\.vscode\extensions` for VS Code
itself, which this row never enters. What the editor leaves there from installs it never finished is
the [unfinished extension installs row](#vs-code-unfinished-extension-installs)'s.

### What is protected

**Everything in `User`, which is the most valuable directory in the folder.** The founding audit
measured `workspaceStorage` alone at 11.3 GB, and this row treats none of it as a cache. The one
exception is a browser an extension downloaded for itself, which the
[extension browsers row](#vs-code-extension-browsers) removes from that extension's storage, and
nothing beside it:

| Neighbour | What it really is |
| --- | --- |
| `User\workspaceStorage` | The state of every workspace you have opened — the editors, terminals and layout the editor restores |
| `User\globalStorage` | What every installed extension has stored: sign-ins, indexes and its own settings |
| `User\History` | Your local undo history. For a file you never committed it is the only copy of what came before |
| `User\settings.json`, `User\keybindings.json`, `User\snippets`, `User\profiles` | Everything you have configured |

Nothing outside the recognised names is ever a candidate, whatever it is called — a folder named
`CachedSomethingNew` stays exactly where it is, and so does anything Deguffer finds inside a webview
partition that is not the one cache it recognises. Deguffer asserts afterwards that each of the
directories above survived.

The folder holds Chromium's `Local State` as well, so the [Chromium rows](#chromium-application-caches)
reach it too, the [log row](#vs-code-editor-logs-and-crash-reports) works in the same folder, and
the [extension browsers row](#vs-code-extension-browsers) works inside `User\globalStorage`.
Each row leaves what another row removes there, such as `Code Cache` or `logs`, out of what it
reports as left alone and out of what it asserts, because a clean with both rows ticked removes it.
Anything no row removes is asserted by every row that reaches the folder.

Deguffer also refuses to delete through a link. If you have redirected one of these caches to
another drive with a junction, it removes nothing there and tells you why.

### What it costs you

The editor starts more slowly once. It recompiles its own code, rescans your installed extensions,
and then behaves exactly as before. Your extensions themselves are installed elsewhere and are
untouched; only the downloaded installer packages go, and the marketplace supplies one again if it
is ever needed.

Close the editor first if you can. A running one keeps files open, and anything held open is left in
place rather than removed.

### Why Tier 1

Every one of these is derived content with an authoritative source elsewhere: the editor's own code
is on your disk, the extension packages are in the marketplace, and the webview content is on the
server that served it. The editor refills all of it without being asked.

---

## VS Code editor logs and crash reports

**Tier 3 — permanent: user data in a cache costume.** Never pre-selected.

| | |
| --- | --- |
| **Location** | `logs` and `Crashpad`, in the same editor folder as the caches above |
| **Method** | Delete the two directories |
| **Typical size** | 0.29 GB was measured on one workstation, across 65 sessions |

### What it is

The editor writes a new folder under `logs` **every single time it starts**, holding what it and
every installed extension wrote to their output channels. It removes none of them. `Crashpad` beside
it is the crash reporter's database: the dump and the metadata for every time the editor stopped
unexpectedly.

Both grow for as long as the editor is installed. On the measured machine `logs` held 141.7 MB
across 65 session folders, and `Crashpad` 152.9 MB.

### What Deguffer does

It removes the two directories, one step each, in every editor folder it identifies — the same two
positive tests as the caches above. The directories themselves are re-created the next time the
editor starts.

### What is protected

The same `User` tree as above, named the same way and asserted to survive in the same way. The
editor's **caches** are left in place here: they are offered separately, under Tier 1, because a
Tier 3 confirmation is not the one you should be giving to delete a regenerable cache. Because they
belong to that row, and to the Chromium rows for the engine's caches, this row does not report them
as left alone or assert that they survived. A clean with both rows ticked removes them.

### What it costs you

**Permanently.** Nothing re-creates the log of a session that has already ended, or the dump of a
crash that will not happen again to order. If an extension author has asked you for a log, this is
where it is. If you are halfway through a bug report, the evidence is here and there is no other
copy.

There is no age cut-off, deliberately. A log written this morning may be exactly the one you need,
and Deguffer will not decide that for you: the tier keeps the row unselected and the confirmation
says plainly that the loss is permanent. If you want a cut-off, the guard on recently changed files
is yours to set, and it protects the session you are running now without anything having to guess
which one that is.

### Why Tier 3

Tier 1 requires that whatever produced the content re-creates it on demand, so that nothing is lost.
Nothing re-creates a record of something that happened. This is the same judgement as [crash dumps
and error reports](#crash-dumps-and-error-reports) and [Windows servicing
logs](#windows-servicing-logs) below, for the same reason.

---

## VS Code C/C++ IntelliSense cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Microsoft\vscode-cpptools` |
| **Method** | Delete `ipch`, and each workspace's database folder |
| **Typical size** | 6.0 GB on the machine the spec was written against |

### What it is

The C/C++ extension for Visual Studio Code keeps an IntelliSense database for every workspace in
which you opened C or C++ files. It is what makes go-to-definition and completion answer quickly.
The folder holds two kinds of thing:

- **`ipch`** — precompiled headers, shared by every workspace, that only speed up IntelliSense.
- **One folder per workspace**, named by a hash, each holding that workspace's browse database
  (`.BROWSE.VC.DB`) and the SQLite files beside it.

The folder is never trimmed. It gains a database for every workspace you open and keeps it after the
project is gone.

### What Deguffer does

It deletes `ipch`, and each workspace's database folder. Each one is its own item, listed with when
it was last written, so you can keep the workspaces you still use. `ipch` covers every workspace at
once, so it shows no date.

There is no eviction command to prefer under §5.1. The extension's own reset is a command in the
editor's command palette, which has no command-line form and clears only the workspace that is open.

**A workspace's folder is recognised by what it holds, not by its name.** A hash proves nothing, so
Deguffer reads the folder's listing, and opens no file in it. The folder qualifies only if it holds at least
one file, no subfolder, and nothing but browse database files. The leading part of the database's
file name comes from the workspace, and the `C_Cpp.default.browse.databaseFilename` setting can
change it, so only the end of the name is matched. One unexpected entry, or a folder Deguffer cannot
read, keeps the whole folder in Tier 4.

A child that is a link is named in the plan and left alone, because Deguffer does not delete through
a link.

### What is protected

The `vscode-cpptools` folder itself, and every child of it that Deguffer did not recognise, links
included. The deleted folders and the spared ones look the same and differ only in what they hold,
so the run asserts that each spared folder survived by name, not only the folder around them.

In Explore, Deguffer refuses everything in the folder except `ipch`, because Explore cannot see what
a workspace folder holds.

The extension keeps its databases open while the editor runs, and Microsoft's own advice is to clear
them with the editor closed. Deguffer warns you when VS Code or the extension's language server is
running.

### What it costs you

The next time you open a C or C++ workspace, the extension rebuilds its database and its precompiled
headers. Go-to-definition, completion and the error squiggles are slow or incomplete until that
finishes, and then everything behaves as before.

### Why Tier 1

Everything removed is derived from source files that are still on your disk, by an extension that
is still installed, and the extension rebuilds it without being asked. Microsoft's own guidance is
that everything the extension writes to this folder may be deleted.

---

## Claude Code MCP server logs

**Tier 3 — permanent: user data in a cache costume.** Never pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\claude-cli-nodejs\Cache\<project>\mcp-logs-<server>` |
| **Method** | Delete each server's log folder |
| **Typical size** | 320 KB across 242 files on the machine this was measured on, the oldest ten weeks old |

### What it is

Every time Claude Code starts an MCP server, it writes what that server reported to a new file, in a
folder per server per project. The folders sit outside Claude Code's own folder, and
`CLAUDE_CONFIG_DIR` does not move them. On the measured machine, eleven of the files were older than
the 30 days after which Claude Code removes a session's own folders, so nothing clears them.

### What Deguffer does

It removes each `mcp-logs-<server>` folder, one step each, and shows when each was last written to.
Nothing else in a project's folder is recognised.

### What is protected

The cache folder, the `claude-cli-nodejs` folder above it, every project's folder, and everything in a
project's folder that is not a server's log folder.

### What it costs you

**Permanently.** Nothing re-creates the log of a server run that has already ended. If a server's
author has asked you for its log, this is where it is.

There is no age cut-off, deliberately, for the reason given for the VS Code logs above: the log you
need may be this morning's. The guard on recently changed files is yours to set on top of that.

### Why Tier 3

Tier 1 requires that whatever produced the content re-creates it on demand, so that nothing is lost.
Nothing re-creates a record of something that happened. This is the same judgement as [VS Code editor
logs and crash reports](#vs-code-editor-logs-and-crash-reports) above, for the same reason.

---

## Claude Code rewind snapshots

**Tier 3 — permanent.** Never pre-selected.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.claude\file-history\<session>`, or inside `CLAUDE_CONFIG_DIR` where that is set |
| **Method** | Delete each session's snapshot folder |
| **Typical size** | About 105 MB across 6,279 files on the machine this was measured on |

### What it is

Before Claude Code edits a file, it saves a copy, so that a session can be rewound to how its files
were. It keeps one folder of these per session in its own folder. Claude Code removes a session's
folder itself once nothing has written to it for its retention period, 30 days unless you changed it.

### What Deguffer does

It removes each session's folder, one step each, and shows when each was last written to.

- **A session is dated by its folder, never by the snapshots in it.** A snapshot keeps the date of
  the file it copied. On the measured machine, 574 of 1,159 sampled snapshots were more than an hour
  older than their folder, some by five months. Dated by its files, a session in use this morning
  would look months old.
- **A session Claude Code lists as running is left alone**, and each entry in that list is checked
  against Windows. If the list cannot be read, no session is offered, and the row says so. The list is
  read again when you press Clean, and each session's snapshots are checked against a reading no more
  than a second old before they are removed, so a session you resume after the scan keeps every
  snapshot it may rewind to.
- **Nothing written in the last 7 days is offered**, whatever the list says, and whatever the guard on
  recently changed files is set to. A session can run for days. The same cut-off applies again when you
  press Clean, so a session you resume after the scan keeps the snapshots it has taken since.
- **Only a folder named for a session is recognised.** Anything else in `file-history` is left alone.

### What is protected

Claude Code's folder, `file-history` itself, the folder of any session that is running or was written
to in the last 7 days, and everything in `file-history` that is not a session's folder. The rest of
Claude Code's folder is outside this row: [Claude Code session leftovers](#claude-code-session-leftovers)
and [Claude Code conversations](#claude-code-conversations) cover it.

### What it costs you

**Permanently.** Those sessions can no longer rewind the files they edited to how they were before.
The files as they are now, your conversations and your settings are untouched, and new sessions take
their own snapshots as before.

With the typed confirmation turned on, clearing this and
[Claude Code MCP server logs](#claude-code-mcp-server-logs) in one pass means typing both names. They
are separate rows because what each must leave standing, and how each decides that something is
finished with, differ. VS Code has three rows for the same reason.

### Why Tier 3

Nothing re-creates a snapshot. It is the record of a file as it was, which is the judgement made for
[crash dumps and error reports](#crash-dumps-and-error-reports).

---

## Claude Code conversations

**Tier 3 — permanent.** Never pre-selected.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.claude\projects\<project>\<session>.jsonl` and the `<session>` folder beside it, or inside `CLAUDE_CONFIG_DIR` where that is set |
| **Method** | Delete each conversation, and its session's folder, one session at a time |
| **Typical size** | About 6.7 GB across 1,405 conversations and their folders on the machine this was measured on, where Claude Code was set to keep them for two years |

### What it is

Claude Code saves every conversation, so that you can resume it: the messages, every tool call and
its result. Beside each conversation is a folder of the same name, holding what its subagents said
and the tool output it set aside. Claude Code deletes both itself once nobody has used them for its
retention period, `cleanupPeriodDays`, which is 30 days unless you changed it.

### What Deguffer does

**This row is for control, not for space.** Everything here goes on its own once its retention period
runs out, so removing a conversation brings its deletion forward rather than freeing space that would
otherwise stay taken. Each item says when Claude Code would have deleted it anyway.

It lists each session by the title Claude Code shows for it, grouped by project, with when it
started and when it expires. A session is two items, the conversation and its folder, so that either
can stay. Keeping a session keeps both.

- **A session Claude Code lists as running is left alone**, and each entry in that list is checked
  against Windows. If the list cannot be read, no conversation is offered, and the row says so.
- **Every conversation in a project Claude Code is running in is left alone.** A running session can
  resume any conversation in its project. A session counts as in a project if it is working in it or
  inside it, or if it started there and has since moved, into a worktree for example. A project is
  the folder as Claude Code wrote it: Claude Code names a project by the text of the folder it was
  started in, so a session started in `S:\app`, with `S:` a `subst` letter for `C:\Users\<user>\src`,
  is in a different project from `C:\Users\<user>\src\app` and cannot resume that one's conversations.
- **If any project folder cannot be listed, no conversation is offered.** Which folders are a session's
  is answered across every project folder.
- **A session goes whole or not at all.** If anything in its folder was written in the last 7 days, the
  conversation stays too, and if the conversation is written to after the scan, both stay.
- **Nothing used in the last 7 days is offered**, whatever the list says, and whatever the guard on
  recently changed files is set to. A conversation is written to all the time it is in use.
- **A conversation Deguffer cannot place in a project is not offered.** The format is Claude Code's
  own and changes between versions, and a conversation that cannot be described cannot be chosen.
  The row says how many it left.
- **The list is read again when you press Clean**, and each item is checked against a reading no
  more than a second old before it is removed, so a conversation you resume after the scan, or one in
  a project you open after it, stays.
- **The title, project and date are read from the start and the end of each conversation**, never
  more. The last line of a conversation is the last thing you typed, word for word, and it is never
  shown. Deguffer records the path, project and start of each conversation it read, with the size and
  time it had then, in `%LOCALAPPDATA%\Deguffer\claude-code-placements.bin`, so that the next scan opens
  only the conversations that changed. The record never holds a title, and a record that cannot be read
  is no record.

The expiry date is the one your own Claude Code settings set. A project's settings, or your
organisation's, can set a different period, and the row says so.

§5.1 was asked, and the answer is no. Claude Code's own purge removes a whole project's conversations
and memory together, and nothing removes one conversation.

### What is protected

Claude Code's folder, `projects`, every project folder, each project's `memory`, `.credentials.json`,
every conversation that is running, is in a project Claude Code is running in, was used in the last
7 days or could not be read, the folder of each of those sessions, and anything in a project folder that is not a conversation or a
session's folder, such as a conversation Claude Code set aside. A session folder whose conversation
has already gone is outside this row: [Claude Code session leftovers](#claude-code-session-leftovers)
covers it.

### What it costs you

**Permanently.** Those conversations cannot be resumed or read again. Claude Code would have deleted
each of them on the date shown, so what you lose is the rest of that time. Your other conversations,
each project's memory, your settings and your sign-in are untouched.

With the typed confirmation turned on, clearing this and
[Claude Code rewind snapshots](#claude-code-rewind-snapshots) in one pass means typing both names.
They are separate rows for the reason that row gives.

### Why Tier 3

Nothing re-creates a conversation. It is the record of what was said, which is the judgement made
for [crash dumps and error reports](#crash-dumps-and-error-reports).

---

## Firefox caches

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Mozilla\Firefox\Profiles\<profile>`, for each profile `profiles.ini` names, and the same under `zen`, `Waterfox`, `librewolf` and `Floorp` |
| **Method** | Delete five recognised cache directories, per profile |
| **Typical size** | 350 MB across the five in one profile on the machine this was measured on, of which `cache2` was 322 MB |

### What it is

Firefox is not Chromium, so nothing the Chromium provider recognises applies to it. It also keeps a
profile in **two** places rather than one, and the split is the whole of why this is safe:

| Half | Where | What is in it |
| --- | --- | --- |
| **Roaming** | `%APPDATA%\Mozilla\Firefox\Profiles\<profile>` | Bookmarks, history, saved passwords, certificates, every preference |
| **Local** | `%LOCALAPPDATA%\Mozilla\Firefox\Profiles\<profile>` | The disk cache and the other files Firefox refills by itself |

Deguffer plans against the local half only. Nothing in the roaming half is ever a candidate, whatever
it is called.

| Directory | What it holds |
| --- | --- |
| `cache2` | Web content saved so the same thing is not fetched twice |
| `startupCache` | Interface and script data Firefox precompiles for its own start-up |
| `safebrowsing` | The Safe Browsing lists Firefox checks sites against |
| `thumbnails` | The page images on the new-tab page |
| `jumpListCache` | Icons for Firefox's taskbar jump list |

### Browsers built from Firefox

Zen, Waterfox, LibreWolf and Floorp keep exactly the same profile, split the same way, under a folder
named for themselves instead of `Mozilla\Firefox`. Firefox's engine picks that folder from the
browser's own `application.ini`: its `Profile` value where it sets one, and `Vendor\Name` where it
does not. Each fork sets one, read from its released Windows build:

| Browser | Folder under `%APPDATA%` and `%LOCALAPPDATA%` | Process |
| --- | --- | --- |
| Firefox | `Mozilla\Firefox` | `firefox.exe` |
| Zen | `zen` | `zen.exe` |
| Waterfox | `Waterfox` | `waterfox.exe` |
| LibreWolf | `librewolf` | `librewolf.exe` |
| Floorp | `Floorp` | `floorp.exe` |

They are part of this row rather than rows of their own: the caches, the tier and the cost are
Firefox's. Each is read only through the `profiles.ini` in its own folder, and each profile's caches
are listed under the browser's name as well as the profile's. A portable build keeps its profile
beside the program and has no register in either folder, so Deguffer does not find it.

### What Deguffer does

**It asks Firefox which directories are profiles.** `%APPDATA%\Mozilla\Firefox\profiles.ini`, and
the same file in each fork's folder, is Mozilla's own register of them, and a directory it does not name as a profile is never entered — a
directory called `cache2` in a folder nobody registered is left exactly where it is. Each profile's
caches are their own steps, so you can clear one profile and leave another alone.

Firefox has no command that clears its cache from outside the running browser, so these are deleted
directly rather than by asking the tool, and only by exact name.

**A profile you moved somewhere yourself is reported and not examined.** Where `profiles.ini` records
an absolute path, Firefox keeps that profile's cache in the same directory as its bookmarks and
passwords rather than separately from them, and the argument above stops applying. Deguffer says so
in the plan instead of guessing. The same goes for a relative path that climbs out of Firefox's own
folder. Either way, Explore refuses to remove that profile or anything inside it. A profile kept at
the top of a drive or share is the exception: Explore refuses its bookmarks, passwords and settings
by name, and leaves the rest of a local drive to you. Explore removes nothing from a share.

### What is protected

**The whole roaming half, and everything in the local half that is not one of the five.** A profile
kept outside Firefox's folder is protected the same way. Deguffer asserts afterwards that these
survived:

| Neighbour | What it really is |
| --- | --- |
| `places.sqlite` | Your bookmarks and browsing history |
| `key4.db` | The key that decrypts your saved passwords |
| `logins.json` | Your saved usernames and passwords |
| `cert9.db` | The certificates and exceptions you have accepted |
| `prefs.js` | Every setting you have changed |
| `profiles.ini` | The register itself. Losing it loses every profile |

`remote-settings` is the one directory Deguffer names and then leaves alone. It is datasets Firefox
synchronises for itself, most of it the Firefox Suggest data, and it was four fifths of the local
profile on the machine this was measured on — 1.5 GB of a 1.9 GB folder. It is not user data, but
Mozilla documents no way to remove it and nobody has established what re-downloading it would cost,
so Deguffer measures it, tells you how big it is, and does not offer it.

Deguffer also refuses to delete through a link, and it checks the whole path rather than just the
last folder. If you have moved `%LOCALAPPDATA%\Mozilla` onto another drive with a junction, it
removes nothing there and tells you why.

### What it costs you

Firefox fetches pages from the network rather than from disk for a while, and rebuilds its startup
cache the first time it opens, so one start is slower. The Safe Browsing lists are downloaded again
shortly after that start, and the new-tab thumbnails are drawn again as you revisit the pages.

**Bookmarks, history, saved passwords, open tabs and settings are untouched.** They are all in the
other half of the profile, which Deguffer never removes anything from.

Close the browser first if you can. A running browser keeps its cache files open, and anything held open
is left in place rather than removed.

### Why Tier 1

Every one of the five is derived content with an authoritative source elsewhere: pages the server
still has, lists Mozilla still publishes, and compiled output of code that is still on your disk.
Firefox refills all of it without being asked.

---

## Thunderbird caches

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Thunderbird\Profiles\<profile>`, for each profile `profiles.ini` names |
| **Method** | Delete three recognised cache directories, per profile |
| **Typical size** | 124 KB in a new profile on Thunderbird 159, nearly all of it the startup cache. A profile in use grows with the web content Thunderbird has fetched |

### What it is

Thunderbird is built on Firefox's engine and keeps its profiles the same way, in two halves, under
its own folders rather than below a `Mozilla` folder:

| Half | Where | What is in it |
| --- | --- | --- |
| **Roaming** | `%APPDATA%\Thunderbird\Profiles\<profile>` | Your mail, address books, calendars, saved passwords, OpenPGP keys and every setting, your accounts among them |
| **Local** | `%LOCALAPPDATA%\Thunderbird\Profiles\<profile>` | The disk cache and the other files Thunderbird refills by itself |

A new profile on Thunderbird 159 held these three in its local half, and nothing else:

| Directory | What it holds |
| --- | --- |
| `cache2` | Content Thunderbird downloaded and kept so it would not fetch the same thing twice |
| `startupCache` | Interface and script data Thunderbird precompiles for its own start-up |
| `safebrowsing` | Where the engine keeps its Safe Browsing lists |

### What Deguffer does

The same as for Firefox. It reads `%APPDATA%\Thunderbird\profiles.ini` to learn which directories
are profiles, deletes only the three directories above by exact name from each profile's local
half, reports a profile kept somewhere else instead of examining it, and refuses to delete through
a link anywhere on the way.

Firefox's other caches, `thumbnails` and `jumpListCache`, were not in the measured profile, so in a
Thunderbird profile they are not recognised and are left alone.

### What is protected

**The whole roaming half, and everything in the local half that is not one of the three.**
Deguffer asserts afterwards that these survived:

| Neighbour | What it really is |
| --- | --- |
| `Mail`, `ImapMail`, `News` | Your mail and newsgroups |
| `calendar-data` | Your local calendars |
| `abook.sqlite`, `history.sqlite` | Your address book, and the addresses collected from mail you sent |
| `key4.db`, `logins.json`, `logins.db` | Your saved account passwords and the key that decrypts them |
| `secring.gpg`, `pubring.gpg`, `openpgp.sqlite` | Your OpenPGP keys, and which of them you have accepted |
| `cert9.db` | The certificates and exceptions you have accepted |
| `prefs.js` | Every setting you have changed, your accounts among them |
| `global-messages-db.sqlite` | The search index of your mail |
| `profiles.ini` | The register itself. Losing it loses every profile |

**The search index is not offered.** Thunderbird rebuilds `global-messages-db.sqlite` when it is
missing, so nothing is lost, but it re-reads every message to do so, and that can take a long time.

### What it costs you

Thunderbird fetches web content from the network rather than from disk for a while, and rebuilds
its startup cache the first time it opens, so one start is slower.

**Mail, address books, calendars, saved passwords and settings are untouched.** They are all in the
other half of the profile, which Deguffer never removes anything from.

Close Thunderbird first if you can. It keeps its cache files open while it runs, and anything held
open is left in place rather than removed.

### Why Tier 1

Each of the three is derived content that Thunderbird refills without being asked: content the
server still has, lists Mozilla still publishes, and compiled output of code that is still on your
disk.

---

## Epic Games launcher web cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache*`, for each such folder on disk |
| **Method** | Delete the recognised cache directories inside each folder, never the folder itself |
| **Typical size** | 339 MB of a 343 MB folder on the machine this was measured on, of which the HTTP cache alone was 287 MB |

### What it is

The launcher does not draw its store itself. It embeds a browser and points it at Epic's web pages,
and that browser keeps its data under the launcher's own `Saved` folder.

**The folder is renamed by every launcher update, and the old ones are left behind.** The suffix is
the engine build the launcher was updated to, so a machine that has run the launcher for years can
be holding `webcache`, `webcache_4147` and `webcache_4430` at once. That is why Deguffer matches a
pattern rather than a name — a known word *and* a number, so `webcache_backup` is not one of these.

Inside each of them is an ordinary browser profile:

| Directory | What it holds |
| --- | --- |
| `Cache` | Pages and pictures saved so the same thing is not fetched twice |
| `Code Cache` | Compiled JavaScript and WebAssembly from the store's own pages |
| `Service Worker\CacheStorage` | Responses a background worker stored so the store works offline |
| `Service Worker\ScriptCache` | The background workers' own scripts |

### What Deguffer does

**It reaches inside the folder rather than removing it, and Epic's own advice is the other way
round.** Epic's support article tells you to delete each `webcache*` folder whole, and for
troubleshooting a broken launcher that is the right instruction. It is the wrong one for reclaiming
space, because the folder also holds `Cookies`, `Local Storage`, `Session Storage` and `IndexedDB` —
your sign-in and the store's saved data. Deleting it signs you out.

Naming the caches inside costs about four megabytes of the 343 MB and keeps you signed in. It is
also the same rule Deguffer already applies to every other embedded browser: see
[Chromium application caches](#chromium-application-caches), which refuses to take a profile folder
whole for exactly this reason.

The launcher exposes no command that clears its cache, so these are deleted directly and only by
exact name.

**`Cache` is removed whole and `Service Worker` is not**, and the difference is what is known to sit
beside the cache. `Cache` is the browser's HTTP disk cache and its entire content is cache entries.
`Service Worker` is not: `Database` inside it is the register of which background workers are
installed for which pages, which is not a cache, so only the two caches beside it are named.

### What is protected

**The `Saved` folder, every `webcache*` folder, and everything in one that is not a recognised
cache.** Deguffer asserts afterwards that these survived:

| Neighbour | What it really is |
| --- | --- |
| `Cookies` | Your sign-in to the store. Removing it signs you out |
| `Local Storage`, `Session Storage` | What the store's pages saved in your browser |
| `IndexedDB` | The store's offline data |
| `Service Worker\Database` | Which background workers are registered for which pages |
| `Config` | The launcher's settings, including the library folders you have added |
| `Saves` | Cloud saves the launcher keeps on your behalf |
| `Data`, `UserVaultSettings` | The launcher's own state and your vault settings |

Deguffer also refuses to delete through a link, and it checks the whole path rather than just the
last folder. If you have moved `%LOCALAPPDATA%\EpicGamesLauncher` onto another drive with a
junction, it removes nothing there and tells you why.

### What it costs you

The store fetches its pages and pictures from the network instead of from disk the first time the
launcher is opened again, and recompiles the scripts behind them, so the store fills in more slowly
once.

**You stay signed in, and nothing in your library changes.** Installed games are not in this folder
at all.

Close the launcher first if you can. It keeps its browser's cache files open while it runs, and
anything held open is left in place rather than removed.

### Why Tier 1

Every one of these is derived content with an authoritative source elsewhere: pages Epic's servers
still have, and compiled output of scripts those servers still send. The browser refills all of it
without being asked, and the folder it refills into is left standing.

---

## Epic Games launcher store artwork

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%PROGRAMDATA%\Epic\EpicGamesLauncher\Data\ContentCache` |
| **Method** | Delete that one folder, and nothing else under `%PROGRAMDATA%\Epic` |
| **Typical size** | 497 MB in 3,917 files on the machine this was measured on, 3,912 of them JPEGs |

### What it is

The launcher keeps a **second** data directory, outside anybody's profile and shared by every
account on the machine. The store's pictures go there: the cover images, screenshots and banners
behind every page you have opened.

Nothing ever removes one. On the machine this was measured on the timestamps ran from November 2022
to September 2026 — nearly four years of artwork, in one flat folder with no subdirectories at all,
including games that have long since left the store.

It is a different folder from the [web cache](#epic-games-launcher-web-cache) above, which is the
embedded browser's own cache inside your profile. A machine that has run the launcher has both.

### What Deguffer does

It removes `ContentCache` and nothing else. Epic documents no command that clears this directory, so
there is nothing to prefer to deleting the path, and the folder is named outright rather than found
by looking around. Nothing under `%PROGRAMDATA%\Epic` is ever classified, so nothing there can
become a candidate by being noticed.

**It does not need administrator rights**, even though `%PROGRAMDATA%` belongs to the machine rather
than to you. Epic's own installer gives every account on the machine full control of
`%PROGRAMDATA%\Epic`, and that carries down to the artwork, so you can clear it as you are. On a
machine whose permissions have been tightened the clean stops, tells you nothing was removed, and
leaves the folder exactly as it was.

### What is protected

**Everything else under `%PROGRAMDATA%\Epic`.** What sits beside the artwork matters more here than
on most rows:

| Neighbour | What it really is |
| --- | --- |
| `Data\Manifests` | **The launcher's record of which games are installed.** Losing it makes the launcher forget your installed library |
| `Data\ManifestTemp` | Where the launcher assembles a new copy of that record before replacing it |
| `VaultCache` | Downloaded game data the launcher is keeping on purpose |
| `Data\DownloadManager`, `Data\Update` | Downloads and updates that are part-finished |
| `Data\Catalog`, `Data\SDMeta`, `Data\ThirPartyManagedApps` | Store and integration data the launcher reads rather than re-fetches |
| `Data\Launcher.manifest`, `Data\Launcher.manifest.meta` | The launcher's record of the build it is running |
| `UnrealEngineLauncher\LauncherInstalled.dat` | The machine's record of where its Epic games are installed, which other launchers read to find them |
| `EpicOnlineServices` | The services Epic games sign in and play online through |

Deguffer asserts afterwards that every one of them survived.

**`Data\EMS` is left alone deliberately**, and it is 79 MB that could have been offered. It holds
promotional images, but beside them sit `.layout`, `.sdmeta` and `.ini` files describing the panels,
and nobody has established what that metadata is for. §5.2's answer to something unidentified is to
leave it, and 79 MB does not justify guessing.

Deguffer also refuses to delete through a link, and it checks the whole path rather than just the
last folder. If you have moved `%PROGRAMDATA%\Epic\EpicGamesLauncher` onto another drive with a
junction, it removes nothing there and tells you why.

### What it costs you

The store downloads each picture again the first time the page showing it is opened, so the
storefront fills in more slowly once.

**Your installed games, your library and your sign-in are untouched.** No game data is in this
folder.

Close the launcher first if you can. It writes artwork into this folder as you browse the store, and
anything it holds open is left in place rather than removed.

### Why Tier 1

Every file in there is a picture Epic's servers still hold. The launcher fetched it on demand and
fetches it again on demand, and nothing else is the authority for any of it.

---

## Epic Games launcher logs and crash reports

**Tier 3 — permanent.** Never pre-selected, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\EpicGamesLauncher\Saved\Crashes` and `...\Logs` |
| **Method** | Delete the two recognised directories |
| **Typical size** | 56 MB of crash reports and 0.7 MB of logs on the machine this was measured on |

### What it is

The launcher writes a log every time it or its updater runs, and gathers a full crash report
whenever it fails. Neither folder is ever trimmed, so on a machine that has run the launcher for
years the crash reports alone can be tens of megabytes.

### What Deguffer does

It removes the two directories by name. They sit in the same folder as the launcher's settings, its
cloud saves and the store's browser data, so nothing else in that listing is ever a candidate.

**This is a separate row from the web cache above, deliberately.** They are two different kinds of
thing with two different costs, and keeping them apart lets you clear 339 MB of browser cache
without touching the evidence of a crash. It is the same split
[Windows servicing logs](#windows-servicing-logs) made against
[crash dumps and error reports](#crash-dumps-and-error-reports).

**There is no age cut-off, and each row carries the newest write inside it instead.** A report
written this morning may be the only evidence in a support ticket somebody is still writing, so the
decision stays yours: the row is never ticked for you, and it shows you how recently something was
written.

### What is protected

Everything else in the launcher's folder: `Config`, `Data`, `Saves`, `UserVaultSettings` and every
`webcache*` folder. Deguffer asserts afterwards that they survived.

### What it costs you

The record of every crash and every session the launcher has already had is destroyed, so none of it
can be attached to a support ticket afterwards. **This is permanent.** Nothing re-creates a crash
report.

The launcher writes a fresh log the next time it starts, and nothing about how it runs changes.

### Why Tier 3, not Tier 1

Tier 1 requires that whatever produced the content re-creates it, so that nothing is lost. What is
re-created here is the *next* log, never the ones removed: a crash report is the record of an event,
and the event will not happen again to order. That is the property that puts logs and records in
Tier 3, and the consequence column there says the loss is permanent — which is exactly right.

---

## Battle.net launcher cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Battle.net\Cache` |
| **Method** | Delete that one folder, and nothing else in the launcher's folder |
| **Typical size** | 40.4 MB on the machine this was measured on |

### What it is

Blizzard's desktop launcher keeps a cache of what it downloads in its own folder in your profile.
Every file in it is named by 32 hexadecimal digits and filed under a folder named by the first two
of them. That is the shape of a store of downloads looked up by a hash, which the launcher fills
from Blizzard's servers.

It is not the launcher's built-in browser cache, which is larger (220 MB on the same machine) and
sits beside it in `BrowserCaches`. That one is reached by the
[Chromium application caches](#chromium-application-caches) row.

### What Deguffer does

It removes `Cache` and nothing else. The launcher has no command that clears it, so there is nothing
to prefer to deleting the path, and the folder is named outright rather than found by looking
around. Nothing else in the launcher's folder is ever classified, so nothing there can become a
candidate by being noticed.

### What is protected

Everything else in `%LOCALAPPDATA%\Battle.net`, and Deguffer asserts afterwards that it survived:

| Neighbour | What it really is |
| --- | --- |
| `Account` | The launcher's data for each account that has signed in on this machine |
| `CachedData.db` | A database the launcher keeps. Nobody has established what is in it, so it is left alone |
| `BrowserCaches`, and the `LocalPrefs.json` in it | The built-in browser, with your sign-in to it and the key that decrypts it |
| `Logs` | The launcher's logs, which have a [row of their own](#battlenet-launcher-logs) |

Deguffer also refuses to delete through a link, and it checks the launcher's folder as well as the
cache. If you have moved either onto another drive with a junction, it removes nothing there and
tells you why.

### What it costs you

The launcher downloads what it had cached again the next time it needs it, so it may start more
slowly once. **Your sign-in, your games and your settings are untouched.**

Close the launcher first if you can. Anything it holds open is left in place rather than removed.

### Why Tier 1

The folder has the shape of a store of downloads looked up by a hash, and every file in it came
from Blizzard's servers, which still hold it. The launcher downloads what it needs again, so the
cost of clearing it is that download.

### Not offered: the machine-wide folders

Blizzard's support article
([Deleting the Battle.net cache folder](https://us.support.blizzard.com/en/article/34721)) has
players delete the `Blizzard Entertainment` folder under `%PROGRAMDATA%`. Deguffer does not offer
that folder, and it does not offer the launcher's other machine-wide folder,
`%PROGRAMDATA%\Battle.net` (25.9 MB on the same machine), either. That folder holds `Agent`, the
update agent's live state, and nobody has established what removing either folder costs. Deguffer
leaves both alone until somebody does.

---

## Battle.net launcher logs

**Tier 3 — permanent.** Never pre-selected, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Battle.net\Logs` |
| **Method** | Delete that one folder, and nothing else in the launcher's folder |
| **Typical size** | 1.0 MB on the machine this was measured on |

### What it is

The launcher writes a log every time it starts, and its built-in browser writes another beside it.
Nothing removes the old ones.

### What Deguffer does

It removes `Logs` by name, and nothing else in the launcher's folder. It is a separate row from the
[launcher cache](#battlenet-launcher-cache) because the two cost different things: you can clear the
cache without touching the record of what the launcher did. The row is never ticked for you, and it
shows how recently a log was written.

### What is protected

The same neighbours as the cache row: `Account`, `CachedData.db`, `BrowserCaches` and the
`LocalPrefs.json` in it, and the launcher's `Cache`. Deguffer asserts afterwards that they survived.

### What it costs you

The record of every session the launcher has already had is destroyed, so none of it can be attached
to a support ticket afterwards. **This is permanent.** The launcher writes a fresh log the next time
it starts, and nothing about how it runs changes.

### Why Tier 3, not Tier 1

What is re-created here is the *next* log, never the ones removed. That is the reasoning the
[Epic Games launcher logs](#epic-games-launcher-logs-and-crash-reports) row gives, and it applies
unchanged.

---

## Steam HTTP cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `appcache\httpcache` under wherever Steam is installed |
| **Method** | Delete the named cache |
| **Typical size** | 0.8 MB on the machine this was measured on |

### What it is

The Steam client keeps an HTTP cache of its own beside the program, in `appcache\httpcache` under
the install directory. The install directory is not under your profile. It moves with whichever
drive you gave your game library, and the same folder holds every game you have installed.

**The built-in browser's folder is not this row's.** The client draws its store, its library and the
in-game overlay in a browser built into the client, and keeps that browser's folder in your profile,
at `%LOCALAPPDATA%\Steam\htmlcache`. Despite its name, that folder is not only a cache. It is a whole
browser's folder: on the machine this was measured on it held 129 MB, with your sign-in to the
store and community pages (`Login Data`, `Web Data` and the cookies) beside the caches. Deguffer
never removes it whole. The [Chromium application caches](#chromium-application-caches) row removes
the browser's caches from inside it (120 MB of the 129 MB) and leaves your sign-in, the same way it
treats the Battle.net launcher's browser. The Epic Games launcher's browser follows the same rule
on its own row.

### What Deguffer does

**It asks Windows where Steam is rather than assuming.** Steam records its own install directory as
it starts, and Deguffer reads that record. It then treats the directory as an install only if the
Steam program is actually sitting in it — a record pointing somewhere Steam is not gets a sentence in
the plan, not a deletion. If nothing on the machine says where Steam is, the plan says that too, and
the cache is neither cleared nor ruled out. It is never guessed at.

**The folder is never listed.** Deguffer names the cache outright and looks at nothing else, so
there is no route by which something beside it could be found and classified.

Steam has no command that clears the cache from outside the running client, so it is deleted
directly rather than by asking the tool.

### What is protected

**Everything else in the install directory**, and the things that matter most are asserted by name
rather than covered by an assertion on the folder above them:

| Neighbour | What it really is |
| --- | --- |
| `steamapps` | Your installed games |
| `steamapps\common` | The games themselves, on disk |
| `steamapps\downloading` | The half-downloaded part of an update. Removing it restarts the download |
| `steamapps\workshop` | Workshop content you subscribed to |
| `userdata` | Your Steam settings, cloud saves and screenshots, per account |
| `config` | Steam's own configuration, including who is signed in on this computer |
| `appcache\appinfo.vdf`, `appcache\packageinfo.vdf` | Steam's own indexes, sitting in the same folder as the cache |

`appcache\librarycache`, the artwork Steam downloaded for your library, is not part of this row: it
has a row of its own, [Steam library artwork](#steam-library-artwork).

In Steam's folder in your profile, Explore refuses `htmlcache` whole and offers only the
caches the Chromium rows recognise inside it. Two other things there are recognised and then
deliberately left alone. `widevine` is a content-decryption module Steam downloaded so protected
video will play, which is downloaded software rather than a cache. `cefdata` is the embedded
browser's working data, and nobody has established what removing it costs.

Deguffer also refuses to delete through a link. If you have moved the cache onto another drive with
a junction, it removes nothing there and tells you why.

### What it costs you

The client fetches what it had cached from Valve's servers again as it needs it, so some of what it
shows loads more slowly the first time.

**Your installed games, any download in progress, your Workshop content, your cloud saves, your
settings and your sign-in are untouched.**

Close Steam first if you can. A running client keeps the cache open, and anything held open is left
in place rather than removed.

### Why Tier 1

It is a copy of what Valve's servers still have. The client downloads what it needs again the next
time it needs it, and nothing that only exists on your disk is in it.

### The shader cache is a separate row

`steamapps\shadercache`, the shaders Steam downloads for each game, is not part of this row. Getting
it back costs a download from Valve rather than a slower page, so it is Tier 2 and has a row of its
own: see [Steam shader pre-cache](#steam-shader-pre-cache).

---

## Steam library artwork

**Tier 2 — costly to rebuild.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `appcache\librarycache\<app id>` under wherever Steam is installed |
| **Method** | Delete the folders for single games, one item each |
| **Typical size** | 1,675 MB across 3,911 games on the machine this was measured on |

### What it is

Steam downloads the pictures it shows for every game in your library: the capsule, the banner, the
hero image behind the game's page and its logo. That includes games you own and have never
installed. It keeps them per game, in a folder named by the game's Steam application id:

```
<Steam install>\appcache\librarycache\<app id>\library_600x900.jpg
```

**Steam keeps them for years.** On the machine this was measured on, the oldest files were years old
and the newest were from that day. The folder grows with your library, and it sits with the Steam program, which is
often on the system drive even when the games are on another one.

### What Deguffer does

**Only what belongs to a single game is offered.** Inside `librarycache`, a folder is removed only if
its name is a Steam application id: digits only, and no larger than Steam allows. Older Steam clients
wrote each picture straight into `librarycache` as `<app id>_<picture>.jpg` or `.png`, and those files
are offered too, as part of their game. Anything else, such as `backup`, `440.old` or a file that is
not a picture, stays in Tier 4, and the plan names it.

**Each game is its own item.** Deguffer names a game from Steam's manifest for it where the game is
installed, and shows the app id where it is not. It says whether the game is installed in any of
Steam's libraries, and says nothing about it where a library Steam lists could not be looked in, such
as one on a drive that is not connected: the plan names that library. Keeping a game keeps all of its
artwork, in either layout.

**Steam's index of the artwork, `assetcache.vdf`, is never removed.** Removing a game's folder does
not need it to change: with the folders for three games removed and the index left listing them,
Steam drew their artwork and downloaded the files again within seconds of showing the games.

Steam's **Settings → Downloads → Clear Download Cache** is reported to clear `appcache`, but Valve
has not said that it reaches this folder, and it is a button in a running client rather than a
command Deguffer can run. So the folders are deleted directly.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| `appcache\librarycache` itself | The container. Only what belongs to single games inside it goes |
| `appcache\librarycache\assetcache.vdf` | Steam's index of the artwork it has saved |
| `appcache\appinfo.vdf`, `appcache\packageinfo.vdf` | Steam's own indexes |
| `steamapps`, `steamapps\common`, `steamapps\downloading` | Your games, and the half-downloaded part of an update |
| `userdata` | Your settings, cloud saves, screenshots, and artwork you chose through Steam, per account |
| `config` | Steam's own configuration, including who is signed in on this computer |

Explore enforces the same rule: it refuses `librarycache`, the index and anything unrecognised in it,
and allows only what belongs to a single game. It looks at what each entry is, not only at its name,
so a file named like a game's folder, or a folder named like a picture, is refused there too.

Deguffer also refuses to look through a link. If `librarycache` or a game's folder in it is a link to
another drive, it removes nothing there and tells you why.

### What it costs you

Steam downloads a game's artwork again the next time it shows the game in your library. While you
are offline, a game may show a blank picture until it can.

**If you replaced any of these pictures by hand, that picture is lost.** Changing a game's artwork by
overwriting the files in this folder is a long-standing trick, and Deguffer cannot tell such a file
from one Steam downloaded. Keep that game, or set the picture through Steam's own **Manage → Set
custom artwork**, which stores it under `userdata` where Deguffer never goes.

### Why Tier 2

Almost every file is a copy of a picture Valve's servers still have, and Steam fetches it again on
demand. That was observed on a real client rather than assumed, and on that evidence alone this
would be Tier 1.

It is not, because of the pictures replaced by hand. Tier 1 is for what loses nothing, and it is
ticked without asking. A replaced picture is lost for good, and Deguffer cannot tell it from a
downloaded one. So the row is offered but never ticked for you, and you acknowledge it before it
runs.

---

## Steam shader pre-cache

**Tier 2 — costly to rebuild.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `steamapps\shadercache\<app id>` in every Steam library |
| **Method** | Delete the folders for single games, one item each |
| **Typical size** | Nothing measured here: pre-caching was off, and the folder was empty. Reports from machines with large libraries and pre-caching on run past 60 GB |

### What it is

A game compiles its shaders for your graphics card the first time it needs them, and it stutters
while it does. With **Shader Pre-Caching** switched on in Steam's settings, Steam downloads those
shaders already compiled for your card and driver, and keeps them per game:

```
<Steam library>\steamapps\shadercache\<app id>\fozpipelinesv6\...
```

Every Steam library has one, and a library can be on any drive. The folder is named by the game's
Steam application id, such as `440`, rather than by the game's name.

### What Deguffer does

**It reads Steam's own list of your libraries.** Steam records every library you have added in
`steamapps\libraryfolders.vdf` under the install directory, and Deguffer reads that file rather than
searching your drives. Both the current layout of the file and the older one are understood. If the
list cannot be read or does not make sense, Deguffer still looks in the library beside the Steam
program, and the plan says plainly that any other library was neither cleared nor ruled out.

**Only folders named as a game are offered.** Inside `shadercache`, a child is removed only if its
name is a Steam application id: digits only, and no larger than Steam allows. Anything else, such as
`backup` or `440.old`, stays in Tier 4, and the plan names it.

**Each game is its own item, named as Steam names it.** Deguffer lists the games in the row's items,
so you can choose them one by one and keep one you want to hold on to. It reads each game's name from
Steam's manifest for it, `appmanifest_<app id>.acf`, and says whether the game is still installed in
any library. A cache for a game you have uninstalled costs nothing to remove. Where a manifest is
missing, the item shows the app id instead. Where Deguffer could not look in every library, it says
nothing about whether a game is installed rather than guess. A library on a drive that is not
connected counts: the plan names it.

**A library the list names but Deguffer cannot place**, an entry with no full path, is named on the
plan as a warning, and a shader cache in it is neither cleared nor ruled out.

**No row where there is nothing to reclaim.** An empty `shadercache`, or one holding only empty game
folders, produces no row. Steam keeps the folder even with pre-caching switched off.

Steam can delete pre-cached shaders itself, from **Settings → Shader Pre-Caching**. That is a button
in a running client, not a command Deguffer can run, so the folders are deleted directly.

### What is protected

**Everything in the library except the game folders inside `shadercache`**, and the things that matter
most are asserted by name after a clean rather than covered by an assertion on the folder above them:

| Neighbour | What it really is |
| --- | --- |
| The library folder and `steamapps` | Your games, and Steam's records of them |
| `steamapps\common` | The games themselves, on disk |
| `steamapps\downloading` | The half-downloaded part of an update. Removing it restarts the download |
| `steamapps\temp` | Steam's working space for an update in progress |
| `steamapps\workshop` | Workshop content you subscribed to |
| `steamapps\sourcemods` | Mods for Source games that you installed yourself |
| `steamapps\libraryfolders.vdf` | Steam's list of your game libraries |
| `libraryfolder.vdf` | Steam's record that a folder is one of its libraries |
| `steamapps\appmanifest_<app id>.acf` | Steam's record that a game is installed, for each game whose cache is removed |
| `steamapps\shadercache` itself | The container. Only the game folders inside it go |

Explore enforces the same rule: in every library it refuses `steamapps`, everything in it, and
`shadercache` itself, and allows only a game's folder inside `shadercache`.

Deguffer also refuses to look through a link. If `steamapps` or `shadercache` is a link to another
drive, or a game's folder is, it removes nothing there and tells you why.

### What it costs you

**While pre-caching is on, Steam downloads the shaders again from Valve for each game you play**,
which can be several gigabytes. With it off, a game compiles its own shaders as it runs, and stutters
the first time each scene appears.

**Your games, your saves, your Workshop content and any download in progress are untouched.**

Close Steam first if you can. The client downloads and processes shader caches while it runs, and a
plan made with Steam open warns you.

### Why Tier 2, not Tier 1

A shader cache the game or driver rebuilds on your machine is Tier 1, as the
[GPU shader caches](#gpu-shader-caches) are. This one is downloaded. Switching pre-caching off and on
again is reported to fetch all of it again from Valve
([steam-for-linux#13215](https://github.com/ValveSoftware/steam-for-linux/issues/13215)), so the
cost of removing it is bandwidth and time rather than a moment of stutter. That is the second tier
by definition.

---

## Emulator shader caches

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | Cemu `shaderCache\precompiled` and `shaderCache\driver`; RPCS3 `cache\<serial>`; Dolphin `Cache\Shaders`; PCSX2's and DuckStation's shader files in their cache folders; PPSSPP's `.vkshadercache` and `.glshadercache` files and `vulkan_spirv.cache` in `PSP\SYSTEM\CACHE`; Vita3K `cache\shaders\<title id>`; Azahar's, Lime3DS's and Citra's `shaders\opengl\precompiled`, their Vulkan pipeline caches in `shaders\vulkan`, and Azahar's in `shaders\vulkan\pipeline`; Ryujinx's host shader files in `games\<title id>\cache\shader`, and `cpu\0` and `cpu\1` in `games\<title id>\cache\cpu`; `vulkan_pipelines.bin` in each game's folder in Eden's `cache\shader` and in Citron's and yuzu's `shader`, and Eden's `cache\shader\vulkan_static_pipelines.bin`. Each inside that emulator's own folder, found as the table below describes |
| **Method** | Delete the recognised folders, or for PCSX2, DuckStation, PPSSPP and the Switch and 3DS emulators' Vulkan caches the recognised files, one item each |
| **Typical size** | Nothing measured: the machine this was written on has no emulator that has compiled a shader. Community reports for a real library run to many gigabytes |

### What it is

A console emulator translates each game's shaders for your graphics card as the game draws, and
the game stutters while it does. Every emulator here keeps the result, so the next session loads it
rather than translating again. RPCS3 also keeps each game's PPU and SPU code, compiled from the
PlayStation 3 program into code for your processor, and Ryujinx keeps each game's translated code
(its PPTC cache) for the same reason.

The Nintendo Switch emulators keep two shader caches for each game. The guest cache (Ryujinx's
`guest` and `shared` files, and `vulkan.bin` and `opengl.bin` in the yuzu family) records every
shader the game has used. Only playing builds it, and players often share it. The host cache
(Ryujinx's files named by graphics API and vendor, such as `vulkan_nvidia.toc`) or the driver's
pipeline cache (`vulkan_pipelines.bin`) is compiled from it for this graphics card when the game
boots. Deguffer offers the second and never the first, as it does for Cemu.

The Nintendo 3DS emulators Azahar, Lime3DS and Citra do the same. Their `transferable` folders, for
OpenGL and for Vulkan, record every shader each game has used, and only playing builds them. Azahar's
Vulkan `.vkch` files in that folder hold the record and the shaders compiled from it together, so
Deguffer keeps them whole. It offers only the OpenGL programs and Vulkan pipeline caches compiled for
this graphics card.

### What Deguffer does

**It looks where each emulator keeps its data, and nowhere else.**

| Emulator | Where Deguffer looks | What proves it is that emulator's |
| --- | --- | --- |
| Cemu | `%APPDATA%\Cemu`, and in each emulator folder you add: `portable` inside it, or the folder itself | `settings.xml` |
| RPCS3 | The folder `RPCS3_CONFIG_DIR` names, read as RPCS3 reads it, and in each emulator folder you add: `portable` inside it, or the folder itself | `config\config.yml`, or `config.yml` from an older version |
| Dolphin | The folder in Dolphin's `UserConfigPath` registry value, `Documents\Dolphin Emulator`, `%APPDATA%\Dolphin Emulator`, and in each emulator folder you add: `User` inside it, or the folder itself | `Config\Dolphin.ini` |
| PCSX2 | `Documents\PCSX2`, and in each emulator folder you add: the folder `portable.txt` names, or the folder itself | `inis\PCSX2.ini` |
| Ryujinx | `%APPDATA%\Ryujinx`, and in each emulator folder you add: `portable` inside it, or the folder itself | `Config.json`, or `PRConfig.json` from a test build |
| Eden | `%APPDATA%\eden`, and `user` inside each emulator folder you add that holds `eden.exe` or `eden-cli.exe`. You can also add that `user` folder itself | `config\qt-config.ini` |
| Citron | `%APPDATA%\citron`, and the same as Eden for a folder that holds `citron.exe` or `citron-cmd.exe` | `config\qt-config.ini` |
| yuzu | `%APPDATA%\yuzu`, and the same as Eden for a folder that holds `yuzu.exe` or `yuzu-cmd.exe` | `config\qt-config.ini` |
| DuckStation | `Documents\DuckStation`, `%LOCALAPPDATA%\DuckStation`, and each emulator folder you add that holds a `duckstation-qt-*.exe` program | `settings.ini` |
| PPSSPP | `Documents\PPSSPP`, and in each emulator folder you add: the folder `installed.txt` names, `memstick` inside it, or the folder itself | `PSP\SYSTEM\ppsspp.ini` |
| Vita3K | Only each emulator folder you add that holds `Vita3K.exe`: `portable` inside it, or the folder itself. You can also add that `portable` folder itself | `config.yml` |
| Azahar | `%APPDATA%\Azahar`, and `user` inside each emulator folder you add that holds `azahar.exe`. You can also add that `user` folder itself | `config\qt-config.ini`, or `config\sdl2-config.ini` |
| Lime3DS | `%APPDATA%\Lime3DS`, and the same as Azahar for a folder that holds `lime3ds.exe`, `lime3ds-gui.exe` or `lime3ds-cli.exe` | The same as Azahar |
| Citra | `%APPDATA%\Citra`, and the same as Azahar for a folder that holds `citra-qt.exe` or `citra.exe` | The same as Azahar |

**Add an emulator folder in Settings for a portable install, and for every RPCS3 and Vita3K
install.** RPCS3 keeps everything beside `rpcs3.exe`, and Vita3K its settings and cache beside
`Vita3K.exe`, wherever you unpacked them, and a portable Cemu, Dolphin, PCSX2, DuckStation, PPSSPP,
Ryujinx, Eden, Citron, yuzu, Azahar, Lime3DS or Citra does the same. Windows records none of those places anywhere Deguffer can rely on, so Deguffer does
not search your drives for them. A folder you add is looked in only for the settings file in the
table, for DuckStation, Vita3K and the Switch and 3DS forks also for the program, and for PPSSPP
also for the `installed.txt` that names its memory stick. A folder with none in it gets a note on the plan, and this row touches nothing in it. A
folder that holds RetroArch gets no note, because the
[RetroArch rows](#retroarchs-downloaded-shaders-databases-and-thumbnails) answer for it.

**A folder counts only where the emulator's own settings file is in it.** A folder that merely holds
a `cache` directory is not an emulator's. A folder that holds your whole profile, or a drive's root,
is never treated as an emulator's folder, whatever file is in it.

**Eden, Citron and yuzu are told apart by their program, and so are Azahar, Lime3DS and Citra.**
Each one's portable folder is called `user` and holds the same settings file, so Deguffer reads a
`user` folder as a fork's only where that fork's program is beside it. The old `shader` folder that
Eden's migration can leave in its folder is not Eden's cache, and is left alone. In the same way,
DuckStation's `settings.ini` is a name many programs use, and Vita3K's `config.yml` is the name an
older RPCS3 used, so a folder you add is read as DuckStation's or Vita3K's only where its program is
there, and a Vita3K folder is never also read as RPCS3's.

**Azahar's migration copies, and never moves.** When Azahar first starts, it offers to copy your
`%APPDATA%\Citra` or `%APPDATA%\Lime3DS` folder. The old folder stays, with its own caches, so
Deguffer looks in all three and offers each under its own name.

**Only the paths in the Location row are offered, found by their path from that folder.** This is
what keeps Dolphin safe: `Shaders` in Dolphin's folder holds post-processing shaders you installed,
and `Cache\Shaders` is the compiled cache. Only the second is offered. In RPCS3's `cache`, only a
folder named by a game's serial, such as `BLUS30443`, is offered, which is the folder RPCS3's own
**Remove All Caches** removes. In PCSX2's cache folder, only the shader and pipeline files each
renderer writes are offered, as files, because the same folder holds other things, and the same is
true of DuckStation's cache folder, which also holds your achievement record. In PPSSPP's
`PSP\SYSTEM\CACHE`, only the files with a shader cache's extension are offered, because a game's id
is not always of one form. In Vita3K's `cache\shaders`, only a folder named by a game's title id,
such as `PCSE00001`, is offered, which is the folder Vita3K's own **Delete Shader Caches** removes.
In the 3DS emulators' `shaders` folder, which also holds your post-processing shaders, only the
paths in the Location row are reached. In the Switch
emulators, only a folder named by a game's title id, such as `0100f2c0115b6000`, is entered, so
Citron's `shader\nvidia` is left alone, and so is everything beside the game folders except Eden's
`vulkan_static_pipelines.bin`.

**PCSX2's and DuckStation's cache folders are where their settings put them.** `[Folders] Cache` in
PCSX2's `inis\PCSX2.ini` and in DuckStation's `settings.ini` can move it anywhere, and Deguffer reads
it rather than assuming the default.

**One folder is one folder, however it is named.** A folder you add that is an emulator's default
folder reached through a `subst` letter or a second mount of the volume is read once, and a cache
folder a setting names inside the emulator's folder that way is still treated as inside it. Explore
refuses each at both names.

**Nothing of an emulator's while it runs.** An emulator writes its cache while you play, so while
one is running its caches are not offered, the plan says why, and Explore refuses them. A folder that
two forks of yuzu or of Citra both use is held back while either one runs. The clean
asks again before it removes each item, so an emulator started while the preview is on screen holds
its cache back too.

No emulator here offers a command Deguffer could run to clear its own cache. RPCS3's, Cemu's,
Vita3K's and Azahar's are menu items inside the running program, and Cemu's and Azahar's also remove
the transferable caches, which Deguffer keeps.

### What is protected

**Everything in an emulator's folder except the items in the Location row.** Anything Deguffer does
not recognise, at any level between the emulator's folder and the cache, is left alone, and these
are asserted by name after a clean:

| Emulator | Neighbour | What it really is |
| --- | --- | --- |
| Cemu | `shaderCache\transferable` | Every shader each game has used, built over hours of play or downloaded. The other two caches are compiled from it, and a downloaded one may not be obtainable again |
| Cemu | `mlc01` | The emulated Wii U storage: your saves, installed games, updates and DLC |
| Cemu | `graphicPacks`, `gameProfiles`, `controllerProfiles`, `settings.xml` | What you installed and chose |
| Cemu | `keys.txt`, `otp.bin`, `seeprom.bin` | Keys and console data you dumped |
| RPCS3 | `cache\playlists` | Custom soundtracks you built in games that support them |
| RPCS3 | `dev_hdd0` | The emulated hard drive: your saves, installed games, updates and DLC |
| RPCS3 | `dev_flash` | The firmware you installed |
| RPCS3 | `savestates`, `captures`, `config` | Your save states, recordings and settings |
| Dolphin | `Shaders` | Post-processing shaders you installed. Same name as the cache, and not it |
| Dolphin | `GC`, `Wii`, `GBA` | Memory cards, the emulated Wii's storage, and Game Boy Advance saves and BIOS |
| Dolphin | `StateSaves`, `Load`, `Config`, `GameSettings`, `ResourcePacks`, `ScreenShots` | Save states, the virtual SD card, and what you set, installed and took |
| Dolphin | The rest of `Cache` | The game list, covers, downloads and the `.uidcache` lists Dolphin precompiles from |
| PCSX2 | `bios` | The BIOS you dumped. It cannot be downloaded |
| PCSX2 | `memcards`, `sstates` | Your memory cards and save states |
| PCSX2 | `inis`, `cheats`, `patches`, `textures`, `covers` | What you set and added |
| PCSX2 | Everything else in the cache folder | The game list, achievement badges, and the fonts you downloaded |
| Ryujinx | `guest.toc`, `guest.data`, `shared.toc`, `shared.data` in each game's `cache\shader` | The guest shader cache. Built only by playing, often shared, and the host cache is compiled from it |
| Ryujinx | `system`, `bis`, `sdcard`, `profiles` | Your keys and firmware, the emulated storage with your saves and games, the SD card and your profiles |
| Ryujinx | `mods`, `Config.json`, and each game's `Config.json` and `gui` | What you installed and chose |
| Eden, Citron, yuzu | `vulkan.bin` in each game's folder, and `opengl.bin` from Eden's and yuzu's OpenGL renderer | The guest shader cache. Built only by playing, often shared, and the pipeline cache is compiled from it |
| Eden, Citron, yuzu | `keys`, `nand`, `sdmc` | Your keys, the emulated storage with your saves, firmware and games, and the SD card |
| Eden, Citron, yuzu | `load`, `dump`, `amiibo`, `tas`, `screenshots`, `play_time`, `config` | What you installed, dumped, recorded and chose |
| Eden | `lossless`, `post_shaders`, `post_presets` | What you added for scaling and post-processing |
| DuckStation | `achievements.db` in the cache folder | Your achievement unlocks recorded on this machine. They cannot be downloaded again |
| DuckStation | Everything else in the cache folder | The game list, the game database and downloaded images |
| DuckStation | `shaders` | Post-processing shaders you installed. Not the compiled cache |
| DuckStation | `bios`, `memcards`, `savestates` | The BIOS you dumped, your memory cards and save states |
| DuckStation | `cheats`, `patches`, `textures`, `gamesettings`, `inputprofiles`, `covers`, `screenshots`, `settings.ini`, `playtime.dat` | What you set, added and took |
| PPSSPP | Everything else in `PSP\SYSTEM\CACHE` | Copies of game images read from a slow drive, downloads and achievement icons |
| PPSSPP | `PSP\SHADERS` | Post-processing shaders you installed. Not the compiled cache |
| PPSSPP | `PSP\SAVEDATA`, `PSP\PPSSPP_STATE`, `PSP\GAME` | Your saves, save states, and the games and homebrew you installed |
| PPSSPP | `PSP\TEXTURES`, `PSP\Cheats`, `PSP\PLUGINS`, `PSP\SCREENSHOT`, `PSP\NAND`, `PSP\SYSTEM\ppsspp.ini` | What you installed, added, took and set, and the firmware you supplied |
| Vita3K | `cache\decrypted_selfs` | Game programs you asked Vita3K to decrypt |
| Vita3K | `config.yml`, `config`, `gui-configs`, `textures`, `patch` | What you set, installed and added |
| Vita3K | `fs` in a portable install | The emulated PS Vita storage: your saves, games, updates, DLC and firmware |
| Azahar, Lime3DS, Citra | `shaders\opengl\transferable`, `shaders\vulkan\transferable` | The transferable caches. Built only by playing, and the compiled caches are built from them |
| Azahar, Lime3DS, Citra | `shaders\anaglyph` | Anaglyph shaders you installed |
| Azahar, Lime3DS, Citra | `sdmc`, `nand`, `sysdata` | The emulated SD card and system storage with your games and saves, and your keys and console files |
| Azahar, Lime3DS, Citra | `states`, `cheats`, `load`, `dump`, `config`, `log` | Your save states, and what you added, dumped and set |

The rest of Vita3K's `cache`, and the post-processing shaders you put loose in a 3DS emulator's
`shaders` folder, are never reached: Deguffer goes only to `cache\shaders` and to the paths in the
Location row by name, and lists nothing beside them.

Explore enforces the same rule. In each emulator's folder it allows only the way to the cache, and
in the cache folder only what the plan recognised.

Deguffer also refuses to look through a link. If an emulator's folder, any folder on the way to its
cache, its cache folder or one game's cache is a link to somewhere else, it removes nothing there and
tells you why. Eden's migration can turn its folder into a link to an old yuzu or Citron folder, and
its link to Ryujinx puts links among your saves.

### What it costs you

**Each emulator compiles its shaders again, so each game stutters until it has been played for a
while**, or waits longer before it starts if the emulator is set to compile ahead. **RPCS3 also
compiles each game's code again the next time the game boots**, a pass that can take minutes and is
often mistaken for a hang. **Ryujinx translates each game's code again over its next few boots**, so
they start more slowly.

**Your saves, memory cards, save states, firmware, keys, games and settings are untouched**, and so
are Cemu's and the 3DS emulators' transferable caches and the Switch emulators' guest shader caches.

### Why Tier 2, not Tier 1

A [GPU shader cache](#gpu-shader-caches) costs a few seconds of stutter. These cost minutes before a
game starts, or stutter through a whole play session, which Dolphin's own settings describe: shader
compilation causes stuttering, and compiling ahead costs a longer delay before the game starts. That
is a cost in time rather than a slower next use, so it is the second tier.

---

## RetroArch's downloaded shaders, databases and thumbnails

Two rows, because they are two tiers.

| | |
| --- | --- |
| **Rows** | **RetroArch shaders and game databases**, Tier 2. **RetroArch thumbnails**, Tier 3. Both researched: See *Some rows are researched rather than observed* at the top of this page |
| **Location** | `shaders_slang`, `shaders_glsl` and `shaders_cg` in RetroArch's shader folder; the `.rdb` files in its database folder; `Named_Boxarts`, `Named_Snaps`, `Named_Titles` and `Named_Logos` in each system's folder in its thumbnails folder. Each folder is where RetroArch's settings put it, `shaders`, `database\rdb` and `thumbnails` beside the program by default |
| **Method** | Delete the recognised folders, and the `.rdb` files one by one, one item each. Thumbnails are grouped by system |
| **Typical size** | Nothing measured: the machine this was written on has no RetroArch. The libretro servers put the shader sets at about 15 to 54 MB compressed each, a few hundred megabytes extracted, and the databases at about 52 MB compressed. Thumbnails run to many gigabytes for a large library |

### What it is

RetroArch's **Online Updater** downloads shader sets, game databases and thumbnails, and nothing in
RetroArch ever removes them. The shaders are the effects a preset applies, such as a CRT look. The
databases are what **Scan Directory** matches your games against to build a playlist. The thumbnails
are the box art, title screens, snapshots and logos shown beside each game in a playlist, fetched by
the **Playlist Thumbnails Updater**, or as each game is shown where on-demand thumbnails are
switched on.

### What Deguffer does

**It finds RetroArch beside the program, because that is where RetroArch keeps everything.** Every
folder's Windows default begins `:\`, which RetroArch reads as the folder `retroarch.exe` is in, so
a location in your profile finds nothing. Deguffer looks:

- in each folder you add under **Where Deguffer looks** in Settings, and
- where Steam's own record of RetroArch, `appmanifest_1118310.acf` in any Steam library, says it is
  installed.

A folder counts only where `retroarch.exe`, or `retroarch_angle.exe`, is in it. The installer's
records are not read, so **add the folder of an installed or unpacked copy under Where Deguffer looks** in Settings.

**It reads RetroArch's own settings, in RetroArch's own order.** A `retroarch.cfg` beside the
program wins whenever it exists. Otherwise it is `%APPDATA%\retroarch.cfg`, with no `RetroArch`
folder between, although that folder is widely written about. The file is read by RetroArch's own
rules, which are not an INI file's: the first entry for a setting wins, `#include` is followed, and
a value set to `default` switches the thumbnails or the shaders off. A setting relative to where
RetroArch was started from is not followed, and the plan says so. Settings in `%APPDATA%` that no
program found is using are followed only where they give a full path. A setting naming a folder
inside RetroArch's own through a `subst` letter or a second mount of the volume is read as that
folder, and a folder two copies name two ways is read once. Explore refuses each at both names.

**Only what the updater writes, by the name it writes it under.** The updater extracts each shader
set into a folder of its own name, so only those three are offered, and the presets you saved in the
shader folder stay. It extracts the databases straight into the database folder, so only `.rdb`
files are offered there, and a folder you pointed the setting at keeps everything else.

**Nothing of RetroArch's while it runs.** RetroArch writes thumbnails as you browse and extracts an
update in place, so while it is running nothing is offered, the plan says why, and Explore refuses
the folders. The clean asks again before it removes each item.

RetroArch has no command Deguffer could run to remove a downloaded set.

### What is protected

**Everything in RetroArch's folder except the items in the Location row.** These are asserted by
name after a clean:

| Neighbour | What it really is |
| --- | --- |
| `system` | BIOS and system files you supplied. Much of it cannot be downloaded at any price, and the updater's route into it is not a way to restore it |
| `saves`, `states` | Your saves and save states |
| `playlists`, `playlists\logs` | Your playlists, and how long you have played each game. The `logs` folder is a record, not logs |
| `config`, `config\remaps`, `config\record` | The settings, remaps and recording settings you chose |
| `screenshots`, `recordings` | What you captured |
| `downloads`, `downloads\core_backups` | Content the downloader fetched for you, and your core backups. The updater does not stage anything here |
| `cheats`, `autoconfig`, `overlays` | The updater extracts into these beside your own files, with no record of which is which |
| `filters`, `assets`, `info` | Filters, the menu's look with your wallpapers, and what RetroArch knows about each core |
| `cores` | The cores you installed. The updater updates only installed cores, so each would have to be picked again by hand |
| `database`, `database\cursors` | The database folder itself, and queries you saved |
| `shaders` | The shader folder itself, with the presets you saved |
| `retroarch.cfg`, `retroarch-core-options.cfg`, `custom.ini` | RetroArch's settings |
| `thumbnails\discord`, `thumbnails\cheevos` | Discord avatars and achievement badges, which are not thumbnails |
| Anything else in a system's thumbnails folder | Not one of the four kinds of picture |

Explore enforces the same rule. In RetroArch's folder it allows only the way to what is offered, and
in each folder it reads only what the plan recognised. A system's thumbnails folder with none of the
four kinds of picture in it is refused whole. Deguffer does not look through a link anywhere between
the program and what it removes.

### What it costs you

**Shaders and game databases:** until you download them again from **Online Updater**, with **Update
Slang Shaders**, **Update GLSL Shaders**, **Update Cg Shaders** and **Update Databases**, a shader
preset that uses one does not load, and **Scan Directory** finds no games. Your playlists stay.

**Thumbnails:** RetroArch shows no pictures for those games until they are downloaded again. **A
picture you added yourself is gone for good**, and so is one for a game the libretro server does not
carry.

### Why these tiers

The shaders and databases are a documented re-download through a named menu entry. That is a cost in
time and bandwidth, and nothing is lost, so they are Tier 2.

Most thumbnails download again too, but RetroArch lets you add your own, and a picture you added sits
in the same folder, under the same kind of name, as a downloaded one. Nothing tells them apart, and
yours cannot be downloaded, so the thumbnails are Tier 3: never selected for you, and confirmed as
every Tier 3 row is.

---

## Unreal Engine derived data cache

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\UnrealEngine\Common\DerivedDataCache`, `%LOCALAPPDATA%\UnrealEngine\Common\Zen\Data`, `%PROGRAMDATA%\Epic\Zen\Data`, and any Zen store a setting moves |
| **Method** | Delete each cache folder as a whole |
| **Typical size** | Nothing measured here: the machine held Unreal's settings and no cache. Community reports put an active project's cache at 16 to 100 GB, growing by 1.5 to 2 GB each working day |

### What it is

Unreal Engine compiles shaders and prepares every asset in a form the editor can use, and it keeps
the results in a *derived data cache* so it does not have to do that work again each time a project
opens. One cache is shared by every project on the machine, in one of two forms:

- **The filesystem cache**, used by Unreal Engine 5.3 and earlier, at
  `%LOCALAPPDATA%\UnrealEngine\Common\DerivedDataCache`. Later versions put it into a mode that only
  deletes, and expire anything nothing has used for eight days.
- **A Zen store**, used by Unreal Engine 5.1 and later and run by a small server, `zenserver`, that
  the editor starts. Its default moved at 5.4: 5.1 to 5.3 keep it at `%PROGRAMDATA%\Epic\Zen\Data`,
  and 5.4 and later at `%LOCALAPPDATA%\UnrealEngine\Common\Zen\Data`. Epic's documentation still
  gives the first for 5.4, which is out of date. A machine that ran both can hold both.

A setting can move the Zen store:

| Setting | Where the store goes |
| --- | --- |
| `UE-LocalDataCachePath`, as an environment variable or the editor's **Global Local DDC Path** preference | A `Zen` folder inside the path |
| `UE-ZenDataPath` or `UE-ZenSubprocessDataPath`, as an environment variable, or `DataPath` under `HKEY_CURRENT_USER\Software\Epic Games\Zen` | The path itself |

Deguffer reads every one of these. A path given on one editor's command line is recorded nowhere, and
cannot be found.

### What Deguffer does

**It looks for content, not for folders.** `%LOCALAPPDATA%\UnrealEngine` exists on any machine that
has run the Epic launcher, and on the machine this was measured on it held only settings. A cache
folder that holds nothing produces no row.

**Each cache is deleted whole.** Epic documents no command that clears either one, and Epic's own
advice for clearing one by hand is to delete the folder and let it fill again.

**A folder a setting names is reached only where it is Zen's alone.** It is a folder somebody chose,
and Zen writes into whatever folder it is given. So Deguffer removes the store only where Zen's own
`root_manifest` file is there and every entry at its top is one Zen writes. A single file of anybody
else's, and the folder is left alone. A store inside or around Unreal's own folders, or inside or
around another store a setting names, is never followed either. Each is asked at every path the
folder is reachable at, so a store named through a `subst` letter or a second mount of the volume is
declined as surely as one named at the path it stands for. The filesystem cache an older
engine wrote straight into a local cache path is not removed: nothing tells its entries apart from
anything else in that folder, and the delete-only mode empties it anyway.

**While `zenserver` is running, every Zen store is left alone.** The server can be set to keep
running after the editor closes, and removing a store's data under the server writing it is not
provably safe. The plan says so, Explore refuses the store too, and closing the editor and the server
and scanning again includes it. The question is asked again when you press Clean, immediately before
each store is removed, so a server that starts after the scan keeps every store. A running editor is a
warning beside the filesystem cache, and anything it holds open stays.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| `%LOCALAPPDATA%\UnrealEngine` and `Common` | Unreal's own folders. Only the caches inside them go |
| Every engine version's folder beside `Common`, and its `Saved\Config` | That version's editor settings and crash reports |
| `Common\Zen\Install` and `%PROGRAMDATA%\Epic\Zen\Install` | The Zen server itself |
| `%PROGRAMDATA%\Epic`, `EpicGamesLauncher`, `EpicOnlineServices` | Epic's other machine-wide data |
| `UnrealEngineLauncher\LauncherInstalled.dat` | The machine's record of where its Epic games and engines are installed |
| A folder a setting names | Somebody's own folder. Only the store inside it goes |
| Anything else beside a cache in `Common`, `Common\Zen` or `%PROGRAMDATA%\Epic\Zen` | Not recognised as part of the cache, so it is named and left alone |

Explore enforces the same rule: it refuses Unreal's folder, `Common`, each default `Zen` folder and
everything in them except the caches themselves. Deguffer also refuses to look through a link.

### What it costs you

**The next time you open a project, Unreal compiles its shaders and prepares its assets again.** On a
large project that can take tens of minutes. Your projects, your engine settings and your installed
engines are untouched.

### Why Tier 2, not Tier 1

Nothing in the cache is anyone's only copy, so it is not Tier 3. But the refill is a shader compile
measured in tens of minutes on a real project, which is §3's definition of the second tier: re-created,
but only by re-indexing for minutes.

---

## Unity GI cache

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Unity\Caches\GiCache` |
| **Method** | Delete the folder as a whole, only while no Unity Editor is running |
| **Typical size** | Nothing measured here: the surveyed machine had no Editor installed. Unity trims the cache to its own **Maximum Cache Size**, which is 10 GB unless you change it |

### What it is

While the Unity Editor precomputes a scene's lighting, it keeps the intermediate files in a *GI
cache*, so that a later bake can reuse them. Every Unity project on the computer shares the one
cache, so it sits outside every project, and the Unity project library row never reaches it. Unity
deletes the oldest files itself once the cache reaches its maximum size.

Unity's documentation says only that the cache is in Unity's `Caches` folder. The full path is
inferred, not observed: `Caches` on Windows is `%LOCALAPPDATA%\Unity\Caches`, and `GiCache` is the
name Unity gives the folder. If Unity kept the cache elsewhere by default, Deguffer would not find
it. It would never remove the wrong folder.

### What Deguffer does

**It removes `GiCache` by name, and nothing else in Unity's folder.** Nothing in
`%LOCALAPPDATA%\Unity` or `Caches` is listed to find a target. A `GiCache` folder that holds nothing
produces no row, because the Editor creates the folder each time it starts.

**While a Unity Editor is running, the cache is left alone.** Unity says "It's not safe to delete the
GI Cache directory manually while the Editor is running", because the Editor keeps references to the
files in it. The plan says so, Explore refuses the cache too, and closing every Editor and scanning
again includes it. An Editor building from the command line counts. Unity Hub does not. The question
is asked again when you press Clean, immediately before the cache is removed.

**A cache moved in Unity's preferences is named, never removed.** **Preferences → GI Cache → Custom
cache location** moves the cache to a folder you pick. Deguffer reads that setting from the Editor's
own preferences, under `HKEY_CURRENT_USER\Software\Unity Technologies\Unity Editor 5.x`, and the plan
names the folder. Unity does not say whether it writes into that folder or into a folder of its own
inside it, and its files are named by a hash with nothing to recognise them by, so nothing tells
Unity's files there apart from yours. Use **Clean Cache** on the same preferences page to clear a
moved cache. The cache it left at the default location is still offered.

**§5.1 has nothing to prefer.** Unity's only route is that **Clean Cache** button, inside the
running Editor, with no command line behind it.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| `%LOCALAPPDATA%\Unity` and `Caches` | Unity's own folders. Only the GI cache inside them goes |
| `Caches\bee` | Unity's build cache, which every project shares. Unity warns that "Modifying or deleting these files outside of Unity can lead to unexpected issues during subsequent builds", so it is Tier 4 |
| `Caches\CurlRequestCache.db` | Not classified, so Tier 4 |
| `cache` | Unity's Package Manager cache, which trims itself and has no supported way to be emptied by hand |
| `Editor` | The Editor's logs |
| `licenses` | Your Unity licence |
| A folder the GI Cache preferences name | Your own folder. Nothing in it is reached |

Explore enforces the same rule: it refuses Unity's folder, `Caches` and everything in them except the
GI cache itself. Deguffer also refuses to look through a link.

### What it costs you

**The next time a scene's lighting is baked, Unity precomputes it from the start.** On a large scene
that can take hours. Your projects, your baked lightmaps, your licence and the build cache are
untouched.

### Why Tier 2, not Tier 1

Nothing in the cache is anyone's only copy, so it is not Tier 3. But Unity calls clearing it "a last
resort", because the refill is a full lighting bake, which is §3's definition of the second tier:
re-created, but only by re-computing for a long time.

### Considered and not offered

- **The Package Manager cache** (`%LOCALAPPDATA%\Unity\cache\upm`). It trims itself to 10 GB from
  Unity 2023.2, and Unity says "There is no equivalent procedure for removing UPM packages from the
  global cache."
- **Asset Store downloads** (`%APPDATA%\Unity\Asset Store-5.x`). Some assets are "no longer
  available for new or existing users" once they are removed from the store, so a download can be
  the only copy left. That is Tier 3 with no vendor command.

---

## Spotify streaming cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Spotify\Data` for the edition Spotify's own installer puts in place, and `LocalCache\Spotify\Data` inside the Microsoft Store edition's package folder |
| **Method** | Delete the named cache folder, never the folder around it |
| **Typical size** | Not measured: Spotify was not installed on the machine this was researched on |

### What it is

Spotify's own storage article says the app uses your disk to "Store parts of music and podcasts as
cache, so it can play without lagging" and to "Store downloaded music and podcasts to play offline".
Those are two stores in two folders, and only the first is a cache:

| Folder | What is in it |
| --- | --- |
| `Data` | The streaming cache |
| `Storage` | The music and podcasts you downloaded to play offline |

**Spotify documents neither path.** Its article names no folder on Windows at all. The locations here
are what Spotify's community moderators, its volunteer experts and other tools report, so they are
observed rather than Spotify's word. The sources are listed at the end of this section.

The Microsoft Store edition lays the same things out differently. Its cache is under
`LocalCache\Spotify` inside `%LOCALAPPDATA%\Packages\SpotifyAB.SpotifyMusic_zpdnekdrzrea0`, and its
downloads sit beside its settings under `LocalState\Spotify`.

### What Deguffer does

**It removes `Data` by name, and never lists either Spotify folder.** There is no route by which
anything beside the cache could be found and classified.

**It never offers `Storage`, at any tier.** Downloads are a Premium feature, so getting them back
needs an active subscription, and Deguffer cannot see whether you have one. If your Premium has
lapsed, deleting them loses offline listening for good. At least two general-purpose cleaners treat
`Storage` as cache; Deguffer does not.

**It reads where Spotify keeps its storage rather than assuming.** Spotify's Settings page can move
its storage to another folder, and Spotify records the move in its `prefs` settings file. Which of
the two stores moves is not something anyone can say for certain: Spotify's help says the button
stores "your cache somewhere else", the app labels it offline storage, and Spotify's moderators say
the cache cannot be moved at all. So Deguffer assumes neither:

- **Nothing in a folder the settings move storage to is measured or removed.** Deguffer says it was
  neither cleared nor ruled out, checks afterwards that it is still there, and refuses it on the
  Explore page unless it is a whole drive, which Explore would otherwise lose entirely. A folder
  above Spotify's own is refused along with everything else in it, except what another row
  recognises in a folder of its own further down.
- If that folder **is** a cache folder, sits inside one or holds one, that cache is **not offered**,
  because your downloads may be in it. That is asked at every path each folder is reachable at, so a
  storage location named through a `subst` letter or a second mount of the volume holds the cache
  back as surely as one named at the path it stands for.
- If the settings file **cannot be read**, or names a location Deguffer cannot place, **no Spotify
  cache is offered**, for the same reason. A file that is not plain UTF-8 text counts as one Deguffer
  cannot place, and any location beside the one it cannot place is still protected.

Spotify's documented way to clear the cache is a button inside the running app: **Settings**,
**Storage**, **Clear cache**. Nothing does the same from outside the app, so this is the path-based
case §5.2 governs rather than §5.1's command.

### What is protected

**Everything else in Spotify's folders**, and the things that matter most are asserted by name rather
than covered by an assertion on the folder above them:

| Neighbour | What it really is |
| --- | --- |
| `Storage` | The music and podcasts you downloaded. Getting them back needs Premium |
| `offline.bnk` | Spotify's record of what you downloaded |
| `prefs` | Spotify's settings, including where it keeps your downloads and who is signed in |
| `Users` | Spotify's settings and saved state for each account signed in on this computer |
| A moved storage folder | Wherever Spotify's settings say its storage is now, or was before |

In the installer's edition, `Storage` and `offline.bnk` sit beside the cache in
`%LOCALAPPDATA%\Spotify`, and `prefs` and `Users` sit with the program in `%APPDATA%\Spotify`. In the
Store edition all four sit in `LocalState\Spotify`.

Deguffer also refuses to delete through a link. If you have moved the cache onto another drive with a
junction, it removes nothing there and tells you why.

### What it costs you

Songs and podcasts Spotify had kept on disk are streamed again the next time they play, so they may
take a moment to start and use more data for a while.

**The music and podcasts you downloaded, your settings and your sign-in are untouched.**

Close Spotify first if you can. It keeps its cache files open while it plays, and anything held open
is left in place rather than removed.

### Why Tier 1

Everything in the cache is a copy of something Spotify's servers still have, and Spotify fetches it
again on the next play. Spotify's own instruction for clearing it carries no warning about what
clearing removes, which is the vendor's own assessment of the cost. The downloads beside it are the
opposite case, which is why they are kept out entirely rather than offered at a higher tier.

### Sources

- Spotify's storage article, for what the cache and the downloads are and how the app clears the
  cache: <https://support.spotify.com/us/article/storage-information/>
- Spotify Community threads in which Spotify's moderators say the desktop app's cache location
  cannot be changed, and that the storage setting moves offline storage:
  <https://community.spotify.com/t5/Desktop-Windows/Changing-the-Cache-location/td-p/4758102> and
  <https://community.spotify.com/t5/Desktop-Windows/Data-on-quot-C-quot-drive-still-grows-even-when-I-select-offline/td-p/4807400>
- A Spotify Community thread on the Microsoft Store edition's `LocalCache` and `LocalState` folders:
  <https://community.spotify.com/t5/Desktop-Windows/localState-folder-and-localCache-folder/td-p/5153299>
- Winapp2, which lists `Storage` for both editions, in a section of its own named for downloaded
  songs: <https://github.com/MoscaDotTo/Winapp2>
- spicetify, which reads `offline.bnk` from `%LOCALAPPDATA%\Spotify`: <https://github.com/spicetify/cli>
- A comment in a proposed BleachBit cleaner rule, which records that the storage location is saved
  in `%APPDATA%\Spotify\prefs` and shows the format of the `storage.location` line:
  <https://github.com/bleachbit/cleanerml/blob/f28fbdaec0e8264c38e00c6c6463d39c081cadf6/pending/spotify.xml>

---

## Plex Media Server transcoder files

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `Cache\Transcode\Sessions` and `Cache\PhotoTranscoder` in `%LOCALAPPDATA%\Plex Media Server`, and `Transcode\Sessions` in the folder Plex's transcoder setting names |
| **Method** | Empty those folders in place, taking nothing written in the last 24 hours |
| **Typical size** | Not measured: no media server was installed on the machine this was researched on. Plex's forums report single sessions of 23 GB |

### What it is

When a player cannot play a file as it is, Plex converts it as it streams and writes the parts to
`Transcode\Sessions`, one `plex-transcode-…` folder per stream. A stream that ends badly, or a
server that crashes, can leave its parts there for months. `PhotoTranscoder` holds the posters and
thumbnails Plex resized for its apps, which Plex makes again as they are shown.

### What Deguffer does

**It reads Plex's settings rather than assuming.** Plex on Windows keeps its settings in the registry
under `HKEY_CURRENT_USER\Software\Plex, Inc.\Plex Media Server`, not in `Preferences.xml`:

| Value | What it moves |
| --- | --- |
| `LocalAppDataPath` | The folder `Plex Media Server` is in |
| `TranscoderTempDirectory` | The transcoder's folder. Plex writes into `Transcode\Sessions` inside it, never into the folder itself |
| `DownloadsTempDirectory` | Where Plex prepares downloads for its apps |

The default `Sessions` folder is still offered when the transcoder has moved, because Plex left its
segments there until the setting changed.

**It leaves anything written in the last 24 hours alone.** A stream playing now writes into the
same folder its dead predecessors sit in, and deleting a live segment ends somebody's film part-way
through. 24 hours is the rule Jellyfin's own clean-up follows. The cut-off is fixed when the preview
is made, so a segment written while the preview is on screen is left alone too.

**It never offers the downloads folder.** A download waiting to go to a phone is not a cache. Where
one of these folders and the downloads folder overlap, Deguffer leaves that folder alone and says
so, because neither setting says what Plex keeps where. The overlap is asked at every path each
folder is reachable at, so a setting naming one through a `subst` letter or a second mount of the
volume is caught as surely as one naming the path it stands for. If the downloads setting is not a
full path, Deguffer cannot rule out an overlap, and leaves every folder alone.

Plex's scheduled tasks clear old cache files, and an administrator's sign-in can start them over the
network. Deguffer holds no sign-in, so this is the path-based case §5.2 governs rather than §5.1's
command.

### What is protected

Everything else in Plex's folder. The Explore page may remove nothing from it, or from either folder
the settings name, because Explore removes a folder whole and applies no cut-off. Deguffer asserts
afterwards that these survived:

| Neighbour | What it really is |
| --- | --- |
| `Cache\Transcode\Sync`, beside `Sessions` | Media Plex converted and is still waiting to send to a phone or tablet |
| `Plug-in Support\Databases` | Plex's database: your libraries, watch history and ratings |
| `Metadata` | The artwork and details Plex gathered, which take hours of processor time to gather again on a large library |
| `Media` | What Plex worked out from your media files, such as chapter pictures and preview thumbnails |
| The downloads folder | Where Plex prepares downloads for its apps |

### What it costs you

Plex converts a film or an episode again the next time a player that cannot play the original asks
for it, and resizes posters and thumbnails again as they are shown.

### Why Tier 1

Every segment and every resized picture is derived from media still on disk, so the cost of losing
one is making it again.

### Sources

- Plex's list of server settings, including `LocalAppDataPath` and `TranscoderTempDirectory`:
  <https://support.plex.tv/articles/201105343-advanced-hidden-server-settings/>
- Plex on the transcoder's temporary folder:
  <https://support.plex.tv/articles/200250347-transcoder/>

---

## Jellyfin transcoder files

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `cache\transcodes` in Jellyfin's data folder, or the folder `TranscodingTempPath` names |
| **Method** | Empty that folder in place, taking nothing written in the last 24 hours, and only where Jellyfin's own marker, or the cache tag above the default folder, shows the folder is Jellyfin's |
| **Typical size** | Not measured: no media server was installed on the machine this was researched on |

### What it is

The same thing as [Plex's](#plex-media-server-transcoder-files): the parts of films Jellyfin
converted as it streamed, left behind by a stream that ended badly. Jellyfin empties the folder when
it starts, and its daily clean-up task removes files older than a day.

### What Deguffer does

**It finds the data folder the way Jellyfin's tray program does.** The installer records the folder
you chose as `DataFolder` under `HKEY_LOCAL_MACHINE\SOFTWARE\Jellyfin\Server`, in the 32-bit view of
the registry. Deguffer also looks in the two defaults: `%LOCALAPPDATA%\jellyfin`, and
`%PROGRAMDATA%\Jellyfin\Server` for a service install.

**It reads Jellyfin's settings rather than assuming.** `CachePath` in `config\system.xml` moves the
cache folder, and the `JELLYFIN_CACHE_DIR` variable moves it where the setting does not.
`TranscodingTempPath` in `config\encoding.xml` moves the transcoder, which then writes **straight
into** the folder it names.

**So the folder has to prove it is Jellyfin's.** Jellyfin writes a `.jellyfin-transcode` file into
whichever folder it transcodes to. Deguffer empties a folder only where that file is there, or where
the folder is the default `transcodes` folder and the cache folder above it carries the
`CACHEDIR.TAG` Jellyfin writes. A folder with neither is named, checked afterwards, and left whole.

A moved folder is trusted only through the settings of the install the installer still records. A
marker outlives the server that wrote it, and a folder you once pointed Jellyfin at may be one you
use again. Deguffer also leaves alone any transcoder folder that holds Jellyfin's data folder, or
overlaps one of the folders in the table below. Both are asked at every path each folder is
reachable at, so a setting naming one through a `subst` letter or a second mount of the volume is
caught as surely as one naming the path it stands for, and a transcoder folder named two ways is
offered once.

**It leaves anything written in the last 24 hours alone**, which is Jellyfin's own rule, so a film
playing now keeps its files. Jellyfin's clean-up task is the route §5.1 prefers, but starting it
needs an administrator's sign-in to the server, which Deguffer does not hold.

A service install's files belong to the service's account, so Deguffer says that removing them needs
administrator rights.

### What is protected

Everything else in Jellyfin's data folder, and Deguffer asserts afterwards that these survived. The
Explore page may remove nothing from it, or from a moved transcoder folder.

| Neighbour | What it really is |
| --- | --- |
| `config` | Jellyfin's settings, including where it keeps everything else |
| `data` | Jellyfin's database: your libraries, users and watch history |
| `data\backups` | The backups Jellyfin made of its own database and settings |
| `metadata` | The artwork and details Jellyfin gathered |
| `plugins` | The plugins you installed, and their settings |
| `root` | How your libraries are defined |

### What it costs you

Jellyfin converts a film or an episode again the next time a player that cannot play the original
asks for it.

### Why Tier 1

Every segment is derived from media still on disk.

### Sources

- Jellyfin's server, for the transcoder folder, its marker and the clean-up task:
  <https://github.com/jellyfin/jellyfin>
- Jellyfin's Windows installer and tray program, for the registry key:
  <https://github.com/jellyfin/jellyfin-server-windows>
- Jellyfin's server configuration: <https://jellyfin.org/docs/general/administration/configuration/>

---

## Emby Server transcoder files

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `transcoding-temp` in `%APPDATA%\Emby-Server\programdata`, and `transcoding-temp` in the folder `TranscodingTempPath` names |
| **Method** | Empty those folders in place, taking nothing written in the last 24 hours |
| **Typical size** | Not measured: no media server was installed on the machine this was researched on |

### What it is

The same thing as [Plex's](#plex-media-server-transcoder-files). Emby clears the folder when it
starts, so the leftovers are those of a server that has run for a long time.

### What Deguffer does

**It empties only a folder called `transcoding-temp`.** `TranscodingTempPath` in
`config\encoding.xml` moves the transcoder, and Emby then writes into a `transcoding-temp` folder it
makes inside the folder the setting names. Emby's help warns that it deletes everything in the folder
it transcodes to, so the folder the setting names is never a target. The default folder is still
offered when the transcoder has moved, because Emby left its segments there until the setting
changed, and goes back to it when it cannot write to the new one. A setting that names Emby's
program data folder through a `subst` letter or a second mount of the volume has moved nothing, so
its `transcoding-temp` is offered once.

**It leaves anything written in the last 24 hours alone**, so a film playing now keeps its files.

### What is protected

Everything else in Emby's program data folder, and Deguffer asserts afterwards that `config`, `data`,
`metadata`, `plugins` and `root` survived. The Explore page may remove nothing from it, or from a
moved `transcoding-temp` folder.

### What it costs you

Emby converts a film or an episode again the next time a player that cannot play the original asks
for it.

### Why Tier 1

Every segment is derived from media still on disk.

### Sources

- Emby on transcoding and its temporary folder: <https://emby.media/support/articles/Transcoding.html>
- Emby on its program data folder: <https://emby.media/support/articles/Server-Data-Folder.html>

---

## Affinity machine-learning models

**Tier 2 — costly to rebuild.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.affinity\Common\<version>\modelcache` and `%APPDATA%\Affinity\Common\<version>\modelcache` |
| **Method** | Delete the whole `modelcache` folder inside each version folder, and nothing else in it |
| **Typical size** | 404 MB for Affinity 2 and 326 MB for Affinity 3 on the measured machine; ~730 MB together |

### What it is

Affinity Photo, Designer and Publisher run machine-learning models for subject selection, object
selection and the other selection tools that work out what is in a picture. Those models are not in
the installer. The application downloads them the first time one of the features needs one, and
keeps them in `modelcache` inside the folder its products share.

The shared folder is per major version, and the location has moved: Affinity 1 kept it under
`%APPDATA%\Affinity`, Affinity 2 moved it to a hidden `.affinity` folder in your profile, and
Affinity 3 moved it back. Both roots are live on a machine that has run more than one version, so
Deguffer reads both and works out the version folders inside them rather than looking for `2.0` or
`3.0` by name.

**A version you have uninstalled keeps its models.** On the measured machine the whole Affinity 2
tree had not been written to for eleven months, and 404 MB of it was models nothing would ever load
again.

### What Deguffer does

Inside `Common`, Deguffer looks in a folder only if its **whole name is two dotted numbers** —
`1.0`, `2.0`, `3.0`. That is the shape Affinity has always written. `3`, `3.0.1`, `v3` and anything
you created yourself do not qualify: they stay in Tier 4, Deguffer does not look inside them, and it
tells you it is leaving them alone.

Inside a version folder, **`modelcache` is the only child Deguffer will ever remove.** Every other
entry is Tier 4 by construction, whether or not Deguffer has heard of it.

A version folder Deguffer is not allowed to list is left alone entirely, even though the cache
inside it can still be reached by its full name. Listing a folder and passing through it are
separate permissions, so a folder that refuses the first would let Deguffer remove the cache while
never having seen what was standing beside it — and there would then be nothing to check afterwards.

### What is protected

**Everything else in the version folder, by name**, which is the point of this entry rather than a
footnote to it. `modelcache` sits directly beside:

- **`user`** — your asset library and your raster and vector brushes. On the measured machine
  `assets.propcol` alone was 903 MB, which is more than every model put together.
- **`Licences`** and **`Receipts`** — what keeps the product activated.
- **`Settings`**, **`Plugins`** and **`migrate`** — your settings, your plugins, and what Affinity
  carried forward from the version before.
- **`locks`**, **`clipboard`**, **`ipc.dat`**, **`cs.dat`** and **`sp.db`** — live state three
  applications share while they are running.

Also protected: both profile roots, the `Common` folder, and every version folder. A cleaner that
removed `Common\<version>` instead of `Common\<version>\modelcache` would take your whole asset
library with the models, which is why Deguffer names every entry it leaves standing and checks
afterwards that each one is still there.

The per-product folders beside `Common` — `Photo`, `Designer`, `Publisher`, `Affinity` — are not
touched at all. `autosave`, `backup` and `temp-critical` in them hold recovery copies of documents
you have not saved.

### What it costs you

**A download, the next time a selection tool needs a model.** Affinity fetches it again before the
feature will run: a few hundred megabytes over an internet connection, and on Affinity 3 through the
account you are signed in with. The application keeps working; it is the machine-learning features
that wait.

Your documents, brushes, assets, licences and settings are untouched.

### Why Tier 2, not Tier 1

Nothing fetches a model back in the background. The next subject selection is what discovers it has
gone, and getting it back needs a connection you may not have at that moment.

**Affinity has its own control for this, and it is the one to prefer.** Settings → Machine Learning
lists the model categories and offers install and uninstall for each, and Affinity's help says the
models can be uninstalled to reclaim space and reinstalled when the features are next wanted. It is
a window rather than a command, so Deguffer cannot call it on your behalf, but §5.1's preference
still stands and the row says so.

**Serif publishes nothing about clearing this folder.** What is written here is direct observation
of what Affinity writes, and Deguffer says that in the row rather than leaving it out.

Sources:

- Affinity Photo 2 help — machine learning:
  <https://affinity.help/photo2/en-US.lproj/pages/Extras/machineLearning.html>

---

## Topaz Labs AI models

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%PROGRAMDATA%\Topaz Labs LLC\<Product>\models`, and `Topaz Video\models\models` for Topaz Video |
| **Method** | Delete a product's whole `models` folder, or for an installed product holding its sign-in record there, only the `models` folder inside it |
| **Typical size** | Topaz states 51 GB for Topaz Photo and 48 GB for Topaz Gigapixel; a full install of everything is around 70 GB |

### What it is

Topaz Photo, Gigapixel and Video, and the discontinued DeNoise AI, Sharpen AI and Mask AI, run
machine-learning models that are not in their installers. Each application downloads the models
its filters need and keeps every one it has used, for every user of the computer, in a folder named
for the product under `%PROGRAMDATA%\Topaz Labs LLC`. Newer models are 4 to 7 GB each.

**A product that is gone keeps its models.** Topaz renamed its products (Photo AI became Photo,
Gigapixel AI became Gigapixel, Video AI became Video), and the data folder was renamed with them, so
an upgrade can leave the old folder behind. The classic applications are discontinued. A models
folder whose product is no longer installed is weight nothing will load again, and Deguffer lists
those first, under **No longer installed**.

### What Deguffer does

Inside `Topaz Labs LLC`, Deguffer looks only in folders whose name starts with `Topaz `. Anything
else stays in Tier 4, and Deguffer tells you it is leaving it alone. Inside a product's folder,
**`models` is the only child Deguffer will ever remove**. A single model file is never removed: a
part-removed set is reported to fail with "Error Loading Model" rather than download again.

A product counts as **no longer installed** only when all of these hold, and every place Deguffer
read answered:

- there is no `Program Files\Topaz Labs LLC\<Product>` folder, in either program directory;
- no `Uninstall` entry has an install folder of that name, or a display name that is the product's
  name with at most a version after it (so `Topaz Photo AI 3.1.2` does not count for `Topaz Photo`);
- none of `TVAI_MODEL_DIR`, `TVAI_MODEL_DATA_DIR`, `VEAI_MODEL_DIR`, `VEAI_MODEL_DATA_DIR` or
  `PAI_MODEL_DIR` names a folder inside it.

A folder or a registry key Windows would not read could be the installation, so the product is then
treated as installed.

For a product that is no longer installed, the whole `models` folder goes. For one that is, or may
be, installed, Deguffer first looks at the top of `models`, and at the top of the `models` folder
inside it, which Topaz Video has. A user report has Topaz Video AI keeping `auth.tz`, the product's
sign-in record, and `tvai.tz`, whose role nobody has established, beside its model files. If either
is in the outer folder, only an inner `models` folder holding neither may go. If either is in the
inner folder, or there is no inner folder, or it is a link Deguffer does not look through, nothing goes, and the folder is named and left alone.
Which of Topaz Video's files sit at which level is not documented, so Deguffer asks the files
rather than assuming.

While a program runs from a Topaz program folder, an installed product's models are held back and
Explore refuses them. That covers Topaz Video's renders through the `ffmpeg.exe` it installs beside
itself, which open no window. So does a Topaz application running from anywhere, or Photoshop or
Lightroom, which Topaz's plugins were reported running inside. The clean asks again just before it
removes each one, and if Deguffer cannot tell what is running, the models are held back too.

### What is protected

The `Topaz Labs LLC` folder and every product folder, which are never removed; everything beside
`models` in a product folder, such as `Logs`; the sign-in record and every other file beside an
inner `models` folder; and the applications in `Program Files`, which Deguffer never reaches.
Each entry Deguffer leaves standing is named, and checked afterwards to be still there.

**Not reached at all:** a models folder moved with Topaz Video's Resource Folder setting, Photo
AI's `ModelDir` registry value or a model variable, and Topaz Video's temporary and workspace
folders. Topaz publishes no default path for those, and the workspace folder mixes preview files
with your `.tvai` projects.

### What it costs you

**Nothing, for a product that is no longer installed.** Reinstalling it downloads its models again.

**A download, for one that is installed.** The application fetches each model again the next time
a filter needs it, which needs an internet connection and a signed-in, licensed Topaz account.
Gigapixel does this only while **Enable in-app model downloads** is on in its preferences. If a
model will not load afterwards, run the product's installer again and choose **Repair**, which Topaz
staff say downloads missing or damaged models again.

Your projects, presets and settings are untouched.

### Why Tier 2, not Tier 1

Nothing fetches a model back in the background, and getting it back needs a connection and an
account. On a metered connection, or a computer kept offline, that is close to permanent.

**§5.1 has nothing Deguffer can call.** Topaz Video's **File → Model Manager** downloads models,
and Photo's and Gigapixel's installers choose which models to install, but none of them removes
one. They are the way back, and the row names them.

**No administrator rights are declared, and nobody has measured the folder's rights.** The
applications download models on demand into these folders as the signed-in user, so that user can
write there. A model an installer placed may carry rights that refuse an ordinary account. Then
Deguffer reports the refusal, and Repair is the way back from a part-removed set.

Sources:

- Topaz Photo system requirements: <https://docs.topazlabs.com/topaz-photo/system-requirements>
- Topaz Gigapixel system requirements: <https://docs.topazlabs.com/topaz-gigapixel/system-requirements>
- Topaz Video troubleshooting: <https://docs.topazlabs.com/topaz-video/troubleshooting>
- Topaz Video preferences: <https://docs.topazlabs.com/topaz-video/reference-guide/preferences>
- Topaz Photo installation issues: <https://docs.topazlabs.com/topaz-photo/installation-or-update-issues>
- Topaz community, model download errors: <https://community.topazlabs.com/t/resolved-steps-for-model-download-errors/90098>

---

## Capture One previews and thumbnails

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `<Catalog>.cocatalog\Cache` in each catalog, and `CaptureOne\Cache` inside each folder of images in a session, wherever Capture One's own list says they are |
| **Method** | Delete each `Cache` folder, and nothing else in the catalog or the `CaptureOne` folder |
| **Typical size** | Not measured here: Capture One was not installed where this was written. Its user community reports 51.8 GB for 33,608 images at a 2,560-pixel preview size, and 1.66 GB for 451 images at 5,120 pixels |

### What it is

Capture One keeps a thumbnail and a preview of every image so that browsing does not wait on the raw
files. A catalog keeps them in `Cache` inside the catalog's own folder, in `Thumbnails`, `Previews`
or `Proxies`, and `Browser`. A session gives every folder of images it shows a `CaptureOne` folder,
and keeps them in `Cache` inside that. On Windows a `.cocatalog` package is an ordinary folder.

Capture One's own help says that anything in `Cache` can be deleted, and that it rebuilds the files
the next time an image is viewed. The size of each preview follows the preview size set in its
preferences, which is why the figures above vary so widely.

### How Deguffer finds them

**Through Capture One's own record, and nowhere else.** Catalogs and sessions live wherever you put
them, which is often a shoot drive or an external disk rather than your profile, so a search of the
profile would miss them and a search of every drive would find folders that only look like
catalogs. Capture One keeps its settings in a `user.config` under `%LOCALAPPDATA%\Capture_One`, or
under `%LOCALAPPDATA%\Phase_One` for versions older than 21, and lists the documents you opened in
it. Deguffer reads every full path in that file that ends in `.cocatalog`, `.cocatalogdb` or
`.cosessiondb`, and takes nothing else from it.

That has two limits, both stated here rather than left to be discovered:

- **A catalog or session that has dropped off Capture One's recent list is not found.** Open it once
  in Capture One and it is listed again.
- **In a session, only the session's own folder is searched.** A folder of images elsewhere that the
  session lists as a favourite has a `CaptureOne` folder too, and is not reached.

A catalog or session on a drive that is not connected is named in the scan, nothing in it is
examined, and the row does not claim to be clear. One Capture One still lists after it was deleted
from a drive that is connected holds nothing to examine, and the scan says it no longer exists. If a settings file or folder cannot be read, the
scan says so, because a catalog it lists was neither cleared nor ruled out.

### What Deguffer does

A path in Capture One's list is not evidence on its own. **A catalog must be a folder named
`<Name>.cocatalog` holding its database**, a file ending in `.cocatalogdb`, and **a session's folder
must hold its session file**, ending in `.cosessiondb`. A catalog database anywhere else does not make
the folder around it a catalog, a session file at the root of a drive names no session, and a session
folder that is a folder a volume is mounted at, or holds your profile or its application data, or is
inside that data, is not searched. Each is asked at every path the folder is reachable at, so a session
opened through a `subst` letter or a second mount of the volume is declined as surely as one opened
at the path it stands for. A listed folder that fails any of these is left
alone, and the scan says why.

Inside a catalog, and inside each `CaptureOne` folder of a session, **`Cache` is the only thing
Deguffer will ever remove.** Everything else is Tier 4 by construction, whether or not Deguffer knows
what it is. A folder called `CaptureOne` is recognised only with one of Capture One's settings folders,
such as `Settings166`, beside its `Cache`, since the name alone is anybody's. A folder called `Cache`
anywhere else in a session is yours, and is not offered. A link inside a session, or a `Cache` that is
a link, is left alone and named.

A session inside another session's folder is its own. Its `CaptureOne` folders are offered once,
under it, and whether it is open is asked of its own session file.

**A catalog or session Capture One has open is never offered.** Capture One writes previews while it
works, so before anything is offered Deguffer asks Windows whether anything holds the catalog's
database or its `writelock` file, or the session file, open. One that is held is left alone and
named, and the same question is asked again when you press Clean. A plan made while Capture One is
running also says so by name.

### What is protected

**Everything beside each `Cache`, by name**, which is the point of this entry rather than a footnote
to it. The worst case here is total:

- **`Originals`**, in a catalog that imported its images: **your photographs**, inside the same
  folder as the cache. For many of them it is the only copy.
- **`Settings120`, `Settings166` and their kin**: **every adjustment you have made**. Capture One
  never writes to a raw file, so these small files are the edits. Their number follows Capture One's
  rendering engine and keeps changing, which is why the rule names `Cache` and nothing else rather
  than listing what to avoid.
- **`Adjustments`**, holding your masks, and the catalog's **`.cocatalogdb`** or the session's
  **`.cosessiondb`**, holding every image's place, rating and keyword.
- The catalog folder, the session folder, each folder of images and each `CaptureOne` folder.

**Nothing under `%LOCALAPPDATA%\CaptureOne` or `%APPDATA%\Capture One` is touched.** Those hold your
styles, presets and preferences, and no cache at all.

### What it costs you

**Every preview and thumbnail is rebuilt from the original the next time you view the image.** For a
large catalog that is the re-rendering of thousands of raw files, which takes a long time.

**A catalog whose originals are offline loses its offline browsing.** Capture One builds offline
working on this cache on purpose: with the drive holding the originals disconnected, the catalog
stays browsable and you can still adjust its images. With the cache gone, those images show as
missing until you reconnect the drive. Your photographs and your adjustments are untouched either
way.

### Why Tier 2, not Tier 1

A thumbnail cache would normally be Tier 1. This one is not, and the reason is a feature rather than a
caveat. Previews can be rebuilt only from the original raw files, and **Deguffer cannot tell "the
originals are on this disk" from "the originals are on a shelf"**: both look the same from the cache
folder. Where the originals are online, rebuilding a large catalog's previews is also §3's
"re-indexing for minutes". So the row is not pre-selected, and it states the offline cost.

**Capture One has no command to empty its cache**, so §5.1 has no route to drive. Its documented
route is **Regenerate Previews** on the images you select, a menu item in the running program. Since
Capture One 16.3 previews take less space, so regenerating an older catalog's previews in a current
version is a reclaim of its own, and keeps the previews.

Sources:

- The Cache folder in Capture One:
  <https://support.captureone.com/hc/en-us/articles/30111725200413-The-Cache-folder-in-Capture-One>
- Session sidecar files explained:
  <https://support.captureone.com/hc/en-us/articles/360002862137-Session-sidecar-files-explained-What-s-inside-the-CaptureOne-folder>
- Working with offline photos:
  <https://support.captureone.com/hc/en-us/articles/8236352543005-Working-with-offline-photos>

---

## DaVinci Resolve render cache

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | Each project's folder inside a hidden `CacheClip` folder, at the root of a local drive or in your Videos folder |
| **Method** | Delete each project folder that holds render files and nothing else, and nothing else in `CacheClip` or beside it |
| **Typical size** | Not measured here: no render cache existed on the machine this was written on, although Resolve 20 was installed. The format you choose sets the size. At 25 frames a second, ProRes 422 HQ at 1920×1080 is about 23 MB a second of timeline, and DNxHR HQX at 3840×2160 about 87 MB a second |

### What it is

DaVinci Resolve renders the graded and effected parts of a timeline ahead of time, so that playback
stays real time. Its manual says it writes them to a hidden `CacheClip` folder in the first Media
Storage location you set, and to the system disk if you set none. Inside it, Resolve keeps one folder
of `.dvcc` render files for each project. Resolve creates the folder the first time it writes to the
cache, so a machine with Resolve installed and no `CacheClip` folder is the ordinary case.

### How Deguffer finds it

**Where Resolve puts it by default, and nowhere else.** Deguffer looks for `CacheClip` at the root of
each drive on this computer, including a USB drive, and in your Videos folder. One report finds the
cache in the Videos folder where no Media Storage location was set, and Resolve's manual gives no path
for that case. A network share and a drive whose files are stored in the cloud are not searched, and
neither is a Videos folder that has been moved onto one: a Resolve on another computer may be writing
there, and Deguffer can see only what runs on this one.

**Deguffer never reads Resolve's settings or its project database** to work out where the cache is.
The database's name, format and layout are undocumented and change between versions, and a deletion
target worked out from them is one nobody can check. So one limit is stated here rather than left to
be discovered:

- **A Media Storage location that is not a drive's root is not searched.** If you set Resolve's first
  location to a folder such as `D:\Resolve`, use Resolve's own **Delete Render Cache** instead.

### What Deguffer does

Inside `CacheClip`, **only a folder that holds `.dvcc` render files and nothing else, at every
depth, is offered**, as one project's render cache. A project folder is removed whole, so one holding
any other file, or a link, is left alone and named. Everything else in `CacheClip` is Tier 4, whether
or not Deguffer knows what it is. The cache folder itself stays.

**`OptimizedMedia` is never offered, although it holds `.dvcc` files too.** Resolve writes optimised
media into the same folder as its render cache, with the same extension, so its name is the only
thing that tells the two apart. Resolve's manual says optimised media must be deleted by hand, so it
is not a cache Resolve rebuilds on its own. A folder whose name begins with `OptimizedMedia`, such as
a copy called `OptimizedMedia_old`, is refused, and `ProxyMedia` is refused in the same way.

A `CacheClip` that is a link, or a project folder that is a link, is left alone and named. A
`CacheClip` or a project folder that Windows will not list is named, and the row does not claim to be
clear.

**Nothing is offered while Resolve is running.** Resolve writes the cache while it is open, and can
keep running in the background after its window closes. While it runs, every `CacheClip` is left
alone and named, and Explore will not remove anything in it. The same question is asked again when
you press Clean.

### What is protected

Resolve writes its cache into a folder that holds your only copies of your work. **What Resolve
writes beside `CacheClip` is named, checked after the run, and refused in Explore**, and none of it is
ever a target:

- **`Capture`**: audio you recorded in Resolve, such as voiceover. Nothing can recreate it.
- **`ProjectBackup`**: Resolve's backups of your projects and timelines.
- **`Resolve Live`**: the snapshots Resolve Live took on set.
- **`.gallery`**: your saved stills and PowerGrades.
- **`ProxyMedia`**: your proxies. Resolve can edit with the proxies alone, and with the camera
  originals archived a proxy is the only copy that can be edited.

Inside `CacheClip`, `OptimizedMedia`, `ProxyMedia` and anything not recognised are checked and refused
in the same way. Anything else beside `CacheClip`, such as your footage, is not something this row
reaches at all.

### What it costs you

**Resolve renders the cache again as you play each timeline**, so graded and effected sections play
back slowly until it has, which for a long graded timeline takes hours. It can do that only while the
media is connected. Your projects, media, optimised media, proxies, backups and recordings are
untouched.

### Why Tier 2, not Tier 1

The render cache is produced from your media and your grade, and Resolve re-creates it by itself as
you work, so nothing is lost. The refill is the render itself, though. Resolve caches a section
because it plays slower than real time, so each second of cache costs at least a second of rendering,
and a feature's cache is hundreds of gigabytes of it. That is §3's "re-indexing for minutes", the
same reason the Unreal Engine derived data cache is Tier 2. With the media on a drive that is not
connected, nothing can be rendered again until it is.

**Resolve has its own ways to delete the cache, and Deguffer cannot drive any of them.** They are
**Playback → Delete Render Cache**, with **All**, **Unused** or **Selected Clips**, the Cache Manager
under **Playback → Manage Render Cache**, and, from Resolve 20, a preference that deletes cache older
than a number of days. All of them are inside the running program. The Cache Manager gives no
warning and has no undo. Resolve's scripting interface has no call that deletes the cache, and
external scripting needs the paid edition.

Sources:

- DaVinci Resolve 20 reference manual:
  <https://documents.blackmagicdesign.com/UserManuals/DaVinci_Resolve_20_Reference_Manual.pdf>
- DaVinci Resolve 19 reference manual:
  <https://documents.blackmagicdesign.com/UserManuals/DaVinci_Resolve_19_Reference_Manual.pdf>
- A render cache in the Videos folder, where no location was set:
  <https://learn.microsoft.com/en-us/answers/questions/4351404/can-i-delete-cacheclip-folder-in-videos>
- Apple ProRes white paper, for the ProRes 422 HQ rate: <https://www.apple.com/final-cut-pro/docs/Apple_ProRes.pdf>
- Avid DNxHR codec bandwidth specifications:
  <https://kb.avid.com/pkb/articles/en_US/Knowledge/DNxHR-Codec-Bandwidth-Specifications>

---

## Adobe media cache

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `Media Cache Files`, `Peak Files` and `Media Cache` in `%APPDATA%\Adobe\Common`, and `Media Cache Files` and `Media Cache` in each folder Adobe's settings name |
| **Method** | Delete what is inside each of those folders, and nothing beside them |
| **Typical size** | Not measured here: Adobe was not installed on the machine this was written on. Adobe keeps the cache until you delete it, so it grows with every clip you import |

### What it is

Premiere Pro, After Effects, Audition and Media Encoder share one media cache. When you import a
clip, they convert its audio to a `.cfa` file and draw its waveform into a `.pek` file, so that it
plays and shows at once, and they record what they read from the file so that a project loads
faster. Adobe's documentation calls these the media cache files, and keeps them in a folder called
`Media Cache Files`. A database that indexes them is in a folder called `Media Cache`. Adobe keeps
all of it until you delete it.

### How Deguffer finds it

**Where Adobe puts it by default:** `%APPDATA%\Adobe\Common`, which is where Adobe's own
instructions for deleting the cache by hand send you. Adobe's automatic clean-up also names a
`Peak Files` folder there, beside `Media Cache Files`, which holds waveforms.

**Where your settings put it.** You can move the cache under **Preferences → Media Cache**, and
Adobe records the new place in the registry, under
`HKEY_CURRENT_USER\Software\Adobe\Common <version>\Media Cache`: `FolderPath` for the cache files
and `DatabasePath` for the database. The version in the key's name changes between releases, so
Deguffer reads every `Common` key it finds there. Each value names the folder Adobe writes its own
folder *into*. Adobe's default reads `...\AppData\Roaming\Adobe\Common\` for both, while the files
are in `Media Cache Files` inside it. So in a folder a setting names, only `Media Cache Files` or
`Media Cache` is reached, and nothing else there, which is your own folder, ever is. A setting naming
the default folder, or another a setting names, through a `subst` letter or a second mount of the
volume names the same folder, which is offered once and refused in Explore at both names.

**The default folder is looked at even after you move the cache.** Adobe moves only the converted
audio and the waveforms. What it read from each file stays in `%APPDATA%\Adobe\Common\Media Cache
Files` wherever the cache is set.

Some limits are stated here rather than left to be discovered:

- **A cache on a network share, or on a drive whose files are stored in the cloud, is left alone and
  named.** An Adobe application on another computer may be using it, and Deguffer can see only what
  runs on this one. This includes the default folder, where a roaming profile puts it on a share.
- **A setting that is not a full path is named, and nothing is removed for it**, because Deguffer
  cannot tell where Adobe puts the cache.
- **Some users find a second cache in `Public\Documents`.** Why Adobe writes one there is not
  established, so Deguffer does not look there.

### What Deguffer does

Deguffer **removes what is inside each cache folder, and the folder itself stays.** A cache folder
that is a link is left alone and named. A folder that Windows will not list is named, and the row
does not claim to be clear.

**Nothing is offered while an Adobe application is running.** Adobe says to close the application
before you delete its cache, and the database is open while it runs. While Premiere Pro, After
Effects or its command-line renderer, Audition, Media Encoder, or the Dynamic Link server that
Premiere Pro and After Effects share is running, every cache folder is left alone and named, and Explore will not remove anything in it.
The same question is asked again before each folder is emptied.

### What is protected

`%APPDATA%\Adobe\Common` is never a target, and nothing in it is listed. The cache folders are named
outright, and **what you keep beside them is named, checked after the run, and refused in
Explore**:

- **`Team Projects Local Hub`**: Team Projects' local copies, with their auto-save history.
- **`LUTs`**: the look-up tables you installed for Premiere Pro and Media Encoder.
- **`Motion Graphics Templates`**: the templates you installed.

Anything else in `%APPDATA%\Adobe\Common` is refused in Explore in the same way, whether or not
Deguffer knows what it is. What else Adobe keeps there has not been established.

**A folder your settings name is refused in Explore, and what you keep in it is not.** A setting can
name a whole working folder or a drive, so Explore refuses only that folder itself, and leaves your
own folders inside it to you.

**Never your auto-save folders.** Premiere Pro's `Adobe Premiere Pro Auto-Save` folder in your
Documents holds copies of your projects for crash recovery. It is not a cache, and this row does not
reach it.

### What it costs you

**Adobe converts the audio and draws the waveforms of your footage again as each project opens**,
so a large project opens slowly once. Premiere Pro keeps its analysis for media search in the same
cache, so it analyses your footage again too. Footage on a drive that is not connected is converted
once the drive is back. Your projects, footage, LUTs, templates and Team Projects are untouched.

### Why Tier 2, not Tier 1

Every file in the cache is made from footage that is still on disk, and Adobe makes each one again
by itself, so nothing is lost. The refill is converting and analysing every clip of every project
again as it opens, and Adobe's own page warns of the delay. That is §3's "re-indexing for minutes",
the same reason the DaVinci Resolve render cache is Tier 2.

**Adobe has its own ways to delete the cache, and Deguffer cannot drive any of them.** Premiere Pro's
**Edit → Preferences → Media Cache** has a **Delete** button, which removes unused cache files or all
of them. A preference can delete files older than a number of days, 90 by default, or the oldest
once the cache passes a share of the drive, 10% by default. It is off by default, and when it is on
it runs ten minutes after the application starts and then weekly. All of these are inside the
running application.

Sources:

- Adobe, delete media cache files manually:
  <https://helpx.adobe.com/premiere/desktop/troubleshooting/media-issues/delete-media-cache-files-manually.html>
- Adobe, manage the media cache:
  <https://helpx.adobe.com/premiere/desktop/troubleshooting/media-issues/manage-media-cache.html>
- Adobe, managing the media cache database:
  <https://helpx.adobe.com/media-encoder/using/media-cache-database.html>
- Adobe, clearing the media cache in Premiere Pro: <https://helpx.adobe.com/premiere-pro/kb/clear-cache.html>
- The registry values, and which files stay on the system drive, from Adobe's community forums:
  <https://community.adobe.com/t5/premiere-pro-discussions/premiere-pro-preferences-media-cache-settings-for-all-users-in-active-directory/m-p/10048268>
  and
  <https://community.adobe.com/t5/premiere-pro-discussions/premiere-media-cache-location-has-a-mind-of-its-own/td-p/9928211>
- Team Projects' local hub:
  <https://community.adobe.com/t5/team-projects-discussions/is-there-a-way-to-keep-a-copy-of-a-team-project-saved-locally/m-p/9456123>
- Media search analysis kept in the media cache:
  <https://dev.larryjordan.com/articles/ai-powered-media-intelligence-search-in-premiere-pro-2025/>

---

## Redshift texture cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | The numbered folders in `Cache\Textures`, in `%LOCALAPPDATA%\Redshift`, in the `Redshift` folder inside each Maxon application's preferences folder under `%APPDATA%\Maxon`, and in the folder `REDSHIFT_CACHEPATH` names |
| **Method** | Delete those numbered folders, only while no program that renders with Redshift is running |
| **Typical size** | 4.33 GB after one GPU run of Cinebench 2026, which renders with Redshift. Redshift trims the textures to its own **Texture Cache Max GB**, 32 GB unless you change it |

### What it is

Before Redshift renders, it converts every texture the scene uses into its own format, and keeps the
converted `.rstexbin` files so that the next render can start at once. Maxon's Redshift runs inside
Cinema 4D, Maya, Houdini, 3ds Max, Katana and Blender, and on its own from the command line. Redshift
deletes the least recently used files itself when it starts and the cache is over its limit.

The layout was observed on Cinebench 2026, which is Cinema 4D's engine with Redshift inside. A Maxon
application keeps Redshift's folder inside its own preferences folder: Cinebench 2026 used
`%APPDATA%\Maxon\cb2026_<id>\Redshift`, and Redshift's log named that folder as its local data path.
It held `preferences.xml`, `Log` and `Cache`. `Cache` held `Textures` and `Meshes`. `Textures` held
only numbered folders between 1 and 255, each holding numbered folders, each holding one converted
texture. `Meshes` held one folder for each computer and one for each running program with a `lock`
inside. A standalone install keeps its cache in `%LOCALAPPDATA%\Redshift\Cache`, the default that
Maxon documents and that Redshift's own library holds. No standalone install has been observed, so
the same rules apply to it unchanged.

### What Deguffer does

**It deletes the numbered folders in `Textures`, and nothing else.** Anything else in `Textures`, a
file or a folder with any other name, is left alone, because `Textures` is a common name for a
folder of source images. Nothing in Redshift's folder or in `Cache` is listed to find a target, and
`Textures` itself stays. Deguffer lists `%APPDATA%\Maxon` only to find each application's `Redshift`
folder. A cache with no numbered folder in it produces no row.

**`REDSHIFT_CACHEPATH` is followed where the folder is Redshift's.** Maxon documents it as the
variable that moves the cache. Deguffer refuses the folder if it is a drive root, one of your own
folders such as Documents, or a folder that holds a temporary folder. It also leaves the folder
alone if it holds `Textures` but no `Meshes`, which Redshift's log showed it making in the cache as
it started. The plan says which and why.

**The `CacheFolder` preference is not read.** In the observed run, `preferences.xml` named
`%LOCALAPPDATA%\Redshift\Cache` as the cache, while Redshift's own log shows that it used the folder
inside Cinebench's preferences. A setting seen to disagree with the cache in use does not say where
the cache is.

**While a program that renders with Redshift is running, the cache is left alone.** Maxon says "The
caches must remain untouched only as long as a rendering of the corresponding project is still
running", and nothing outside the application says whether a render is running. So while one of
these programs runs, the plan leaves the cache alone, Explore refuses it, and the question is asked
again when you press Clean. Cinebench was seen rendering with Redshift. The other names are those the
programs of Cinema 4D and its Team Render client and server, Maya, Houdini, 3ds Max, Katana, Blender
and Redshift's command-line renderer are published under, and were not checked against an
installation.

**A cache that is not on a disk in this computer is left alone.** A cache folder can be on a share
that other computers render from, and a render on another computer may be using it. No check here
can see such a render.

**§5.1 has nothing to prefer.** Cinema 4D's **Clear Baked Textures** is a command inside the running
application, and clears one project's textures. Deguffer found no command that clears the cache from
outside an application.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| Redshift's folder, `Cache` and `Textures` | Redshift's own folders. Only the numbered folders in `Textures` go |
| Anything else in `Textures` | Not one of Redshift's numbered folders, so Tier 4. It may be your own images |
| `Cache\Meshes` | Redshift's mesh cache, with a lock for each running program. Tier 4 |
| `preferences.xml` | Redshift's preferences: the cache limit and the devices it renders on |
| `Log` | Redshift's logs |
| Anything else in `Cache` | Not classified, so Tier 4. A shader cache Redshift may keep here has not been seen |
| A `.rstexbin` file outside the cache | You can convert textures yourself and keep them beside the images. Nothing outside the cache is reached |

Explore enforces the same rule: it refuses Redshift's folder, `Cache` and everything in `Textures`
except the numbered folders, and refuses those too while a program that renders with Redshift is
running. Deguffer also refuses to look through a link.

### What it costs you

**The next render converts its textures again.** The first render of each scene after a clean starts
more slowly. Your scenes, your images, Redshift's preferences and its logs are untouched.

### Why Tier 1

Every converted texture is made from an image the scene still names, and Maxon says missing cache
files are recalculated, so the cost of losing one is converting it again.

Sources:

- What the cache holds, its default location and the 32 GB limit:
  <https://support.maxon.net/hc/en-us/articles/25006553155484-Texture-Cache-Memory>
- The preferences, including the cache folder:
  <https://help.maxon.net/r3d/cinema/en-us/Content/html/Redshift+Preferences.html>
- `REDSHIFT_CACHEPATH` and the other variables:
  <https://help.maxon.net/r3d/houdini/en-us/Content/html/Redshift+Environment+Variables.html>
- The local data path and custom install locations:
  <https://help.maxon.net/r3d/cinema/en-us/Content/html/Custom+Install+Locations.html>

---

## CapCut editing cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**, because nobody working
on Deguffer has seen a CapCut installation.

| | |
| --- | --- |
| **Location** | Seven named folders in `%LOCALAPPDATA%\CapCut\User Data\Cache`, and the same in `%LOCALAPPDATA%\JianyingPro\User Data\Cache` |
| **Method** | Delete those folders, and nothing beside them |
| **Typical size** | Not measured here: CapCut was not installed on the machine this was written on. One user measured 54 GB in `recognize` alone |

### What it is

CapCut is a free video editor from ByteDance. Jianying Pro is its edition for mainland China, and
keeps the same folders under its own name. While you edit, the editor keeps what it works out from
your clips so that it does not have to work it out again:

- **`frameThumbnail`**: thumbnails of video frames for the timeline.
- **`audioWave`**: waveforms of audio clips.
- **`recognize`**: audio extracted from clips to write automatic subtitles.
- **`AlgorithmCache`**: results of the editor's analysis of clips.
- **`MotionBlurCache`**: frames rendered for the motion blur effect.
- **`ttsTemp`**: speech generated from text while it was placed in a draft.
- **`tmp`**: the editor's scratch space.

### How these folders were chosen

Not every folder in `Cache` is a cache. One user measured each folder of Jianying Pro's cache,
removed them and reopened every draft. A published cleaner adopted the result, and the folder names
match those in a real CapCut tree. The folders above are the ones that test showed the editor makes
again. The rest are material your drafts use:

- **`effect`, `onlineMaterial`, `artistEffect`, `music` and `template`** hold effects and material
  downloaded for your drafts, which the drafts name directly.
- **`image` and `importcache3`** hold copies of media you imported, which may be the only copy left.
- **`agencycache`, `prerender` and `RemuxCache`** hold footage the editor transcoded or rendered.
  They regenerated in that test, but they can outlive the original file, and CapCut's settings can
  move them to a folder you chose.

CapCut's own **Clear cache** button has no command behind it, and no source says which folders it
empties, so Deguffer cannot use it (§5.1).

### What Deguffer does

It removes the seven folders above, and nothing else. **Nothing is offered while CapCut or Jianying
Pro is running**, because the editor reads these folders while a draft is open. The same question
is asked again before each folder goes. A folder that is a link is left alone and named.

### What is protected

`%LOCALAPPDATA%\CapCut`, `User Data` and `Cache` are never targets. **What you keep is named,
checked after the run, and refused in Explore**: your drafts in `User Data\Projects`, the settings
and automatic draft backups in `User Data\Config`, the installed builds in `Apps`, and every `Cache`
folder listed under *How these folders were chosen*. Any other folder in `Cache` is left alone.

### What it costs you

The next time you open a draft, CapCut draws its thumbnails and waveforms again, which takes a moment
on a long timeline. Subtitles you already made are in the draft, so `recognize` is filled again only
if you make subtitles again.

### Why Tier 1, and why not pre-selected

Each folder is derived from media the draft still names, and the editor makes it again when it needs
it. That is Tier 1. The row is not pre-selected only because the evidence is research: see *Some rows
are researched rather than observed* at the top of this page.

---

## After Effects disk cache

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `<folder>\Adobe\After Effects\<version>\Disk Cache - <computer>.noindex`, where `<folder>` is the one chosen under **Preferences → Media & Disk Cache**, read from After Effects' own preferences |
| **Method** | Delete the cache folder named for this computer, one per version, and nothing beside it or above it |
| **Typical size** | Not measured here: After Effects is not installed on the machine this was written on. Adobe's default maximum is 10% of the volume, up to 100 GB, for each version |

### What it is

After Effects keeps the frames it renders from your compositions on disk, so that a frame it has
already rendered does not have to be rendered again. The cache persists between sessions, holds
frames from every project you have opened, and each version of After Effects keeps its own. Adobe
notes that purging one version's disk cache does not purge any other version's, so the caches older
versions left behind stay on the disk until something removes them.

It is **not the media cache**. The media cache holds conformed audio and peak files derived from
your source media, and is shared by Adobe's video and audio applications. The disk cache holds
frames rendered from compositions.

### How Deguffer finds it

**Only where After Effects' own preferences say.** Adobe's documentation describes the location
through a **Choose Folder** button and publishes no default path, so Deguffer never guesses one: a
wrong guess would be a deletion in a folder you chose for something else. After Effects records the
folder in the preferences it keeps for each version under `%APPDATA%\Adobe\After Effects\<version>`,
as `"Folder 7"` in the `["Disk Cache Controls"]` section (`"Folder 6"` in version 11). The file's
name is translated with the program, so Deguffer reads every text file in the version's folder and
takes the one that has that section.

After Effects never writes into the chosen folder directly. It makes
`Adobe\After Effects\<version>\Disk Cache - <computer>.noindex` inside it, and that folder, named for
this computer, is the only thing Deguffer removes. On Windows the chosen folder is often your
temporary folder.

A version whose preferences name no folder, or whose preferences Deguffer could not read, is named
on the row, and the row does not claim to be clear.

### What Deguffer does

Deguffer removes each version's cache folder named for this computer, whole. A cache folder named
for another computer is left alone and named: a cache on a shared drive can be in use by an After
Effects that Deguffer cannot see. A link where the cache or a folder above it was expected is left
alone and named, and never followed.

**Nothing is offered while After Effects is running**, or while its command-line renderer,
`aerender`, is. After Effects writes the cache while it is open. While either runs, every cache is
left alone and named, and Explore will not remove it. The same question is asked again when you
press Clean.

**In the temporary folder, the cache is offered on this row only.** The **Temporary files** row
leaves it out, and still takes whatever else in that folder is old enough, including anything else
After Effects left there.

### What is protected

The chosen folder is often one you keep other things in, so it is yours, and nothing in it is
reached except what After Effects made. **The `Adobe\After Effects` folder inside it, each version's
folder, and everything in it but this computer's cache are named, checked after the run, and
refused in Explore, whether or not this computer's cache is there.** Inside a temporary folder, the
Temporary files row's own rules apply to everything except the cache, so nothing there is named or
checked by this row. Both are asked at every path the folder is reachable at, so a cache the
preferences name through a `subst` letter or a second mount of the volume is still claimed from the
Temporary files row, and what sits beside it there is still left to that row.

Your projects, your media and After Effects' auto-save folder, which holds the only copy of unsaved
work, are never inside the cache folder, which is the only thing removed.

### What it costs you

**After Effects renders each frame again the next time you preview it**, so previews start slowly
until it has, which for a heavy composition takes a long time. Your projects, media, auto-saves and
settings are untouched.

### Why Tier 2, not Tier 1

The cache is produced from your compositions and their media, and After Effects re-creates it by
itself as you preview, so nothing is lost. The refill is the render itself, though. After Effects
caches a frame to disk only where reading it back is faster than rendering it again, so each frame
removed costs a render, and a full cache is up to 100 GB of them. That is §3's "re-indexing for
minutes", the same reason the DaVinci Resolve render cache is Tier 2.

**After Effects has its own ways to empty the cache, and Deguffer cannot drive them.** They are
**Empty Disk Cache** under **Preferences → Media & Disk Cache**, and **Edit → Purge → All Memory &
Disk Cache**. Both are inside the running program, and each empties only the running version's
cache.

Sources:

- Memory and storage in After Effects:
  <https://helpx.adobe.com/after-effects/using/memory-storage.html> (read from the Internet Archive's
  copy of 16 November 2022, because Adobe's site refused the request)
- Preferences files from After Effects 13.0 on Windows and 22.6 on macOS, and translated 22.6 files,
  published in open-source projects that read them:
  <https://github.com/jadamburke/abxStudio>, <https://github.com/rendertom/Prefs>
- Scripts that read `"Folder 7"` and build the cache path from it:
  <https://github.com/alxkocic/afterbox>, <https://github.com/0ather/AFX-PerformanceMonitor>
- A user's report of `Disk Cache - <computer>.noindex` below the chosen folder:
  <https://community.adobe.com/t5/after-effects/disk-cache-piling-up/td-p/4371720>

---

## Squirrel updater leftovers

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\SquirrelTemp`, and the `packages` folder inside each application Squirrel installed |
| **Method** | Delete what the updater unpacked, and the update packages an application's own index has stopped naming |
| **Typical size** | 466 MB of staging, and 87 MB of spent packages across three applications, on the machine this was measured on |

### What it is

Squirrel is the updater behind a large family of Windows desktop applications. An application using
it installs into `%LOCALAPPDATA%\<the application's name>` and keeps three things there: `Update.exe`,
one `app-<version>` folder per installed build, and a `packages` folder holding what it downloaded.
Installs and updates are unpacked somewhere else again — `%LOCALAPPDATA%\SquirrelTemp`, which **every
Squirrel application on the machine shares**.

Both locations are meant to be temporary, and neither reliably is:

| Where | Why it accumulates |
| --- | --- |
| `SquirrelTemp` | The unpacked copy is deleted when the update finishes. An application killed part-way through never gets there, and what it unpacked stays |
| `packages` | After an update, Squirrel deletes every package its index no longer names — in a loop with no error handling, so the first failure abandons the rest |

This is not a rare edge. Squirrel's own issue tracker carries reports of 718 MB, 2 GB, 6.2 GB, 13 GB
and 35 GB in one staging folder, over nine years, and it was never fixed. The maintainer's answer
both times was that deleting the folder is safe, and that the library cannot do it itself: Squirrel
is a library, several applications use it, and one of them cannot know that another is not
installing through that folder at this moment.

### What Deguffer does

**It identifies an application positively, and needs both halves.** A folder qualifies only if it
holds `Update.exe` *and* a child named for a version Deguffer can read. Other software ships a file
called `Update.exe`, and a folder holding a directory whose name begins `app-` is not evidence of an
updater. A folder that fails the pair is invisible, and nothing inside it is offered.

**In the staging folder it removes only what Squirrel's own name generator produced.** Those names
are the word `temp` followed by a single character from a fixed 360-character alphabet — `tempa`,
`tempb`, and so on — because the updater hands out the first free name each time. A directory whose
name does not match is somebody else's and is left alone.

That rule is deliberately narrower than the generator. Given more than 360 staging directories at
once the updater starts producing longer names, and Deguffer leaves those alone too, because a
longer run of letters cannot be told from an ordinary word: matching `temp` followed by *one or
more* characters would also claim `templates`, `temporary` and `tempdata`. Under the default folder
that would cost nothing, since nothing else writes there. Under a `SQUIRREL_TEMP` pointing at a
folder you share with anything else, it would offer your directory for deletion. The location is read from `SQUIRREL_TEMP` where that is set,
because Squirrel reads it too — and if it is set to something that is not a full path, Deguffer says
so and leaves the folder alone rather than guessing.

**Before removing a staging directory it asks whether an install or an update may be using it,
and refuses the ones that may be.** This is the collision the maintainer named, and it is a refusal
rather than a warning. It counts three things as in use:

- a program running from inside the directory, which is how a first install runs;
- a program working anywhere in the staging folder;
- a program that was already running when the directory was last written, and runs from the
  staging folder or from any folder in your `%LOCALAPPDATA%` that holds `Update.exe` — the
  application's updater, or one of its `app-` builds. An update is unpacked from there rather than
  from the staging folder, so where the updater is cannot show which directory it is using, and when
  it started can. Where Windows will not list `%LOCALAPPDATA%`, every program running from anywhere
  in it is asked instead.

The third holds back more than it strictly needs to. An application that has been running since
before a staging directory was written keeps that directory until it exits, updating or not,
because nothing outside it says which directory it made. A leftover from an update that failed
while the application was open is offered once the application has been restarted.

It asks again when you press Clean, immediately before each directory is removed, so an install or
an update that starts after the scan keeps the directory it is using. It cannot see an updater
running as administrator or as another account, or one belonging to an application installed
somewhere other than your own `%LOCALAPPDATA%`. If `SQUIRREL_TEMP` points at a network share,
the share's clock dates the directories, so while one of those programs is running Deguffer leaves
every staging directory there alone rather than compare two clocks.

**In a `packages` folder it reads the application's own index.** `RELEASES` lists the packages the
application still needs. Deguffer removes package files that index has stopped naming, and nothing
else. If the index is missing, will not parse, or Windows will not say whether it is there, nothing
in that folder is offered at all — without it there is no way to tell a spent package from the one
the next update is built against. The same holds while an update is unfinished, because a spent
package is only spent by comparison with the build that is installed.

**A package for a build newer than the one installed is never removed, even when the index does not
name it.** Squirrel writes a downloaded update into that folder *before* it rewrites the index, so an
unnamed package can be an update part-way through downloading rather than debris.

Squirrel has no clean-up command. `Update.exe` can install, uninstall, download, update, make and
remove shortcuts, start a process, update itself and check for updates, and nothing else — so these
are deleted directly rather than by asking the tool.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| `SquirrelTemp` itself, and the setup logs in it | The shared folder, which stays, and the record of past installs |
| `packages\RELEASES` | The application's index of its own packages. **A shortcut that starts the application through its updater reads this file to decide which build to start**, and reads it without error handling — so removing it stops the application launching |
| `packages\.betaId` | The identifier deciding whether this computer gets that application's staged releases early |
| The package the index still names | The base the next update is applied as a patch against |
| A package for a newer build | Possibly an update part-way through downloading |
| `Update.exe` | The updater itself |
| Every `app-<version>` folder | A build. This row removes packages and staging, never a build |
| The application's own folder | Never a target |

Deguffer also refuses to delete through a link. If you have moved the staging folder onto another
drive with a junction, it removes nothing there and tells you why.

### What it costs you

Nothing. Every application still starts, still updates itself, and still applies its next update as
a patch rather than a whole download. The next install or update unpacks itself into the staging
folder again, exactly as it would have done.

If an application found in your `%LOCALAPPDATA%` is installing or updating while you clean, Deguffer
leaves the staging directories it may be using alone and says so.

### Why Tier 1

Every file here is one the updater itself was supposed to delete and did not. Nothing reads the
staging directories once an update has finished, and a package the application's own index has
stopped naming is one that application will never open again.

---

## Claude Code session leftovers

**Tier 1 — rebuilds itself.** Pre-selected wherever there is something to remove.

| | |
| --- | --- |
| **Location** | Named folders inside `%USERPROFILE%\.claude`, or wherever `CLAUDE_CONFIG_DIR` points |
| **Method** | Delete what a session or an editor left behind, once whatever wrote it has ended |
| **Typical size** | Under 4 MB on the machine this was measured on, across more than a thousand entries |

### What it is

Claude Code, Anthropic's coding agent, keeps each session's working state in one folder, beside your
conversations, each project's memory, your settings and your sign-in. It clears old sessions out
itself after 30 days by default. Some of what a session leaves behind is outside that clean-up, and
the rest stays for the whole 30 days:

| Leftover | Where | What shows it is finished with |
| --- | --- | --- |
| An editor's handshake file | `ide\<port>.lock` | The editor process it names has ended |
| A messaging key | `sessions\<process>.<hash>.key` | The Claude Code process it names has ended |
| Spilled tool output | `projects\<project>\<session>\`, holding only `tool-results` | No project folder holds that session's conversation, and the session is not running |
| A hook environment | `session-env\<session>\` | The same |
| A shell capture | `shell-snapshots\snapshot-*.sh` | It was taken before every running session began |
| Unsent usage events | `telemetry\1p_failed_events.<session>.<id>.json` | The session it names is not running |

On the measured machine, 203 of 217 handshake files named an editor that had closed, the oldest three
months earlier, and each still held that editor's connection token. 428 environment folders belonged
to sessions that had ended, and every one of them was empty.

### What Deguffer does

**Nothing is offered on its name alone.**

- **A file that names a process** is offered once Deguffer has asked Windows about that process and
  found it has ended. A process it could not ask about keeps its file. A handshake file an editor
  wrote outside Windows, and a key stamped with another process namespace such as WSL, are never
  offered, because the id they record is not one this machine issued. A key with no namespace at
  all predates Claude Code recording one, and is read as this machine's, as Claude Code's own sweep
  reads it. Where a key records when its
  process started, a process id that has since passed to another program is told apart from the
  process itself.
- **Anything that names a session** is offered only where Claude Code's own list of running sessions
  (`sessions\<process>.json`) does not list it, and each entry in that list is checked against
  Windows too. If the list cannot be read, nothing that names a session is offered, and the row says
  so. The list is read again when you press Clean, and each item is checked against a reading no more
  than a second old before it is removed, so what a session you resume after the scan left behind
  stays.
- **Whether a session still has a conversation is asked of every project folder at once.** A session's
  folders can sit under a different project folder from its transcript. If any project folder cannot
  be listed, no session is called an orphan.
- **Nothing that names a session, or no process at all, is offered if Claude Code wrote it in the last
  7 days**, whatever the list says. A session can run for days, and an older version of Claude Code
  does not keep the list at all. A file that names a process needs no such wait, because that process
  has been asked about directly. Anything written after the scan read its evidence is kept when you
  press Clean, so a handshake file an editor started after the scan writes under the same port stays.
  A folder is dated
  by its own timestamp and its immediate contents, never by the files deep inside it: a file copied
  into place keeps the date of the file it was copied from.
- **A session folder holding anything besides spilled tool output**, such as a subagent's
  conversation, is left for you.

An empty folder frees no bytes, so the row counts what it removes in entries as well. A row made only
of empty leftovers says how many items it would remove rather than showing "0 B" and offering nothing.

§5.1 was asked, and the answer is no. Claude Code has no command that removes these alone: its own
purge removes a whole project's conversations and memory together.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| `.claude` itself, and every folder at its top level | Your conversations, memory, settings, hooks and styles, and anything a later release adds. Nothing at that level is ever removed |
| `.credentials.json` | Your sign-in |
| `settings.json`, `CLAUDE.md` | Your settings and your own instructions |
| `projects\<project>\memory` | That project's memory, which Claude Code's own clean-up never removes either |
| `sessions\<process>.json` | The list of running sessions, which Deguffer reads and never removes |
| `%USERPROFILE%\.claude.json` | Claude Code's own configuration: your account, and each project's trust decisions |
| `%USERPROFILE%\.claude-swap-backup` | Not Claude Code's at all. Another program's saved sign-ins, under a name that begins the same way |

A conversation that still exists, and the output beside it, is never removed here. Whether to remove
a conversation is a choice about your own history, made one conversation at a time in
[Claude Code conversations](#claude-code-conversations).

### What it costs you

Nothing. Every conversation, its memory, your settings and your sign-in stay. A session that starts
afterwards writes its own handshake files, keys and shell capture exactly as before.

### Why Tier 1

Everything here was left by a process or a session that has ended, and nothing reads it again. An
editor that has closed never connects through its handshake file, and Claude Code itself treats a key
whose process has gone as unusable. Losing any of it loses nothing of yours: the usage events are
Anthropic's diagnostics, not your data.

---

## Superseded application versions

**Tier 2 — costly to rebuild.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | The `app-<version>` folders, other than the newest, inside each application Squirrel installed |
| **Method** | Delete the folders holding builds the application has replaced |
| **Typical size** | 719 MB for one application on the machine this was measured on, sitting beside the 722 MB it actually runs |

### What it is

A Squirrel application installs each version into a folder of its own — `app-3.6.3`, then `app-3.6.4`
beside it — and launches the newest one it finished installing. Updating does not replace a folder;
it adds one.

Squirrel does delete the old ones, but it deliberately keeps two. Its clean-up excludes both the
build it has just installed and the one that build replaced, so after an update a **full second copy
of the application** sits beside the one you use, until the update after next removes it.

### What Deguffer does

It offers every build except the newest, which is the one the application starts. A Squirrel
application starts in one of two ways, and both choose at launch:

- **The small program in the application's own folder** starts the highest version, skipping any
  folder that holds a `.not-finished` file. The updater writes that file into a new build before it
  unpacks it, and removes it after.
- **`Update.exe --processStart`**, which many shortcuts use, starts the highest version that
  `packages\RELEASES` names and that is on disk. The updater rewrites that file only after it has
  unpacked a new build.

Once an update has finished, both start the newest build.

**If an update did not finish, that application gives up nothing at all.** An update stopped by a
crash, a power cut or a full disk leaves a newest folder that neither way starts, and the build they
do start is the one an ordering by version alone would call superseded. So Deguffer offers nothing
from an application where any version folder holds `.not-finished`, where `RELEASES` does not lead
to the newest folder, or where it cannot read `RELEASES` or Windows will not say whether either file
is there. A missing `RELEASES` does not hold anything back: the updater's shortcut then starts
nothing, whatever is removed.

**If any version folder carries a number Deguffer cannot order, that application gives up nothing at
all.** A pre-release version such as `2.0.0-beta1` sorts below its own release under one reading and
above it under another. Rather than choose, Deguffer stops: naming the wrong folder superseded would
remove the build you are running.

**An application that is running gives up nothing either.** This is a refusal, not a warning. The
question it answers is whether the application is running at all, not whether the old folder itself
is busy — the process holding it open runs from the build that replaced it. It is asked again when you
press Clean, immediately before each old build is removed, so an application you start after the scan
keeps its old builds.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| The newest `app-<version>` | The build you are using |
| `Update.exe` | The updater, and the program many of these applications' shortcuts actually run |
| `packages` | The packages the application updates itself from, and its index of them |
| A version folder whose number could not be read | Deguffer cannot tell whether it is the one in use |
| Every version folder of an application whose last update did not finish | The newest folder may not be the one the application starts |
| The application's own folder | Never a target |

Your settings, your sign-ins and anything an application saved live somewhere else entirely — a
Squirrel application's data is not kept in its version folders.

### What it costs you

Every application still starts, and starts the version you are using now.

What you give up is the build it replaced. **There is no supported way back to it**: Squirrel has no
rollback, and its own documentation says so. You also give up one step the updater would have taken
for you. Before deleting an old build, Squirrel runs that build's own tidy-up hook, which is where an
application undoes what that version registered. Deguffer removes the folder without running it,
because starting a vendor's executable to tidy up after a deletion is not something this tool does.

### Why Tier 2, not Tier 1

Tier 1 means the tool re-creates what was removed. Nothing re-creates an old build: once that folder
is gone, that version is gone unless you can find its installer again. That alone rules Tier 1 out,
whatever the application's own updater intends to do with the folder later.

It is not Tier 3 either. These are not your files. They are a vendor's superseded program, which the
vendor's own updater treats as already uninstalled — its clean-up comment calls the old versions
dead — and which it deletes itself at the next update. So the row is offered, never selected for you,
and it asks for the extra acknowledgement Tier 2 carries.

---

## CapCut superseded builds

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | The build folders in `%LOCALAPPDATA%\CapCut\Apps` and `%LOCALAPPDATA%\JianyingPro\Apps`, other than the one CapCut starts and the newest |
| **Method** | Delete the folders holding builds CapCut has replaced |
| **Typical size** | Not measured here: CapCut was not installed on the machine this was written on. Users report 21 builds holding 31.5 GB, and 50 GB recovered |

### What it is

CapCut installs each update as a complete new copy of the program, in a folder named by its version
(`6.6.0.2610`) inside `Apps`. A small launcher, `Apps\CapCut.exe`, starts the build that
`Apps\configure.ini` names on its `last_version` line. Nothing removes the old builds, so each
update leaves another behind.

### What Deguffer does

It reads `last_version` and offers every build except **the one it names** and **the newest one**.
The newest is kept even when the record names an older build: tools that stop CapCut updating do so
by pinning `last_version` to an old build, and an update may have written a new build before it
rewrote the record. Builds are ordered by their version numbers, so `10.0.0.100` is newer than
`9.2.0.3931`.

**Every build is left alone, and the row says why, if** `configure.ini` is missing or cannot be read,
it names no build or two different ones, it names a build that is not there, or a build's number is
too large to order. In each case Deguffer cannot tell which build CapCut starts.

**Nothing is offered while anything runs from `Apps`**: the editor, its helpers and its background
service all run from a build, and an update may still be reading the folder beside the one it
started from. The same question is asked again before each build goes. A build that is a link is left
alone and named.

### What is protected

The `Apps` folder, the launcher, `configure.ini`, `uninst.exe` and every build that is not offered
are named, checked after the run, and refused in Explore. Only a folder named by four numbers
(`3.8.0.1431`) is ever a build. A folder an update is still writing, which is named by a timestamp,
and anything else in `Apps` is left alone.

### What it costs you

CapCut starts the build it starts now. Each older build is gone for good: CapCut offers no way to
download an old version again. Your drafts, settings and caches are in `User Data` and are untouched.

### Why Tier 2

A build does not refill: getting an old version back means finding its installer somewhere else. So
the row is offered, never pre-selected, and needs an acknowledgement. It is also researched: see *Some
rows are researched rather than observed* at the top of this page.

---

## Dart analysis server cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\.dartServer` |
| **Method** | Delete `.analysis-driver` and `.pub-package-details-cache` only |
| **Typical size** | Grows without limit. 3.2 GB was measured on one workstation, all but 0.7 MB of it `.analysis-driver` |

### What it is

Every editor with Dart or Flutter support — VS Code, Android Studio, IntelliJ — runs the same
program behind the scenes: the Dart analysis server, which is what produces the errors, the
completions and the go-to-definition. Analysing a package from source is slow, so the server writes
a summary of each file it has read and reuses it the next time. That store is `.analysis-driver`,
and Dart's own performance guidance names the folder holding it when it tells you to exclude it from
real-time virus scanning.

Nothing trims it. It gains entries for every package you have ever opened, keeps them after the
project is gone, and so grows out of all proportion to the work in front of it.

`.pub-package-details-cache` is a much smaller companion: the package listing fetched from pub.dev
so that typing a dependency name can complete it.

### What Deguffer does

It deletes those two children and nothing else. There is no eviction command to prefer under §5.1 —
the Dart SDK ships none for this store, and the remedy in Dart's own issue tracker is deleting the
directory.

The folder is also never removed through a link. If you have redirected `%LOCALAPPDATA%\.dartServer`
onto another drive with a junction to keep 3 GB off a small system disk, Deguffer removes nothing
and tells you why: what the link points at is a folder it never looked inside.

### What is protected

The `.dartServer` folder itself, and the three children that are not caches. All five children are
dot-named directories sitting side by side, which is exactly the arrangement an over-broad rule gets
wrong while looking correct:

| Child | Why it stays |
| --- | --- |
| `.prompts` | Your own answers to the questions the server asks, so that it stops asking. A preference file, and nothing regenerates it. |
| `.plugin_manager` | State for the analyzer plugins the server loads. |
| `.instrumentation` | The server's instrumentation log and the identifier it is keyed to. |

Deguffer names all three explicitly and asserts they survived the run, the same treatment
`gradle.properties` gets. Anything else that turns up in there is unrecognised, so it is left alone,
Deguffer says so, and the run asserts it survived. A folder in there that is a link to somewhere else
gets the same treatment.

**An analysis server may be running.** One is started by whichever editor has a Dart or Flutter
project open, and it holds this store while it runs, so Deguffer warns you when it sees one. An
access-denied on a file the server is using is an ordinary outcome here, not a failure: the file is
skipped and the rest of the store still goes.

### What it costs you

One slow analysis pass, per project, the next time you open it. Errors, completion and navigation
are unavailable or incomplete until it finishes, and then everything behaves exactly as before.

### Why Tier 1

Nothing here originated with you. It is derived from Dart sources that are still on your disk, by an
analyser that is still installed, and the server rebuilds what it needs without being asked. The one
thing in the folder that *is* yours, `.prompts`, is never a candidate.

**Not to be confused with the pub cache**, which is a different folder holding downloaded packages,
and which Deguffer does not offer for an unrelated reason — see
[Dart/Flutter pub cache](#dartflutter-pub-cache--clean-uninstalls-your-global-tools) below.

---

## Roslyn solution index cache

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\Microsoft\VisualStudio\Roslyn\Cache` |
| **Method** | Delete a program's whole set of indexes, once everything in it is recognised |
| **Typical size** | Grows without limit. 538 MB was measured on one workstation across 19 sets, 280 MB of it in five sets not written to since 2024 or earlier |

### What it is

Roslyn is the engine behind C# and Visual Basic in Visual Studio and in the C# extension for VS Code.
When it opens a solution it builds an index of the code — what is declared where, and what refers to
it — and saves that in a small SQLite database, so that searching, navigating and finding references
work straight away the next time.

It keeps those databases per program. Each program's folder is named after the program and a
checksum of the full path it ran from, and inside it there is one folder per solution:

```
Cache\<program>-<checksum>\<solution>-<checksum>\sqlite3\v2\
    storage.ide, storage.ide-wal, storage.ide-shm, db.lock
```

So a program that runs from a new folder starts a new set. The C# extension for VS Code installs each
update into a folder named after its version, which makes every update do this, and nothing ever
removes the set left behind.

Microsoft documents neither this folder nor any way to clear it. The layout above is what was observed
on disk, and it matches Roslyn's own source code, which is where the folder names are built.

### What Deguffer does

It deletes a program's whole set, one row per set, each dated by the newest entry anywhere inside
it, folders included.
A set is deleted only when everything in it is exactly what Roslyn writes: solution folders named the
way Roslyn names them, each holding `sqlite3\v2`, and in that the database with its three companion
files. One file or folder that does not fit, anywhere in the set, and Deguffer leaves the whole set
alone and says so. Explore applies the same test before it removes a set.

There is no eviction command to prefer under §5.1. Neither Visual Studio nor Roslyn offers one.

**Keeping the set in use.** If you have told Deguffer to leave recently changed files alone, it leaves
each file changed within that time where it is. A set nothing has written to within that time still
goes whole, and the set in use keeps what it wrote recently. The index of a solution in that set that
you have not opened within that time still goes, and is rebuilt the next time you open it. Each row's
date shows which set is which.

Nothing is removed through a link. If `Roslyn` or its `Cache` folder is a junction onto another drive,
Deguffer removes nothing and tells you why.

### What is protected

`%LOCALAPPDATA%\Microsoft\VisualStudio` is never a target, because it holds far more than this cache:

| Child | Why it stays |
| --- | --- |
| The per-installation folders | Each Visual Studio installation's settings and extensions. |
| `SettingsBackup_*` | Earlier copies of your settings. |
| `BackupFiles` | Visual Studio's recovery copies of documents you had not saved. Losing them is permanent. |
| `Roslyn` and `Roslyn\Cache` | The folders the indexes are kept in. Only sets inside `Cache` go. |

After every run Deguffer asserts that `VisualStudio`, `BackupFiles`, `Roslyn` and `Cache` survived,
along with every set it left alone. Explore refuses the same folders, and every other child of
`VisualStudio`, because Deguffer does not recognise them.

**Visual Studio may be running.** It holds the databases of any solution it has open, and so does the
C# extension's language server, so Deguffer warns you when it sees either. An access-denied on a file
in use is an ordinary outcome here, not a failure: the file is skipped and the rest still goes.

### What it costs you

The next time you open a solution whose index went, Roslyn builds it again from the source. Searching,
navigating and finding references are slower or incomplete until that finishes, and then everything
behaves exactly as before. A set left behind by a program that no longer runs from that folder costs
nothing at all, because nothing will read it again.

### Why Tier 1

Nothing here originated with you. Every index is derived from source code still on your disk, by a
Roslyn that rebuilds it without being asked.

---

## Superseded JetBrains IDE caches

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\JetBrains\<product><version>` for IntelliJ IDEA, Rider, PyCharm and the other IDEs on the IntelliJ platform, and `%LOCALAPPDATA%\Google\AndroidStudio<version>` for Android Studio |
| **Method** | Delete the caches, indexes and temporary files of a version that is no longer installed and that nothing has changed in for 180 days |
| **Typical size** | 633 MB for one replaced Android Studio on the machine this was measured on, about 250 days after its last write |

### What it is

Each version of an IDE built on the IntelliJ platform keeps a *system folder* of caches, indexes, local
history and logs, named after the product and the version. Updating to a new version starts a new
folder and leaves the old one behind. Settings, keymaps and plugins live in a separate *configuration
folder* of the same name under `%APPDATA%`
([JetBrains](https://www.jetbrains.com/help/idea/directories-used-by-the-ide-to-store-settings-caches-plugins-and-logs.html),
[Android Studio](https://developer.android.com/studio/troubleshoot#directories)).

### What Deguffer does

It offers part of what the IDE already deletes by itself, under a stricter test. After an update, the IDE
schedules a scan for a week later. On a project opened after that, it deletes every other version's
system folder in which nothing has changed for 180 days, and never a configuration folder. That rule
is in the IDE's own source:
[UpdateCheckerProjectActivity.kt](https://github.com/JetBrains/intellij-community/blob/master/platform/platform-impl/update-checker/src/com/intellij/openapi/updateSettings/impl/UpdateCheckerProjectActivity.kt)
sets the 180 days, and
[ConfigImportHelper.java](https://github.com/JetBrains/intellij-community/blob/master/platform/platform-impl/initial-config-import/src/com/intellij/openapi/application/ConfigImportHelper.java)
chooses the system folder, and the logs folder only where it is separate. On Windows the logs are in
the system folder's own `log` folder.

**Only three folders inside a version are offered**: `caches`, the IDE's store of what it has read
from disk, and `index` and `tmp`, its indices and temporary files. The IDE's own source names each one
([FSRecords.java](https://github.com/JetBrains/intellij-community/blob/master/platform/vfs-impl/src/com/intellij/openapi/vfs/newvfs/persistent/FSRecords.java),
[PathManager.java](https://github.com/JetBrains/intellij-community/blob/master/platform/util/src/com/intellij/openapi/application/PathManager.java)).
The IDE deletes the whole version folder, but that folder also holds `LocalHistory`, the version's
record of earlier states of your files, and `log`. Deguffer treats histories and logs as your data,
which it never pre-selects, so it leaves both, with the version folder itself and anything else it
does not recognise.

They are offered only when both of these hold:

- **The version is no longer installed.** Each system folder holds a `.home` file, which the IDE
  rewrites at every start with the folder it was started from. That folder's `product-info.json`
  names the version installed there now. Where it names another version, or where the folder is
  gone, this version is no longer installed. This is the IDE's own test, from
  [OldDirectoryCleaner.java](https://github.com/JetBrains/intellij-community/blob/master/platform/platform-impl/initial-config-import/src/com/intellij/ide/OldDirectoryCleaner.java).
  The IDE's automatic clean does not use it, and deletes by age alone; Deguffer requires both.
- **Nothing in the folder has changed for 180 days.** The newest change to any file or folder at any
  depth decides, as it does for the IDE. The folder is read once to find it.

Deguffer is stricter than the IDE wherever something cannot be read. The IDE treats a missing or
unreadable `.home` as "not installed", and skips a folder it cannot list and judges the age by the
rest. Deguffer keeps the version in each case and says why, because a file Windows would not let it
read is not evidence, and an age read without part of the folder reads older than it is.

Under `%LOCALAPPDATA%\Google`, only Android Studio's folders are read: the same folder holds Chrome,
Drive and other Google products.

**If you start an old version between the preview and the clean**, it rewrites its `.home` first, and
Deguffer holds that version's folder back when you press Clean.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| The configuration folder of the same name under `%APPDATA%` | Your settings, keymaps and plugins, and on one measured machine a credential database (`c.kdbx`), its key (`c.pwd`) and a licence key. Never offered |
| The version's own folder, its `LocalHistory` and its `log` | Your record of earlier states of your files, and the version's logs. Gone for good if removed, so never offered here |
| `plugins` inside a version's folder | Not the plugins: the folder the IDE keeps its start-up actions in. Not recognised, so it stays |
| The installed version's system folder | The IDE you use |
| A replaced version used within 180 days, or one any part of which could not be read | It may still be in use, and the IDE keeps it too |
| A version whose installed test could not be read | Deguffer cannot tell whether it is installed |
| Every other folder in `%LOCALAPPDATA%\JetBrains` and `%LOCALAPPDATA%\Google` | Not an IDE version's system folder |
| `%LOCALAPPDATA%\JetBrains` and `%LOCALAPPDATA%\Google` themselves | Never a target |

### What it costs you

Nothing, for the IDE you use. If you start an old version again, it builds its caches and indexes
again from scratch. Its local history, its logs, its settings and its plugins are untouched.

### Why Tier 1

The three folders offered are what one version of the IDE derived from your projects, and that
version is no longer installed. The vendor deletes them without asking, after the same 180 days.

---

## Playwright browsers

**Tier 2 — costly to rebuild.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\ms-playwright`, or wherever `PLAYWRIGHT_BROWSERS_PATH` points |
| **Method** | Delete recognised browser builds (`chromium-1228`, `firefox-1532`, …) |
| **Typical size** | ~1 GB per Playwright version you have used |

### What it is

Playwright is a browser-automation and end-to-end testing framework. It does not drive the browsers
already installed on your machine; it downloads its own pinned builds so that a test run is
reproducible. Each Playwright release pins specific browser revisions, and the folder name records
which: `chromium-1228`, `firefox-1532`, `webkit-2210`. Alongside the browsers sit helper downloads
with the same naming — `ffmpeg-1011` for video capture, `winldd-1007` for dependency checks, and
`chromium_headless_shell-1228` for headless runs. Playwright writes every hyphen in a download's own
name as an underscore, so its pre-release builds appear as `chromium_tip_of_tree-1229` and
`firefox_beta-1533`.

**This is why the folder grows.** Upgrading Playwright downloads a new revision; it does not
necessarily remove the old one straight away. A project that has moved through several Playwright
versions can be holding several complete Chromium builds.

### What Deguffer does

It resolves the location through `PLAYWRIGHT_BROWSERS_PATH` before falling back to the default. If
that variable is set to `0` — Playwright's sentinel meaning "install browsers inside each project's
`node_modules`" — Deguffer offers nothing, because there is no shared cache to clean and the
per-project copies belong to the projects.

Within the folder, a child is removed only if it is **both** a browser name Playwright is known to
publish **and** followed by a numeric revision. `chromium-1228` qualifies. `chromium`,
`chromium-abc`, `chromium-1228-backup` and anything you created yourself do not — they stay in
Tier 4 and Deguffer tells you it is leaving them alone.

A build a running program is using, such as the browser a test suite launched, is left alone and
named, and the clean asks again before each removal. The browser is an ordinary `chrome.exe` or
`firefox.exe`, so Deguffer finds it by where it runs from rather than by its name. Deleting a build
under a running browser fails part of the way through: the tests break, and what is left is a build
Playwright can neither launch nor recognise as missing. A build Deguffer could not check is left
alone too, and the row says so.

### What is protected

The cache root itself, and **`.links`**. That directory is the subtle one: it looks like more cache,
but it is Playwright's record of which installations still reference which browser versions, and
Playwright reads it to decide when a version has no users left and may be removed. Deleting the
browsers is something Playwright recovers from cleanly. Deleting the registry that tracks them
breaks its own housekeeping.

Every other folder in there that Deguffer leaves alone, including one that is a link to somewhere
else and a build a running program is using, is asserted to have survived the run too.

### What it costs you

**Your Playwright tests stop running until you reinstall.** The next run fails with
`Executable doesn't exist` until somebody runs `playwright install`, which re-downloads roughly a
gigabyte.

Your test code, configuration and reports are untouched.

### Why Tier 2, not Tier 1

This is the distinction the tier model exists to make. A package cache refills itself the moment the
tool next needs it — you notice a slower build and nothing else. These binaries do not. Playwright
resolves its pinned browser at launch and fails outright if it is missing; recovery needs a
deliberate command from you.

So the honest description is not "a slower next test run" but "a broken next test run, followed by a
re-download you have to start". That is a decision to put in front of you rather than tick on your
behalf — hence Tier 2, not pre-selected.

Deguffer does **not** use `playwright uninstall`, despite §5.1's preference for a tool's own
command. Playwright's CLI is normally a per-project binary reached through `npx`, and without
`--all` it evicts only the browsers belonging to the installation in the current directory — the
wrong scope for a machine-wide cleaner, and unreachable when Playwright is a project dependency
rather than a global install.

---

## Puppeteer browsers

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.cache\puppeteer`, or wherever `PUPPETEER_CACHE_DIR` points |
| **Method** | Delete recognised browser builds (`chrome\win64-127.0.6533.88`, `firefox\win64-stable_129.0`, …) |
| **Typical size** | A few hundred megabytes per build, and one build per browser for each Puppeteer version you have used |

### What it is

Puppeteer is Google's browser-automation library for Node.js, and Playwright's opposite number. Like
Playwright, it does not drive the browsers already installed on your machine. It downloads its own
builds of Chrome, Chrome's headless shell, ChromeDriver, Chromium or Firefox, pins each Puppeteer
release to one of them, and keeps every build it has installed. Since Puppeteer 19 the builds go
into your profile rather than into each project's `node_modules`, so every project on the machine
shares them.

The folder has two levels: one folder per browser, and inside it one folder per build, named for the
platform and the build — `chrome\win64-127.0.6533.88`, `chromium\win64-1108766`,
`firefox\win64-stable_129.0`.

**This is why the folder grows.** Upgrading Puppeteer installs a new build and leaves the old one
where it was.

### What Deguffer does

It resolves the location through `PUPPETEER_CACHE_DIR` before falling back to the default. A
relative value is left alone rather than guessed at: Puppeteer reads it against the folder a script
runs in, which Deguffer cannot know. A project can also move the cache with `cacheDirectory` in its
`.puppeteerrc` file, and Deguffer cannot see that either, because the file belongs to one project.
The default folder is still examined.

Within the folder, a browser folder is recognised only if Puppeteer names that browser: `chrome`,
`chrome-headless-shell`, `chromedriver`, `chromium` or `firefox`. Within a browser folder, a build is
removed only if its name is a platform Puppeteer names followed by a build **in that browser's own
shape**: four dotted numbers for Chrome's builds, a revision number for Chromium (and for `chrome`
under Puppeteer 19 and 20, which kept Chromium there), and a Firefox version, usually with its
release channel in front. The channel is optional because the first releases of
`@puppeteer/browsers` installed Firefox Nightly under its bare version, such as `113.0a1`, and
Puppeteer's own parser still reads that name as Nightly. A Firefox version under `chromedriver`,
`chrome\win64-127.0.6533.88-backup`, a `webkit` folder and anything you created yourself do not
qualify. They stay in Tier 4 and Deguffer tells you it is leaving them alone.

A build a running program is using, such as a browser a script launched, is left alone and named,
and the clean asks again before each removal. Deleting a build under a running browser fails part of
the way through and leaves a build Puppeteer can neither launch nor download again.

### What is protected

The cache root, each browser folder, and the **`.metadata`** file in each browser folder. That file
maps an alias such as `stable` to a build and records where each build's executable is, and
Puppeteer resolves a launch through it. Every folder Deguffer declined is checked after the clean
to prove it survived.

When the cache is in its default place, `%USERPROFILE%\.cache` itself is checked as well, however
the variable names that place: `S:\.cache\puppeteer` through a `subst` letter for the profile still
has the same models beside it. Deguffer never lists that folder, and the models other tools keep
beside Puppeteer's folder are never touched.

### What it costs you

**Puppeteer scripts and tests that launch a removed browser stop running until you reinstall.** The
launch fails with `Could not find Chrome` until somebody runs `npx puppeteer browsers install` or
installs the Puppeteer package again, which downloads the build again.

Your scripts, configuration and projects are untouched.

### Why Tier 2, not Tier 1

For the reason [Playwright's browsers](#playwright-browsers) give: Puppeteer does not download a
missing build on its own, so the next run fails rather than running slowly, and recovery needs a
command from you.

Deguffer does **not** use `@puppeteer/browsers clear` or `uninstall`, despite §5.1's preference for a
tool's own command. `clear` removes the whole cache folder, which is the tool root §5.2 forbids, and
the metadata with it. Both are reached through `npx`, which downloads the package where no project
has it installed.

---

## VS Code extension browsers

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%APPDATA%\<editor>\User\globalStorage\<extension>\puppeteer\.chromium-browser-snapshots`, in VS Code and every editor built on it |
| **Method** | Delete recognised browser builds (`chromium\win64-1108766`, …) |
| **Typical size** | 747 MB for one Chromium build, measured in Cline's storage |

### What it is

Some VS Code extensions let an assistant use a web browser. Cline is the measured case. The
extension does not drive the browser you have installed: the first time it needs one, it downloads
its own build of Chromium into the extension's storage, and it keeps that build there. On the
measured machine the build was 747 MB, two thirds of Cline's whole storage folder.

The extension finds its browser through `puppeteer-chromium-resolver`, which keeps what it downloads
in a `.chromium-browser-snapshots` folder in the layout Puppeteer itself uses: one folder per browser,
and inside it one folder per build, such as `chromium\win64-1108766`. The extensions built from
Cline's source keep the same layout in their own storage.

### What Deguffer does

It looks in every editor Deguffer recognises as VS Code or an editor built on it, and in each
extension's storage folder it looks for exactly one path: `puppeteer\.chromium-browser-snapshots`.
It never searches an extension's storage for large folders, because the large things in there are
usually conversation transcripts.

Inside that folder it applies [Puppeteer's](#puppeteer-browsers) rules unchanged. A browser folder
is recognised only if Puppeteer names that browser, and a build only if its name has the shape
Puppeteer gives that browser's builds. Anything else stays in Tier 4, and Deguffer tells you it is
leaving it alone.

A link anywhere on the way down is named and never followed. A build a running browser is using is
left alone and named, and the clean asks again before each removal.

### What is protected

The `User` folder is never a target, and neither is the extension's storage folder or `puppeteer`.
The extension's storage folder holds its conversation history (`tasks`, 359 MB on the measured
machine), its checkpoints (`checkpoints`, a shadow git repository of your workspace) and its
settings. Each folder beside `puppeteer`, each folder beside the browser cache, the cache folder
itself, each browser folder and Puppeteer's `.metadata` file are checked after the clean to prove
they survived.

### What it costs you

**The next time the extension opens a browser, it downloads the build again**, which is several
hundred megabytes. The extension's conversations, checkpoints and settings are
untouched.

### Why Tier 1

Unlike [Puppeteer's own cache](#puppeteer-browsers), nothing breaks. The resolver downloads a missing
build again by itself, without a command from you, so the cost is a wait and not a failure.

Neither the extension nor the resolver has a command that removes the browser, so §5.1 has nothing
to prefer.

---

## VS Code unfinished extension installs

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\<dot-folder>\extensions` for VS Code (`.vscode`) and every editor built on it, and the folder `VSCODE_EXTENSIONS` names |
| **Method** | Delete recognised leftover folders (`.<uuid>` and `<folder>.<hash>.vsctmp`), each whole |
| **Typical size** | 3,455 MB across nine folders on one workstation, the largest 1,313 MB |

### What it is

An editor built on VS Code installs an extension in two steps. It unpacks the package into a folder
named `.` followed by a random UUID, inside your extensions folder, and then renames that folder to
`<publisher>.<name>-<version>`. If the unpacking or the rename fails, the editor tries to delete the
temporary folder and ignores any error, so a file held open leaves it behind. If the editor closes
part way through, it never tries. The editor's own clean at start-up deletes only folders ending
`.vsctmp`, and it never loads a folder whose name starts with a dot, so these folders stay until
someone deletes them by hand.

On the measured machine, nine such folders held full copies of five extension builds, every one
older than the build installed. The two largest were builds of one assistant extension that updates
several times a week.

A `.vsctmp` folder is the other leftover. When the editor removes an extension, it first renames the
folder to `<folder>.<hash>.vsctmp` and then deletes it. The next start clears any that are left, so
one stays only when an editor is uninstalled or never restarted.

### What Deguffer does

**It identifies the folder by the editor's own list before it looks inside.** Every folder in your
profile whose name starts with a dot is asked, so the editor's name never needs to be known. Its
`extensions` folder is entered only where it holds an `extensions.json` that is a list of entries,
each with an `identifier` and a `location`, which is the shape the editor writes. An empty list is
not enough. The folder that `VSCODE_EXTENSIONS` names is asked the same question, and a value that is
not a full path, or that names a drive root or one of your own folders, is not followed.

Inside an identified folder, exactly two names are recognised:

| Folder | Recognised when |
| --- | --- |
| `.<uuid>` | The name is a dot followed by a lower-case UUID in the 8-4-4-4-12 form, the editor's list does not name it, and nothing in it has changed for 7 days |
| `<folder>.<hash>.vsctmp` | The name ends in a hexadecimal hash and `.vsctmp`, the editor's list does not name it, and nothing in it has changed for 7 days |

**Each folder goes whole or not at all.** The editor writes into a `.<uuid>` folder only while it
unpacks a package and for at most two minutes of rename attempts, so the age is what tells a folder
left behind from an install in progress. A folder with anything inside changed in the last 7 days,
at any depth, is left alone whole. The clean looks at the disk again before it removes each folder,
and removes nothing from one in which a file has appeared since the preview. A folder a running
program is using is left alone, and the clean asks again before each removal.

**It reaches only the folders it can see from outside the editor.** An extensions folder moved with
the `--extensions-dir` option, or a portable install's, is not looked at.

### What is protected

Everything else in the extensions folder is Tier 4: every installed extension, `extensions.json`,
`.obsolete`, `.init-default-profile-extensions` and any folder whose name Deguffer does not
recognise, a folder in the leftover shape that the editor's list names included. The extensions
folder itself is never a target. Each of these is checked after the clean to prove it survived.

A link is never followed, whether it is the extensions folder itself or a folder inside it. Deguffer
names it and leaves it alone.

### What it costs you

Nothing. The editor never loads these folders, and each installed extension is a separate folder
that this row never touches. If a build that failed to install is ever needed again, the marketplace
supplies it.

### Why Tier 1

What is left is a copy of an extension package the editor unpacked and then abandoned. The editor
keeps no reference to it, and the marketplace holds the original. The editor has no command that
removes these folders: none of its extension options touches a `.<uuid>` folder, so §5.1 has
nothing to prefer.

---

## LM Studio superseded runtimes

**Tier 2 — costly to rebuild.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.lmstudio\extensions\backends\llama.cpp-win-<arch>-<accelerator>-<version>` |
| **Method** | LM Studio's own `lms runtime remove --yes <name>@<version>`, one runtime at a time, while LM Studio is open |
| **Typical size** | 1.26 GB on one workstation, beside the 3.3 GB `extensions` folder |

### What it is

LM Studio runs language models with llama.cpp, and downloads a build of it for each kind of hardware
it supports: CUDA 12, an older CUDA line, Vulkan, and the processor alone. Each is a *runtime line*,
and LM Studio keeps every version of a line it has downloaded. It uses one.

LM Studio has a clean-up of its own, and it runs only after a line downloads a new version. It then
keeps the five versions of that line used most recently, filled up with the newest where fewer have
been used, and removes the rest. So a line that never updates keeps every version it has, and a line
that does keeps five.

### What Deguffer does

It asks LM Studio. `lms runtime ls` lists every runtime LM Studio has installed and marks the ones it
uses, so Deguffer never works out which runtime is live from a folder name. Of each line it keeps the
newest version and any LM Studio marks as used, and offers the rest, one item per runtime, grouped by
line.

A runtime is offered only if its line is a llama.cpp build for Windows, its version is plain dotted
numbers, and its folder is where LM Studio keeps runtimes, is not a link, and is not already marked
for removal. If LM Studio's listing cannot be read, or marks no runtime as used, nothing is offered.

**LM Studio must be open.** `lms` starts LM Studio when it finds it closed, and a preview must not
open a program. So with LM Studio closed the row says to open it, and asks nothing. The question is
asked again when you press Clean: a runtime is not removed if LM Studio was closed in the meantime.

**The space comes back when LM Studio next starts.** On Windows, `lms runtime remove` does not
delete a runtime. It writes a `MARKED_FOR_DELETION` file into its folder, and LM Studio deletes the
folder at its next start. Deguffer checks for that
file after each command, since the command reports success before LM Studio has written it, and
reports the runtime's size as *removed at next start* rather than as removed.

LM Studio's command also removes the shared CUDA and Vulkan libraries in `backends\vendor` that only
the removed runtime used. That is LM Studio's judgement, not Deguffer's, and is the reason to use its
command rather than delete the folders.

### What is protected

`.lmstudio` itself, `extensions\backends`, `backends\vendor`, `models` and `.internal` are checked
after the clean to prove they survived. So is every folder in `backends` that was not offered: the
runtime LM Studio uses, the newest version of each line, and anything Deguffer does not recognise.
Because LM Studio removes a runtime later rather than at once, each of those is also checked for LM
Studio's `MARKED_FOR_DELETION` file. A folder that gained one during the clean fails the check, and
deleting that file keeps the folder.

Everything else under `.lmstudio` is Tier 4: models, chats, settings, credentials, plugins and the
rest. Explore refuses `.lmstudio` and every runtime folder directly, for the same reason.

### What it costs you

Nothing, until you go back to a removed version. Selecting it in LM Studio downloads it again, a few
hundred megabytes, and a specific old version may no longer be offered. Your models, chats and
settings are untouched.

### Why Tier 2, not Tier 1

Nothing recreates a removed runtime on its own. Getting it back is a deliberate download, of a
version that may not stay published, so it is offered and never ticked on your behalf.

---

## Hugging Face models and datasets

**Tier 3 — permanent.** Offered one repository at a time, and **never pre-selected**.

| | |
| --- | --- |
| **Location** | `%USERPROFILE%\.cache\huggingface\hub\<type>s--<owner>--<name>`, wherever `hf env` says the hub cache is |
| **Method** | Hugging Face's own `hf cache rm <type>/<owner>/<name> --cache-dir <hub> --format json --yes`, one repository at a time, with `huggingface_hub` 1.32 or later |
| **Typical size** | 3.4 GB in two repositories on one workstation, one of them 3.1 GB |

### What it is

Every model, dataset and Space a Python program downloads from the Hugging Face Hub through
`huggingface_hub` is kept in one cache: Transformers, Diffusers, faster-whisper and many more use it.
Each repository has a folder of its own, with every revision of it that a program asked for. On a
machine that runs local models it is tens of gigabytes.

The cache moves with `HF_HUB_CACHE`, then `HUGGINGFACE_HUB_CACHE`, then `HF_HOME\hub`, and `HF_HOME`
follows `XDG_CACHE_HOME`. Deguffer asks `hf env` where it is, rather than working it out, and tells
every later command the same folder with `--cache-dir`, so what the preview examined is what the
clean acts on.

Deguffer remembers what `hf env` said until one of these changes, and then asks again: the `hf` it runs,
the Python that runs it, that Python's installed packages, or any environment variable
([the variables](https://huggingface.co/docs/huggingface_hub/package_reference/environment_variables)).
The list of repositories is asked for again on every scan.

### What Deguffer does

`hf cache ls --format json` lists the repositories with their sizes, and each is one item, grouped
into models, datasets and Spaces. An item is removed by `hf cache rm`, which removes every revision of
the repository. The size shown is the tool's own figure, which it prints to three figures.

A repository is offered only if the tool lists it with a type and a name the Hub would give a
repository, and its folder is where the tool's own naming rule puts it and is not a link. A listing
Deguffer cannot read in full offers nothing.

**Only from 1.32.** From version 1.32 the cache can keep one copy of a file that several repositories
share, in `hub\blobs`, and each repository's files are then links into it. Older versions leave a
removed repository's shared files behind, and other tools can remove a shared file that another
repository still uses. So below 1.32 the row offers nothing, and says to update with
`pip install -U huggingface_hub`. For the same reason nothing in the cache is ever deleted by path:
deleting a repository's folder leaves its shared files, and deleting `hub\blobs` breaks every
repository that links into it.

**Not `hf cache prune`.** It removes every revision that no branch or tag names, and a revision a
program pinned by its full commit hash is stored with none, so prune cannot tell a superseded
revision from one a program depends on.

**In use.** The tool keeps no lock while a model is loaded, but a program that has loaded a model
holds its files open. Deguffer asks Windows about every file in every revision, and a repository a
program has open, or one it cannot ask about in full, is not offered. It asks again when you press
Clean, because a removal stopped part-way by an open file leaves a broken repository.

### What is protected

The hub cache itself, `CACHEDIR.TAG`, `version.txt`, `.locks`, the shared `blobs` store, every
repository not chosen or held back, and every folder the tool did not list are checked after the
clean to prove they survived. So are the access tokens in `token` and `stored_tokens`, the `assets`
folder, and every other folder beside `hub` in the Hugging Face folder. Explore refuses the hub cache
and the Hugging Face folder directly.

### What it costs you

A program that needs a removed model or dataset downloads it again, if the Hub still offers it.
Model weights are often several gigabytes.

### Why Tier 3, not Tier 2

A model that is gated, private, withdrawn, or replaced by a new revision under the same name cannot
be downloaded again, so the copy in the cache may be the only one you can get.

---

## Vagrant superseded box versions

**Tier 2 — costly to rebuild, researched.** Not pre-selected.

| | |
| --- | --- |
| **Location** | `boxes` in `%USERPROFILE%\.vagrant.d`, unless `VAGRANT_HOME` moves it |
| **Method** | `vagrant box prune --force --keep-active-boxes`, offered from what `vagrant box prune --dry-run` names |
| **Typical size** | Each box version is a whole virtual disk image, often several GB |

### What it is

Vagrant keeps every version of a box it downloaded, so updating a box leaves the old versions
beside the new one.

### What Deguffer does

It asks Vagrant's own prune, as a dry run, which versions it would remove: every version older than
the newest for the same box and provider. It measures those versions' folders and runs the prune.

The row is not offered while Vagrant's machine index records a machine created from one of those
versions, because Vagrant's own in-use check does not reliably recognise one, and a Hyper-V linked
clone's disk depends on the image in the box's folder. It is also not offered while a version is
installed for two architectures, because the prune stops with an error part-way through.

The prune decides again when it runs which versions are older than the newest, so immediately
before it runs Deguffer reads the box folders and the machine index again. It does not run the
prune if any box version has been added or removed since the preview, if a machine is now recorded
as created from a version it would remove, or if either cannot be read. Scanning again shows what
the prune would remove now.

A `VAGRANT_HOME` that puts the home at your profile, a drive's root or another folder Deguffer never
treats as one tool's is left alone: Vagrant is not run, and nothing in it is offered. Deguffer
reads `VAGRANT_HOME` as the prune it starts sees it, which is its value when Deguffer started, so a
change made since applies to the prune once Deguffer is started again. Explore protects the home the
variable names now in the same way as the one the prune uses, because a Vagrant you start yourself
would use it. Vagrant is
never started for a home with no `boxes` folder, because every Vagrant command creates its home.
Running Vagrant loads the Vagrantfile in its home and any Vagrantfile in the folder Deguffer runs
tools in or above it, such as your profile. It also contacts HashiCorp unless
`VAGRANT_CHECKPOINT_DISABLE` is set. A cancelled prune is left to finish.

### What is protected

The home, `boxes`, every box folder, the newest version of every box, every version the prune does
not name, `Vagrantfile`, `data\machine-index`, `insecure_private_key(s)`, `plugins.json`, `gems` and
`aliases`. Explore refuses everything in the home, and in a home it has left alone, only Vagrant's
own entries.

### What it costs you

A Vagrantfile asking for a removed version downloads it again the next time a machine is created
from it. Machines already created are untouched.

### Why Tier 2, not Tier 1

Getting a version back is a download of a whole disk image.

---

## restic local cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\restic\<repository-id>\{data, index, snapshots}`, unless `RESTIC_CACHE_DIR` moves the folder |
| **Method** | `restic --cache-dir <folder> cache --cleanup --max-age 0`; a path deletion where restic cannot be found or the folder holds something restic does not write |
| **Typical size** | restic publishes no figure, so Deguffer measures rather than predicts |

### What it is

restic is a backup program. For each repository it opens, it keeps a local copy of the repository's
index files, snapshot records and the packs that hold its folder listings, in a folder named by the
repository's 64-digit identifier. restic's documentation: "The cache is ephemeral: When a file cannot
be read from the cache, it is loaded from the repository."

restic takes the folder from `RESTIC_CACHE_DIR`, and otherwise from Go's user cache folder, which on
Windows is `%LOCALAPPDATA%`. It has no configuration file that moves it. A `--cache-dir` given on one
command line is invisible to everything else.

### What Deguffer does

It reads `RESTIC_CACHE_DIR`, and cleans the folder it names and the default folder too, which still
holds what restic cached before the variable moved it.

- **With restic installed,** it runs `restic cache --cleanup --max-age 0` with `--cache-dir` naming
  each folder. restic removes every repository's cache it finds there, whole, and reads no
  repository to do it.
- **Otherwise,** it removes `data`, `index` and `snapshots` in each repository's cache by path.

restic's cleanup removes each repository's cache whole, so it is used only where everything it would
take is a repository's cache holding nothing but those three folders and restic's `version` file.
A folder or file restic does not write, a cache that `restic check` made for itself, or a link sends
the plan to the path route, and the clean looks again immediately before the command runs.

### What is protected

The cache folder itself, its `CACHEDIR.TAG`, each repository's cache folder and the `version` file
in it, any `restic-check-cache-<n>` folder, and anything else Deguffer does not recognise. A link is
left alone. A `RESTIC_CACHE_DIR` that names a drive root, a folder of your own or a temporary folder
is not treated as restic's at all.

**The repository is never touched.** It may be a folder on the same disk, and it is never inside the
cache folder. Deguffer does not read or name it.

Nothing is removed while restic is running. A backup, check or prune that is running reads and
writes its cache.

### What it costs you

The next restic run re-downloads this metadata from the repository, which for a repository in the
cloud takes longer and may cost transfer. **Nothing in your backups changes.**

### Why Tier 1

Every byte is a copy of something in the repository, and restic says it reads anything missing from
the repository again.

---

## Kopia local cache

**Tier 1 — rebuilds itself, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\kopia\<unique-id>`, unless a connection records another folder or `KOPIA_CACHE_DIRECTORY` moves it |
| **Method** | A path deletion of the folders Kopia caches into |
| **Typical size** | Up to the limits each connection sets, 5,000 MB of contents and 5,000 MB of metadata by default (soft limits) |

### What it is

Kopia is a backup program, with KopiaUI as its desktop application. For each repository it is
connected to, it keeps a cache of the repository's indexes, folder listings and recently read file
contents. Kopia's documentation: "It is always safe to remove files from cache."

**Two folders, and the difference between them is your connection to your backups.**

- **`%APPDATA%\kopia`** holds the connections: one `.config` file each repository, holding where
  the repository is and the credentials to reach it, and the repository's password where Windows'
  credential store was not used.
- **`%LOCALAPPDATA%\kopia`** holds the caches, one folder each connection, and Kopia's logs.

Each connection file records its own cache folder as `caching.cacheDirectory`, usually relative to
the file. KopiaUI connects to every `.config` file in the folder, and the command line to the one
`KOPIA_CONFIG_PATH` names.

### What Deguffer does

It reads each connection file for the cache folder it records, uses `KOPIA_CACHE_DIRECTORY` where
that names a full path, and also finds each cache folder in `%LOCALAPPDATA%\kopia` by its name, so a
cache whose connection has gone is still found. In each one it removes these folders by path:

- **`contents`** and **`server-contents`** — file contents read from the repository, or sent by a
  Kopia repository server.
- **`metadata`** — folder listings and snapshot records.
- **`indexes`** and **`index-blobs`** — the repository's indexes.
- **`own-writes`** and **`blob-list`** — Kopia's record of what it wrote lately, and a copy of the
  list of files in the repository.

`kopia cache clear` is not used, and neither is `kopia cache info --path`. Both open the repository
before they act, which needs its password and a connection to wherever the backups are stored. What
`cache info --path` prints is what the connection file records, which Deguffer reads directly.
`cache clear` itself only removes the cache folder and makes it again.

### What is protected

`%APPDATA%\kopia`, every connection file wherever `KOPIA_CONFIG_PATH` puts it, and the
`.kopia-password` file Kopia may keep beside each, none of which is ever searched for anything to
remove.
`%LOCALAPPDATA%\kopia` and the logs in it, each cache folder, the format records and the
`CACHEDIR.TAG` Kopia keeps as files in it, and anything else Deguffer does not recognise. A link is
left alone. A cache folder a connection records that is a drive root, a folder of your own or a
temporary folder is not treated as Kopia's at all.

Nothing is removed while Kopia or KopiaUI is running. KopiaUI keeps a Kopia server running for as
long as it is open, and Kopia closes a repository before it clears that repository's cache.

### What it costs you

The next Kopia run re-downloads this metadata from the repository, which for a repository in the
cloud takes longer and may cost transfer. **Nothing in your backups changes.**

### Why Tier 1

Every byte is a copy of something in the repository, and Kopia says it is always safe to remove.

### Why only restic and Kopia

"Cache" in a backup program's own vocabulary usually does not mean regenerable. Veeam's backup cache
holds restore points that may be the only copy, and the folder Duplicati calls its cache holds the
job configuration. restic and Kopia use the word to mean what a cleaner needs, and both say so.

---

## Pulumi plugin cache

**Tier 1 — rebuilds itself, researched.** Not pre-selected.

| | |
| --- | --- |
| **Location** | `plugins` in `%USERPROFILE%\.pulumi`, unless `PULUMI_HOME` moves Pulumi's folder |
| **Method** | `pulumi plugin rm <kind> <name> <version> --yes --non-interactive` for each plugin you choose; by path where Pulumi is not installed |
| **Typical size** | A cloud provider's plugin is often hundreds of MB a version; three versions of the Kubernetes provider have been reported at 661 MB |

### What it is

Pulumi downloads a plugin for every provider and version a stack uses: resource providers such as
AWS, Azure and Kubernetes, and language hosts, policy analyzers, converters and tools. Each is a
folder named `<kind>-<name>-v<version>`, and Pulumi keeps every one, so each provider upgrade adds
another beside the last.

### What Deguffer does

It lists each plugin as its own item, grouped by name, with its version and when Pulumi last
started it. Each plugin you choose is removed by Pulumi's own `pulumi plugin rm`, told the plugin's
exact kind, name and version, so a plugin you leave out is one no command names. `--yes` is part of
the command, because Pulumi asks before it removes and Deguffer gives a tool nothing to answer with.
Pulumi removes the folder and the `.lock` and `.lastused` files it keeps beside it.

Where Pulumi is not installed, which is the commonest way to be left with this cache, Deguffer
removes each plugin by path instead: its folder, whole or not at all, and then the two files beside
it, which is all Pulumi's own remove does. A plugin whose folder or `.lastused` file changed within
the guard on recently changed files is left alone whole, because a plugin missing some of its files
is one Pulumi still lists and then fails to start.

A folder is recognised only where its name is written exactly as Pulumi writes the plugins it
installs. Pulumi reads a version leniently, so `v6.0` and `v6.0.0` are the same plugin to it, and
its remove would take both. A plugin whose remove would also take another folder is left alone and
named.

Nothing is offered while `pulumi` is running, because a deployment may be about to start or install
a plugin, and a plugin a program is running from is held back. Immediately before each remove runs,
Deguffer asks both questions again, lists the cache again, and does not run the command if the
cache has become a link or if another folder Pulumi reads as the same plugin has appeared.

A `PULUMI_HOME` that puts Pulumi's folder at your profile, a drive's root or another folder Deguffer
never treats as one tool's is left alone, and nothing in it is offered. Deguffer reads
`PULUMI_HOME` as the command it starts sees it, and as a Pulumi you start next sees it where it
removes by path. Running Pulumi may ask whether a newer version exists. A cancelled remove is left
to finish.

### What is protected

Pulumi's folder and everything in it beside the plugin cache: `credentials.json`, the workspaces,
templates, policy packs, the CLI in `bin`, and, for a stack kept in the local backend, its `stacks`,
`history` and `backups`. In the cache, the cache itself, every plugin not chosen, a plugin Pulumi has
not finished installing, an older Pulumi's `.tmp` extraction folders, and anything not named as
Pulumi names its plugins. Explore refuses all of these, and the whole cache while Pulumi is running.

### What it costs you

The next Pulumi command that needs a removed plugin downloads and installs it again.

### Why Tier 1

Pulumi's documentation for its own remove: "If a deleted plugin is subsequently required to execute
a Pulumi program, the Pulumi CLI will attempt to download and install it automatically."

---

## Test browser profiles

**Tier 1 — rebuilds itself.** Pre-selected.

| | |
| --- | --- |
| **Location** | Directly inside this account's temporary folder, ordinarily `%LOCALAPPDATA%\Temp`, and inside `C:\Windows\Temp` |
| **Method** | Delete each recognised profile folder, taking only what nothing has touched for the number of days set for temporary files — seven by default, and 0 means no age limit |
| **Typical size** | 6,750.9 MB across 1,862 profiles on one workstation, the oldest 70 days old |

### What it is

Each time a test starts a browser, Playwright and Puppeteer make a fresh profile for it in the
temporary folder and delete it when the browser closes. That deletion runs inside the test runner as
it exits. A test run that is stopped part way — a cancelled build, a debugger stopped mid-suite, a
crashed runner — never gets to it, and nothing else ever collects the profile. A machine that runs
browser tests every day collects them by the thousand.

This is a different location from [Playwright browsers](#playwright-browsers), which are the browser
builds themselves. `PLAYWRIGHT_BROWSERS_PATH` moves those and has no effect on these.

### What Deguffer does

It looks at the immediate children of each temporary folder and recognises a profile by its name
alone. Each tool builds the name and hands it to Node's `mkdtemp`, which adds exactly six random
letters and digits:

| Name | Written by |
| --- | --- |
| `playwright_chromiumdev_profile-XXXXXX` | Playwright, for Chromium |
| `playwright_firefoxdev_profile-XXXXXX` | Playwright, for Firefox |
| `playwright_webkitdev_profile-XXXXXX` | Playwright, for WebKit |
| `puppeteer_dev_chrome_profile-XXXXXX` | Puppeteer, for Chrome |
| `puppeteer_dev_firefox_profile-XXXXXX` | Puppeteer, for Firefox |

Anything else in the folder is left alone, including names that are nearly right: a different
number of characters after the hyphen, a capital letter at the start, or a browser name neither tool
uses. Playwright's `playwright-artifacts-XXXXXX` folders are not profiles, and are not offered here.
A link with a profile's name is named and never followed.

It does not need Playwright or Puppeteer to be installed. The name says which tool wrote the folder,
and the machine with abandoned profiles is often one where the tool has since been removed.

### What is protected

Each temporary folder itself, and every sibling named like a profile but not in either tool's
shape, are checked after the clean to prove they survived. Nothing else in the folder is touched.

A profile a running browser is using is left alone. A test browser runs from its own install folder
and works wherever the test runner does, so neither of those shows which profile it has open. Its
command line does: Playwright starts Chromium with `--user-data-dir=` and Firefox with `-profile`,
and Puppeteer uses `--user-data-dir=` and `--profile`, each naming the profile's path. Deguffer reads
the command line of every running program it may inspect, and leaves alone any profile one was
started with. It also leaves alone a profile a program is running from or working in.

The age limit is the other half. A test that is running now has a profile it wrote to moments ago,
so a profile is offered only where its folder's own times are older than the number of days set
for temporary files. That check is made on the folder, because an empty profile has no files. The
files inside an offered profile are then aged one by one against the same limit, and any file
changed within it is left. A folder's times do not change when a file deeper inside it changes, so
a profile with an old folder and some recent files is offered, and only its old files are removed.
On the workstation measured, the default of seven days still offered 5,140.2 MB of the 6,750.9 MB.

A browser that runs as another account or as administrator cannot be inspected from an ordinary
Deguffer, so its profile is then protected by the age limit alone. With the limit set to 0 and no
guard on recently changed files, nothing protects it, and the row says so in a warning.

The question is asked again when you press Clean, immediately before each profile is removed, so a
profile a browser was started with after the scan stays, and is checked afterwards to prove it is
still there. A profile the scan found in use is not checked after the clean, because its test runner
deletes it as soon as the browser closes. Its going is not something Deguffer did.

### What it costs you

Nothing. The next test run makes a new profile for every browser it starts, and nothing reads an old
one again. Playwright's WebKit is not given its profile at all unless a test asks for a persistent
one, so a WebKit profile is normally an empty folder. It is still offered, because removing the
leftover folder is the whole of what this row is for.

### Why Tier 1

A profile made for one launch holds nothing a later launch reads, and nothing of yours. There is no
command to prefer under §5.1, because the only cleanup the tools have is the exit hook that never ran.

The [Windows temporary folders](#windows-temporary-folders) row leaves every profile to this one,
so each is offered once, here.

---

## Azure Functions Core Tools releases

**Tier 2 — costly to rebuild.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\AzureFunctionsTools\Releases` |
| **Method** | Delete whole release directories (`4.18.1`, `3.40.0`, …) |
| **Typical size** | ~150 MB per release; 599 MB across four on the measured machine |

### What it is

The Azure Functions Core Tools are what runs a Functions project on your own machine. Visual Studio
and the Azure Functions extension do not use a copy you installed. They read a feed, work out which
release each version of the Functions runtime needs, and download it themselves into your profile.

Each release is a complete, self-contained copy: the `func` host under `cli_x64`, the project
templates, and one isolated worker runtime per .NET version it supports. A v4 release is around
140 MB and a v3 release around 210 MB.

**This is why the folder grows.** Nothing removes an old release. When the tooling decides it needs
a newer one it downloads it beside the last, so a machine that has followed several updates holds
every release it has ever fetched.

Beside `Releases` the tooling keeps two things it reads rather than downloads: `feed-v<sequence>.json`,
the cached feed telling it what is available and what it already has, and `Tags\v1` … `Tags\v4`,
each holding a `LastKnownGood-v<sequence>` file whose whole content is a release version. Those tag
files are the tooling saying, in its own words, which copy it will reach for.

### What Deguffer does

Within `Releases`, a child is removed only if its **whole name is three dotted numbers** — `4.18.1`,
`2.60.0`, `4.0.5455`. That is the shape the feed has always served. `v4`, `4`, `4.18`,
`4.18.1-backup` and anything you created yourself do not qualify: they stay in Tier 4 and Deguffer
tells you it is leaving them alone.

**Every release is offered, including the one the tooling still points at,** unless a running
program is using it (see below). Deguffer cannot know
whether you still have a Functions v2 project, and withholding 166 MB on the chance that you might
would be Deguffer making your decision for you. What it does instead is tell you which is which:
each row carries the date its release arrived, and its description says whether the tooling's own
tag records still name it — "the release it uses for Functions v4", against "the tooling's own
records no longer name".

That description is read from `Tags` rather than worked out by comparing version numbers, because
the tooling keeps one release per runtime line and "the newest" is four different answers. If **any**
of those records cannot be read, every row says neither. "Nothing points at this release" is a claim
about all four records, so a partial reading cannot support it, and describing a release you still
use as superseded is a worse answer than saying nothing.

A release a running program is using, such as the `func` host of a project being debugged, is left
alone and named, and the clean asks again before each removal. Deleting a release under a running
host fails part of the way through on the files it holds, which breaks the session and leaves a
release the tooling can neither run nor recognise as missing. A release Deguffer could not check is
left alone too, and the row says so.

### What is protected

The tooling's folder, `Releases` itself, **`Tags`** and the cached **`feed-v<sequence>.json`**.
The last two are the subtle ones: both look like more cache, and both are how the tooling knows
which releases it already holds and which one each runtime line should use. Removing a release is
something the tooling recovers from by downloading it again. Removing the record of what it has
interferes with the part that decides.

Every child of `Releases` that Deguffer leaves alone, including a release a running program is
using, is asserted to have survived the run too.

### What it costs you

**A wait, the next time a project needs a release you removed.** Visual Studio downloads it again
before the project will start — a few minutes and a few hundred megabytes over the network.

Your function projects, their code and their settings are untouched. So are any releases you kept.

### Why Tier 2, not Tier 1

The same distinction Playwright's browsers make. A package cache refills itself the moment the tool
next needs it and you notice a slower build. A release does not refill itself so much as get fetched
again, on the tooling's schedule rather than yours, and the wait lands in the middle of opening a
project rather than in the background.

Deguffer uses no eviction command here because there is none. Neither Visual Studio nor the Core
Tools offers a way to remove a downloaded release, and the documented remedy for a bad download is
to delete the directory — so §5.1's preferred route does not exist, and §5.2's path-based one is
what is left.

---

## Graphics driver installer files

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `C:\NVIDIA\DisplayDriver`, `%PROGRAMDATA%\NVIDIA Corporation\Downloader` and `C:\AMD`, where `C:` is the drive Windows is installed on |
| **Method** | Delete the recognised driver packages one by one, never the folders that hold them |
| **Typical size** | Not measured: none of these folders was on the machine this was researched on. An NVIDIA driver installer is about 900 MB today, and reports put `C:\AMD` at around 2 GB |

### What it is

A graphics driver installer unpacks the whole driver package onto the disk before it installs
anything. The driver it installs runs from the copy Windows keeps in its own driver store, so the
unpacked package has no part to play once the installation has finished. Older installers left it
behind, one folder per release:

| Folder | What wrote it |
| --- | --- |
| `C:\NVIDIA\DisplayDriver\<release>` | NVIDIA's driver installer, for releases up to 576.52. From 576.80 on it unpacks into a temporary folder and removes it |
| `%PROGRAMDATA%\NVIDIA Corporation\Downloader` | GeForce Experience, which kept the driver packages it downloaded |
| `C:\AMD\AMD-Software-Installer` | AMD's installer since 23.7.1. It removes the folder when it finishes, so one still here is from an installation that stopped part-way |
| `C:\AMD\<release folder>` | AMD's installers before 23.7.1, one folder per release, under names that were never consistent |

AMD's installer clears its older release folders itself from Adrenalin 24.1.1 on, "to save space"
in AMD's words, so AMD's own installer treats them as disposable.

### What Deguffer does

**It never lists the top of the drive.** `C:\NVIDIA` and `C:\AMD` sit beside `Program Files`,
`Users` and `Windows`, so Deguffer reaches each by name, checks every folder on the way down for
being a link, and lists only `DisplayDriver`, `Downloader` and `C:\AMD`. Inside each one it
recognises:

- in `DisplayDriver`, a folder named as NVIDIA names a release: three digits, a point and two
  digits, such as `546.33`;
- in `Downloader`, `latest` and folders named by a long hexadecimal identifier;
- in `C:\AMD`, `AMD-Software-Installer`, and any other folder holding AMD's display driver package
  (`Packages\Drivers\Display`), because the older release folders cannot be recognised by name.

Anything else is left alone, and Deguffer says so.

**A folder with nothing in it is not offered.** An installer that tidies up after itself removes
the files and can leave the folders that held them, and an AMD machine keeps `C:\AMD` for its
chipset driver alone. Neither is shown as something to reclaim.

**A package an installer is running from is left alone**, and so is one a program is working in,
because it is then the installation in progress.

**Each release is its own item**, so you can keep the one you might reinstall. None of these
vendors offers a command that removes its downloaded packages, so this is the path-based case §5.2
governs rather than §5.1's command.

### What is protected

| Neighbour | What it really is |
| --- | --- |
| `C:\AMD\Chipset_Software` | The chipset driver's install source. Windows Installer reads it to repair, upgrade or remove the chipset driver, and a reinstall fails with error 1308 once it has gone. Refused by name, whatever it holds |
| `C:\AMD\Chipset_Driver_Installer` | An older chipset driver's install source. Nothing establishes that it is safe to remove |
| `C:\AMD\Chipset_SoftwareLogs` | The chipset installer's logs |
| `C:\AMD\WU-CCC2` | What a driver Windows Update installed is removed through |
| `Downloader\config` and `status.json` | GeForce Experience's settings and its record of what it downloaded |
| The rest of `%PROGRAMDATA%\NVIDIA Corporation` | Including the NVIDIA app's own update store, `NVIDIA app\UpdateFramework`. It can run to tens of gigabytes, but somebody who cleared part of it reported games crashing afterwards, and nothing establishes which part is safe. Deguffer does not reach it |
| The rest of `C:\NVIDIA` | Including `PhysX`, where the PhysX installer unpacks itself |

Deguffer also refuses to delete through a link. If one of these folders is a junction to another
drive, it removes nothing there and tells you why.

### What it costs you

**The driver you are running is untouched.** To reinstall a release you removed, download its
installer again from the vendor. An older AMD Software installation may ask for its setup files if
you repair it, and the answer is the same.

### Why Tier 2, not Tier 1

The proposal for this location said Tier 1, because nothing installed depends on these files. That
is true, but Tier 1 also asks that whatever wrote the content re-creates it on demand, and nothing
re-creates an installer payload: the only thing that needs one again is reinstalling that release,
which means downloading several hundred megabytes. That is Tier 2's consequence. It also keeps a
location nobody has measured out of the default selection.

### Sources

- The extraction settings built into NVIDIA's driver installers from 341.96 to 581.80, read from the
  installers downloaded from `us.download.nvidia.com`, for the `DisplayDriver\<release>` layout and
  for the change at 576.80.
- NVIDIA's driver installation guide, for how the driver is removed, which does not use `C:\NVIDIA`:
  <https://docs.nvidia.com/datacenter/tesla/driver-installation-guide/windows.html>
- How-To Geek on GeForce Experience's `Downloader` folder, for what in it is a package and what is
  its own state:
  <https://www.howtogeek.com/342322/why-does-nvidia-store-gigabytes-of-installer-files-on-your-hard-drive/>
- AMD's release notes for Adrenalin 24.1.1, which say the installer "will now automatically clear
  previously installed drivers located in the C:\AMD folder to save space":
  <https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-24-1-1.html>
- The Guru3D thread for Adrenalin 23.7.1, on the fixed `AMD-Software-Installer` folder:
  <https://forums.guru3d.com/threads/amd-software-adrenalin-edition-23-7-1-driver-download-and-discussion.448586/page-2>
- A Ten Forums thread in which a chipset driver reinstall fails with error 1308 after
  `C:\AMD\Chipset_Software` was deleted:
  <https://www.tenforums.com/drivers-hardware/190784-amd-chipset-driver-3-10-22-706-wont-install-3.html>
- A Guru3D thread on what `C:\AMD` holds, including `WU-CCC2`:
  <https://forums.guru3d.com/threads/whats-in-the-c-amd-folder-and-do-i-need-it.402897/>
- An NVIDIA forum thread reporting crashes after files in the NVIDIA app's update store were
  removed:
  <https://www.nvidia.com/en-us/geforce/forums/game-ready-drivers/13/569266/grd-post-processing-folder-in-nividia-corpapp-fi/>

---

## Autodesk installer files

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**, and requires an
acknowledgement.

| | |
| --- | --- |
| **Location** | `C:\Autodesk`, where `C:` is the drive Windows is installed on |
| **Method** | Delete the recognised installer folders one by one, never `C:\Autodesk` itself |
| **Typical size** | Not measured: the folder was not on the machine this was researched on. Autodesk puts it at 5 to 30 GB |

### What it is

An Autodesk installer extracts the whole product onto the disk before it installs anything, and
runs its setup from that copy. The installed product runs from `Program Files`, so the copy has no
part to play once the installation has finished, and nothing removes it. Every release and every
update adds its own:

| Folder | What wrote it |
| --- | --- |
| `C:\Autodesk\<download>_dlm` | A product or an update downloaded in the browser, extracted into a folder named after the file it came from, such as `AutoCAD_2024_English_Win_64bit_dlm` |
| `C:\Autodesk\WI` | Where the installers keep what they download. A product downloaded from 2025 on is extracted here as well |
| `C:\Autodesk\IM` | Where the current installer keeps what it downloads |

Autodesk's own guidance is that the folder "only contains installation files, not the programs",
and that clearing it can free 5 to 30 GB.

### What Deguffer does

**It never lists the top of the drive.** `C:\Autodesk` sits beside `Program Files`, `Users` and
`Windows`, so Deguffer reaches it by name, checks that it is not a link, and lists only
`C:\Autodesk` itself. Inside it, it recognises `WI`, `IM`, and any folder whose name ends in
`_dlm`. Anything else is left alone, and Deguffer says so.

**A folder with nothing in it is not offered**, and neither is a `C:\Autodesk` that holds only
the licence server described below.

**Each folder is its own item**, so you can keep the product you expect to repair. Autodesk offers
no command that removes these, so this is the path-based case §5.2 governs rather than §5.1's
command.

**It leaves a folder alone while an installer runs from it**, because an installer runs its setup
from inside the folder it extracted, and that folder is then the installation in progress. It also
warns while Autodesk's current installer is running, since that one runs from `Program Files` and
writes into `WI` and `IM`.

### What is protected

Autodesk's advice in one article is to delete the whole folder. Its knowledge base says otherwise
elsewhere, and Deguffer follows the more careful answer:

| Neighbour | What it really is |
| --- | --- |
| `C:\Autodesk\Network License Manager` | Where the network licence server installs by default and runs from. Autodesk: "Don't delete 'Network License Manager' folder." Removing it stops every seat it licenses |
| `C:\Autodesk\Deployments` | Where Autodesk's own instructions suggest an administrator keeps the deployment images they build. Each one is their own work |
| `C:\Autodesk\Access` | The updates Autodesk Access downloads and installs in the background. Deguffer cannot tell when it has finished with them |

Each is refused by name whatever it holds, and checked after every clean. Deguffer also refuses to
delete through a link: if `C:\Autodesk` or a folder in it is a junction to another drive, it removes
nothing there and tells you why.

### What it costs you

**Your installed products keep working.** Repairing one, or installing some updates, asks for
these files, and Autodesk's answer is to download and extract the product again first. Deguffer
says so before you clean. A 2022 or later product can then fail to reinstall or uninstall with "The feature you are trying to use is on
a network resource that is unavailable". Autodesk documents the fix, which is to remove that
product's `SourceList` registry key.

### Why Tier 2, not Tier 1

The proposal for this location said Tier 1, because the installed products do not depend on these
files. Tier 1 also asks that whatever wrote the content re-creates it on demand, and nothing
re-creates an extracted installer: the next repair or update needs a download of several
gigabytes. That is Tier 2's consequence. It also keeps a location nobody has measured out of the
default selection.

### Sources

- Autodesk, "C drive space full due to Autodesk software", for deleting the folder and the 5 to
  30 GB figure:
  <https://www.autodesk.com/support/technical/article/caas/sfdcarticles/sfdcarticles/C-drive-space-issue-due-to-Autodesk-software.html>
- Autodesk, "Can files in folder C:\Autodesk be deleted?", for the `Network License Manager`
  exception:
  <https://www.autodesk.com/support/technical/article/caas/sfdcarticles/sfdcarticles/C-Autodesk-contain-to-many-files.html>
- Autodesk, on what `WI`, `IM` and `Access` hold:
  <https://www.autodesk.com/support/technical/article/caas/sfdcarticles/sfdcarticles/Purpose-of-C-Autodesk-IM-BackUps-folder.html>
- Autodesk, "Finding downloaded files after installation", for the `_dlm` folders:
  <https://www.autodesk.com/support/technical/article/caas/sfdcarticles/sfdcarticles/Finding-downloaded-files-after-installation.html>
- Autodesk, on installing a product downloaded in the browser from 2025 on, which extracts into `WI`:
  <https://www.autodesk.com/support/download-install/individuals/configure/install-your-product>
- Autodesk, on deploying from an Autodesk Account, which gives `C:\Autodesk\Deployments` as the
  example image path:
  <https://www.autodesk.com/support/download-install/admins/account-deploy/deploy-from-autodesk-account>
- Autodesk, on installing updates once the folder has been deleted:
  <https://www.autodesk.com/support/technical/article/caas/sfdcarticles/sfdcarticles/How-to-install-updates-after-deleting-the-C-Autodesk-folder.html>
- Autodesk, on the "network resource that is unavailable" error and its fix:
  <https://www.autodesk.com/support/technical/article/caas/sfdcarticles/sfdcarticles/The-feature-you-are-trying-to-use-is-on-a-network-resource-that-is-unavailable-when-installing-an-Autodesk-2022-product.html>

---

## Local copies of cloud files

**Tier 2 — costly to rebuild.** Offered, **not pre-selected**, and confirmed with an
acknowledgement. Nothing is deleted, here or in the cloud.

| | |
| --- | --- |
| **Location** | The folder OneDrive keeps in step with the cloud, for each account and each SharePoint or Teams library its client syncs |
| **Method** | Mark each chosen file as not needed on this PC, through Windows' own Cloud Files API. OneDrive then releases its local copy |
| **Typical size** | Everything you have opened from OneDrive since it was last freed. On a machine syncing a large shared library, tens of gigabytes |

### What it is

OneDrive's Files On-Demand keeps every file listed on this PC, and downloads a file's contents the
first time you open it. From then on the file is **locally available**: its contents stay on the
disk as well as in the cloud, until something frees them. OneDrive's own *Free up space* command
does that one file or folder at a time. This row does it for everything that qualifies.

### What Deguffer does

It marks each file as **online-only** with `CfSetPinState`, the call Microsoft opens to any
application, and never with `CfDehydratePlaceholder`, which belongs to the sync app. OneDrive then
releases the local copy in the background. Each file stays in its folder, keeps its name, and opens
normally while the machine is online: opening it downloads it again.

**The figure is a request, not a result.** Windows documents that unpinning a file gives "no
guarantee" it is freed straight away, and on a test sync root unpinning alone freed nothing: the
sync app does the freeing.
So the preview shows what the files hold on this PC, and after a clean the result card shows it as
*Asked to release*, apart from *Removed by Deguffer*. The free space line under the free space figure
shows what OneDrive had freed by then, which can be less.

**OneDrive must be running.** A request made while it is closed releases nothing. The row says so,
offers nothing, and asks you to start it and scan again. Deguffer asks again at the moment of the
clean.

### What is protected

Every one of these stays exactly as it is, and each rule is Deguffer's own, because Windows' call
refuses none of them:

- **Files you chose to always keep on this device**, and everything inside a folder you chose that
  for. Releasing one would undo that choice, and the only way back is a full download. A file inside
  a pinned folder carries no pin of its own, so Deguffer reads each folder above it.
- **Files with changes OneDrive has not uploaded yet.** A file is released only when OneDrive has
  marked it as matching the cloud and it holds no bytes the cloud lacks.
- **Files excluded from sync**, which the cloud may not hold.
- **Ordinary files and links inside the folder.** Only a file Windows reports as a cloud file is
  touched, and a junction or symbolic link is never followed.
- **Anything changed inside your guard window**, if you set one.
- **Sync apps Deguffer does not recognise.** Nextcloud and Proton Drive use the same mechanism, and
  are added once a real install has shown how each registers. Until then their folders are named in
  the row and left alone.

Each file is judged again at the moment of the clean, through the handle that marks it. A file that
gained an edit or a pinned folder while the preview was on screen is left alone. After the clean,
Deguffer checks that every file it named is still there (§5.6). A file the sync app turned back into
an ordinary file also counts, because all of it is then on this PC.

### What it costs you

A released file downloads again the next time you open it, which costs time and bandwidth. **While
offline, a released file will not open until you reconnect.** Nothing is lost.

### Why Tier 2

§3's Tier 2 is "re-created only by re-downloading". That is exactly what opening a released file
does, and offline it is a file you cannot open. So the row is not pre-selected, and is confirmed on
its own.

---

## Dropbox cache

**Tier 2 — costly to rebuild, researched.** Offered but **not pre-selected**: see *Some rows are researched rather than observed* at the top of this page.

| | |
| --- | --- |
| **Location** | `.dropbox.cache` at the top of each Dropbox folder that `%APPDATA%\Dropbox\info.json` or `%LOCALAPPDATA%\Dropbox\info.json` records |
| **Method** | Path deletion of everything inside the folder. The folder itself stays |
| **Typical size** | Not measured: Dropbox was not installed on the machine this was written against. Normally small, and larger while the app cannot finish syncing |

### What it is

Dropbox describes `.dropbox.cache` as "a hidden folder that stores temporary files" and "a staging
area for downloading and uploading files", and says "the cache folder is automatically cleared every
three days". It is at the top of every Dropbox folder. A personal account and a business account
connected on the same computer each have their own Dropbox folder, and each has its own cache.

The three-day purge keeps the folder small. It grows when the app cannot finish syncing, and one
user reports hundreds of gigabytes on a client in that state. That user report was not verified.

Dropbox records each Dropbox folder in `info.json`, as the `path` of its `personal` and `business`
entries, and documents the file in both `%APPDATA%\Dropbox` and `%LOCALAPPDATA%\Dropbox`.

### What Deguffer does

Deguffer reads both records and empties the cache of each Dropbox folder they name, once each
however it is named. Dropbox has no command for this. Its own instructions are to quit the app
fully, open the folder, and move the files in it to the Recycle Bin. Deguffer empties the same
folder with the app closed, but it deletes the files rather than moving them to the Recycle Bin.

A recorded folder is followed only where it may be a Dropbox folder: never the profile, a drive
root, Documents or a folder holding a temporary folder, and never a value that is not a full path.
Deguffer says which folder it left alone and why. A record that cannot be read is said, and is never
read as Dropbox not being set up. A record that names a folder that is no longer there is passed
over.

While Dropbox (`Dropbox.exe`) is running, nothing is offered, because Dropbox stages its downloads
and uploads in this folder and its own steps start with quitting it. The clean asks again before it
empties each cache.

### What is protected

- **The `.dropbox.cache` folder itself.** Only what is inside it is removed.
- **The Dropbox folder, and every entry beside the cache**: your files and folders, whatever
  their names.
- **Both `info.json` records.**
- **A cache that is a link** to somewhere else, which is never looked through.

After the clean, Deguffer checks that each of these is still there (§5.6). In Explore, what is
inside a cache may be removed, and the cache itself may not.

### What it costs you

Dropbox downloads again anything it had staged here and still needs. Your files, your settings and
your account are untouched.

### Why Tier 2

Dropbox calls the folder a staging area for uploads as well as downloads. With the app closed,
emptying it should be safe, but nothing Dropbox publishes says that a staged upload is never the
only copy of a change. So the row is not pre-selected, and is confirmed on its own.

---

## Per-project build output

**Tier 1 for .NET intermediate output, the caches in Visual Studio's `.vs` folders, Nx's task cache,
Rust's incremental compilation caches, Godot's shader caches and three Python tools' caches, Tier 2
for the rest.** With [Git LFS old file versions](#git-lfs-old-file-versions) and the workspace half of [Nx task caches](#nx-task-caches),
the only thing Deguffer looks for inside your own folders, and the only thing it will not look for
anywhere else.

| Directory | What it belongs to | Tier |
| --- | --- | --- |
| `obj` | .NET intermediate build output | 1 |
| Caches inside `.vs` | A Visual Studio solution's caches, and nothing else in the folder | 1 |
| `cache` inside `.nx` | An Nx workspace's task cache, and nothing else in the folder | 1 |
| `Library` | A Unity project's imported assets and caches | 2 |
| `Intermediate` | An Unreal project's intermediate build files | 2 |
| `DerivedDataCache` | An Unreal project's own derived data cache | 2 |
| `target` | Rust build output: what Cargo wrote inside it, and nothing else | 2 |
| `incremental` in each profile inside `target` | Rust's incremental compilation caches | 1 |
| `imported` inside `.godot` or `godot` | A Godot 4 project's imported assets, and nothing else in the folder | 2 |
| `shader_cache` inside `.godot` or `godot` | A Godot 4 project's compiled shaders, and nothing else in the folder | 1 |
| `.import`, `import` | A Godot 3 project's imported assets | 2 |
| `node_modules` | Installed Node.js dependencies | 2 |
| `.venv`, `venv` | A Python virtual environment | 2 |
| `.pytest_cache` | pytest's record of the last run | 1 |
| `.mypy_cache` | mypy's per-module results | 1 |
| `.ruff_cache` | ruff's per-file results | 1 |
| `.tox` | tox's test environments | 2 |
| `.nox` | nox's test environments | 2 |
| `.dart_tool` | A Dart or Flutter package's resolved dependencies and build state | 2 |

### It only looks where you tell it to

Every other location in this document belongs to a tool, and Deguffer knows where to find it. These
are your project folders, and Deguffer has no idea where you keep them — so it does not guess.
**Settings → Where Deguffer looks** is the whole of its permission: it searches inside the folders listed
there and nowhere else, and with the list empty these providers find nothing at all.

That holds even when finding something would be free. On a machine running as administrator,
Deguffer reads the volume's file table and already knows about every `node_modules` on the disk. It
still offers only the ones inside a folder you added. A cheap answer is not permission.

**The one folder Deguffer will not search is one you added on a cloud drive.** A cloud client that
shows its storage as an ordinary drive or folder looks exactly like a disk, and reading a folder on
it downloads every file inside onto this computer — the computer you are clearing space on. What a
clean would then free is space in the cloud rather than space here. So Settings warns you when you
add such a folder, and searches it only if you say to go ahead. A folder added before that warning
existed, or one you declined, is left alone and the scan says which folder it was. Add it again
to change your mind. The row in Settings says which of your folders carry that permission, and
removing the folder is how you take it back.

Approving a folder approves it for **every** kind of build output in the table above, which is what
the Settings description says, and for [Git LFS old file versions](#git-lfs-old-file-versions) in
the repositories inside it. If you want a narrower scope, add narrower folders.

**A folder does not have to hold your own code.** The single largest thing this section can offer is
usually a Python virtual environment that nobody would think to declare: a machine-learning or
image-generation application installs into its own folder, builds an environment there holding a
CUDA-enabled `torch`, `tensorflow` and their neighbours, and never comes near your projects. One
measured at 7.3 GB, which is worth roughly ten of the environments a web project keeps. It meets
every condition below — `pyvenv.cfg` inside it, a dependency manifest beside it — and it is Tier 2
like any other. Deguffer simply never looks there, because you never said it could. Add the
application's own folder if you want that environment offered.

The model weights such an application downloads are a different matter, and are never offered: they
sit outside the environment, they are not regenerable from a manifest, and re-fetching them is not a
slow build but a download of tens of gigabytes.

### What Deguffer does

**A directory's name is not evidence.** `build`, `target` and `Library` are ordinary English words,
and a folder called one of them is as likely to hold somebody's exports as a compiler's output. So
recognition is never by name: it is by the project standing around the directory, and by the marker
the tool itself writes inside it.

| Directory | Must sit beside it | Must be inside it |
| --- | --- | --- |
| `obj` | A project file the restore manifest names | `project.assets.json`, and the generated NuGet imports for that same project |
| `obj` of an old-style project | An old-style project file (the MSBuild 2003 namespace, no `Sdk`) that the build's records name | Only configuration and platform directories, at least one holding the build's file list, which names that same directory |
| Caches inside `.vs` | A `.sln` or `.slnx` | Each cache its own files, and only those. See [Visual Studio's `.vs` folder](#visual-studios-vs-folder-the-caches-and-nothing-else) |
| `cache` inside `.nx` | `nx.json` beside `.nx` | `terminalOutputs`, and an index that only Nx 23.3 or later reads. See [Nx task caches](#nx-task-caches) |
| `Library` | `Assets`, `Packages`, `ProjectSettings` | — |
| `Intermediate` / `DerivedDataCache` | A file ending in `.uproject`, whose name is the project's own | — |
| `target` | `Cargo.toml` | `CACHEDIR.TAG`, opening with the tagging specification's header. Only Cargo's own children inside it are removed: see *Inside `target`, only what Cargo wrote*, below |
| `imported`, `shader_cache` inside a Godot data folder | `project.godot` beside the data folder, whose settings say Godot 4 and name that folder | Only what Godot writes. See [Godot's data folder](#godots-data-folder-two-caches-and-nothing-else) |
| `.import` / `import` | `project.godot`, whose settings say Godot 3 and name that folder | Only imported files with their `.md5` records, and a `.gdignore` |
| `node_modules` | `package.json`, **and a lock file** | — |
| `.venv` / `venv` | A dependency manifest: `requirements.txt`, `pyproject.toml`, `Pipfile`, `setup.py` or `environment.yml` | `pyvenv.cfg` |
| `.pytest_cache` | A file pytest reads its settings from: `pytest.toml`, `.pytest.toml`, `pytest.ini`, `.pytest.ini`, `pyproject.toml`, `tox.ini` or `setup.cfg` | `CACHEDIR.TAG` with the header, then "created by pytest" |
| `.mypy_cache` | `mypy.ini`, `.mypy.ini`, `pyproject.toml` or `setup.cfg` | `CACHEDIR.TAG` with the header, then "automatically created by mypy" |
| `.ruff_cache` | `.ruff.toml`, `ruff.toml` or `pyproject.toml` | `CACHEDIR.TAG` holding the header alone, **and** the `.gitignore` ruff writes, "# Automatically created by ruff." and `*` |
| `.tox` | `tox.ini`, `tox.toml`, `pyproject.toml` or `setup.cfg` | `CACHEDIR.TAG` with the header, then "created by tox" |
| `.nox` | `noxfile.py` | `CACHEDIR.TAG` holding the header alone, **and** the `.gitignore` nox writes, `*` alone |
| `.dart_tool` | `pubspec.yaml` **and** `pubspec.lock` | `package_config.json` with `"generator": "pub"` and `"configVersion": 2`, and `package_graph.json` |

**A cache directory tag is read, never only found.** The
[Cache Directory Tagging Specification](https://bford.info/cachedir/) says a `CACHEDIR.TAG` opens
with a fixed 43-byte header, and many tools write one. So does a person, to keep a folder out of a
backup. A file of that name says only that somebody called the folder disposable. Deguffer reads the
header, and where the tool names itself on the next line, reads that line too. ruff and nox write the
header alone, so for those it reads the `.gitignore` each writes beside the tag in the same step, and
requires both files exactly as the tool writes them. A line may end in `\n` or `\r\n`, because mypy,
tox and nox write through Python's text mode, which uses `\r\n` on Windows. Nothing else is
relaxed: a tag opening with a byte order mark, or with any other character before the header, is not
a tag. Each tool's text was read from its own source: pytest's
[cacheprovider.py](https://github.com/pytest-dev/pytest/blob/main/src/_pytest/cacheprovider.py),
mypy's [build.py](https://github.com/python/mypy/blob/master/mypy/build.py), ruff's
[cache.rs](https://github.com/astral-sh/ruff/blob/main/crates/ruff/src/cache.rs), tox's
[path.py](https://github.com/tox-dev/tox/blob/main/src/tox/util/path.py) and nox's
[virtualenv.py](https://github.com/wntrblm/nox/blob/main/nox/virtualenv.py). Cargo's `target`
requires the header alone, because a `Cargo.toml` beside it already says which tool this is.

Each of these tools can be told to keep its folder somewhere else, by a setting or a variable. A
folder moved that way is not beside the configuration, and is not found.

**Inside `target`, only what Cargo wrote.** A project's own build scripts keep their output in
`target` too, because it is the one folder every Rust repository ignores: release archives,
screenshots and a downloaded Zig toolchain were all found there beside Cargo's builds. So `target`
is never removed whole, and neither is a folder `cargo clean` would take with it. Deguffer removes
only the children Cargo is recognised to have written, each by what Cargo puts in it:

| Inside `target` | Recognised by |
| --- | --- |
| A profile (`debug`, `release`, or a custom profile's own name) | The `.cargo-lock` file Cargo writes into every profile, beside the fingerprints of either build layout: the `.fingerprint` folder Cargo wrote before 1.100, or the `fingerprint` folder each build unit keeps in `build\<package>\<hash>` from 1.100 on. A profile both layouts wrote is one profile |
| A target platform's folder, such as `x86_64-pc-windows-msvc`, or a whole target folder another tool pointed Cargo at | A `CACHEDIR.TAG` carrying Cargo's own line, "created by cargo". Its children are recognised the same way, two levels deep |
| `doc` | The `.lock` Cargo takes on it and the `crates.js` index rustdoc writes |
| `tmp` | Its name: it is the scratch folder Cargo creates for integration tests as `CARGO_TARGET_TMPDIR` |

Everything else in `target` stays and is named as left alone, and so does `target` itself. That
includes `package`, which holds the `.crate` archive `cargo publish` uploads, the small files at the
top of `target`, and any link. Each profile's `incremental` folder is a row of its own, Rust
incremental compilation caches, so the build output row empties each profile around it.

Cargo calls its build layout internal and subject to change, so a profile a later Cargo lays out
differently again is left alone and named until Deguffer learns it. A folder holding `.cargo-lock`
and no fingerprints Deguffer can read is left alone with its own reason. That is what Cargo leaves in `target` when
`build.build-dir` moves its build folder elsewhere: the finished programs, beside a lock that alone
does not show the rest is Cargo's. A build folder moved that way is not found by either Rust row.

A profile is Cargo's own output folder and is not looked inside further, so anything another tool
writes into one goes with it. Tauri's bundler is the known case: it writes the installers it builds
into `target\release\bundle`. They come back with the next `cargo tauri build`, but copy any you
mean to keep out of `target` first.

**`.dart_tool` is recognised by what pub writes in it.** pub documents `"generator"` as "for `pub`
this is always `'pub'`"
([package_config.dart](https://github.com/dart-lang/pub/blob/master/lib/src/package_config.dart)),
and writes `package_graph.json` beside it
([entrypoint.dart](https://github.com/dart-lang/pub/blob/master/lib/src/entrypoint.dart)). The
generator alone is not enough: a test fixture inside a published package was found carrying
`"generator": "pub"` with both pubspec files beside it, and no `package_graph.json`. A member of a pub
workspace has neither the lock file nor the configuration, which pub keeps at the workspace's root
only ([workspaces](https://dart.dev/tools/pub/workspaces)), so a member's `.dart_tool` is left alone.
`flutter clean` would remove the folder, but it runs once per project, inside each one, so Deguffer
removes the folder itself.

Every condition has to hold. A directory that fails any of them is left alone, and the scan says
how many were left and why. `obj`, `.dart_tool`, `.vs` and Nx's `cache` carry an extra check: git is asked whether the
directory holds any tracked file, because the tool's output never should, and one that does is not
the tool's output whatever stands beside it. For `.dart_tool` this was found, not imagined: test
fixtures holding one are committed into the Flutter SDK's own repository. The directory is matched without regard to
case, as Windows matches it, so a folder the repository spells in another case still counts. The check needs git on `PATH`. Where git
is installed but cannot answer, the directory is left alone. So is one in a repository whose index is
missing, because git then lists nothing whatever is committed, unless nothing was ever added to the
repository. So is one in a repository whose index changed while git answered. Where git cannot be found at all, the
conditions above decide alone, as they do for every other directory here, and for a directory inside
a repository the scan says that the tracked-file check did not run.

What git answered about a directory is used again while these all read the same: the
repository's `index`, and any `sharedindex.*` beside it, `HEAD`, `config` and `config.worktree`, the
`.git` file and `commondir` of a linked worktree or a submodule, git itself, and the environment. The
index is also compared by which file it is and by the time Windows records for its last change of any
kind. The user's own git configuration is not compared, because it cannot change what the index lists.
An answer git did not give is never used again. Nor is one from a repository with no index, one where a
file of the repository in this list is a link, or one where any of these files was written within two
seconds of the question or after it.

An old-style .NET project, the kind Visual Studio made before the SDK format and still makes for
.NET Framework, writes no restore manifest, so its `obj` is recognised by the records the build
keeps instead. Every directory inside it has to be a configuration (`Debug`) or a platform holding
configurations (`x64\Debug`). A configuration a build ran in holds `<project>.FileListAbsolute.txt`,
the build's own list of what it wrote, and that list has to name a path inside that very directory:
a copy of the source tree keeps lists naming the original, so the copy is left alone. A
configuration Visual Studio only opened holds a few files a design-time build writes, and anything
else there means the whole `obj` is left alone. Every record has to name the same project, and the
file list is only read as evidence: nothing it names outside `obj` is ever removed. A project moved
or renamed since it was last built is left alone until it is built again.

Two of those requirements are there for a reason worth stating, because both look like fussiness and
neither is:

- **`node_modules` needs a lock file.** "Regenerable" is a claim that reinstalling gives you back
  what was there, and only a lock file makes that true. Without one, `npm install` re-resolves
  version ranges and can hand you a different dependency tree — which is a change to your project,
  not a regeneration of it. A `node_modules` with no lock file beside it is left alone.
- **A virtual environment needs a manifest.** With no record of what was installed into it, the
  environment is the only copy of its own contents, and removing it destroys information rather than
  freeing space. `pyvenv.cfg` proves the folder is an environment; the manifest proves it can be
  rebuilt. Neither alone is enough.

Nested directories belong to their parent. A `node_modules` inside another one is removed with the
directory that contains it rather than offered as a second row. A vendored crate kept inside an
outer `target` is not something Cargo wrote there, so it is left alone with its own `target`.

### A project you are using now is never offered

This is the part with no equivalent anywhere else in this document. Clearing a cache under a running
tool costs a slower next use. Removing a build directory under a live editor or a build in flight
breaks the work you are doing at that moment, and nothing re-downloads the afternoon.

So before anything is offered, Deguffer asks whether each project is in use, and holds back
the ones that are. It needs no administrator rights to ask. Four signals, each of them positive
evidence rather than a guess, with one cautious exception in the fourth:

- **The tool's own lock file is held open.** Unity writes `Library\UnityLockfile` when the editor
  opens a project and removes it when the editor closes, and Windows will say which process is
  holding it. Whether the file *exists* is not the test — a crashed editor leaves one behind for ever
  — so what is asked is whether anything has it open.
- **A running program lives inside the directory.** An activated virtual environment runs
  `.venv\Scripts\python.exe`, and a Rust binary you started runs out of `target\debug`.
- **A running program is working inside the project.** A build in flight, a terminal sitting in the
  folder, or an editor with the solution open.
- **A running program is working beside a solution that names the project.** Visual Studio's working
  directory is the solution's own folder, and in the usual layout that folder is above each project
  rather than inside it. A terminal at the top of a repository sits in the same kind of place and is
  using none of the projects below it, so the folder alone is not the test: a `.sln` or `.slnx` in it
  has to name the project. The exception: a solution Deguffer cannot read, or a folder it cannot
  list, counts for every project below it, because it could name any of them. This applies to .NET's
  `obj`, the one build directory here whose editor opens its projects from above.

Each of the last three is asked at every path the project is reachable at, so a program working in
`S:\Game` through a `subst` letter or a second mount of the volume is using the project as surely
as one at the path it stands for, and so is a solution opened that way.

A held-back project is listed as something left alone, with what is using it named, so you can close
it and scan again. The same question is asked again when you press Clean, immediately before each
directory is removed, so a project you open or build after the scan keeps its build directory, and the
result says what is using it.

**The Unreal Editor is found by its log.** It works in the engine's folder rather than the
project's, so the three signals after the first do not see it. It does hold its log in the project's
`Saved\Logs` open for the whole session, and Deguffer asks about every log there, so a project the
editor has open is held back like any other. A switch on the editor's command line can move the log
out of the project, so a plan made while an Unreal editor, a commandlet or Unreal Build Tool runs
also says so by name.

Explore refuses the build directories a scan would hold back, for the same reason the scan gives,
including one held back because Deguffer could not tell whether anything is using it. It asks the
scan's question of each build directory in your source folders. Where Explore's own scan listed a
folder, Explore reads the build directories from that listing rather than searching the folder a
second time, so one created after the scan is found by the next scan. Before the first scan, and
for a folder the scan did not list whole, it searches the folder itself.

**It can miss.** Four things it does not see, all of them stated
here because a safeguard whose limits are unwritten gets trusted past them:

- A compiler holding a file deep inside a tree that is neither its own program nor its working
  folder. Nothing can ask that question about a directory without administrator rights.
- **A program running as administrator, or as another user.** Deguffer runs unelevated, and Windows
  will not let it inspect those at all — so a build started from an elevated terminal is invisible.
- **A solution outside every folder you approved.** Deguffer reads nothing outside them, so Visual
  Studio open on such a solution holds back only a project in the solution's own folder.
- A project whose path is longer than 260 characters, for the lock-file signal only. Windows'
  Restart Manager refuses a path that long, so Unity's lockfile cannot be asked about there. That
  project is left alone and the scan says the check could not run, rather than reporting the
  project idle. Other projects are checked as usual.

Where a check cannot run, the scan leaves what it could not check alone and says so — "could not
tell" and "nothing is using it" are different answers, and only the second is permission. Scan
again to include them once the check can run. The age column
beside each row carries the rest of the decision: a project nobody has touched in a year is where the
space actually is.

### What is protected

Everything except the one directory in each row, the caches inside `.vs`, or what Cargo wrote inside
`target`, asserted by name after the deletion runs:

- **The project folder itself** — only the build directory inside it is removed. For `.vs`, the
  solution folder, the `.vs` folder and the folders between it and each cache stay standing.
- **Every file the rebuild reads.** `Assets`, `Packages` and `ProjectSettings` for Unity;
  the .NET project file and `packages.config`; `Cargo.toml`; `package.json` and the lock file; the
  Python manifest; each Python tool's configuration file; `pubspec.yaml` and `pubspec.lock`; the
  `.sln` or `.slnx`. These are what make the directory regenerable, so losing one would falsify the
  whole claim.
- **For Unreal, the `.uproject` descriptor, `Source`, `Content`, `Config` and `Plugins`, and `Saved`
  and `Binaries`.** `Saved` holds the editor's autosaves, which are the only copy of work nobody
  saved, and your editor settings. `Binaries` is compiled output, but on a team an artist often
  receives the compiled game from source control and has no compiler to rebuild it, so on that
  machine it is the only copy. Neither is ever offered.
- **`bin`, for .NET, `src` and `Cargo.lock` for Rust, and `lib` for Dart.** None of them identifies the directory
  being removed; each is named because it is what a rule reaching one level too far would take.
  `bin` in particular looks equivalent to `obj` and is not — it can hold hand-placed native
  dependencies and copied assets that no build reproduces — so it is out of scope entirely.
- **`target` itself, and everything in it that Cargo did not write.** See *Inside `target`, only
  what Cargo wrote*, above.
- **A Godot project's data folder, and everything in it but the two caches**, including
  `export_credentials.cfg`, which holds the project's export passwords and encryption key. See
  [Godot's data folder](#godots-data-folder-two-caches-and-nothing-else).
- **Every directory that was left alone**, whether because it could not be confirmed or because
  something is using it. Those sit in the same trees as the targets, separated only by evidence,
  which is exactly the situation where an over-broad rule takes one with the other.

### What it costs you

| Directory | The next use |
| --- | --- |
| `obj` | The next build regenerates it, so that build is slower. Nothing here is unique. |
| `cache` inside `.nx` | The next Nx run in the workspace runs its tasks again rather than restoring them, so that run is slower. The index, its task history and the rest of `.nx` stay. |
| Caches inside `.vs` | The next time the solution opens, Visual Studio evaluates its projects, runs design-time builds and indexes its files again, and for C++ rebuilds the browsing database and precompiled headers. That open is slower, and Find in Files and IntelliSense can be incomplete until it finishes. |
| `Library` | Unity reimports every asset when you next open the project. On a large one that is tens of minutes, and packages it had downloaded are fetched again. |
| `Intermediate` | A C++ project's next build compiles its code from the start, and its Visual Studio solution shows the projects as unavailable until you choose **Generate Visual Studio project files** on the `.uproject`. A Blueprint-only project opens as before. |
| `DerivedDataCache` | Unreal compiles the project's shaders again the next time it opens, which on a large project can take tens of minutes. |
| `target` | The next build recompiles the project and every dependency, per profile — minutes to hours on a large workspace, and anything you built and are running from `target` goes with it. Anything else your own scripts keep there stays. |
| `incremental` in a profile | The next build compiles the project's own crates in full once, and is incremental again after that. Compiled dependencies and built programs stay, so nothing is downloaded and no dependency is compiled again. |
| `imported`, `.import` | The Godot editor imports every asset again the next time the project opens. On a large project that takes minutes. |
| `shader_cache` | The Godot editor compiles its shaders again the next time the project opens, so that start is slower. |
| `node_modules` | The project will not build or run until dependencies are installed again. The lock file pins the versions, so what comes back is what was there. |
| `.venv` / `venv` | The environment has to be created again and the install re-run from the manifest. **A manifest only lists what somebody wrote down** — check it covers what you had before removing an environment you still use. |
| `.pytest_cache` | pytest makes it again on its next run. Until a run has finished, `--lf` and `--ff` have no record of what failed, so they run everything. |
| `.mypy_cache`, `.ruff_cache` | The next run checks every file rather than only what changed, so that one run is slower. |
| `.tox`, `.nox` | The next run builds every environment again and installs its dependencies, from the network unless pip's cache still holds them. |
| `.dart_tool` | The package will not build until `pub get` resolves its dependencies again, which Flutter and the Dart tools do by themselves on the next build. The lock file pins the versions. Flutter's next build then compiles from the start. |

Where a package manager's own cache still holds the downloads, most of this is offline. Clearing that
cache in the same run is what makes it a download — so a run that takes both the npm cache and a
`node_modules` needs the network afterwards.

### Why `obj`, Visual Studio's caches, Rust's incremental caches and three Python caches are Tier 1, and the others Tier 2

Tier 1 means the tool re-creates it on demand and you lose only time. That is `obj`: a missing one
makes the next build slower and nothing else. The caches in a `.vs` folder are the same: Visual
Studio rebuilds each of them by itself the next time the solution opens. pytest's, mypy's and ruff's caches are the same: each
tool records them as it runs and makes them again on the next run, and what goes is one slower run,
and for pytest the record of which tests failed last. Rust's incremental caches are the same: Cargo
keeps incremental state only for the workspace's own crates, never for a dependency from a
registry, so what goes is one full compile of your own code. On one measured project's debug
profile it was 1.67 GB of 3.86 GB.

The three Python caches are researched, written from each tool's source on a machine where none of
them had been run, so their rows are not pre-selected: see *Some rows are researched rather than
observed* at the top of this page. `obj`, the `.vs` caches and Rust's incremental caches were observed, and are. Of the Tier 2
rows, tox's and nox's environments and the two Unreal folders are researched too.

The others cost more than a slower next use, and §3's definition of Tier 2 — "re-created, but
only by re-downloading gigabytes or re-indexing for minutes" — is met by each of them differently:

- **Unity** is the re-indexing case exactly. Nothing in `Library` is anyone's only copy; all of it is
  built from `Assets`, `Packages` and `ProjectSettings`, which is why every Unity `.gitignore`
  excludes it. What makes it Tier 2 is the reimport, plus the packages in `Library\PackageCache` that
  are fetched again.
- **Unreal's `Intermediate` and `DerivedDataCache`** are the same two cases in one project: a
  C++ recompile, and a shader compile. They are separate rows because they cost different things,
  and a row that took both would state one price for two.
- **Rust `target`** is Tier 2 rather than the Tier 1 it might look like, and the reason is worth
  being clear about: restoring it is not a slower build, it *is* the build. Every dependency is
  compiled from source, per profile and per feature set, which is where the five to twenty gigabytes
  came from. That is the same argument that puts vcpkg's binary cache in Tier 2 — a cache whose
  entries are recovered by compiling rather than by downloading — and it applies here with more
  force, because there is no cache to fall back on.
- **`node_modules`, a virtual environment, `.tox` and `.nox`** are the ordinary Tier 2 shape: a
  download, and a project that does not run until it finishes. tox and nox hold virtual
  environments, one for each test configuration.
- **`.dart_tool`** is a resolution and a compile: `pub get` runs again, and Flutter rebuilds what it
  kept there.

None of them is pre-selected, and each needs an acknowledgement before it runs.

### Godot's data folder: two caches, and nothing else

A Godot 4 project keeps its project data in `.godot` beside `project.godot`, or in `godot` where the
project turns `application/config/use_hidden_project_data_directory` off. Godot's documentation
calls it "project cache data", but the editor also keeps `export_credentials.cfg` there, holding
the script encryption key and every export option marked secret, such as a keystore password.
Beside it are the editor's state for the project, the C# build output and caches the editor
rewrites, and an add-on can keep anything it likes there. So the folder is never offered, and only
two children inside it are:

- **`imported`**, Tier 2, where every file is named `<asset>-<md5>.<extension>` with the `.md5`
  record the importer writes beside each asset's products. The editor imports the assets again by
  itself, which on a large project takes minutes.
- **`shader_cache`**, Tier 1, where every file is a shader variant at
  `<shader>\<sha256>\<sha1>[.<api>].cache`. The editor compiles them again on the next start.

Each is its own row, so the shader cache can be taken alone. One file in any other shape leaves that
cache alone, and the scan names it. A Godot 3 project kept the same import cache as the whole of its
data folder, `.import`, which is offered whole on a row of its own.

**The folder's name is read from `project.godot`, never guessed.** `config_version` says which
engine wrote the file, and the setting above says whether the name starts with a dot. A
`project.binary`, an `override.cfg` that names the setting, or a feature-tag variant of it, such as
`.windows`, could change the answer, so a project with one is left alone. A settings-override file
the project names inside it is read the same way. One kept outside the project, in `user://`,
cannot be read from the project, and is the one case where the name rests on `project.godot` alone.
The content rules above then decide what is offered. Git is asked as well, and a data folder holding
a tracked file is left alone.

**An open editor is found by where it works.** The Godot editor holds nothing open in the data
folder, so a delete would not fail on a lock: it would leave the editor's resources pointing at
files that are gone. But the editor changes its working directory to the project it opens, whether
it is given `--path` or a `project.godot`, and the project manager and the editor's own game runs
both pass `--path`. So the check in *A project you are using now is never offered*, above, holds a
project back while an editor has it open, and no list of the editor's versioned program names is
needed.

### Not reached: `dist` and Dart's `build`

Both are per-project directories that look like obvious candidates and are not offered.

**`dist` has no evidence to go on.** It is produced by a build script on some projects and curated by
hand on others, and nothing inside it or beside it tells the two apart. The name is the only signal,
and §5.2 says an unrecognised thing stays in Tier 4.

**A Dart or Flutter `build` has the same problem, one step further along.** A `pubspec.yaml` and a
`.dart_tool` beside it prove a Dart package is there and that `pub get` has run — both facts about
the *parent*, neither about the directory. The toolchain does not always create a top-level `build`,
so a folder of that name beside a package can be somebody's own, and unlike Unity's `Library` there
is nothing inside it that only the toolchain writes: `.last_build_id` appears in some `build`
directories and not others, which was checked against real projects rather than assumed. Every other
directory here is recognised by something written inside it, or by a parent whose identity implies
the child. This one would be recognised by its name and its neighbours alone.

Visual Studio's `.vs` folder was once listed here as well. It is now offered in part, and the
next section says which part.

### Visual Studio's `.vs` folder: the caches, and nothing else

**`.vs` is not the small, disposable folder it appears to be, so it is never removed whole.**
Measured across 42 of them on one workstation (569 MB), the caches were about 165 MB, and
Copilot's snapshots of files alone were 253 MB, beside Copilot conversations, solution options and
window layouts. Those are yours. The rest is caches Visual Studio rebuilds by itself, and only those are offered, one step per
cache, named with its solution.

| Cache | Where it sits | What must be inside it |
| --- | --- | --- |
| Project evaluation cache | `.vs\ProjectEvaluation` | Only `<name>.projects`, `.metadata` and `.strings` files, each with a format version |
| Find in Files index | `.vs\<solution>\FileContentIndex` | At least one `<guid>.vsidx`, an optional `read.lock`, and an optional `merges` folder holding only `.vsidx` files |
| Design-time build cache | `.vs\<solution>\DesignTimeBuild` | Only `.dtbcache.v<n>` |
| C++ precompiled header cache | `.vs\<solution>\v<N>\ipch` | One `AutoPCH` folder of folders holding only `.ipch` files |
| C++ browsing database | `.vs\<solution>\v<N>\Browse.VC.db` | An SQLite database, with no `-journal`, `-wal` or `-shm` beside it |
| C++ solution database | `.vs\<solution>\v<N>\Solution.VC.db` | The same |

- **A solution beside it is required.** `<solution>` is the name of a `.sln` beside the `.vs`
  folder without its extension, or of a `.slnx` with it, as Visual Studio names them. A folder named
  for a solution that is no longer there, as renaming one leaves behind, is left alone whole. `v<N>`
  is the folder of one Visual Studio version, from `v14` (2015) to `v18` (2026). An unknown version
  is left alone.
- **No Microsoft page names these folders.** Microsoft documents what each one does instead: the
  design-time build cache, the project evaluation cache, the Find in Files index, and the C++
  browsing database and automatic precompiled headers. So the names and file shapes above are what
  was observed. A folder of the right name holding anything else is left alone.
- **Everything else in `.vs` stays, and is checked after the clean:** `CopilotSnapshots`,
  `copilot-chat`, `CopilotIndices`, Live Unit Testing's `lut`, IIS Express's `config`, `.suo` and
  `.wsuo`, `DocumentLayout.json`, `fileList.bin`, `TestStore`, the `Server` folder, and anything
  Deguffer does not recognise. A `.vs` folder that git tracks a file in is left alone whole.
- **A solution that is open is left alone whole.** Visual Studio works in the solution's folder,
  and `DevHub.exe` holds the Find in Files index open, so Deguffer asks both: whether a program is
  working there, and whether anything holds a file the caches are recognised by.
- **Where the C++ caches use the *Fallback Location*,** they are in your temporary folder, and the
  Windows temporary folders row reaches them there.

---

## Git LFS old file versions

**Tier 2 — costly to rebuild.** Not pre-selected.

| | |
| --- | --- |
| **Location** | `.git\lfs\objects` in each Git repository inside a folder listed in **Settings → Where Deguffer looks**, and each submodule's store in `.git\modules\<name>\lfs\objects` |
| **Method** | `git lfs prune --verify-remote`, offered from what `git lfs prune --dry-run --verbose` names |
| **Typical size** | In a game, art or machine-learning repository, often larger than the checkout itself |

### What it is

Git LFS keeps large files outside a repository's history, and keeps a local copy of every version of
each one it has downloaded. Switching branches, pulling and checking out older commits all add
versions, and nothing removes them on its own.

### What Deguffer does

It looks in the same source folders as [Per-project build output](#per-project-build-output), and
nowhere else, for repositories that keep a Git LFS store. Each repository is a separate item, and
so is each submodule, because a submodule keeps a store of its own that pruning the repository does
not reach. A linked worktree shares its repository's store, so it is pruned once, with the
repository.

For each one it runs Git LFS's own prune as a dry run, which names every file it would remove, and
measures those files. Prune keeps every file that the last commit of each worktree uses, that the
repository's staged changes use, that a stash uses, that a commit you have not pushed uses, or that a
recent commit or branch uses.
The repository's `lfs.fetchrecentrefsdays`, `lfs.fetchrecentcommitsdays` and `lfs.pruneoffsetdays`
settings say how recent. Deguffer does not decide which versions go. Git LFS does.

The clean runs prune with `--verify-remote` and `lfs.pruneverifyunreachablealways=true`. Before Git LFS removes anything, it asks the
repository's server whether it still has every file it would remove. If one is missing there, or the
server does not answer, nothing is removed from that repository. This includes a file that no commit names any
more, such as one from a commit you amended before pushing, or from changes that a rebase or a merge has put
aside until it ends. Git LFS is told never to ask you to
sign in, so a server that needs you to sign in leaves the repository as it was. Prune also removes
Git LFS's own unfinished downloads that are more than an hour old, at the preview and at the clean.

Git is told which repository, which checkout and which store to act on, by full path, so nothing is
left for it to work out when it runs. A cancelled prune is stopped: it removes one file at a time,
so stopping it leaves fewer old versions and no damaged store.

**These are not offered:**

- A folder named `.git` that holds no `HEAD` file, because it is not a Git repository.
- A repository whose `lfs.storage` setting keeps its files somewhere else, or whose store is reached
  through a link. Several repositories can share one store that way, and Git LFS's own manual says
  not to prune a shared store.
- A submodule whose configuration does not say where it is checked out, or whose checkout is gone.
- A repository whose remote is a folder or a drive rather than a server, or that has no remote. Git
  LFS does not ask a folder whether it still holds a file, so a version that was never pushed, such
  as one a commit you amended before pushing held, could be removed with no copy anywhere else.
- A repository that a program is working in, such as an editor, a terminal or Git itself, also where it
  works in a linked worktree. Prune
  takes no lock, and a file Git is adding at that moment could be removed. Deguffer asks again
  immediately before prune runs. It also reads the settings and the address of the remote again then.
- A repository whose own settings name a program for Git or Git LFS to run when it compares files,
  signs in or asks the server: `core.sshCommand`, `core.askPass`, a credential helper, a transfer
  agent or its arguments, a Git LFS extension, or a filter other than Git LFS's own. The same settings in your own
  Git configuration do not matter. If you trust the program, and the
  remote is a server, run `git lfs prune --verify-remote --verify-unreachable` in the repository
  yourself. Do not leave out the second option. Without it, Git LFS can remove the only copy of a file.
- A repository with another Git repository in it that its `.gitmodules` file does not name, or whose
  `.gitmodules` file is not in the checkout. Git would follow the settings of that other repository.
- A repository whose remote has a quotation mark, a backslash or a control character in its name,
  because Deguffer cannot give that name to Git safely.
- A repository Git will not read, such as one another account owns, until you allow it with Git's
  `safe.directory` setting.
- Every repository, where Git LFS is older than version 3.8.1. Earlier versions can run a program that
  a repository names. Update Git LFS, and then scan again.
- Every repository, where Git LFS is not installed, or where its dry run fails or does not list
  every file it counts.
- A repository where Git LFS would remove a file that is staged and not committed. Git LFS does not see
  a file that is staged in a linked worktree only, and its stored copy can be the only one. Deguffer
  asks Git what is staged in every worktree, at the preview and again immediately before prune runs.
  Commit the file, and then scan again.
- A repository where a file is in conflict, in the checkout or in a linked worktree. Git LFS does not
  see the versions of that file. Resolve the conflict, and then scan again.
- A repository with a linked worktree that Git does not list, because the file that says where it is went
  missing, or whose record is on a drive that is not connected. Git LFS cannot tell which files that worktree needs.

Deguffer reads only folder names inside a `.git` folder, to find the stores and the worktrees, and the
file that says where each worktree is. Nothing inside one is
ever deleted by path, and the source search never goes inside one.

### What is protected

The repository's checkout and its `.git` folder, and in it `HEAD`, `config`, `objects`, `refs`,
`index` and `packed-refs`. Git LFS's `lfs` folder and its `objects` folder are protected too, because
prune removes files from the store and never the store. Every repository and store that was not
offered is protected as well. Deguffer checks after the clean that all of these are still there.

### What it costs you

Checking out an older commit, or a branch that is no longer recent, downloads the large files it
needs from the repository's server again. On a slow connection, or for a large repository, that is a
long wait. The files your checkout uses stay, so nothing changes until then.

### Why Tier 2, not Tier 1

Getting a removed version back is a download from the repository's server, and it depends on the
server still holding it. So it is offered and never ticked on your behalf.

---

## Recycle Bin

**Tier 3 — permanent.** Offered, **never pre-selected**, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | `$Recycle.Bin` at the root of every fixed drive Deguffer can read |
| **Method** | Delete this account's own bin inside each one |
| **Typical size** | Whatever you have deleted and not yet purged. 3.6 GB across two drives was measured on one workstation, with the system drive holding nothing at all |

### What it is

Every drive keeps its own Recycle Bin. Deleting a file on `D:` fills `D:`'s bin, not `C:`'s, and
the bin on each drive holds those files at full size until something empties it.

**This is why the space is easy to miss.** Emptying the Recycle Bin from the desktop clears every
drive at once, but tools that go looking for the folder almost always look on the system drive
alone — where, on a machine whose work lives elsewhere, there is frequently nothing to find.

Inside a drive's `$Recycle.Bin` is one folder per Windows account, named after that account's
security identifier: a string like `S-1-5-21-…` that identifies exactly one person on exactly one
machine. Your deleted files are in yours, another user's are in theirs, and Windows itself keeps
one under `S-1-5-18`.

### What Deguffer does

It takes **your own** bin from each fixed drive, one row per drive, and it does not touch the
`$Recycle.Bin` folder that contains them. Your own folder is left standing and empty when Windows
does the emptying, and re-created on your next delete when Deguffer does it directly. Either way the
bin keeps working exactly as it did.

Each row carries the date that bin last changed, because that is what the decision turns on. A
drive you last deleted something on eight months ago is a different proposition from one you were
clearing out this morning, and the two are indistinguishable by size.

Drives that are not fixed are left out entirely. A network drive has no Recycle Bin — Windows
deletes across one outright — so a `$RECYCLE.BIN` sitting on a share belongs to the server's users
rather than to you. Removable media can be swapped between the scan and the clean, which would
put a plan you approved for one disk in front of another. A fixed drive with nothing in it to read,
which is unusual but possible, is skipped as well. A fixed drive Windows will not let Deguffer read
is not skipped in silence: the preview names it, says its Recycle Bin was not looked at, and the row
reads "Could not be read" rather than "Already clear".

**Windows has a command for this, and Deguffer uses it.** §5.1 says to prefer a tool's own eviction
command, and `SHEmptyRecycleBin` is one: it empties the bin on a drive you name. Asking Windows
rather than deleting the files means Windows knows the bin changed, so a Recycle Bin window you
already had open, the desktop icon and anything else watching all agree with the disk straight away.

The scan is unaffected. The call takes a *drive*, and Deguffer's plan still names the exact
folder on each drive, how large it is and when you last used it, and still checks afterwards that
everything it promised to keep is still there. Those are two different paths, and only the second is
what you are shown.

**The reason to doubt it was §5.2, and it was measured rather than assumed.** A command that names a
drive and no account looks, from its shape alone, like exactly the too-broad rule that section
refuses. On a scratch drive carrying this account's bin, a second account's bin beside it, and a
folder that was not an account identifier at all, the call removed this account's entries and left
all three of the others exactly as they were. That test ran with administrator rights, which is the
case worth stating: a token that may delete anything did not widen what Windows chose to delete.
Deguffer still asserts the survivors on every run, so the answer is proved again each time rather
than resting on that one measurement.

**It is slower than deleting the files, which is why the other route is still here.** Against a bin
holding 1,000 deleted files the call took between 4 and 6 seconds where removing the same files took
under a fifth of a second; at 3,000 files the two were 60 seconds and under a second. The gap widens
the more the bin holds, so it is worst on the bin most worth emptying. **Empty Recycle Bins without
Windows**, on the Settings page, takes the fast side instead and gives up the notification, so a
Recycle Bin window left open may keep showing the old contents until you refresh it. That is a stale
picture rather than a stale deletion. The same folder is emptied either way, and other accounts'
bins are untouched by both.

**Leaving recently changed files alone always uses the direct route.** Windows empties a bin whole
and offers no way to hold anything back, so a plan made under that setting removes the files itself
whatever the setting above says, and tells you it is doing so.

### What is protected

The `$Recycle.Bin` folder on each drive, and **every account folder inside it that is not yours**.
Both are asserted to have survived the run.

That protection is the whole of the design here. The folder Deguffer removes and the folders it
must not touch are siblings under one parent, identical in every respect except the identifier they
carry — so a rule that was even slightly too broad would take another person's deleted files with
yours. Deguffer matches your identifier exactly, treats everything else as untouchable, and tells
you what it is leaving behind.

**Elevated as another account, it empties nothing.** A standard user who types an administrator's
credentials into the elevation prompt, and Windows' administrator protection, both give the
elevated Deguffer another account's identity, and `SHEmptyRecycleBin` empties the bin of whoever
calls it. "Your own bin" would then be that account's, and yours would look like another person's.
So while the account Deguffer runs as is not the one signed in to Windows, this row offers no bin
at all, says whose account it is running as, and proves both accounts' bins standing after every
clean. Open Deguffer without elevating to empty your own.

**If Deguffer cannot establish which account it is running as, it offers nothing at all.** With no
identifier to match, every bin on the machine belongs to somebody it cannot name, and guessing is
not available.

It also refuses to delete through a link. If a drive's `$Recycle.Bin` has been redirected
elsewhere, that drive is skipped and the reason is stated.

### What it costs you

**Everything in those bins stops being restorable.** The files are not moved anywhere: they are
removed, and no undo exists at any level. Anything you deleted meaning to think again about is gone
at that point.

Nothing else changes. Deleting a file afterwards still sends it to the Recycle Bin, and restoring
that file still works.

### Why Tier 3

The contents of a Recycle Bin are, by definition, files you deleted and can still get back. That is
recoverable user data, which is §3's Tier 3 exactly — and it is the one place where the "cache
costume" the tier model was built for is not even a disguise. The folder is full of things whose
only remaining purpose is to be restorable.

So it is never pre-selected, and it is the first location in Deguffer whose confirmation says the
loss is permanent rather than costly. Switch *Type a name to delete user data* on and it asks you to
type the name out as well.

---

## Windows File History

**Tier 3 — permanent, researched.** Offered, **never pre-selected**, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | The drive File History is set to save to, under `FileHistory\<account>\<machine>\Data` |
| **Method** | Run Windows' own `FhManagew.exe -cleanup <days>`, from `System32` and never from `PATH`. Nothing on the drive is ever deleted by Deguffer |
| **Typical size** | Whatever has accumulated. File History's shipped retention is *never delete*, so these targets routinely reach tens of gigabytes |

### What it is

File History saves a copy of every file in your protected folders each time it changes, onto a
drive you chose. Each copy is a **version**: what that file looked like at one moment. Going back
to how a document was three months ago is what the feature exists for.

**Its default retention is "never delete".** Windows' own `FH_RETENTION_TYPES` documents
`FH_RETENTION_DISABLED` as the default — "previous versions are never deleted from the backup
target" — so the drive fills up because that is what it was configured to do, not because anything
went wrong. That is why a File History drive is frequently the largest thing on a machine that
nothing else accounts for.

File History is **not** a deprecated feature. It appears on neither Microsoft's deprecated-features
nor removed-features list. Its configuration *API* is deprecated, which is a different thing, and
Backup and Restore (Windows 7) is a different feature again.

### What Deguffer does

It runs the command Microsoft ships for exactly this job:

```
FhManagew.exe -cleanup <days> -quiet
```

**Deguffer deletes nothing on the backup drive itself, and that is the whole design.** The command
is documented to remove a version only when *both* of two conditions hold:

- the version is older than the age given, **and**
- the file is no longer in the protection scope, **or** a newer version of it is already on the
  drive.

The second condition is what guarantees the last remaining copy of a file you are still protecting
survives. **That guarantee belongs to the command**, and no rule Deguffer could write about folders
would reproduce it. §5.2 rules out the folders independently: the layout of a File History target
is documented nowhere by Microsoft, so every folder inside it is unrecognised and therefore Tier 4.

**How the drive is found.** Windows uses exactly one backup target at a time, and a machine that has
changed drives keeps a complete, stale `FileHistory` folder on the old one. Deguffer reads the File
History settings in your own profile to learn which drive is in use, rather than trimming whichever
folder it finds first. If those settings name no drive it can reach, the row says so and offers
nothing. It does not guess.

**The age is yours to set.** *Keep File History versions for*, on the Settings page, defaults to
**365 days** — which is `FH_RETENTION_AGE`'s own documented default, so an untouched install asks
Windows for what it would have done had a retention policy been switched on. The minimum is 1 day,
and that is a safety floor rather than a tidy number: `-cleanup 0` keeps only the newest version of
files *currently in the protection scope*, which silently discards every version of everything you
have since moved, renamed or deleted. Deguffer will not ask for it.

### About the size shown

**It is a ceiling, not a forecast, and the row says "~".** `FhManagew.exe` reports nothing
before it runs, so there is no way to ask Windows what a cleanup would free. What Deguffer shows
instead is its own measurement of the *first* of the two conditions above: this machine's saved
versions older than the age you set. The second condition can only take away from that, never add to
it, so the real reclaim is usually smaller — Windows keeps the newest copy of every file it is still
protecting, however old that copy is. Nothing else on the drive is counted.

The figure that is not a forecast is the one measured afterwards. Deguffer measures that same folder
before and after the command and reports the difference.

**A drive holding nothing old enough reads as "Nothing old enough", never "Already clear".** Those
are different claims, and only one of them would be true of a full drive whose versions are all
recent.

### What is protected

These are named on every plan, and the run checks afterwards that each is still there:

- **Every other account's File History.** A backup drive is routinely shared, and another person's
  history sits beside yours under a folder named for their account.
- **Your own File History of every other machine.** One drive holds one folder per machine you back
  up, and this run covers only the machine it is running on.
- **The catalogue**, in `Configuration` beside `Data`. It is what makes the saved versions
  restorable. Removing it would leave every version on the drive, intact and unreachable, and no
  comparison of sizes would show that had happened.
- **Your File History settings** in your own profile, which record what is protected and where it is
  saved.

Everything else on the drive is untouched as well — a File History target is very often an ordinary
external disk with the rest of your files on it — but Deguffer names the folders above rather than
the whole drive, so those are the ones the check covers.

**What the check proves, exactly.** The command is Windows' own, so what it reaches is Windows'
decision rather than Deguffer's, and §5.6 is the answer to that. After the run, each folder above
must still be there, and each one that held something must still hold something somewhere inside
it: a file, a link, or a folder Deguffer is not allowed to open. A cleanup that removed another
account's backup is reported as a failure, and so is one that left the folders standing and took
everything out of them. The folders that lead down to this machine's saved versions are the
exception to the second half, because Windows was sent there: they may end the run holding nothing
when every version in them was old enough to go.

**What it cannot prove.** A cleanup that trimmed another account's old versions the way it trims
yours would leave that account's newest versions and its catalogue behind. The folder still holds
files, so the check passes. Only a comparison of sizes could see it, and the size of a folder
Deguffer does not own changes between a scan and a clean for ordinary reasons.

The emptied-in-place half also depends on what your account may read. A folder Deguffer is not
allowed to open is never recorded as holding anything, so emptying it is never reported. A folder
inside it that Deguffer may not open counts as something still there, however much went from around
it. Both only ever keep an alarm from being raised: neither can report a failure that did not
happen.

### What it costs you

**Older versions of your files stop existing.** A version is a snapshot of a file as it was, so
nothing can regenerate one — the state it captured exists nowhere else once it goes. If you might
want to go back to how a document was before the cut-off date, do not clean this.

What does not change: File History keeps running exactly as before, the newest copy of everything it
protects stays on the drive, and the files on your own machine are untouched.

### Why Tier 3, and not Tier 2

Tier 2 means regenerable at a cost — re-downloaded, or rebuilt. **A superseded version of a file is
not regenerable at any cost.** No command, download or rebuild recreates the way a spreadsheet
looked in March. That test settles it, and it is why this is offered but never selected for you, and
why its confirmation says the loss is permanent rather than costly.

---

## Crash dumps and error reports

**Tier 3 — permanent.** Offered, **never pre-selected**, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | `%LOCALAPPDATA%\CrashDumps`, `ReportArchive` and `ReportQueue` under both `%LOCALAPPDATA%\Microsoft\Windows\WER` and `%PROGRAMDATA%\Microsoft\Windows\WER`, `%LOCALAPPDATA%\Microsoft\Windows\TaskManager\LiveKernelDumps`, `C:\Windows\LiveKernelReports`, `C:\Windows\Minidump`, and `C:\Windows\MEMORY.DMP`, plus wherever this machine's crash settings send dumps instead |
| **Method** | Delete each of those nine, one row each, and each dump in a place the settings name, one file at a time |
| **Typical size** | Usually tens of megabytes. `MEMORY.DMP` is the exception: on a machine set to write a complete dump it is the size of your installed memory, so one stop error leaves 32 or 64 GB behind |

### What it is

When a program crashes, Windows writes down what it was doing at the time. There are three kinds
here and they come from different places:

- **`CrashDumps`** in your own profile holds dumps of ordinary applications that stopped working.
- **`WER`** — Windows Error Reporting — holds the reports Windows prepares to send to Microsoft.
  `ReportQueue` is what has not been sent yet, and `ReportArchive` is the record of what has. There
  is one pair for the whole machine and one in your own profile.
- **`TaskManager\LiveKernelDumps`** in your own profile holds the live kernel memory dumps somebody
  asked Task Manager for, from its *Create live kernel memory dump file* command. Microsoft gives
  this as where they go by default.
- **`Minidump`, `LiveKernelReports` and `MEMORY.DMP`** are the kernel's own. A minidump is written
  for each blue screen; a live kernel report is written when a driver was reset without stopping the
  machine; and `MEMORY.DMP` is the full dump from the most recent stop error.

### What Deguffer does

It removes the nine locations above, one row each, so you can clear the application dumps and keep
the kernel ones — or the reverse.

**Windows can be told to write dumps somewhere else, and Deguffer reads where.** Four settings move
them: `DumpFile` and `MinidumpDir` under `HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\CrashControl`
move the kernel's full dump and its minidumps, `LiveKernelReportsPath` in that key's
`LiveKernelReports` subkey moves live kernel reports, and `DumpFolder` under
`HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps` moves application
dumps, for every application or, in a key named after one, for that application alone. Moving the
full dump to another drive is common when the system drive is small. Each moved place is named in
the plan, whatever was found there.

A moved folder is never offered as a folder, because it can be any folder: a drive root, Documents,
anywhere. Deguffer offers only the files directly inside it that are named `*.dmp` and start the way
a crash dump starts, each one by name, and everything else there stays. The file `DumpFile` names is
offered by that name on the same test. Live kernel reports go one level deeper: Windows writes each
small one into a folder named after the component that asked for it, so Deguffer also offers the
dumps directly inside a folder named `NDIS`, `PDCRevocation`, `PoW32kWatchdog`, `USBHUB3` or
`WATCHDOG` there, the five Microsoft names, and never looks into a folder of any other name. Deguffer
does not look into a moved folder at all where it is
a drive root, one of your own folders, or another folder other rows remove things from, and it does
not look through a link. A full kernel dump can be read only by an administrator, so without the
**Elevate** button a moved one is named and left alone rather than offered on its name.

**`C:\Windows` itself is never listed and never touched.** This is the strictest rule in Deguffer,
and it works differently from every other location in this document. Elsewhere Deguffer looks inside
a folder and decides what each thing in it is. Here it does not look inside at all: it holds a list
of exact paths, and nothing else under the Windows directory is reachable, whatever it is called.
`WinSxS` and `Windows\Installer` — the two large folders Deguffer never deletes from by path, and the two
that break Windows if you get them wrong — are named as things that must still be there when the run
finishes, and Deguffer checks that they are.

**Most of it needs administrator rights.** Only the folders in your own profile are yours to clear.
Deguffer shows the rest either way, tells you which they are, and leaves them unticked until you
restart it as administrator with the **Elevate** button. It does not hide them, because a folder you
are never told about is one you can never decide about.

Each row carries the date something last wrote to it. For `MEMORY.DMP` that date is the moment the
machine stopped.

### What is protected

`C:\Windows`, `%PROGRAMDATA%`, your profile's local application data, and everything Deguffer never
named — which is everything else in those folders. A folder the crash settings move dumps to is
protected the same way: the folder and everything in it that is not a dump directly inside it. `WinSxS`, `Windows\Installer` and
`%PROGRAMDATA%\Package Cache` are checked explicitly afterwards.

Deguffer also refuses to delete through a link, at any level. If one of these folders, or any folder
on the way down to it, has been redirected elsewhere, it removes nothing there and says so.

### What it costs you

**The record of every crash on this list stops existing.** If you are in the middle of a bug report,
or somebody has asked you for a dump, this is the copy — nothing re-creates it, and no undo exists at
any level.

Nothing that is running is affected, and Windows keeps writing new dumps exactly as before.

### Why Tier 3

A crash dump is a record of something that already happened, and the crash will not happen again to
order. That is the whole of the argument. Tier 1 means "whatever produced it makes it again on
demand, so nothing is lost", and nothing here meets that: what Windows re-creates is the *next*
dump, never the ones you removed.

It is worth being blunt about this because the obvious reading is the other one. These folders are
full of files nobody has looked at, in a location that sounds like scratch space, and every disk
cleaner treats them as disposable. They usually are. But "usually disposable" and "regenerable" are
not the same claim, and the tier model exists to keep them apart.

---

## Windows servicing logs

**Tier 3 — permanent.** Offered, **never pre-selected**, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | `C:\Windows\Logs\CBS`, `C:\Windows\Logs\WindowsUpdate`, `C:\Windows\Panther`, and `C:\Windows\System32\LogFiles\WMI\RtBackup`; and the logs a reset leaves in `C:\$SysReset\Logs`, `C:\$SysReset\OldOSLogs` and `C:\Windows\Logs\PBR` |
| **Method** | Delete each of the first four, one row each. The reset logs are one row, cleared by Windows' own *System recovery log files* cleanup |
| **Typical size** | 64 MB was measured on one workstation. Machines with a long update history are regularly reported in the gigabytes |

### What it is

The trail Windows leaves while maintaining itself.

| Folder | What wrote it |
| --- | --- |
| `Logs\CBS` | Component servicing — what Windows added, removed or repaired. `sfc /scannow` writes here too |
| `Logs\WindowsUpdate` | Windows Update's own trace files |
| `Panther` | Setup logs, from the original installation and from every in-place upgrade since |
| `System32\LogFiles\WMI\RtBackup` | Backup trace files for the event sessions the WMI service runs |
| `$SysReset\Logs`, `$SysReset\OldOSLogs`, `Logs\PBR` | Reset this PC, and the recovery environment's reset and refresh |

### What Deguffer does

It removes the first four, one row each. The reset logs are different, because Windows has a
cleanup of its own for them: Disk Cleanup's *System recovery log files*. Its registration names no
folder, but the handler behind it names these three, so Deguffer asks Windows to run that cleanup
rather than deleting them itself (§5.1). Where Windows does not offer that cleanup, the reset logs
are left where they are. `C:\Windows`, `C:\Windows\Logs` and the three folders above
`RtBackup` are all left standing — Deguffer takes the folder it named, never the one holding it, and
it never lists the Windows directory to find out what else is in there. The rule and the protections
are the same ones described under **Crash dumps and error reports** above.

All four need administrator rights, so on an ordinary run every row is shown, sized, and left
unticked with the reason on it.

**Windows holds some of these files open, and that is normal.** The WMI service keeps its current
trace files locked, and the servicing stack keeps whatever log it is writing. Anything held open is
left exactly where it is, so reclaiming less than the size shown is the expected result here rather
than a failure.

### What is protected

The Windows directory, every folder passed through on the way down, `WinSxS` and
`Windows\Installer` — all of those are named in the plan and checked after the run. For the reset
logs, so are `C:\$SysReset` itself and what Windows keeps at the top of the drive: see
[Previous Windows installation](#previous-windows-installation) below.

Everything else in there is protected differently, and the difference is worth knowing: it is never
reached, rather than reached and then spared. Deguffer holds a list of exact paths and never asks
what else is in the folder, so a folder it does not name is not something it decided to keep — it is
something it never looked at.

### What it costs you

**You lose the history of what this machine has already done to itself.** The next update writes a
fresh log, so nothing stops working — but if an update failed and you wanted to find out why, the
answer was in these files.

That is the case worth pausing on. Each row shows when something last wrote to it, taken from the
newest file inside rather than the folder's own date, so a log being written right now reads as
minutes old rather than months.

### Why Tier 3, and not Tier 1

The same reasoning as the crash dumps, and it is the less obvious of the two. Every guide on the
internet treats these as free space, and most of the time they are. But a log is a record of an
operation that has finished, the operation does not run again on request, and what Windows re-creates
is the next log rather than the ones that went. That is Tier 3's definition and not Tier 1's, so
Deguffer offers them without ticking them, and confirms them as every Tier 3 row is: by default
with a dialog that says the loss is permanent.

---

## Delivery Optimization cache

**Tier 1 — rebuilds itself.** Offered and pre-selected.

| | |
| --- | --- |
| **Location** | Wherever Windows keeps it, ordinarily `C:\Windows\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization`; older Windows builds used `C:\Windows\SoftwareDistribution\DeliveryOptimization`, and a policy can move it to another drive |
| **Method** | `Delete-DeliveryOptimizationCache -Force`, Windows' own command, sized by the `CacheSizeBytes` Delivery Optimization reports through WMI (`MSFT_DOCurrentStatus`) |
| **Typical size** | Nothing at all on a machine set to download from Microsoft only; up to a fifth of the free space on the drive where peer sharing is on |

### What it is

Delivery Optimization is the download service behind Windows Update and the Microsoft Store. It keeps
a copy of what it downloads, so it can pass updates and apps on to other PCs on your network, or on
the internet if that is switched on, instead of each of them downloading the same files again.

Windows looks after the size itself. By default it keeps a file for three days and lets the whole
cache grow to a fifth of the free space on the drive, and it clears the cache as space runs short. On
a machine set to download from Microsoft only, it keeps nothing to share at all.

### What Deguffer does

It asks Windows how much the cache holds, and offers to clear it only when that figure is more than
nothing. The cache is in a profile your account cannot look inside, so Windows' own figure is the
only one there is, and it is exact. A zero is Windows saying the cache is empty, and the row says
*Already clear*. Where Windows will not answer, Deguffer offers nothing rather than guessing.

To clear it, Deguffer runs Windows' own `Delete-DeliveryOptimizationCache` and never deletes a file
itself. After the run it asks Windows for the figure again, and reports the difference as what was
freed.

**`-IncludePinnedFiles` is never used.** A pinned file is one Delivery Optimization was told to keep,
and Deguffer does not overrule that. Such a file stays, so the clean can free a little less than the
figure shown.

### What is protected

`C:\Windows\SoftwareDistribution`, Windows Update's own folder, and the `DataStore` inside it, which
holds the history of the updates installed on this machine. The command reaches neither. Deguffer
asserts after the run that both are still there and have not been emptied. Because the command acts
inside `C:\Windows`, the run asserts the same of `C:\Windows\WinSxS` and `C:\Windows\Installer`,
which nothing may remove by hand.

Delivery Optimization's own folder must still be there after the run too, although what is inside it
is the command's to clear. Windows lets only an administrator look at that folder, so on an ordinary
scan the row says that the run cannot confirm it.

### What it costs you

If Windows needs an update or an app it had kept here, it downloads it again from Microsoft. Other
PCs on your network that would have fetched it from this one download it themselves instead. Nothing
on this machine stops working, and Windows starts filling the cache again with the next download.

### Why Tier 1

Everything in it is a copy of something Windows downloaded and will download again on demand, and it
is kept for other machines rather than for this one. Clearing it costs at most a download that may
never be needed, and nothing is lost.

---

## Previous Windows installation

**Tier 2 — costly to rebuild.** Offered, **not pre-selected**.

| | |
| --- | --- |
| **Location** | `C:\Windows.old`, `C:\$Windows.~BT`, and `C:\$Windows.~WS` with `C:\ESD\Windows` and `C:\ESD\Download` |
| **Method** | Windows' own Disk Cleanup handlers — *Previous Installations*, *Temporary Setup Files* and *Windows ESD installation files* — one row each |
| **Typical size** | `Windows.old` is an entire Windows installation: tens of gigabytes is normal. The other two range from almost nothing to several gigabytes |

### What it is

Upgrading Windows moves the previous installation aside into `Windows.old`, so the upgrade can be
undone from Settings, and leaves Setup's working folder (`$Windows.~BT`) and the installation files
it downloaded (`$Windows.~WS` and `ESD`) beside it. Windows keeps all of it for the *uninstall
window*, ten days after the upgrade unless that has been changed, and then removes it by itself.
Sometimes it does not, and then it stays until somebody notices.

### What Deguffer does

It asks Windows to run its own cleanup for each of them, the same one Disk Cleanup's *Clean up
system files* runs. It never deletes these folders itself. Windows registers the previous-installation
cleanup to remove the uninstall record as well, which is what Settings offers to go back from, and a
folder deleted by hand would leave that record behind, naming something that is gone.

Immediately before Windows removes them, Deguffer looks inside the folders once more, while Windows
works out how much they hold. An Outlook data file, a file changed since the preview that your
recent-files setting would keep, a subfolder Windows will not let Deguffer look inside, or an update
that has started since, and Windows is told to remove nothing.

A folder is offered only when all of these are true:

- **The upgrade can no longer be undone.** The folder is older than the uninstall window, which
  Deguffer reads from the machine rather than assuming ten days. `Windows.old` is dated by its own
  timestamps, which the upgrade set, so moving files out of the old profile inside it does not
  restart the wait. Setup's working folders and the installation files are dated by the newest of
  the folder and what is directly inside it, because a write there is Setup at work. Until then the
  row says how many days are left.
- **No update is unfinished.** No restart is owed for an update, neither the servicing stack nor
  Windows Setup is running, and no restart is due to move a file inside the folder. While any of
  that is true the row reads *Update in progress*. Windows also starts the servicing stack for
  Deguffer's own component store analysis, and keeps it running for minutes afterwards. That stack
  does not hold the row back: the clean waits for it to stop, for up to ten minutes, before Windows
  is asked. It waits in the same way for a stack that started while an earlier row of the same clean ran
  Disk Cleanup, `pnputil` or System Restore, and holds the row if anything else is running by then.
- **Windows' own cleanup says it has something to clear there.** Deguffer asks it first, the way
  Disk Cleanup does, and a folder it does not count as its own is left standing. Windows answers
  that question only for a program running as administrator, so until Deguffer is elevated the row
  is shown as needing it.

Running the cleanup needs administrator rights. An Outlook data file inside any of these folders
stops the row: Windows clears the folder whole and cannot be told to leave one file.

### What is protected

The top of the drive is never listed. Deguffer holds a list of exact names, so a folder you keep
there is never a candidate. What Windows keeps there — `Windows`, `Program Files`,
`Program Files (x86)`, `ProgramData`, `Users`, `Recovery` and `$Recycle.Bin` — is named in the plan
and checked after the run, and so is the `ESD` folder.

### What it costs you

**You can no longer go back to the previous version of Windows**, and anything an upgrade left
behind in the previous installation goes with it. If a file from before the upgrade is missing,
look in `Windows.old\Users` first. Windows describes the downloaded installation files as needed to
reset this PC, so a reset afterwards needs Windows downloaded again or installation media. Windows
itself keeps working exactly as it is.

### Why Tier 2

Nothing here comes back except by upgrading again, and what you pay is a named capability — going
back, and resetting from local files — rather than a slower next use. That is Tier 2's shape. It is
not Tier 3, because none of it is a record of something you did.

---

## Files discarded by a Windows upgrade

**Tier 3 — permanent.** Offered, **never pre-selected**, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | `C:\$WINDOWS.~Q`, `C:\$INPLACE.~TR` and `C:\$Windows.~LS` |
| **Method** | Windows' own Disk Cleanup handler, *Upgrade Discarded Files*, one row for all three |
| **Typical size** | Not yet measured: none of the three was on the machine the survey measured |

### What it is

When Windows upgrades, it keeps a copy of any file it did not move to the new version and did not
recognise as part of Windows. That is Windows' own description, given by the cleanup it registers for
these folders, and it goes on: "If you are sure that no user's personal files are missing after the
upgrade, you can delete these files." Microsoft documents nothing else about them. The three names
are the ones that cleanup's registration lists, in the `SetupDirectories` value under
`HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Upgrade Discarded Files`.

### What Deguffer does

It asks Windows to run that cleanup, the one Disk Cleanup's *Clean up system files* lists as *Files
discarded by Windows upgrade*, and never deletes the folders itself. It is offered on exactly the
terms of the [previous Windows installation](#previous-windows-installation), through the same Windows
component: only once the upgrade can no longer be undone, never while an update is unfinished, and
only where Windows' own cleanup says it has something to clear. Its folders are dated by the newest
of each folder and what is directly inside it, because what they hold may be your only copy. The uninstall window is also the time
to notice that something of yours did not come across. Running it needs administrator rights.

### What is protected

The top of the drive is never listed, and what Windows keeps there is named in the plan and checked
after the run, as for the previous installation. `Windows.old` is a different row, and this one never
names it.

### What it costs you

**Every file the upgrade set aside is gone for good**, including any of your own among them. Before
removing these, check that nothing of yours has been missing since the upgrade, and look in these
folders if something has.

### Why Tier 3

By Windows' own description, what is kept here is whatever the upgrade could not place, which is the
part of an upgrade most likely to be somebody's own files, and the copy here may be the only one.
Nothing re-creates it. The previous installation is Tier 2 because what it costs is a capability,
going back. This costs whatever the files were, and that is Tier 3's definition.

---

## Leftover Windows update folders

**Tier 2 — costly to rebuild.** Offered, **not pre-selected**.

| | |
| --- | --- |
| **Location** | `C:\$WinREAgent` and `C:\$GetCurrent` |
| **Method** | Delete each of the two, whole or not at all, one row each |
| **Typical size** | `$WinREAgent` measured 1.7 GB on one workstation, left by the most recent cumulative update. `$GetCurrent` is usually small |

### What it is

- **`$WinREAgent`** is where an update stages its work on the recovery environment: a new recovery
  image, a backup of the old one, and the state it would roll back to.
- **`$GetCurrent`** is the update assistant's working folder: its logs and the files it downloaded.

Neither is cleared afterwards.

### This one is Deguffer's judgement, not Microsoft's

**Microsoft documents neither folder, and no Windows cleanup names either of them.** Every disk
cleaner deletes them, and nothing first-party says that is safe. So Deguffer offers them on narrow
terms, and the row says that the judgement is Deguffer's own:

- **Nothing inside has been created or written for 30 days.** Whether the update that wrote the
  rollback state has finished cannot be asked of Windows without administrator rights, so age stands
  in for it. The copy on the audited machine was nine days old, and this keeps exactly that back.
- **No update is unfinished**, on the same three tests as the previous installation above.
- **Each folder goes whole or not at all.** A rollback manifest means nothing without the image it
  restores, so a folder with anything recent inside it is held back whole rather than having its
  older half removed. The clean looks again before removing it: a file written since the preview, a
  subfolder Windows will not let Deguffer look inside, or an update that has started since, and
  nothing in the folder is removed.

Removing them needs administrator rights.

### What is protected

The same as the previous installation above: the top of the drive is never listed, and what Windows
keeps there is checked after the run.

### What it costs you

The files the last update staged for the recovery environment, and the rollback state beside them,
are gone, as are the update assistant's logs and downloads. Windows creates the folders again the
next time it needs them.

### Why Tier 2, and why `$SysReset` is not here

The folders come back only when Windows next services itself, which is Tier 2's shape. `$SysReset`
is the third member of the family, but Windows does have a cleanup for its logs, so it is cleared
through that and listed under [Windows servicing logs](#windows-servicing-logs) with the other logs.

---

## Superseded driver packages

**Tier 2 — costly to rebuild.** Offered, **not pre-selected**.

| | |
| --- | --- |
| **Location** | Older package folders in `C:\Windows\System32\DriverStore\FileRepository` |
| **Method** | Windows' own Disk Cleanup handler, *Device driver packages*, as one row. Where Windows cannot load it, `pnputil /delete-driver` for each older package |
| **Typical size** | 94 older packages held 1.06 GB of a 6.5 GB store on one workstation, most of it Intel graphics, wireless and Bluetooth drivers |

### What it is

Windows keeps a copy of every driver package it installs in its driver store, so it can set a device
up again without asking for the driver. When a newer version of a driver arrives, nothing removes the
older copy. A machine that has taken several graphics, wireless or chipset driver updates keeps one
folder for each version: one Bluetooth driver was found 26 times.

### What Deguffer does

It asks Windows to run its own *Device driver packages* cleanup, the one Disk Cleanup's *Clean up
system files* runs. That cleanup is Microsoft's own code deciding which older packages are no
longer needed, which is a better authority than any comparison Deguffer can make.

Deguffer lists the third-party packages with `pnputil`, which works without administrator rights,
and treats two packages as versions of one driver where the INF's name, its provider, its device
class and any extension it provides all match. Everything but the newest version is what the row
counts. Windows' cleanup then decides for itself, so it may remove a little more or less than the
figure.

Where Windows cannot load its cleanup, Deguffer removes each older package with `pnputil
/delete-driver`, one row part for each, and never with `/force` or `/uninstall`. Without `/force`,
`pnputil` refuses to remove a package a device is using. `/uninstall` would take the driver away
from the devices using it.

Nothing is offered:

- **while an update is unfinished**: while a restart is owed for an update, or the servicing stack
  or Windows Setup is running, because Windows Update installs drivers too. The servicing stack
  Deguffer's own component store analysis started, or one that started while an earlier step of the
  clean ran, is waited out instead, as for the previous installation above. A restart due to move a file inside a package's folder also stops its removal
  when the clean reaches it, on either route.
- **for a package a device is using**, whatever its age.
- **where your recent-files setting would keep any of it**, when Windows' cleanup does the work,
  because it takes every older package at once and cannot be told to leave one. Where `pnputil`
  does the work instead, the row says that your recent-files setting does not protect anything from
  it, as it does for every tool Deguffer asks to clear its own files.

Removing a package needs administrator rights.

### What is protected

`FileRepository` itself is never a target. The run checks afterwards that the store, the newest
version of each driver, every package a device is using and every driver that is part of Windows
are still there, and so are `C:\Windows\WinSxS` and `C:\Windows\Installer`, which nothing may
remove by hand. Where `pnputil` does the work, every other third-party package is checked as well,
and immediately before each removal Deguffer asks Windows again whether the package's name still
belongs to the folder it planned to remove. Windows gives a freed name to the next package it
stages, so a name that has changed hands stops that removal.

### What it costs you

Windows can no longer roll a device back to an older version of its driver, or install one from the
copy it kept. A device that needs an older driver again gets it from the manufacturer or Windows
Update.

### Why Tier 2

Getting an older driver back means a download, and at worst a device that needs its driver before
the network works. Nothing here is a record of something you did, so it is not Tier 3.

---

## Superseded Windows components

**Tier 2 — costly to rebuild.** Offered, **not pre-selected**.

| | |
| --- | --- |
| **Location** | The component store, `C:\Windows\WinSxS` |
| **Method** | `DISM /Online /Cleanup-Image /StartComponentCleanup`, run as administrator. Nothing is deleted by path |
| **Typical size** | One workstation's store was reported by Explorer as 23.36 GB, of which DISM counted 21.33 GB as its actual size, 8.35 GB of that shared with Windows and 12.98 GB as superseded components and switched-off features |

### What it is

Windows keeps every version of every system component it has installed in its component store, so it
can turn a feature on without a download and roll an update back. It removes the older versions
itself, about 30 days after each update and only while the machine is idle, so the store can hold
several gigabytes of them at once.

Explorer reports the store as far larger than it is. Most of its files are hard links: a second name
for a file that is also in `System32`, not a second copy of it. Microsoft's own worked example is a
store Explorer reported as 4.98 GB carrying 507 MB of real overhead.

### What Deguffer does

It runs Windows' own cleanup, DISM's `/StartComponentCleanup`, and never deletes anything from the
store. Microsoft warns that deleting from it "may severely damage your system so that your PC might
not boot and make it impossible to update".

The row's figure comes from DISM's own `/AnalyzeComponentStore`, which counts the shared files once.
It is the store's overhead as Microsoft does the arithmetic, *Backups and Disabled Features* plus
*Cache and Temporary Data*, and it is the most a cleanup could free, so the row says "up to". The cleanup never removes the
payload of a feature that is switched off, so it usually frees less. What the clean freed is DISM's
actual size immediately before the command less its actual size afterwards, so the result is
Windows' own measurement rather than the estimate. The row shows DISM's whole analysis: the size
Explorer reports, the part shared with Windows, the actual size, the number of reclaimable packages
and when Windows last cleaned the store.

It is DISM run directly, not Windows' scheduled `StartComponentCleanup` task. The task waits 30 days
after each update and stops after an hour, so a run through it can free nothing without saying so.
DISM has no time limit, and the cleanup can take many minutes. Once it starts it runs to the end,
even if Deguffer stops waiting for it.

Nothing is offered:

- **while DISM still analyses the store.** The analysis can take a minute or more, so the other rows can
  be cleaned meanwhile, and this row says that Windows is still analysing. A clean or another scan that
  starts first stops the analysis, and Deguffer then asks again. Where the analysis stopped and
  nothing asked again, the row says that it was not examined.
- **without administrator rights.** DISM analyses and cleans the store only for an administrator, so
  an unelevated scan says so, and a scan as administrator is what lets Deguffer ask.
- **while an update is unfinished**: while a restart is owed for an update, or the servicing stack
  or Windows Setup is running. It is asked when the scan plans the row and again when the clean
  reaches it. Windows starts the servicing stack for Deguffer's own analysis too, and keeps it
  running for minutes, so a servicing stack started during one of Deguffer's own DISM calls does not
  count. A stack that started while an earlier row of the same clean ran Disk Cleanup, `pnputil` or
  System Restore may be an update's, so the clean waits for it to stop, for up to ten minutes. The previous installation's test for a restart due to move a file inside its folder
  does not apply, because this row removes nothing by path.
- **where Windows reports that the store does not need cleaning**, which is DISM's own verdict.
- **where the cleanup has nothing left to do.** DISM can go on recommending a cleanup that keeps every
  byte. On Windows 11 24H2, which Windows services with checkpoint cumulative updates, the analysis
  counts the checkpoint update and the feature payloads beside it as reclaimable, and the cleanup keeps
  them: the servicing log says the store "matches last scavenge cookie, skipping scavenge". So after a
  cleanup that ran to its end, Deguffer records DISM's figures for the store it left, in
  `%LOCALAPPDATA%\Deguffer\component-store.json`. While a later analysis reads the same figures, the
  row is clear and says why. Any change to the store, such as an update installed, offers it again.
  The record holds DISM's six figures and nothing else, and a record that cannot be read is no record.

### What is protected

No path is ever a target. The run checks afterwards that the store itself, Windows' record of its
installed updates in `C:\Windows\servicing\Packages`, and `System32`, which shares most of the
store's files, are all still there and not emptied, and so is `C:\Windows\Installer`. Every other
row that reaches into `C:\Windows`, whether it deletes by path or by Windows' own command, asserts
`WinSxS` and `Installer` as folders that must survive.

### What it costs you

Windows removes the older versions of its components now rather than 30 days after each update, so
it can no longer roll those components back. Every installed update can still be uninstalled.

### Why Tier 2

The older versions come back only with the updates that bring them, and Windows removes them itself
in time. Nothing is lost that Windows needs to run or to uninstall an update.

---

## Windows update uninstall data

**Tier 3 — permanent loss.** Offered, **never pre-selected**, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | The component store, `C:\Windows\WinSxS` |
| **Method** | `DISM /Online /Cleanup-Image /StartComponentCleanup /ResetBase`, run as administrator. Nothing is deleted by path |
| **Typical size** | The same analysis as *Superseded Windows components* above |

### What it is

Besides the older versions the ordinary cleanup removes, Windows keeps what it needs to uninstall each
update it has installed. `/ResetBase` removes every superseded version of every component, and with
it that ability.

### What Deguffer does

Everything the *Superseded Windows components* row does, with `/ResetBase` added, and as a row of its
own rather than a switch on that one. Microsoft's warning is that "all existing update packages can't
be uninstalled after this command is completed, but this won't block the uninstallation of future
update packages". That cost is permanent, so it is a decision separate from the cleanup: a row of its own, never
pre-selected, and confirmed as every Tier 3 row is.

Both rows can be chosen in one clean. Each asks DISM for the store's size immediately before and after
its own command, so a gigabyte the first frees is not counted again by the second.

A reset that ran to its end settles both rows, because it removes everything the cleanup removes. A
cleanup settles only its own row, and the reset is still offered. The preview's
totals count the store's overhead once, however many of the two rows are chosen.

### What is protected

The same as *Superseded Windows components* above.

### What it costs you

**No update installed so far can be uninstalled afterwards**, from Settings or anywhere else. An update
that turns out to cause a problem can then only be undone by resetting or reinstalling Windows.
Updates installed later can still be uninstalled.

### Why Tier 3

Nothing you made is deleted, but what goes cannot be had back, which is what Tier 3 exists to say.
The confirmation states the loss without calling it user data.

---

## Older restore points

**Tier 3 — permanent loss.** Offered, **never pre-selected**, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | Shadow copies in each protected drive's `System Volume Information`, which no folder shows |
| **Method** | System Restore's own `SRRemoveRestorePoint`, one restore point at a time, run as administrator. Nothing is deleted by path, and no shadow copy is ever named |
| **Typical size** | Up to System Protection's limit, a share of each protected drive. One reported case had it set to 20% of the drive |

### What it is

Windows makes a restore point before updates, driver installations and some program installations,
so System Restore can return Windows to how it was. Each restore point is kept as a shadow copy of the
drive. They grow until System Protection's limit, and Windows then removes the oldest. None of this
appears in any folder, so on a drive that looks full for no reason it is often the answer.

### What Deguffer does

It asks System Restore to remove every restore point except the newest, one at a time, which is the
shape Disk Cleanup's *System Restore and Shadow Copies* clean-up takes. The plan names each restore
point, by its description and date, and the run removes those and no others. A restore point made
after the scan stays. Whatever restore point is newest when the clean runs also stays, so the machine
keeps one way back even if the one the scan kept has gone since.

It is not Disk Cleanup's own button, which nothing outside Disk Cleanup can run, and whose own text
says it also removes file shadow copies and older backup images. It is not `vssadmin delete shadows`
either. That command names shadow copies, and Windows does not say which shadow copies belong to which
restore point, so choosing which to delete would be a guess about another program's data.

The figure is all the space Windows' shadow copies take, as Windows states it, and the row says "up
to". It includes the restore point that stays and any shadow copy another program made, and Windows
gives no figure for a single restore point, so the clean frees less. What the clean freed is Windows'
own figure immediately before and after it.

Nothing is offered:

- **without administrator rights.** Windows lists restore points and shadow copies only for an
  administrator, so an unelevated scan says so, and a scan as administrator lets Deguffer ask.
- **where Windows would not list its shadow copies or state their storage.** Without them the clean
  could not check afterwards that other programs' shadow copies survived.
- **where there is only one restore point**, because the newest is never offered.
- **where point-in-time restore records a snapshot, or its record cannot be read.** See below.

### Point-in-time restore

Windows 11 24H2 and later can keep a shadow copy of the whole system drive every day for three days,
as *point-in-time restore*, in the same storage as restore points and under the same limit. Its
snapshots hold the whole system, your files included, and from Windows' recovery environment they are
the only way back to the last few days. Windows does not say which shadow copies are point-in-time
restore's, or whether System Restore lists them as restore points, and they pass every test that rules
a shadow copy out as a restore point's. So where the feature records a snapshot, the clean could not
prove afterwards that they survived, or be sure the restore point it keeps is System Restore's newest,
and nothing is offered. The row says why.

Deguffer reads what point-in-time restore records of its snapshots from
`HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\Recovery\PITR\Snapshots`, the key its own
library and log name. Whether the feature is on cannot be read there, because a setting nobody changed
is not recorded, so the row goes by the snapshots instead. A record Windows would not show stops the
row as a snapshot would.

### What is protected

The run checks afterwards, by asking Windows again, that the newest restore point is still listed,
that every shadow copy that cannot be a restore point's is still listed, and that System Protection's
limit on each drive is what it was. Where Windows has point-in-time restore, which sets the same limit
from its own maximum usage, a changed limit is reported as unverified rather than as a failure,
because the change may be that feature's rather than the clean's. A snapshot point-in-time restore
records after the preview stops the clean before it removes anything, and one recorded during the
clean is reported as unverified. A shadow copy is ruled out as a restore point's when another
provider made it, when it is not client-accessible, or when it was made without writers, because only
Windows' own provider makes the kind System Restore keeps.

Nothing can rule a shadow copy *in*. On some editions of Windows a shadow copy that holds a restore
point also holds earlier versions of files, or a Windows backup, and it goes with the restore point.

### What it costs you

**Windows can no longer be returned to any of the removed restore points.** The newest stays, so
System Restore can still undo whatever changed since it was made, and Windows goes on making new ones
as before.

### Why not lower the limit instead

Lowering System Protection's limit is how Windows keeps less space for restore points in future, and
it is a setting rather than a removal. Deguffer does not change settings on your behalf (see
[Why not Disk Cleanup or Storage Sense](#why-not-disk-cleanup-or-storage-sense)), so the row names the
limit on each drive and leaves it to you: Control Panel, System, System Protection, Configure. Where
Windows has point-in-time restore, its maximum usage in Settings, System, Recovery is the same limit,
and the row names that too.

### Why Tier 3

Nothing you made is deleted, but a way back that is removed cannot be had back, which is what Tier 3
exists to say.

---

## Other accounts' profiles

**Tier 3 — permanent loss.** Offered, **never pre-selected**, one profile at a time, and confirmed as
every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the loss is permanent.

| | |
| --- | --- |
| **Location** | Each profile folder Windows lists under `ProfileList`, ordinarily `C:\Users\<name>` |
| **Method** | Windows' own `DeleteProfileW`, one profile at a time, run as administrator. Windows removes the folder its list records and the profile's entry together. Deguffer never deletes the folder by path |
| **Typical size** | Whatever the account kept: from a few hundred megabytes for an account that signed in once, to many gigabytes for a former user's documents and mail |

### What it is

Windows makes a profile for every account that signs in: a folder holding its documents, desktop,
downloads, pictures and settings, and an entry in its list of profiles. Deleting an account does not
always remove them, and on a machine more than one person used, the profiles of deleted accounts,
former members of staff and test accounts stay behind. Nothing else in Deguffer names them, and a
size picture shows only large folders under `Users`.

### What Deguffer does

It lists every other account's profile with its size, when Windows last loaded or unloaded it,
whether its account still exists, and whether something is using it. Each profile it does not offer
says why. It offers a profile only where the account is a local account of this PC, Windows says no
such account exists, and nothing else stands in the way. It then asks Windows to remove that profile
with its own profile removal.

It never offers:

- **the account Deguffer runs as**, or a folder that holds or is inside its profile;
- **a profile in use**, or one Windows did not say is not in use;
- **a domain or work account's profile.** Away from its domain, a live domain account fails to
  resolve exactly as a deleted one does, so this PC cannot prove it is gone. Only Microsoft Entra can
  say a Microsoft Entra account is gone;
- **an account Windows did not answer about**, whatever the reason;
- **a folder Windows does not keep profiles in**, the Default or Public profile, a folder that holds
  or is inside another profile's folder, a folder that is a link, or a folder that is already gone;
- **a profile Windows keeps a second, `.bak` entry for**, because nothing documents what Windows'
  removal does with it;
- **a profile holding an Outlook data file or a virtual machine's registered storage**, because
  Windows removes a profile whole and Deguffer never removes either. The run looks for Outlook data
  files again immediately before the removal.

Immediately before each removal, the run asks Windows again and judges the profile on the same rules,
so an account made again, or a profile loaded, since the preview stays.

Windows lets only an administrator look inside another account's profile or remove one, so a scan
without administrator rights lists the profiles and offers to scan as administrator.

### What is protected

The run checks afterwards, by asking Windows again, that the removed profile is gone from Windows'
list and from the disk, and that every other profile, the one Deguffer runs as included, is still
listed with the same folder and that the folder is still there. The folder Windows keeps profiles in
is checked too.

### What it costs you

**Everything the account kept in its profile is gone for good**: documents, pictures, desktop,
downloads, mail and settings. Nothing brings it back. Copy anything you want to keep out of the folder
first.

### Why Tier 3

A profile is a person's own files and settings, which is what Tier 3 exists to protect, so it is never
lower than Tier 3 and is never pre-selected.

### Privacy

A profile's folder is often a person's name. Deguffer shows it on screen and writes it to no log, and a
clean report it produces replaces every account's profile folder Windows lists with `<user>`, wherever
the profiles are kept.

---

## Windows temporary folders

**Tier 2 — costly to rebuild.** Offered, **not pre-selected**, and it needs an extra
acknowledgement before it runs.

| | |
| --- | --- |
| **Location** | This account's own temporary folder, ordinarily `%LOCALAPPDATA%\Temp`, plus `C:\Windows\Temp` |
| **Method** | Empty each folder in place, taking only what nothing has touched for seven days — a setting, and 0 means no age limit |
| **Typical size** | 5.4 GB across the two on one workstation. It grows without limit, so a machine that has never been cleaned holds more |

### What it is

Where every program on the machine puts something it means to throw away. Installers unpack their
payload here, compilers write intermediate output, browsers spool downloads, test runners build
scratch trees. Each of them is supposed to clear up afterwards. A great many never do, usually
because they were killed, crashed, or simply never had the code.

There are two of these folders and they belong to different people:

| Folder | Who writes it |
| --- | --- |
| `%LOCALAPPDATA%\Temp` | Everything running as you |
| `C:\Windows\Temp` | Windows itself, and the services running under system accounts |

**The account's folder can be moved, and Deguffer follows it rather than assuming.** `%TMP%` and
`%TEMP%` are separate settings that are allowed to disagree, and Windows hands a program the first
of the two that is set — so a machine configured that way has a second temporary folder that
ordinary tools never look at. Deguffer resolves both, and the default location as well, and offers
each distinct folder once.

### What Deguffer does

It empties each folder and leaves the folder itself. That is not a nicety: every program on the
machine expects `%TEMP%` to exist, and Windows does not put it back once it is gone, so a profile
whose temporary folder had been deleted would start failing installers for a reason nobody would
connect to a disk cleaner.

Two rules decide what comes out, and both of them hold back more than a plain "empty it" would.

- **Nothing touched in the last seven days.** A temporary folder holds live working files among
  abandoned ones and they look identical — same folder, same kind of name, often the same size.
  Age is the only thing that separates them. Seven days is the interval Windows' own Disk Cleanup
  and Storage Sense apply to these two folders, so an untouched Deguffer offers what the machine
  would have removed on its own rather than inventing a threshold of its own.

  **You can change it, and 0 means no age limit at all.** Settings has *Only offer temporary files
  older than*. Raising it is uneventful. Setting it to 0 is the one value on that page that removes
  a safety rule rather than adjusting one: everything in both folders is then offered however
  recently it was written, including the file a program wrote a second ago and still expects to
  find. The two protections below it survive — Windows will not release a file something holds
  open, and an entry a running program is working in is left alone whatever the setting says — but
  neither covers the program that wrote a file, closed it, and wants it back, which is precisely
  what the age filter was for. The row says so on a warning whenever 0 is in force.
- **Nothing a running program is working in.** Before it plans anything, Deguffer reads the process
  table once and asks which entries of each folder something is running from or working inside. Any
  entry that answers is left alone whatever its age, is named on its row so you can see what is
  holding it, and is checked afterwards to prove it is still there. This catches the case the age
  filter cannot: a program that has been running for a month, working in a scratch directory whose
  files are all older than the cut-off. The question is asked again when you press Clean, immediately
  before each folder is emptied, so an entry a program took up after the scan is left alone too.

**An entry a tool's own row offers is left to that row.** Where Deguffer knows what wrote an entry
of a temporary folder — Node's compile cache, a Roslyn session, VS Code's downloaded update, NuGet's
scratch folder, Visual Studio's symbol cache — the row for that tool offers it, under that tool's rules, and this row leaves it
out and says which rows have it. So each entry is counted once, and an entry that row would keep is
not taken here for being a week old, such as a Roslyn session still in use. That
holds however the tool names the entry, through a `subst` letter or a second mount of the volume
included. See
[Tool caches in temporary folders](#tool-caches-in-temporary-folders) and the three sections after it.

**Work that was never saved is never offered, however old it is.** Some programs keep a document
here until you save it somewhere else, and that copy is the only one:

| Entry | What wrote it |
| --- | --- |
| A folder named `.arduinoIDE-unsaved` followed by random characters | Arduino IDE 2, for every sketch made with *File > New*. It offers the sketch again at its next start |
| `krita-<process>-<document>-autosave.kra`, or the same name starting with `.` | Krita, autosaving an image that was never saved. It offers the file back at its next start, and a crash leaves it here |
| `quit.blend`, and `<process>_autosave.blend` or `<file>_<process>_autosave.blend` | Blender, for *File › Recover › Last Session* and *File › Recover › Auto Save* |
| The `Highlights` folder | NVIDIA Highlights, in GeForce Experience and the NVIDIA app. It keeps every clip it captures in a folder per game until you save the ones you want to the Gallery, and removes the oldest itself under the limit you set |

Neither rule above protects one: it may be a week old, and its program may be closed. So this row
recognises these entries by name and never offers them, with the age limit at 0 too. They are named
on the row, refused in Explore, and checked after every clean to prove they are still there. The
clean looks again before it empties each folder, so work begun after the scan is kept as well. No
row offers them: Deguffer cannot tell an abandoned experiment from a week of work. Krita's `.kra~`
backups are copies of a saved image, so they are ordinary temporary files. A Highlights folder moved
out of the temporary folder is not this row's to touch. One moved to another name inside it is not
recognised, because where NVIDIA records the choice is not known.

The size shown already has all of those taken out of it, so the number the scan reports is what the
clean will actually take — with the one exception described next.

**A file Windows will not release is left where it is, and the next scan stops offering it.**
Two kinds of refusal reach a temporary folder. A program that still has a file open releases it
when the program closes. Windows can also refuse for reasons no amount of waiting changes: an access
rule, or security software guarding a folder. On one workstation, something below the access rules
— most likely security software protecting browser data — refused every file in the browser
profiles that automated test runs had left in `%TEMP%`: nearly two thousand folders and 5.9 GB. It
refused an administrator too.

Deguffer cannot know about a refusal before it has tried, so the first scan offers those files.
The clean then reports what it could not take, with its size and which kind of refusal it was, and
records where it happened. Every later scan asks Windows again about those places only, leaves
out whatever is still refused, and says so on the row; a row with nothing else to offer reads
*Refused by Windows* rather than *Already clear*. If the refusal lifts, the next scan offers the
files again, and every clean tries them again.

One refusal stays invisible to a scan: a running program's own files. Windows lets Deguffer
open a running executable, or a library a running program has loaded, as though it could delete
it, and refuses only the deletion itself. The clean reports those files as refused, and the scan
goes on offering them until the program exits.

This is not specific to temporary folders. Every location Deguffer empties or deletes itself
behaves the same way.

**These rows show no date, deliberately.** Every other row states when its location was last written
to, which is how you tell a project built this morning from one abandoned last year. A temporary
folder is written to by everything on the machine, so its answer is always "moments ago" — beside an
offer that excludes everything newer than the cut-off, which is the opposite of what the row does. A
date that cannot be made to mean anything is left off rather than shown, because a date is what
invites you to delete something.

`C:\Windows\Temp` needs administrator rights. On an ordinary run it is shown, sized, and left
unticked with that reason on it.

### What is refused

A temporary folder is the one location Deguffer is *told* about rather than knowing, because
`%TEMP%` is an environment variable anything on the machine may have written. Four settings are
declined outright, with the reason shown on the row:

- One pointing at the root of a drive, a share or a volume mounted at a folder, where emptying it
  would take the whole volume.
- One that *contains* a directory Windows is built out of — the profile, either program directory,
  the Windows directory, or the machine-wide application data.
- **One Deguffer does not recognise as a temporary folder at all.** This is the rule that does the
  work. Neither `C:\Users\<user>\Documents` nor `C:\Windows\System32` holds anything structural, so
  the test above passes them both — and a row labelled "Temporary files" would then delete every
  file in them older than a week. What Deguffer recognises is a folder called `Temp` or `Tmp`, or
  one sitting directly inside one: the default location, a `D:\Temp` you chose, and the numbered
  per-session folders a Remote Desktop host hands out. A scratch folder called something else is
  left alone and says so. That is deliberate rather than a limitation — Deguffer will not empty a
  folder on the strength of a setting alone.
- **One that nests with a folder already being offered.** Two temporary folders where one sits
  inside the other is the pairing that destroys a live `%TEMP%`: emptying the outer one deletes the
  inner folder rather than clearing it, and Windows does not put it back. A Remote Desktop session
  host produces exactly that by default, so the folder your programs actually resolve to is the one
  kept.

Every refusal here is asked of every path the folder is reachable at, not only the one the setting
names, and so are the folder inside `C:\Windows\Temp` that is left to that folder's own step and two
settings naming one folder, which is offered once. A `subst` letter for the profile or a second mount
of its volume reaches the same folders, so `S:\Documents\Temp` is refused as surely as the path it
stands for, and `S:\AppData\Local\Temp` is found inside the temporary folder it is in however that
one is named.

A temporary folder that turns out to be a link to somewhere else is declined too, on the rule that
applies everywhere in Deguffer: it does not delete through a link, because what is on the far side
was never classified.

`C:\Windows\Temp` is declared before any of your account's settings are read, so a `%TEMP%`
pointing into it is offered once, with the administrator rights it needs, rather than twice.

### What is protected

Both folders themselves, the folder holding each of them, every entry a running program is using,
every entry holding work that was never saved (an Arduino IDE sketch, Krita's autosave of a
never-saved image, Blender's `quit.blend` and autosaves, and the NVIDIA `Highlights` folder), and —
for `C:\Windows\Temp` — the Windows directory, `WinSxS` and `Windows\Installer`. All of them
are named in the plan and checked after the run.

The check on a spared entry is stronger than "is it still there". An over-broad rule here would
leave every folder standing and empty one it promised not to, which no test of existence can see, so
Deguffer records whether each spared entry held anything before the run and reports it as a failure
if it is standing empty afterwards.

### What it costs you

Almost always nothing, at the default. Everything offered was abandoned more than a week ago by a
program that has finished with it, and nothing is running out of it.

The exception is a program that treats a temporary folder as storage rather than as scratch and
still expects to find something there — an installer keeping resume state between reboots, a crash
reporter holding a report you have not sent. That is rare and it is bad practice, but it happens,
and it is the reason this is not Tier 1.

**At an age limit of 0 the cost is a different one**, and it is worth stating separately rather than
as a footnote to the paragraph above: what you lose is whatever any program on the machine was
part-way through. The age filter is the only thing that distinguishes that from rubbish, so with it
switched off there is nothing left to make the distinction with.

### Why Tier 2, and not Tier 1

Tier 1 promises that nothing is lost, because whatever produced the content re-creates it on demand.
Nothing re-creates a temporary file. It is what a program left behind, and the program has gone.

What makes this safe to offer is the age filter and the live-program check, and neither of those is
a claim that the content is regenerable — they are a claim that it is *abandoned*, which is a
different and weaker thing. The practical difference between the two tiers is whether the row is
ticked before you have read it, and on the folder the spec calls the classic mistake it should not
be.

### Why not Disk Cleanup or Storage Sense

Windows does ship a route to both folders, and Deguffer does not use it. Selecting Disk Cleanup's
handler means writing settings into your registry on your behalf, and the run then reports nothing
back — no list of what it took, no size, and nothing to check afterwards. Storage Sense is a setting
rather than a command, and switching it on is not Deguffer's to do. If you would rather Windows did
this on a schedule, Storage Sense is the right answer and Settings is where to turn it on.

---

## Tool caches in temporary folders

**Tier 1 — rebuilds itself.** Offered and pre-selected.

| | |
| --- | --- |
| **Location** | Named entries in this account's temporary folders: `node-compile-cache`, `flutter_tools.<number>`, `dart_test.<number>`, `mozilla-temp-files`, and the session folders under `Roslyn` and `VBCSCompiler`. Also the folder `NODE_COMPILE_CACHE` names, where that is set |
| **Method** | Delete what each tool's own name identifies, under the live check that tool allows |
| **Typical size** | About 2 GB on one workstation, most of it Node's compile cache |

### What it is

A temporary folder belongs to nobody, so nothing in it can be attributed by where it sits. On the
workstation this was measured on, a 1.39 GB folder with a random name held Visual Studio's staged
update, and a 7.27 GB one was a running program's live scratch. An age rule on its own would have
offered both. What makes an entry here offerable is a name that only one tool writes, taken from
that tool's own source:

| Entry | What wrote it |
| --- | --- |
| `node-compile-cache` | Node.js, when a program switches on its module compile cache. It has no size limit and nothing ever removes old entries, so it grows with every Node version used. It measured 1.5 GB across about 237,000 files |
| `flutter_tools.<number>` | The Flutter tool, for one run. It removes the folder when it exits, and leaves it when the run is killed |
| `dart_test.<number>` | Dart's test runner, on the same terms |
| `mozilla-temp-files` | Firefox, for media, printing and the clipboard. Firefox deletes the folder itself once it has been idle for a while |
| A 32-character folder under `Roslyn` or `VBCSCompiler` | Roslyn, the compiler behind C# and Visual Basic, for one editing or build session: copies of the analyzers it loaded, so the originals are not locked |

### What Deguffer does

It removes only entries these names identify, and leaves everything else in the temporary folder to
the *Temporary files* row. Each tool gets the live check its own design allows, and none of them
depends on age:

- **Roslyn says which sessions are alive, and Deguffer asks it the same way.** Roslyn holds a mutex
  named after each session folder for as long as the session runs, and when it starts it deletes
  the folders whose mutex has gone. Deguffer removes exactly those folders and no others, so the two
  cannot disagree.
- **A Flutter or Dart test folder is left alone while Dart is running.** Its name is a random number,
  so nothing ties a folder to the run using it. The only safe answer is that no run is going on.
- **Firefox's folder is left alone while Firefox is running**, or Thunderbird, LibreWolf,
  Waterfox, Floorp, Zen, Pale Moon, SeaMonkey or Basilisk, which are built on the same code.
- **Node's cache needs no check.** Node reads a cache file whole when it loads a module and writes new
  entries only when it exits. A file that has gone is a cache miss, and the module is compiled again.

Any recognised folder a running program is working inside is left alone as well, whatever its tool.
Each of these questions is asked again when you press Clean, immediately before each entry is
removed, so a program that starts, or a session that takes its mutex, after the scan keeps what it
uses.

`NODE_COMPILE_CACHE` moves Node's cache anywhere. Where it is set, Deguffer treats that folder as
Node's and removes only the per-version folders Node makes inside it, named for the Node version,
the architecture and a code-cache tag. Anything else in the folder stays, so a setting that points
at the wrong folder costs nothing. A setting that names a drive root, or a folder holding a
temporary folder or one Windows is built out of, is declined outright, and the row says so: other
rows remove things there, and this row would otherwise count each of those removals as a failure.
A setting naming the temporary folder's own `node-compile-cache` through a `subst` letter or a
second mount of the volume adds nothing, and a folder it names inside a temporary folder that way
is still left to this row by the "Temporary files" row.

### What is protected

The temporary folder itself. `Roslyn` and `VBCSCompiler`, their `AnalyzerAssemblyLoader` and
`AnalyzerPathResolver` folders, Roslyn's shared analyzer cache, and anything in them that is not a
session folder. A session that is still open. The folder `NODE_COMPILE_CACHE` names, and everything
in it that is not a per-version folder. Deguffer does not delete through a link, so a junction named
like one of these entries is left alone.

### What it costs you

Nothing is lost. Node compiles the modules it loads again, a little more slowly the first time.
Roslyn copies the analyzers it needs for the next session.

### Why Tier 1

Node's documentation says to clean its cache by removing the directory, and that it is recreated
the next time it is used. A Flutter or test-runner folder belongs to a run that has ended. Firefox
removes its own folder. A Roslyn session's copies are of analyzers that are still where they were
copied from.

### Sources

- [Node.js: module compile cache](https://nodejs.org/api/module.html#module-compile-cache)
- [Flutter tool: the temporary directory it makes for each run](https://github.com/flutter/flutter/blob/master/packages/flutter_tools/lib/src/base/file_system.dart)
- [Firefox: the anonymous temporary files folder](https://github.com/mozilla-firefox/firefox/blob/main/xpcom/io/nsAnonymousTemporaryFile.cpp)
- [Roslyn: shadow copies and the session mutex](https://github.com/dotnet/roslyn/blob/main/src/Compilers/Core/Portable/DiagnosticAnalyzer/ShadowCopyAnalyzerPathResolver.cs)

---

## Installer downloads in temporary folders

**Tier 2 — costly to rebuild.** Offered, **not pre-selected**, and it needs an extra
acknowledgement before it runs.

| | |
| --- | --- |
| **Location** | Named entries in this account's temporary folders: VS Code's updater folder, `DockerDesktopUpdates`, the packages the Visual Studio Installer stages, and Blender's session folders |
| **Method** | Delete what each application's own name identifies, only while that application is not running |
| **Typical size** | 1.9 GB on one workstation, most of it Visual Studio's staged Windows SDK |

### What it is

Applications that update themselves download the new installer into the temporary folder and keep
it there:

| Entry | What wrote it |
| --- | --- |
| `vscode-stable-user-x64` and the other forms of that name | VS Code's updater: the downloaded installer, and the files it uses to apply an update when VS Code restarts |
| `DockerDesktopUpdates` | Docker Desktop's updater, when it downloads updates in the background |
| The packages in the Visual Studio Installer's staging folder | The Visual Studio Installer. It downloads packages into a randomly named folder and keeps them for the next install or update |
| `blender_<letter><five digits>` | Blender, for one session. It removes the folder on exit, and leaves it when Blender is killed |

The Visual Studio Installer's folder has a random name that cannot be told from a thousand others.
Deguffer finds it the only reliable way: each installed Visual Studio records it, as
`temporaryCache`, in a state file under `%LOCALAPPDATA%\Microsoft\VisualStudio\Packages\_Instances`.
Deguffer follows that only to a folder directly inside one of your temporary folders, however the
state file names it, and removes only the packages in it, named for the package and a 20-digit code.

### What Deguffer does

Everything here waits for its application to close. None of these names ties a folder to the
process using it, and VS Code applies a downloaded update from its folder when it restarts, so
deleting while it runs can change what the update does. Docker does not publish its update
behaviour, so it gets the same treatment. The Visual Studio Installer waits for its installer and
its background downloader. A folder any running program is working inside is left alone as well.
Both questions are asked again when you press Clean, immediately before each entry is removed, so
an application you open after the scan keeps its download.

**Blender's recovery files are not this row's.** `quit.blend` and the autosave files sit loose
beside the session folders, and hold work that may never have been saved anywhere else. The
*Temporary files* row keeps them as work that was never saved: see
[Windows temporary folders](#windows-temporary-folders).

### What is protected

The temporary folder itself. The Visual Studio Installer's staging folder, and anything in it that
is not a staged package. Anything an application is using.
Among VS Code's other folders, `vscode-typescript` is the TypeScript server's working folder while
VS Code runs, and it does not match.

### What it costs you

The next update downloads what it needs again. For Visual Studio that can be more than a gigabyte:
the installer keeps these packages so that its next update does not have to download them.

A Blender session folder costs something different. A bake made for a file that was never saved is
written into the session folder. If you recover that file later, the bake is gone and has to be
made again.

### Why Tier 2, not Tier 1

Nothing re-creates an installer by itself. The application downloads it again when it next needs it,
which is Tier 2's consequence exactly. The Visual Studio Installer keeps its packages on purpose, and
the Blender case is a bake that has to be made again.

### Sources

- [VS Code: where the updater downloads](https://github.com/microsoft/vscode/blob/main/src/vs/platform/update/electron-main/updateService.win32.ts)
- [Docker Desktop: downloading updates in the background](https://docs.docker.com/desktop/settings-and-maintenance/settings/)
- [Visual Studio: downloading updates](https://learn.microsoft.com/en-us/visualstudio/install/update-visual-studio)
- [Blender: the session folder and its recovery files](https://github.com/blender/blender/blob/main/source/blender/blenkernel/intern/appdir.cc)

---

## Tool logs in temporary folders

**Tier 3 — permanent.** Offered, **never pre-selected**, and confirmed as every [Tier 3](#how-to-read-the-tiers) row is: by default with a dialog that says the
loss is permanent.

| | |
| --- | --- |
| **Location** | `DiagOutputDir\RdClientAutoTrace` and `DiagOutputDir\Windows365\Logs`, `servicehub\logs`, and `vscode-inno-updater-<time>.log`, in this account's temporary folders |
| **Method** | Empty each log folder in place, and delete the updater's log files |
| **Typical size** | 569 MB of Remote Desktop traces on one workstation. One report puts ServiceHub's logs past 6 GB |

### What it is

| Entry | What wrote it |
| --- | --- |
| `DiagOutputDir\RdClientAutoTrace` | The Remote Desktop client, which records traces of every connection automatically in case one has to be diagnosed |
| `DiagOutputDir\Windows365\Logs` | The Windows App, on the same terms |
| `servicehub\logs` | ServiceHub, the services behind Visual Studio and the C# tooling in VS Code |
| `vscode-inno-updater-<time>.log` | The helper VS Code's updater runs to replace its files |

None of these is read back by anything. Microsoft's troubleshooting pages send a person to them by
hand, and nothing limits how much they keep.

### What Deguffer does

It empties the folders the logs are written into and leaves the folders, because the tools write
into them again. `DiagOutputDir` is shared by more than one Microsoft client, so only the two log
folders Deguffer knows inside it are emptied, and anything else in it stays. No application has to
be closed: a log that is still being written is held open, Windows refuses to delete it, and it
stays.

### What is protected

The temporary folder itself. `DiagOutputDir`, `servicehub`, and the log folders inside them.
Everything in `DiagOutputDir` and `servicehub` that is not one of those log folders.

### What it costs you

The record of past connections, services and updates. Nothing depends on it, but it is what support
asks for after something has gone wrong, and it cannot be had again.

### Why Tier 3

A log is a record, and nothing rebuilds it. This project treats every log that way, and these are no
different for sitting in a temporary folder.

### Sources

- [Remote Desktop client: where its traces are](https://learn.microsoft.com/en-us/previous-versions/remote-desktop-client/troubleshoot-client-windows)
- [Windows App: collecting its logs](https://learn.microsoft.com/en-us/windows-app/troubleshoot-collect-logs)
- [Visual Studio: log collection, including ServiceHub's](https://devblogs.microsoft.com/setup/visual-studio-and-net-log-collection-utility/)

---

## Claude Code command snapshots

**Tier 1 — rebuilds itself.** Offered and pre-selected.

| | |
| --- | --- |
| **Location** | `%TEMP%\claude\bash-edit-diff\<session>-<project>-<random>` in this account's temporary folders |
| **Method** | Delete each snapshot no running session can be using, and each one Claude Code began to remove |
| **Typical size** | 24.4 GB across 102 snapshots on one workstation, all written in the two days before |

### What it is

Claude Code keeps a snapshot of each project it runs shell commands in, so that it can show what each
command changed. Each snapshot is a private Git folder: an index of the project, and a copy of every
file Git did not already have. A Claude Code process keeps its snapshot of a project for as long as it
runs, and removes it when it exits.

That removal often fails. Claude Code gives it a fraction of a second at exit, and gives up on the
first file Windows will not release, so the rest of the snapshot is left behind. On the measured
workstation, 75 of the 102 snapshots had been half removed in this way. Claude Code clears what is
left only once it is two days old, so the *Temporary files* row, which waits seven days, never reaches
it.

### What Deguffer does

It removes each snapshot that no running Claude Code process can be using, one step each:

- **A snapshot made before every running session started.** A process cannot make anything before it
  exists, so a snapshot made before the start of every session Claude Code lists as running was made
  by a process that has ended. Each entry in that list is checked against Windows, and a session whose
  start cannot be established holds every snapshot back. "Before" means by at least two hours, because
  a clock can be set back, and a temporary folder on a FAT drive keeps local time, which moves by an
  hour with summer time. A snapshot's name starts with a hash of a
  session, but Deguffer does not use it: a process keeps its snapshot when `/clear` or `/resume` moves
  it to another session.
- **A snapshot Claude Code has begun to remove, whatever made it.** Claude Code writes the snapshot's
  `HEAD` before it copies the project's index in, so an index with no `HEAD` beside it is a removal
  that failed part way.

If the list of running sessions cannot be read, or Claude Code keeps none in its folder, only the
snapshots Claude Code began to remove are offered, and the row says so. The list is read again when
you press Clean, immediately before each snapshot is removed, so a session started after the scan
keeps anything it may be using.

There is no seven-day floor, which the other Claude Code rows keep because a version of Claude Code
older than the list cannot be seen in it. Here such a floor would offer nothing, because Claude Code
clears these itself after two days. If a Claude Code process the list cannot see loses its snapshot,
its next diff fails and Claude Code takes a new snapshot, or stops showing diffs for that project
until the session ends. Your project is never touched. If you run Claude Code with
`CLAUDE_CONFIG_DIR` set where Deguffer does not see it, its list of running sessions is somewhere
Deguffer does not read, and every snapshot those sessions are using can be offered at once, each at
that same cost. Start Deguffer with the same setting to avoid it.

Only the snapshot folder belongs to this row. Each session's scratch files and command output, in the
rest of `%TEMP%\claude`, stay with the *Temporary files* row and its age rule.

### What is protected

The temporary folder, `claude`, `bash-edit-diff` itself, every snapshot a running session may be
using, and anything in `bash-edit-diff` that is not named like a snapshot. Deguffer does not delete
through a link, so a junction in place of `bash-edit-diff` is left alone.

### What it costs you

Nothing is lost. A snapshot is Git's view of a project, kept apart from the project, and nothing in
the project refers to it. Claude Code takes a new snapshot the next time it runs a command there.

### Why Tier 1

Nothing of yours is in a snapshot. Every snapshot offered was made before any Claude Code session
Deguffer can see was running, or is one Claude Code had already begun to delete. Claude Code itself deletes each one, and this row removes what its deletion
left behind.

---

## WSL and Docker virtual disks

**Tier 3 — reported only.** Shown with a *Report only* status, and never offered: there is nothing
to tick.

| | |
| --- | --- |
| **Location** | Each WSL 2 distribution's disk, at the `BasePath` WSL records under `HKCU\Software\Microsoft\Windows\CurrentVersion\Lxss` (usually `ext4.vhdx`), and Docker Desktop's data disk where its settings put it: `%LOCALAPPDATA%\Docker\wsl\disk\docker_data.vhdx` by default, `DockerDesktop.vhdx` under the Hyper-V backend, or the `docker-desktop-data` distribution an installation from before 4.30 keeps using |
| **Method** | None. Deguffer reports each disk's size on the drive, whether it is sparse, and, where Docker Desktop is already running, Docker's own `docker system df` figures. It names the vendor's commands and runs none of them |
| **Typical size** | 8.5 GB of container data disk on the audited machine. One public write-up found more than 500 GB of these files holding 30 to 35 GB of data |

### What it is

WSL and Docker Desktop keep a Linux file system in one virtual disk file. The file grows as Linux
writes and does not shrink by itself when files inside are deleted, so pruning images or deleting
files inside a distribution frees space *inside* the disk and none on the drive. That is §5.4, and
it is why the two figures are reported separately: a user who prunes and sees no change on the
drive stops trusting the number.

### What Deguffer does

It finds each disk from the tools' own records, never by searching for `.vhdx` files: a copied disk
or a Hyper-V machine's disk looks the same, and only the record says whose it is and which route
applies. A WSL 1 distribution has no disk and is left out.

Container tools that run on WSL register distributions of their own, and each is named as that
tool's, with that tool's route:

| Distribution | Owner | Source |
| --- | --- | --- |
| `docker-desktop-data`, `docker-desktop` | Docker Desktop's data, and its own Linux | Docker Desktop's documentation |
| `podman-machine-default`, or `podman-<name>` | A Podman machine. Podman adds the `podman-` prefix only to a name that does not already begin with `podman` | containers/podman [`pkg/machine/wsl/machine.go`](https://github.com/containers/podman/blob/main/pkg/machine/wsl/machine.go), [`pkg/machine/env/dir.go`](https://github.com/containers/podman/blob/main/pkg/machine/env/dir.go) (`WithPodmanPrefix`), [`pkg/machine/define/config.go`](https://github.com/containers/podman/blob/main/pkg/machine/define/config.go) (`DefaultMachineName`) |
| `podman-net-usermode` | The distribution Podman makes for user-mode networking | [`pkg/machine/wsl/declares.go`](https://github.com/containers/podman/blob/main/pkg/machine/wsl/declares.go), [`usermodenet.go`](https://github.com/containers/podman/blob/main/pkg/machine/wsl/usermodenet.go) |
| `rancher-desktop-data`, `rancher-desktop` | Rancher Desktop's data (images, volumes and Kubernetes state under `/var/lib`), and its own Linux, which it imports again when missing and replaces on upgrade | rancher-sandbox/rancher-desktop [`pkg/rancher-desktop/backend/wsl.ts`](https://github.com/rancher-sandbox/rancher-desktop/blob/main/pkg/rancher-desktop/backend/wsl.ts) |

Any other distribution is the user's own. A disk a record names that is not there
is reported as missing, not as an empty disk, and one Windows will not describe is reported as
unreadable.

For each disk the row states:

- **The size on the drive**, read from the file system without opening the file, so a disk in use
  is measured too. A sparse disk is said to be sparse, with what it takes against the size it can
  address.
- **What Docker could free inside**, for Docker's data disk only, from `docker system df` sent to the
  `desktop-linux` context, and only when Docker Desktop's backend is already running. Otherwise the
  row says why there is no inside figure. Unused volumes are named as holding data.
- **The route, in order.** For a WSL distribution: delete what is no longer needed inside it, then
  compact the disk with `wsl --manage <distribution> --compact` (WSL 3.0.1 and later), or on an
  older WSL run `wsl --shutdown` and then `Optimize-VHD` from the Hyper-V module. `Optimize-VHD` needs
  the disk detached or attached read-only
  ([cmdlet page](https://learn.microsoft.com/en-us/powershell/module/hyper-v/optimize-vhd)), and the
  Hyper-V module refuses an unelevated user outside the Hyper-V Administrators group (observed), so the
  route says it needs an elevated PowerShell or that membership. A sparse disk gives space back by
  itself once Linux discards it (`sudo fstrim -a`), so its route needs no compaction. No Microsoft
  source settles how `Optimize-VHD` treats a sparse file (the Windows SDK's text for `0xC03A001A` says
  virtual disk files "must not be sparse", and Microsoft Learn's entry for the same code does not), so
  the route claims nothing about it. For
  Docker: `docker system prune` and `docker builder prune` first. Docker Desktop 4.34 and later give
  freed space back to the drive by themselves, which 4.59 turned off for the time being, and Docker
  Desktop's *Clean up data* resets the disk and removes every container and image. For a Podman
  machine: `podman system prune`, which Podman's command on Windows runs through the machine
  ([podman-for-windows](https://github.com/containers/podman/blob/main/docs/tutorials/podman-for-windows.md)),
  then WSL's compaction. For Rancher Desktop's data: with the moby engine, the
  `docker container prune` and `docker image prune --all` its guide to reclaiming the space a storage
  driver change leaves behind runs
  ([Reclaiming Disk Space](https://docs.rancherdesktop.io/how-to-guides/migrating-images)), or its Reset Kubernetes and Factory Reset
  (`rdctl reset --factory`), then WSL's compaction.

Explore says the same thing when you hover a disk, and refuses to delete one or the folder it is in.

### No clean removes a registered disk

The row is how every clean learns where the disks are. Before a preview plans anything, the planner
asks each row that reads a virtualisation tool's records (`IRegistersVirtualMachineStorage`) for the
disks and folders it registered. A step of *any* row that would reach one is withheld, with a
warning naming the disk, and the disk is protected, so §5.6 proves after the run that it survived.
Every clean then proves each registered disk still standing, whichever rows it cleans and whether
or not this row was scanned. Explore's refusal is read from the same registration.

### Why nothing is run

Compacting a disk that is in use, or a sparse one, risks everything in it, and sparse disks were put
behind `--allow-unsafe` in WSL 2.5.6 after reports of corruption (see
[unreached-locations.md §11](todo/unreached-locations.md)). Deguffer never prunes, compacts,
converts or deletes a disk, and never starts WSL or the Docker engine to measure one.

### Why Tier 3

The tier describes the disk. A deleted disk is a whole Linux distribution, or every Docker image,
container and volume, gone for good.

---

## Hyper-V, VMware and VirtualBox virtual machine disks

**Tier 3 — reported only.** Three rows, one per hypervisor, each shown with a *Report only* status
and never offered.

| | |
| --- | --- |
| **Location** | Wherever the hypervisor's own records put each machine's disks. Hyper-V: its WMI namespace, `root\virtualization\v2`, which `Get-VM`, `Get-VMHardDiskDrive` and `Get-VHD` read. VMware Workstation: the machines `%APPDATA%\VMware\inventory.vmls` and the recent list in `preferences.ini` name, each `.vmx` and `.vmsd`, and each disk's descriptor. VirtualBox: `VirtualBox.xml` in `VBOX_USER_HOME` or `%USERPROFILE%\.VirtualBox`, and each machine's `.vbox` |
| **Method** | None. Deguffer reports each disk's size on the drive, says which disks a snapshot or checkpoint keeps, and names the vendor's commands in order. It runs none of them |
| **Typical size** | Not measured. Each snapshot or checkpoint adds a delta disk that grows with every write after it |

### What it is

A virtual machine keeps its drives in disk files that grow as it writes and never shrink by
themselves. A snapshot or checkpoint freezes the disk and starts a new delta disk the machine then
writes to. Everything large in a machine's folder is the machine: deleting a delta (`.avhdx`,
`-000001.vmdk`, a differencing `.vdi`) by path leaves a machine that does not start and loses every
write since the snapshot. Microsoft says "You should not delete the .avhdx files directly"
([checkpoints](https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/checkpoints)).

### What Deguffer does

It finds every disk from the hypervisor's own records, never by searching for `.vhdx`, `.vmdk` or
`.vdi` files. Every disk is registered, with every extent of a split disk, and so is every other
file the records name for a VMware or VirtualBox machine: its configuration, its snapshots' state
and its saved memory. A step of any other row that would reach one is withheld, and every clean
proves afterwards that each is still there (§5.6). Explore refuses each one. Hyper-V's own
configuration and state files are not registered, because Hyper-V's answer names only the disks.

- **Hyper-V** answers only an elevated account or a member of Hyper-V Administrators, and a
  third-party write-up ([Altaro](https://www.altaro.com/hyper-v/?p=21601)) reports `Get-VM` listing
  nothing, rather than failing, for anyone else. So Deguffer asks its own token first, and
  for any other account the row says that whether there are machines is not known, with Hyper-V never
  asked. It asks only where Hyper-V's Virtual Machine Management service (`vmms.exe`) is installed,
  and reads each machine's attached disks, each checkpoint's disks and each disk's `ParentPath` in
  process, without opening any disk. The route: delete checkpoints with `Remove-VMCheckpoint`,
  which merges them, then compact with `Optimize-VHD` while the machine is off
  ([Optimize-VHD](https://learn.microsoft.com/en-us/powershell/module/hyper-v/optimize-vhd)).
- **VMware Workstation** keeps no single complete list, so the machines are its library and its
  recent list together, and a `.vmx` the records name that is not there is reported as missing. A
  disk split into several files is measured across all of them, from its descriptor, and a delta's
  `parentFileNameHint` is followed to its base. The route: delete snapshots in the Snapshot Manager
  or with `vmrun deleteSnapshot`, then *VM > Manage > Clean up Disks* or `vmware-vdiskmanager -k` with
  the machine off. A pre-allocated disk cannot shrink
  ([KB 315631](https://knowledge.broadcom.com/external/article/315631/defragmenting-and-shrinking-vmware-works.html)).
- **VirtualBox**: a disk the machine attaches is its current disk, the disks under it and those a
  snapshot attaches are a snapshot's, and a disk nothing uses is reported as unused. The route:
  `VBoxManage snapshot <machine> delete`, zero the free space inside the guest, then
  `VBoxManage modifymedium disk <file> --compact`, which the manual documents for VDI images only
  ([VBoxManage](https://www.virtualbox.org/manual/topics/vboxmanage.html)). `closemedium --delete`
  deletes the image and is never named.

A suspended or saved machine is said to keep its memory on the drive until it is resumed and shut
down. A record that cannot be read is reported as unknown, never as no machines.

---

## Vortex and Mod Organizer 2 downloads

**Tier 3 — reported only.** Shown with a *Report only* status, and never offered: there is nothing
to tick. Researched from the managers' source; neither was installed on a machine it was checked
against.

| | |
| --- | --- |
| **Location** | Vortex: `%APPDATA%\Vortex\downloads`, or `%PROGRAMDATA%\vortex\downloads` in its shared mode, with one folder per game named by Vortex's identifier for it (`skyrimse`). Mod Organizer 2: each instance's `download_directory`, which defaults to `%BASE_DIR%/downloads`, where `%BASE_DIR%` is `base_directory` and defaults to the instance's own folder |
| **Method** | None. Deguffer reports each download folder's size and names each manager's own way to remove downloads |
| **Typical size** | Tens of gigabytes for each heavily modded game |

### What it is

Both managers keep every mod archive they download after installing it. They use it again to
reinstall the mod, and Vortex to install a collection. Nothing removes them unless you do.

### What Deguffer does

It finds the folders from the managers' own defaults and records, never by searching for archives:

- **Vortex** downloads to `{USERDATA}\downloads`, with a folder per game inside it
  ([`getDownloadPath.ts`](https://github.com/Nexus-Mods/Vortex/blob/master/src/renderer/src/extensions/download_management/util/getDownloadPath.ts)).
  `{USERDATA}` is `%APPDATA%\Vortex` for one account and `%PROGRAMDATA%\vortex` in shared mode. The
  row gives the folder's size and each game's, largest first.
- **Mod Organizer 2** keeps its instances in `%LOCALAPPDATA%\ModOrganizer`, and a folder there is an
  instance only where it holds `ModOrganizer.ini`, the test its own instance manager makes
  ([`instancemanager.cpp`](https://github.com/ModOrganizer2/modorganizer/blob/master/src/instancemanager.cpp)).
  A portable instance is a `ModOrganizer.ini` beside `ModOrganizer.exe`, and it is found through the
  download handler's record, `%LOCALAPPDATA%\ModOrganizer\downloadhandler.ini`, which names the
  executable of each installation set to handle Nexus Mods links. Each instance's download folder is
  read from `[Settings]` in its `ModOrganizer.ini`
  ([`settings.cpp`](https://github.com/ModOrganizer2/modorganizer/blob/master/src/settings.cpp)), in
  the escaped form Qt writes. A folder that is not a full path, or that is one of your own folders,
  a drive root or a temporary folder, is named and not measured as the instance's.
- For each Mod Organizer 2 download folder, the row also gives how much is archives whose `.meta`
  record marks them installed, and how much uninstalled, as Mod Organizer 2's own download list reads
  them: a paused download is neither, and *uninstalled* wins over *installed*. An archive hidden from
  the list (`removed`, as its *Hide* commands and its setting to hide a download once installed leave
  it) is given separately, because the two deletions reach it only while the list shows hidden
  downloads
  ([`downloadmanager.cpp`](https://github.com/ModOrganizer2/modorganizer/blob/master/src/downloadmanager.cpp)).

The routes, in order (§5.1):

1. Mod Organizer 2's *Delete Installed Downloads...* and *Delete Uninstalled Downloads...*, on the
   download list's right-click menu, which move each archive and its record to the Recycle Bin
   ([`downloadlistview.cpp`](https://github.com/ModOrganizer2/modorganizer/blob/master/src/downloadlistview.cpp)).
2. Vortex's *Delete* on its Downloads page, which works on a selection and deletes the archives for
   good.

Explore says the same thing when you hover a download folder, and refuses to delete one or anything
in it.

**Not looked for.** Vortex keeps a download folder moved from the default in its own database, which
Deguffer does not read, so a moved folder is not found, and the row says so. A portable Mod
Organizer 2 that was never set to handle Nexus Mods links is not found either.

### What is never touched

Nothing is removed by this row. It never reports or offers Vortex's staging folders
(`{USERDATA}\{GAME}\mods`), which are the installed mods themselves, and with hard-link deployment
removing them frees nothing. Nor Mod Organizer 2's `mods`, `profiles` or `overwrite`.

### Why Tier 3

An archive looks as if it downloads again, and often does not. Nexus Mods can mark a mod's older
files as archived, which cannot then be downloaded directly, and a file its staff remove is gone.
Deguffer cannot tell which archives are still available, so the folder is reported and the
decision, and the deletion, stay with the manager.

---

## Locations deliberately not offered

Being large is not a reason to clean something. These were investigated and left out, and the
reasons are recorded so the decision can be revisited rather than re-litigated from scratch.

### `%USERPROFILE%\.cache` — mixed, needs per-subfolder rules

Measured at ~3.8 GB on the audited machine, but it is not one cache. It is a shared folder several
unrelated tools write into, and the largest occupants are **downloaded machine-learning model
weights** (`huggingface`, `torch`). Those are expensive to re-fetch and can include models that are
gated, private, or no longer published at all — a Tier 2/3 question, not a Tier 1 one, and different
for each subfolder.

A provider here is viable, but only as a per-subfolder allow-list where each entry is researched on
its own. Treating the folder as a unit is exactly the mistake §5.2 exists to prevent.

One subfolder has since been taken on those terms: [Puppeteer's browsers](#puppeteer-browsers) in
`.cache\puppeteer`. The folder as a whole is still declined, and that provider never lists it.

### Other names in the temporary folder — not identified well enough, or live

The three rows for named tools in temporary folders cover what could be tied to one tool by its
own source. These were looked at and left to the *Temporary files* row, which offers only what is a
week old and not in use:

- **`VSTelem` and `VSTelem.Out`.** Visual Studio's responsiveness monitoring creates them, but nothing
  published says what they hold or whether anything reads them back. They were empty when measured.
- **`.net` and `_MEI<number>`.** Where .NET single-file applications and PyInstaller applications
  unpack themselves. A running application loads its code from there, and the owning program can be
  anything.
- **`pip-<kind>-<random>`, `pub_<number>`, `MSBuildTemp<…>`.** Each tool's own name shape, but nothing
  ties a folder to the run using it, and pip keeps some on purpose when asked to.
- **`chocolatey` and `WinGet`.** Package-manager download caches. §5.1 prefers their own commands, and
  WinGet's folder holds logs beside its downloads.
- **Anything in `C:\Windows\Temp`.** The rows for named tools look in this account's temporary
  folders only. Services running as the system write to the machine's folder, and the live checks
  answer for this account: a Roslyn session a service holds would read as ended from here.

### Dart/Flutter pub cache — `clean` uninstalls your global tools

This is not the Dart analysis server's byte store, which *is* offered — see
[Dart analysis server cache](#dart-analysis-server-cache) above. Different folder, different
contents, different answer.

`%LOCALAPPDATA%\Pub\Cache` measured ~451 MB. It ships a `README.md` stating its contents "should
only be modified using the `dart pub` and `flutter pub` commands", which rules out a path-based
provider outright. That leaves `dart pub cache clean` — and it is the [uv](#uv-package-cache) trap, confirmed.

**`dart pub cache clean` empties the whole `PUB_CACHE`, not just the cached downloads.** Pub's own
cache-layout documentation splits the directory in two:

| Child | What it is |
| --- | --- |
| `hosted/`, `hosted-hashes/`, `git/` | Downloaded package archives — genuinely cache |
| `global_packages/` | Packages installed with `dart pub global activate` |
| `bin/` | Binstubs — the launcher scripts for those packages |
| `log/` | Crash logs from failed pub runs |

`clean` removes all of it. Because `PUB_CACHE\bin` is commonly on `PATH`, clearing the cache stops
globally installed Dart command-line tools from running until each is activated again by hand. This
is a known and *currently unresolved* complaint against pub itself —
[dart-lang/pub#3783](https://github.com/dart-lang/pub/issues/3783), "`dart pub cache clean` probably
shouldn't delete globally activated packages", is open.

That makes it **Tier 2 at best**, not Tier 1: the cost is not a slower next build but a set of
missing commands the user has to notice and restore. It is not offered today because a provider
whose only available method takes working tooling with it is a poor trade for ~450 MB.

Two things would change that, and both need research before any code:

- **`dart pub cache gc`** appears in the CLI's own help — "Prunes unused packages from the system
  cache" — but is absent from the published documentation. If it prunes `hosted/` while leaving
  `global_packages/` and `bin/` intact, it is the §5.1 command this provider actually wants.
- **`dart pub cache repair`** reinstalls rather than deletes, so it is a recovery path rather than a
  reclaim, but it bears on how bad a mistake here would be.

One thing that is *no longer* a risk, and would have been on an older SDK: credentials moved out of
the cache in Dart 2.15, to `%APPDATA%\dart\pub-credentials.json`. A machine on an older SDK still has
them inside it.

### Android SDK — small reclaim, catastrophic failure mode

`%LOCALAPPDATA%\Android` is large (~6.7 GB observed) but almost entirely *installed SDK components*,
not cache. Its only true cache, `.android\cache`, is around 3 MB — and it sits directly beside
`debug.keystore`, `adbkey`/`adbkey.pub`, and `avd`. Losing the keystore changes your debug signing
identity and invalidates every API key registered against its fingerprint; losing `adbkey` revokes
every device's trust; an AVD holds user data that cannot be re-downloaded at any price.

A one-character slip in a name comparison there costs more than the entire reclaim is worth.

### The Visual Studio installer's package caches — no way to clear them safely

Two directories, both large, both holding the installation packages the Visual Studio installer has
downloaded, and both left alone:

| Location | Measured | What it holds |
| --- | ---: | --- |
| `C:\ProgramData\Microsoft\VisualStudio\Packages` | 7.7 GB | A manifest and a payload for every component of every product the installer has put on the machine |
| `C:\ProgramData\Package Cache` | 6.7 GB | The same idea for products installed as a bundle — Visual Studio, the Visual C++ redistributables, the .NET SDKs |

The first is the largest single location no provider reaches, and on the machine where it was
measured it was larger than everything the shipped providers found there put together. Deguffer still
does not offer it, for three reasons that all point the same way.

**There is no command that clears it.** `vs_installer.exe --nocache`, and the
`KeepDownloadedPayloads` policy behind it, are the routes Microsoft documents — and neither of them
frees any space when it runs. They tell the installer to stop keeping payloads, and the existing ones
go during the *next* install, modify or repair of the product they belong to. That operation is long,
needs administrator rights, and is something the user has to want for its own sake. Deguffer's whole
promise is a scan and then a number, and there is no honest number to show for a step that
reclaims nothing.

**The folder cannot be split into "safe" and "unsafe" children.** The measured machine had 1,249 of
them, one per payload, named by component and version, and different on any other machine. No
allow-list can be written, so §5.2 puts every one of them in Tier 4. Nor is the folder uniformly
disposable: `_Instances` holds each installed product's own record of what it is made of, sitting
directly beside the payloads. That is the same trap as `gradle.properties` next to `.gradle\caches`,
which is what §5.2 exists to catch.

**Losing it costs a repair you cannot do offline.** With a network, the installer downloads what it
needs and nothing is lost. Without one, a repair or a change to Visual Studio cannot proceed — which
is precisely why the sibling `Package Cache` was excluded from the start.

So Deguffer reports these and never offers them. Explore refuses to remove anything under
`C:\ProgramData`, and hovering either folder says what it is and what clearing it costs, which is the
question a size picture actually raises. If you want the space back, the supported route is the
installer's own `--nocache` switch, run before the next repair or modify.

`InstallCleanup.exe` turns up in search results for this and is not an answer. Microsoft documents it
as a last resort after a repair or an uninstall has already failed, and warns that it can remove
features belonging to other products.

### Autodesk's folders in your profile — the running application, and data found nowhere else

`C:\Autodesk` is offered, see [Autodesk installer files](#autodesk-installer-files). Autodesk's
folder under `%LOCALAPPDATA%` is a different thing, and two of its children are large enough to
look like the same kind of leftover. Neither is:

| Location | Measured | What it really is |
| --- | ---: | --- |
| `%LOCALAPPDATA%\Autodesk\webdeploy` | 5.32 GB | **Fusion itself.** Fusion installs here rather than in `Program Files`, one folder per version named by a long hash, and one of those held 5.24 GB of the running application |
| `%LOCALAPPDATA%\Autodesk\Common\Material Library` | 356.4 MB | The materials and textures Autodesk products share for rendering, installed with them. Rendering fails until a repair puts it back |

**`webdeploy` may one day be reclaimable, and is not yet.** A launcher beside the version folders
names the one it starts, in the `cmd =` line of `FusionLauncher.exe.ini`, so any other version
folder could in principle be treated as stale. That was seen only on a machine with no stale
folder, so the rule has never been seen to tell a stale folder from a live one. Autodesk documents
no manual deletion. It stays refused until someone checks the rule against a machine that has a
genuinely stale version.

Beside them, and never offered at all:

- **`Identity Services` and `Web Services`**, which hold your Autodesk sign-in.
- **Fusion's upload queue**, in `Autodesk Fusion 360\<id>\W.login\Q`. Autodesk describes it as
  "the directory where files waiting to be uploaded are stored": designs that exist nowhere else
  yet.

Explore describes `webdeploy` and `Material Library` when you point at them, so a reader who finds
them while looking for space learns what they are before deleting either.

### .NET workload packs — the command that clears them cannot say what it would free

`%PROGRAMFILES%\dotnet\packs` holds the workload packs: the Android, iOS and MacCatalyst SDKs, and
the Mono and NativeAOT runtime packs those platforms run on. A full set is kept per SDK feature band
and per workload manifest version, and an SDK update adds a set rather than replacing one.

It measured **4,599.5 MB** on the audited machine, out of 8,604.4 MB for
`%PROGRAMFILES%\dotnet` as a whole. Classifying every pack against the four installed feature bands
put **1,881.9 MB of it — 41% —** on bands (`8.0.100` and `9.0.100`) with no installed SDK, or on
superseded same-band workload SDK packs. The rest of the folder is in use, and part of it is not
workload packs at all: the reference assemblies every .NET project compiles against
(`Microsoft.NETCore.App.Ref` and its siblings) sit in the same directory and arrive with the SDK.

`dotnet workload clean` is the right command for it, and it is the right *shape* of command.
Microsoft documents it as removing "workload components that might have been left behind from
previous updates and uninstallations", and it is reference-counted rather than path-matched: it drops
a pack's installer dependency reference when that pack's `"SDK feature band … does not match any
installed feature bands"`, and removes the pack only once nothing refers to it any more. That is what
§5.1 asks for, and the packs are Tier 2 — rebuilt, but only by a workload re-install that is a
large download.

**It is not offered, for two reasons, and the first is disqualifying on its own.**

**There is no read-only estimate.** The command takes `--all` and `--help` and nothing else. There is
no `--dry-run`, no `--whatif`, and no listing mode, in the CLI or in the documentation. Deguffer's
promise is a number shown before the act and a §5.6 check against a predicted set afterwards, and
neither is available here. Where a provider's method is a command rather than a path, it has a way
to find the number first: `dotnet nuget locals --list` names the directories to measure, and the
conda provider's figure is conda's own dry run.

**On a machine with Visual Studio the reclaim may be zero.** `dotnet workload list` reports an
installation source of `VS <version>` for workloads Visual Studio installed, and Visual Studio holds
the installer dependency references on their packs — so the count never falls to zero and nothing is
removed. The command says so itself rather than failing: it prints *"Workload '…' was not removed
because it is installed and managed by Visual Studio"*, and the code that prints it is commented as
existing "to increase user awareness that they must uninstall via VS". Deguffer would have shown a
1.88 GB row and delivered nothing.

A read-only mode on `dotnet workload clean`, or any documented way to enumerate what it would remove,
is what would change this. Until then the folder is reported in Explore and never offered — the same
treatment as the installer caches above.

### Superseded SDK versions — large, version-partitioned, and still an uninstall

Three separate finds, one verdict. Each keeps one directory per version, each was measured in the
gigabytes, and in each case §5.2 looks satisfiable because the versions are cleanly partitioned. All
three are **Tier 4** anyway, because removing a version is an uninstall and §2 rules those out:
deleting the folder leaves the installer's records claiming the version is still present.

| Location | Measured | Supported route |
| --- | ---: | --- |
| `C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA` | 3,130.1 MB in one superseded version | The toolkit's own entries in Settings, under Apps |
| `%PROGRAMFILES(X86)%\Windows Kits\10` | 1,691.9 MB for one superseded version | Each version's own "Windows Software Development Kit" entry, under Apps |
| `%PROGRAMFILES%\dotnet\sdk` and `shared` | 1,660.9 MB reachable | Each version's own entry under Apps |

The last of those has a tool behind it, and it was considered properly. **`dotnet-core-uninstall`**
reaches that 1,660.9 MB of superseded within-band SDKs and runtime patches, and unlike
`dotnet workload clean` it *does* have a dry run. It is still declined, for three reasons: it is an
uninstaller, which §2 rules out; it is not installed and is a separate download, so Deguffer would be
recommending an install in order to enable a delete; and its own documentation says it can only
remove components installed by particular routes — "the tool might not be able to uninstall all of
the .NET SDKs and runtimes on your machine". A provider whose method may silently apply to only part
of what it listed is not one that can make Deguffer's promise.

All three are reported in Explore. The CUDA toolkit and the Windows SDK carry an entry of their own,
and `%PROGRAMFILES%\dotnet` carries one the map answers with from anywhere inside it, so hovering
says what the folder is and which uninstaller owns it.

### Docker — freeing space inside the disk image does not free it on disk

`docker system prune` reclaims space *inside* `docker_data.vhdx`, while the host file stays exactly
the same size. Reporting one number would be actively misleading. This needs the two figures
reported separately, and the second cannot be measured from the filesystem — it comes from the
container tool's own accounting. See §5.4, and [WSL and Docker virtual disks](#wsl-and-docker-virtual-disks), which reports both.

### Outlook's offline mailbox (`.ost`) — the vendor's own route stops short on purpose

An `.ost` is Outlook's local copy of an Exchange, Microsoft 365 or Outlook.com mailbox, kept in
`%LOCALAPPDATA%\Microsoft\Outlook` by default. It is routinely the largest single file on a business
machine: Microsoft's [Cached Exchange Mode planning guide][ost-plan] gives **50 GB** as the default
maximum, and says local files are *"50 percent to 80 percent larger than the mailbox size reported in
Exchange Server"*. Advice to delete it is everywhere, because Outlook downloads it again.

Deguffer never offers it, no route removes one, and Explore refuses it. The reasons, in the order
that decides it:

**1. §5.2 disposes of it before tiering does.** The `.ost` is not a recognised child of a cache
directory. It is the tool's primary data file, sitting in the tool's own folder beside `RoamCache`,
`Offline Address Books` and, on older versions of Outlook, `.pst` files. A rule permitting
`Outlook\*.ost` has already conceded the shape §5.2 exists to forbid.

**2. The vendor's own eviction is a shrink, and it deliberately stops short.** The route is the
*Mail to keep offline* setting, renamed *Download email for the past* in later versions. Lowering it
makes Outlook [*"do a local-only deletion of excess data that's cached in the OST
files"*][ost-subset], and Microsoft states that the setting does not affect the Calendar, Contacts,
Tasks, Journal, Notes or **Outbox** folders. Deleting the file is not a larger version of that route.
It is the operation the vendor declined to build. Deguffer cannot move the setting for you, and it
will not write `SyncWindowSetting` into your profile: the same line it draws at selecting Disk
Cleanup's handlers on your behalf — see
[Why not Disk Cleanup or Storage Sense](#why-not-disk-cleanup-or-storage-sense).

**3. Microsoft documents content inside the `.ost` that exists nowhere else.** Of the Sync Issues
folder, [the article on retention policies][ost-sync] says *"the folder is a client-side folder
only"* and *"The contents of the Sync Issues folder aren't copied to your server, and you can't view
the items in the Sync Issues folder from any other computer."* Of its `Conflicts`, `Local Failures`
and `Server Failures` subfolders it warns: *"Automatically deleting this content could result in data
loss."* `Local Failures` is where an item that failed to upload goes.

**4. The one sentence authorising deletion is conditional, and the condition cannot be checked.**
[Repair Outlook Data Files][ost-repair] says *"If you're using an Exchange email account, you can
delete the offline Outlook Data File (.ost) and Outlook will recreate the offline Outlook Data File
(.ost) the next time you open Outlook."* Deguffer cannot establish that the account still exists,
that the mailbox is reachable, that you have not been offboarded, that the Outbox is empty, or that
`Local Failures` is. Those are questions for Outlook's own messaging interface, and a disk-cleaning
tool that opens a mail store to answer them has become something else.

**5. Tier 3 is not an escape hatch.** Tier 3 still shows the row, and a 40 GB row is the most
attractive thing on the screen. This is the one location investigated where a single confirmation
could permanently destroy a message you believe you sent, on a machine where you can no longer reach
the mailbox.

**What would change the answer**, stated so the refusal can be tested against it: a vendor-supported,
non-interactive command that both evicts and compacts without writing to your profile; an
authoritative statement that the store is a complete mirror of the server with no client-only
folders, which the Sync Issues article directly contradicts; or a cheap, read-only way to prove the
account is live and both folders are empty. None of these is close.

If you want the space back, *Mail to keep offline* makes the copy smaller, and *Compact Now* in the
data file's own settings gives the freed space back to the disk.

### Outlook data files (`.pst`) — excluded by name, because no path finds them

A `.pst` is not a copy of anything. Microsoft's [introduction to Outlook data files][pst-intro] says
that for a POP or IMAP account *"all of your Outlook information is stored in an Outlook data file,
also known as a Personal Storage Table (.pst) file"*. It is also what an archive is written to, and
where items moved off a mail server to keep the mailbox small end up. New ones are saved in
`Documents\Outlook Files` by default, and in `%LOCALAPPDATA%\Microsoft\Outlook` on older versions.

**It is on an explicit exclusion list, not merely absent from an inclusion list.** No provider
targets one, and that is not enough. A `.pst` is frequently several gigabytes, which is exactly what
puts it in front of somebody in a size picture, and it can be saved anywhere — a data disk, a folder
you named, a share, a temporary folder an archive was opened from — so no list of paths can find
every one. Deguffer therefore asks one question of every file, by every route it removes anything
by: is it an `.ost` or a `.pst`? If it is, it stays. The question is asked of the name whatever else
the file is: a OneDrive placeholder or a deduplicated file carries the same mark Windows puts on a
link, and removing one removes its content, so a store carrying that mark stays too — and so does a
real link named like one, which costs nothing.

In Explore that is a refusal by type rather than by place:

| Refused | Why |
| --- | --- |
| Any file ending in `.pst` or `.ost`, on any drive | The mail store itself, wherever it was saved |
| `%LOCALAPPDATA%\Microsoft\Outlook`, and everything in it | Outlook's own folder: removing it would take the stores inside with it |
| Any folder named `Outlook Files`, and everything in it | Outlook's default folder for data files, found by name because OneDrive and folder redirection move Documents |

A name that only resembles one — `archive.pst.txt`, `archive.pstx`, a folder called
`Outlook Files backup` — is ordinary. A folder of your own that holds a `.pst`, `Documents` included,
is not refused, because a folder is not a store — but the store inside it still stays. Moving the
folder to the Recycle Bin is refused, naming the store, because Windows moves a folder whole. So is
moving a folder with a folder inside that Windows will not let Deguffer list, because nobody can say
what is in it.
Removing it permanently takes everything else, leaves the store and the folders holding it, and
checks afterwards that the store is still there. Hovering any of these says what it is, and
*Compact Now* is the supported way to make one smaller.

**The Storage page never removes one either.** A row whose removal Deguffer performs itself steps
over a store and leaves the folders holding it standing — the *Temporary files* row, a build
directory, a cache folder — and its figure already leaves the store out. A row whose removal is not
Deguffer's to steer is withheld while a store is inside its reach:

| Route | With a store inside |
| --- | --- |
| A removal Deguffer performs itself | The store and the folders holding it stay, the rest goes, and the figure leaves the store out |
| A tool's own clean command (§5.1) | The command is not run, and the scan names the store: the tool cannot be told to leave one file |
| Windows' File History cleanup | Not run while a saved version of a store is on the backup drive, because it can remove the last saved copy of a store you have since deleted |
| A Recycle Bin | That bin is left exactly as it is. Windows empties a bin whole, and emptying around the store would take the record that lets a deleted folder holding it be restored |

Every store a scan finds is named in its notes, and every clean checks that it is still there
afterwards — on the rows the clean does not run as well as on the rows it does — so a clean that lost
one reports a verification failure. A scan runs minutes before the clean, so immediately before
a tool's command runs or a Recycle Bin is emptied, by either route, Deguffer looks on the disk again,
and does none of these where a store has arrived since. It does none of them either where Windows will
not let it list a folder inside, and names the folder: the command or the bin would take that folder
whole, and a store could be in it. A row holding nothing but stores reads
*Outlook data kept*, never *Already clear*.

### Outlook's secure temporary folder — a Tier 1 candidate that needs measuring first

Outlook copies an attachment you open into a folder of its own, `Content.Outlook`, and this is the
one clean Tier 1 candidate in this area. Two things have to hold before any code:

- **Its path is read, never assumed.** Microsoft's [article on attachments left behind][olk-temp]
  says Outlook first reads `OutlookSecureTempFolder` under
  `HKEY_CURRENT_USER\Software\Microsoft\Office\<version>\Outlook\Security` (or the matching policy
  key), and creates a randomly named subfolder under the Temporary Internet Files directory only when
  that value is missing or invalid. That article covers Outlook 2003 to 2010, so the value's
  behaviour on current Outlook is not established from it.
- **It needs measuring on a real Outlook machine.** The accumulation that made the folder famous —
  attachments left behind when Outlook exited or crashed while they were open — is, in Microsoft's
  words, *"resolved in Microsoft Outlook 2010 Service Pack 1 (SP1) and in the Microsoft Office Outlook
  2007 hotfix package dated June 29, 2010."* Whether it still grows to a size worth a row is unknown.

### Office Document Cache — pending uploads, and a vendor warning against deleting it by hand

The Office Document Cache holds the files Office is uploading to a server, so that it can show how
each upload is progressing and whether any needs attention. It is not offered.

- **It can hold work that exists nowhere else.** From Version 2512, [Microsoft
  says][odc-size] Office keeps *"items that have pending changes to upload or items with upload
  errors for a maximum of 365 days"* by default. Before that version, [a file was
  removed][odc-settings] *"only when there are no changes pending upload"*.
- **The documented route moved, and it is interactive.** The Upload Center's *Delete cached files*
  was the old route, and [Microsoft states][odc-upload] that *"In Microsoft 365 apps, the Office
  Upload Center has been removed."* The current route is inside an Office application, under
  *File > Options > Save > Cache Settings > Delete cached files*, which asks separately before it
  deletes files with pending uploads.
- **Microsoft warns against exactly what a path-based cleaner would do.** *"Deleting the Office
  document cache programmatically or by manually navigating to user app data is not recommended.
  Doing this may lead to Office Client crashes and/or unrecoverable data loss."*

Nothing in this Outlook and Office area could be measured: no `.ost` or `.pst` existed on the machine
these notes were written against, and no Outlook profile had ever been created on it.

[ost-plan]: https://learn.microsoft.com/en-us/microsoft-365-apps/outlook/configuration/cached-exchange-mode
[ost-subset]: https://learn.microsoft.com/en-us/troubleshoot/outlook/user-interface/only-subset-items-synchronized
[ost-sync]: https://learn.microsoft.com/en-us/troubleshoot/exchange/compliance/mrm-not-process-sync-issues-folder
[ost-repair]: https://support.microsoft.com/en-us/office/repair-outlook-data-files-pst-and-ost-25663bc3-11ec-4412-86c4-60458afc5253
[pst-intro]: https://support.microsoft.com/en-us/office/introduction-to-outlook-data-files-pst-and-ost-222eaf92-a995-45d9-bde2-f331f60e2790
[olk-temp]: https://learn.microsoft.com/en-us/previous-versions/troubleshoot/outlook/attachments-issues-outlook
[odc-size]: https://support.microsoft.com/en-us/topic/managing-office-document-cache-size-ea64af72-b597-408e-8ecf-fd55daa02476
[odc-settings]: https://support.microsoft.com/en-us/office/office-document-cache-settings-4b497318-ae4f-4a99-be42-b242b2e8b692
[odc-upload]: https://support.microsoft.com/en-us/office/microsoft-office-upload-center-f08161d9-ab64-4486-af69-7cd30b34df71
