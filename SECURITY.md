# Security policy

Deguffer deletes directories on your machine, and it can be relaunched with administrator rights to
read the volume's master file table. That is a larger surface than most desktop tools have, so
security reports are very welcome.

Deguffer runs on your computer. It asks your installed tools where their caches are, reads your
filesystem, and deletes the items that you confirm.

## What Deguffer contacts

Deguffer sends nothing to its author. It has no server, no telemetry, no account and no check for
updates. These functions can contact other computers:

- **Explore, when you use a network path.** The **Path…** box and **Browse the network** ask Windows
  which computers are on your network. They ask a computer that you name for its shares and folders.
  **Sign in** opens the Windows prompt for a password. Deguffer does not see or keep the password.
- **A folder on another computer.** Deguffer reads a network folder if you scan it in Explore, if you add
  it in Settings, or if one of your tools keeps its files there.
- **A clean of old Git LFS files.** Deguffer runs `git lfs prune --verify-remote`. Git LFS asks the
  server of the repository if it has each file, and removes none if the server does not answer.
- **Your own tools.** A scan or a clean of Storage runs tools that you installed, such as npm, Docker and
  Vagrant. A tool can use the network by its own rules. For example, Vagrant asks HashiCorp if a newer
  version is available, unless you set `VAGRANT_CHECKPOINT_DISABLE`. Installed apps can also start the
  uninstaller of a program, and that uninstaller can use the network.
- **Links on the About page.** They open a web page in your browser.

## Reporting a vulnerability

**Report a vulnerability privately. Do not open a public issue.**

1. Open the [Security tab](https://github.com/BootBlock/Deguffer/security) of this repository.
2. Click **Report a vulnerability**.
3. Describe the issue, its impact, and how to reproduce it.

You will get a response as soon as reasonably possible. Please allow reasonable time for a fix
before disclosing publicly.

**Redact your paths before you write the report.** Deguffer's output carries your user name, your
machine name and your directory layout. A private advisory becomes public when it is published, so
replace anything like `C:\Users\yourname\...` with `C:\Users\<user>\...`, and check any screenshot
for the same. Describing a directory by what owns it is usually clearer than the literal path, and
always safer.

## What counts as a vulnerability here

Report privately if you have found a way for **someone or something other than the user** to
influence what Deguffer removes or reads:

- A path that a third party controls reaching a delete, through a junction, a symbolic link, a
  reparse point, or a crafted directory name.
- A provider that can be steered onto a directory outside the cache it owns, including by a
  malicious `.npmrc`, `gradle.properties` or equivalent config the provider reads.
- Anything that lets a subprocess Deguffer invokes run code the user did not intend, such as a tool
  resolved from a writable directory earlier on `PATH`.
- Misuse of the elevated path: work done with administrator rights that did not need them, or a
  privilege that outlives the operation.
- A real filesystem path, user name or machine name written somewhere it can escape the machine.

## What is an ordinary bug, not a vulnerability

**Deguffer removing or offering the wrong directory, with no attacker involved, is a bug report.**
It is the most important kind, and it has its own
[issue template](https://github.com/BootBlock/Deguffer/issues/new/choose). File it publicly, with
the paths redacted, so it can be fixed in the open.

The dividing line is whether someone other than the user can trigger it.

## What to include

- Which provider or subsystem is affected, and whether the app was elevated.
- The Windows version, and the app version with its commit. **Copy details** on the About page
  copies both.
- The steps to reproduce, with every path redacted.
- A minimal proof of concept, if you have one. Do not include one that destroys real data.

## Supported versions

This is an actively developed project. Only the latest `main`, and the most recent release built
from it, is supported. Fixes land on `main`, so please retest there before reporting.
