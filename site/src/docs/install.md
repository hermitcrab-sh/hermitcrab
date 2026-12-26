---
title: "Install HermitCrab"
navTitle: "Install"
order: 0.5
templateEngineOverride: njk,md
description: "Download HermitCrab for macOS: a one-line installer, direct downloads with checksums, or build it from source."
---

HermitCrab is released for **macOS**, on Apple silicon and Intel. Builds for **Linux and Windows aren't available
yet**.

## One-line install

In a terminal on your Mac:

```sh
{{ site.install.command }}
```

The script downloads the archive for your Mac from the latest release and checks it against the release's
`{{ site.checksums.name }}`. It puts the `hermitcrab` binary in `~/.local/bin`, adding that folder to your `PATH` if it
isn't there already. Then it offers to set the Mac up: on a new machine HermitCrab installs what it needs first (see
[Setting up a clean machine](/docs/setup/)). Running the same command again upgrades in place.

It's an ordinary shell script, so you can read it before running it:

```sh
curl -fsSL {{ site.install.scriptUrl }} | less
```

## Download

Each release has an archive for each Mac, holding the `hermitcrab` binary and its `LICENSE`, and a checksum file.
These links always point at the newest release:

| Mac | Download |
| --- | --- |
{%- for d in site.downloads %}
| {{ d.label }} | [`{{ d.name }}`]({{ d.url }}) |
{%- endfor %}
| Checksums for both | [`{{ site.checksums.name }}`]({{ site.checksums.url }}) |

Not sure which Mac you have? `uname -m` prints `arm64` on Apple silicon and `x86_64` on Intel. Older releases are on
the [releases page]({{ site.releasesUrl }}).

### Verify the download

`{{ site.checksums.name }}` lists the SHA-256 of every archive in the release. Download it beside the archive, then
check the archive against its line (here for Apple silicon):

```sh
grep hermitcrab-osx-arm64.tar.gz {{ site.checksums.name }} | shasum -a 256 -c
```

It prints `hermitcrab-osx-arm64.tar.gz: OK` when the file is intact. Anything else means the download is damaged or
isn't the released file: don't run it, download it again.

### Unpack and run

The archive holds `hermitcrab` and `LICENSE` at its top level, so unpack it into a folder of its own:

```sh
mkdir hermitcrab-release && tar -xzf hermitcrab-osx-arm64.tar.gz -C hermitcrab-release
mkdir -p ~/.local/bin && mv hermitcrab-release/hermitcrab ~/.local/bin/
hermitcrab --version
```

If you downloaded the archive in a browser, macOS may refuse to run the binary. Clear the quarantine flag the
browser added, then try again:

```sh
xattr -d com.apple.quarantine ~/.local/bin/hermitcrab
```

If your shell can't find `hermitcrab`, add `~/.local/bin` to `PATH` in your shell's startup file (`~/.zshrc` on a
standard Mac).

## Build from source

{% if not site.buildFromSourceReady -%}
<p class="notice"><span class="label">Not yet.</span> The source isn't public yet, so these steps won't work until it
is. They're here so you know what to expect.</p>
{%- endif %}

You need git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Clone the
[repository]({{ site.repoUrl }}), then run HermitCrab straight from the source:

```sh
git clone {{ site.repoUrl }}.git
cd hermitcrab
dotnet run --project src/HermitCrab.Cli -- --version
```

Or build the same native binary a release ships. On Apple silicon:

```sh
dotnet publish src/HermitCrab.Cli -c Release -r osx-arm64
```

The binary is `hermitcrab` in `src/HermitCrab.Cli/bin/Release/net10.0/osx-arm64/publish/`. On an Intel Mac:

```sh
dotnet publish src/HermitCrab.Cli -c Release -r osx-x64
```

The binary is `hermitcrab` in `src/HermitCrab.Cli/bin/Release/net10.0/osx-x64/publish/`.

## After installing

Run `hermitcrab` in a terminal. On a new machine it installs its own prerequisites (Homebrew, git and chezmoi) after
showing you the plan, then asks for your spec repo. [Setting up a clean machine](/docs/setup/) has the details, and
[Using HermitCrab](/docs/using/) covers the status screen and the CLI.
