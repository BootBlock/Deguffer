# How to release a version

The [release workflow](../.github/workflows/release.yml) builds, tests and publishes a version. These
steps come before it. Land each change on `main`.

1. **Set the version.** The maintainer picks the number. Change `<Version>` in `Directory.Build.props` to
   it.
2. **Write the notes.** Put them in `docs/release-notes/<version>.md`. If notes were written before the
   number was picked, rename their file to match. The workflow stops if the version has no file. [What the notes contain](#what-the-notes-contain) gives the rules.
3. **Take the pictures again.** Do this if a page in `assets/screenshots` looks different from the
   program. [How to take the pictures](#how-to-take-the-pictures) gives the rules.
4. **Read the README and `SECURITY.md`.** Compare each statement with the program.
5. **Run the workflow.** On GitHub, open **Actions**, select **Release** and select **Run workflow**.
6. **Read the release page.** Make sure that it shows the notes, three zips and `SHA256SUMS.txt`.

## What the notes contain

The notes are for users. They say what a user sees or does differently.

- Compare with the release before, and not with each commit.
- Start with `## Changed: read this first`. Put removed locations, changed defaults and changed
  requirements at the top of it. If no location was removed and no default changed, say so.
- Then use `## New`, `## Improved` and `## Corrected`. Leave out a section that has no entry.
- Write each entry on one line. GitHub shows each line break of the file on the page.
- Describe a security repair only by what it protects.

`scripts/write-release-text.ps1` adds the text that is the same for each release.

## How to take the pictures

There is one picture for each of Storage, Explore, Duplicates and Health.

- Use a build that shows only invented drives, folders and files. A picture of a real computer shows
  real names, and a pushed commit is permanent.
- Show the page after a scan, with the standard settings and the dark theme.
- Look at each part of a picture before you commit it. It must show no real name, path, drive or file.
- Update the text that describes the picture for a person who cannot see it.
