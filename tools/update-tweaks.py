#!/usr/bin/env python3
"""Updates the settings in the library, src/HermitCrab.Engine/Library/library.json, that the Add item screen offers.

macOS comes from yannbertrand/macos-defaults and Windows from ChrisTitusTech/winutil (both MIT; see library-NOTICE.txt)
and the per-user preferences in local_windows() and local_macos().
Whatever lands in the file ends up running on someone's machine, so nothing is copied through on trust: a macOS command
must be exactly one plain `defaults write` of a scalar, optionally restarting an app (best effort: no app to restart
isn't a failure), and Windows commands are written
here from the registry values, leaving out anything WinUtil runs as a script. Windows keeps to HKCU, because a chezmoi
script isn't elevated. Skips are printed, so a change upstream shows up as a count that moved.

Every tweak also carries `undo`, the data HermitCrab builds its save-before-set and Undo commands from: on macOS the
domain and key the `defaults write` names and the app it restarts; on Windows each registry value with WinUtil's
`OriginalValue` (null where WinUtil removes the value), which is what Undo falls back to when nothing was saved. `slot`
names the file the previous value is saved in, shared by the tweaks that write the same thing.

A published version of a setting never changes and never goes away, since a spec pins it (`tweak: id@2`) and Undo relies
on its check: a tweak that comes out different from its newest version is added as the next version, one upstream no
longer has keeps every version it had, and each new version gets its line in published.lock. The library's serial goes up
whenever the file changes. See src/HermitCrab.Engine/Library/README.md.

Needs: gh, signed in. Usage: python3 -I tools/update-tweaks.py   (then review the diff of library.json)
       python3 -I tools/update-tweaks.py --same-sources   regenerates from the commits library.json already records
       python3 -I tools/update-tweaks.py --local-only     rebuilds just the local pairs without fetching upstream
"""
import concurrent.futures
import hashlib
import json
import pathlib
import re
import subprocess
import sys

LIBRARY = pathlib.Path(__file__).resolve().parent.parent / "src/HermitCrab.Engine/Library"
OUT = LIBRARY / "library.json"
LOCK = LIBRARY / "published.lock"
MACOS = "yannbertrand/macos-defaults"
WINUTIL = "ChrisTitusTech/winutil"
SAFE = r'[^"$`\\\n]'
WRITE = re.compile(
    rf'(?P<write>defaults(?P<host> -currentHost)? write (?P<domain>[\w.-]+) "(?P<key>{SAFE}+)" -(?P<type>bool|int|float|string) "(?P<value>{SAFE}*)")(?: && killall (?P<restart>[A-Za-z]+))?')
READ = re.compile(rf'defaults(?P<host> -currentHost)? read (?P<domain>[\w.-]+) "(?P<key>{SAFE}+)"')
REG_SAFE = re.compile(r"^[^'`$\"\n]+$")


def gh(*args):
    return subprocess.run(["gh", "api", *args], check=True, capture_output=True, text=True, encoding="utf-8").stdout


def raw(repo, path, sha):
    return gh(f"repos/{repo}/contents/{path}?ref={sha}", "-H", "Accept: application/vnd.github.raw")


def head(repo):
    return gh(f"repos/{repo}/commits/HEAD", "--jq", ".sha").strip()


def slot(text):
    # One plain file name inside HermitCrab's undo folder, whatever upstream names a tweak: no separators, no "..", no
    # leading dot, nothing but letters, digits, dot, dash and underscore.
    name = re.sub(r"\.{2,}", ".", re.sub(r"[^A-Za-z0-9._-]+", "-", text)).strip("-.")
    if not name:
        sys.exit(f"no file name can be made from {text!r}")
    return name


def plain(text):
    text = re.sub(r"<[^>]+>", "", text).replace("`", "")
    return " ".join(text.split())


def expected(kind, value):
    if kind == "bool":
        return "1" if value.lower() in ("true", "yes", "1") else "0"
    if kind == "float":
        return f"{float(value):g}"
    return value


def restarted(write, app):
    """The write, then the app restarted to pick it up: best effort, since with nobody logged in at the desktop (over SSH,
    on a headless Mac) there's no Finder or Dock to restart, and killall exits 1 although the value is written."""
    return write if app is None else f"{write} && {{ killall {app} 2>/dev/null || true; }}"


def macos_page(path, text, skipped):
    title = re.search(r"^title: (.+?) \| (.+)$", text, re.M)
    read = re.search(r"## Read current value\s+```bash\n(.+?)\n```", text)
    if not title or not read or not (reader := READ.fullmatch(read.group(1).strip())):
        skipped["macOS: no plain read command"] += 1
        return []

    tested = re.search(r"Tested on macOS\*\*:\n\s+- (.+)", text)
    slug = re.sub(r"[^a-z0-9]+", "-", path.removeprefix("docs/").removesuffix(".md").lower()).strip("-")
    options = [o for o in re.finditer(r"^## Set to (.+?)\n(.*?)```bash\n(.+?)\n```", text, re.M | re.S)]
    choices = []
    for option in options:
        if "default" in option.group(1).lower():
            continue
        write = WRITE.fullmatch(option.group(3).strip())
        if not write or (write["domain"], write["key"], write["host"]) != (reader["domain"], reader["key"], reader["host"]):
            skipped["macOS: set isn't one plain defaults write"] += 1
            continue
        choices.append((option, write))

    result = []
    for option, write in choices:
        value = write["value"]
        result.append({
            "id": slug if len(choices) == 1 else f"{slug}-{re.sub(r'[^a-z0-9]+', '-', value.lower()).strip('-') or 'empty'}",
            "os": "macos",
            "category": plain(title[2]),
            "title": f"{plain(title[1])}: {value}",
            "description": plain(option.group(2)),
            "tested": tested.group(1).strip() if tested else None,
            "check": f'{read.group(1).strip()} 2>/dev/null | grep -qxF "{expected(write["type"], value)}"',
            "set": restarted(write["write"], write["restart"]),
            "undo": {
                "slot": slot(f"{write['domain']}.{write['key']}" + (".currentHost" if write["host"] else "")),
                "domain": write["domain"],
                "key": write["key"],
                "currentHost": bool(write["host"]),
                "restart": write["restart"],
            },
        })
    return result


def macos(sha, skipped):
    tree = json.loads(gh(f"repos/{MACOS}/git/trees/{sha}?recursive=1"))["tree"]
    pages = [t["path"] for t in tree if re.fullmatch(r"docs/[^/]+/[^/]+\.md", t["path"]) and not t["path"].endswith("index.md")]
    with concurrent.futures.ThreadPoolExecutor(8) as pool:
        texts = list(pool.map(lambda p: raw(MACOS, p, sha), pages))
    return [t for path, text in zip(pages, texts) for t in macos_page(path, text, skipped)]


def ps_value(entry, value):
    return value if entry["Type"] == "DWord" else f"'{value}'"


def ps_check(registry, field):
    tests = [f"((Get-ItemProperty '{r['Path']}' -ErrorAction SilentlyContinue).'{r['Name']}' -eq {ps_value(r, r[field])})" for r in registry]
    return f"exit [int](-not ({' -and '.join(tests)}))"


def ps_set(registry, field):
    steps = []
    for path in dict.fromkeys(r["Path"] for r in registry):
        # Only if it's missing: New-Item -Force on a key that exists empties it.
        steps.append(f"if (-not (Test-Path '{path}')) {{ New-Item -Path '{path}' -Force | Out-Null }}")
    steps += [f"Set-ItemProperty -Path '{r['Path']}' -Name '{r['Name']}' -Value {ps_value(r, r[field])} -Type {r['Type']} -Force" for r in registry]
    return "; ".join(steps)


def windows(sha, skipped, policies):
    tweaks = json.loads(raw(WINUTIL, "config/tweaks.json", sha).lstrip("﻿"), strict=False)
    result = []
    for name, tweak in tweaks.items():
        if not isinstance(tweak, dict):
            continue
        registry = tweak.get("registry")
        if "CAUTION" in (tweak.get("category") or ""):
            skipped["Windows: marked caution upstream"] += 1
        elif not registry or tweak.get("InvokeScript") or tweak.get("service") or tweak.get("UndoScript") or tweak.get("ScheduledTask"):
            skipped["Windows: runs a script or touches services"] += 1
        elif not all(r["Path"].startswith("HKCU:") for r in registry):
            skipped["Windows: needs elevation (HKLM)"] += 1
        elif any(re.search(r"\\Policies(\\|$)", r["Path"], re.IGNORECASE) for r in registry):
            # Only administrators can write HKCU's Policies keys: MachineSetting.cs has the ones Microsoft documents. One
            # published before this rule stays in the library (merge keeps it), and RetiredScripts there stops offering it.
            skipped["Windows: needs elevation (a Policies key)"] += 1
            slug = re.sub(r"(?<!^)(?=[A-Z])", "-", re.sub(r"^WPF(Toggle|Tweaks)", "", name)).lower()
            policies.update({f"windows-{slug}", f"windows-{slug}-on", f"windows-{slug}-off"})
        elif not all(r["Type"] in ("DWord", "String") and all(REG_SAFE.match(str(r[f])) for f in ("Path", "Name", "Value", "OriginalValue")) for r in registry):
            skipped["Windows: value not plain enough"] += 1
        else:
            slug = re.sub(r"(?<!^)(?=[A-Z])", "-", re.sub(r"^WPF(Toggle|Tweaks)", "", name)).lower()
            base = {"os": "windows", "category": plain(tweak["category"]), "description": plain(tweak["Description"]), "tested": None}
            title = plain(tweak["Content"])
            undo = {"slot": slot(f"windows-{slug}"), "registry": [
                {"path": r["Path"], "name": r["Name"], "type": r["Type"], "original": None if r["OriginalValue"] == "<RemoveEntry>" else str(r["OriginalValue"])}
                for r in registry]}
            if tweak.get("Type") != "Toggle":
                result.append({**base, "id": f"windows-{slug}", "title": title, "check": ps_check(registry, "Value"), "set": ps_set(registry, "Value"), "undo": undo})
                continue

            result.append({**base, "id": f"windows-{slug}-on", "title": f"{title}: on", "check": ps_check(registry, "Value"), "set": ps_set(registry, "Value"), "undo": undo})
            if any(r["OriginalValue"] == "<RemoveEntry>" for r in registry):
                skipped["Windows: no off value to set (toggle kept as on only)"] += 1
            else:
                result.append({**base, "id": f"windows-{slug}-off", "title": f"{title}: off", "check": ps_check(registry, "OriginalValue"), "set": ps_set(registry, "OriginalValue"), "undo": undo})
    return result


def local_windows():
    # Each setting starts with the usual Windows 11 default. Keep the values independent of
    # WinUtil's rollback conventions, especially for inverted flags and non-boolean choices.
    # https://learn.microsoft.com/en-us/windows/apps/develop/settings/settings-common
    # https://winhance.net/docs/features/customizations/{explorer,theme,taskbar}.html
    # The pull request that adds a setting lists the sources for its values and default.
    current = r"HKCU:\Software\Microsoft\Windows\CurrentVersion"
    advanced = current + r"\Explorer\Advanced"
    personalize = current + r"\Themes\Personalize"
    result = []

    def pair(category, slug, title, key, name, default, alternative, advice):
        choices(category, slug, title, key, name, default, alternative, advice=advice)

    def choices(category, slug, title, key, name, default, *alternatives, advice):
        base = f"windows-{slug}"
        undo = {"slot": base, "registry": [{"path": key, "name": name, "type": "DWord", "original": str(default[1])}]}
        for label, value in (default, *alternatives):
            registry = [{"Path": key, "Name": name, "Type": "DWord", "Value": str(value)}]
            result.append({
                "id": base + "-" + re.sub(r"[^a-z0-9]+", "-", label.lower().replace("'", "")).strip("-"),
                "os": "windows", "category": category, "title": f"{title} · {label}",
                "choice": label, "defaultChoice": default[0], "description": advice, "tested": None,
                "check": ps_check(registry, "Value"), "set": ps_set(registry, "Value"), "undo": undo,
            })

    pair("File Explorer", "file-extensions", "Known file extensions", advanced, "HideFileExt", ("Hidden", 1), ("Shown", 0),
         "Show extensions to distinguish files like report.pdf and report.exe. Hide them for shorter names.")
    pair("File Explorer", "hidden-files", "Hidden files and folders", advanced, "Hidden", ("Hidden", 2), ("Shown", 1),
         "Show items marked hidden, such as AppData and .git folders. Most dotfiles show either way. System files are separate.")
    pair("File Explorer", "protected-files", "Protected operating system files", advanced, "ShowSuperHidden", ("Hidden", 0), ("Shown", 1),
         "These are system files Windows needs to run. Show them only to inspect them: moving or deleting one can stop Windows starting.")
    pair("File Explorer", "full-path", "Title bar path", current + r"\Explorer\CabinetState", "FullPath", ("Folder name", 0), ("Full path", 1),
         "Show the full path to tell same-named folders apart. Use just the folder name for shorter titles.")
    pair("File Explorer", "status-bar", "Status bar", advanced, "ShowStatusBar", ("Shown", 1), ("Hidden", 0),
         "Show file counts and selection details at the bottom of the window or hide the bar for more space.")
    pair("File Explorer", "item-checkboxes", "Item checkboxes", advanced, "AutoCheckSelect", ("Hidden", 0), ("Shown", 1),
         "Show checkboxes to select several files without Ctrl. Hide them if you prefer keyboard selection.")
    pair("File Explorer", "restore-folders", "Restore folders at sign-in", advanced, "PersistBrowsers", ("Off", 0), ("On", 1),
         "Reopen your previous folders when you sign in or leave this off to start with a clear desktop.")
    pair("File Explorer", "open-to", "Open File Explorer to", advanced, "LaunchTo", ("Home", 2), ("This PC", 1),
         "Choose Home for recent files and pinned folders or This PC for drives and storage.")
    pair("File Explorer", "typing", "Typing in a folder", advanced, "TypeAhead", ("Select item", 0), ("Search", 1),
         "Select a matching name in the current folder or send what you type to the search box.")

    pair("Appearance", "app-theme", "App theme", personalize, "AppsUseLightTheme", ("Light", 1), ("Dark", 0),
         "Choose a light or dark background in apps that follow Windows. The taskbar has its own theme.")
    pair("Appearance", "system-theme", "Windows system theme", personalize, "SystemUsesLightTheme", ("Light", 1), ("Dark", 0),
         "Use a light or dark Start menu and taskbar independently of your app theme.")
    pair("Appearance", "transparency", "Transparency effects", personalize, "EnableTransparency", ("On", 1), ("Off", 0),
         "Turn on for translucent surfaces or off for solid backgrounds with less visual distraction.")
    pair("Appearance", "accent-borders", "Accent on title bars and borders", r"HKCU:\Software\Microsoft\Windows\DWM", "ColorPrevalence", ("Off", 0), ("On", 1),
         "Use your accent color to spot the active window or leave borders neutral.")

    pair("Taskbar", "taskbar-alignment", "Icon alignment", advanced, "TaskbarAl", ("Center", 1), ("Left", 0),
         "Choose Left for a fixed Start button position or Center for icons in the middle on Windows 11.")
    pair("Taskbar", "taskbar-badges", "App badges", advanced, "TaskbarBadges", ("Shown", 1), ("Hidden", 0),
         "Show unread counts on app icons or hide badges to reduce distractions.")
    pair("Taskbar", "taskbar-monitors", "Show taskbar on", advanced, "MMTaskbarEnabled", ("All displays", 1), ("Main display", 0),
         "Keep the taskbar within reach on every monitor or free up space on secondary displays.")
    pair("Taskbar", "clock-seconds", "Clock seconds", advanced, "ShowSecondsInSystemClock", ("Hidden", 0), ("Shown", 1),
         "Show seconds for precise timing on supported Windows 11 builds. Hide them to save power.")
    choices("Taskbar", "taskbar-app-buttons", "Taskbar apps on multiple displays", advanced, "MMTaskbarMode",
            ("All taskbars", 0), ("Main and window's taskbar", 1), ("Window's taskbar only", 2),
            advice="Show open apps on every monitor's taskbar or only on the screen their window is on. "
                   "Applies only when the taskbar shows on all displays.")
    choices("Taskbar", "taskbar-combine", "Combine buttons and hide labels", advanced, "TaskbarGlomLevel",
            ("Always", 0), ("When full", 1), ("Never", 2),
            advice="Combine an app's windows into one icon to save space or never combine to see each window's label.")
    choices("Taskbar", "taskbar-combine-other", "Combine buttons on other taskbars", advanced, "MMTaskbarGlomLevel",
            ("Always", 0), ("When full", 1), ("Never", 2),
            advice="The same choice for the taskbars on secondary displays, when the taskbar shows on all of them.")
    choices("Taskbar", "taskbar-small-buttons", "Smaller buttons", advanced, "IconSizePreference",
            ("When full", 2), ("Always", 0), ("Never", 1),
            advice="Shrink icons to fit more apps or keep them full size. Needs Windows 11 24H2 with the June 2025 update or later.")
    pair("Taskbar", "taskbar-flashing", "Flashing apps", advanced, "TaskbarFlashing", ("On", 1), ("Off", 0),
         "Flash an app's button when it needs attention. Turn off to avoid distraction.")
    pair("Taskbar", "taskbar-show-desktop", "Show desktop from far corner", advanced, "TaskbarSd", ("On", 1), ("Off", 0),
         "Select the far end of the taskbar to reveal the desktop. Turn off to avoid doing it by accident.")
    pair("Taskbar", "taskbar-share-window", "Share any window", advanced, "TaskbarSn", ("On", 1), ("Off", 0),
         "Share a window into a call from its taskbar button. Newer builds can limit it to some apps; that reads as Unknown.")

    pair("System", "run-dialog", "Run dialog (Win+R)", advanced + r"\TaskbarDeveloperSettings", "Run", ("Classic", 0), ("Modern", 1),
         "Use the new Run box or the classic one. Needs Windows 11 25H2 or 26H2 with the November 2026 update; rolls out gradually.")

    pair("Multitasking", "snap-assist", "Snap Assist suggestions", advanced, "SnapAssist", ("Shown", 1), ("Hidden", 0),
         "Suggest windows to fill the remaining space after snapping or hide suggestions to arrange them yourself.")
    pair("Multitasking", "snap-flyout", "Snap layouts on maximize hover", advanced, "EnableSnapAssistFlyout", ("Shown", 1), ("Hidden", 0),
         "Show layouts over the maximize button on Windows 11 or hide the popup if you use Win+Z.")
    pair("Multitasking", "snap-bar", "Snap bar at top of screen", advanced, "EnableSnapBar", ("Shown", 1), ("Hidden", 0),
         "Show layouts when dragging to the top on Windows 11 or hide the bar to avoid accidental activation.")
    return result


def local_macos():
    # Settings with named choices that macos-defaults doesn't have. Each writes one integer with the same plain
    # `defaults write` and check the imported pages use, so Undo puts back what was saved or deletes the key when it
    # wasn't set, which on a fresh Mac it isn't: macOS then uses the value of the choice `default` names.
    # The pull request that adds a setting lists the sources for its values and default.
    result = []

    # Choices are in the slider's order; `default` names the one macOS uses while the key isn't set. A title gives the
    # time a value stands for, in steps of 15 ms.
    def choices(category, slug, title, domain, key, positions, default, advice):
        undo = {"slot": slot(f"{domain}.{key}"), "domain": domain, "key": key, "currentHost": False, "restart": None}
        if default not in dict(positions):
            sys.exit(f"{slug}: no choice is the default {default!r}")
        for label, value in positions:
            write = f'defaults write {domain} "{key}" -int "{value}"'
            if not WRITE.fullmatch(write):
                sys.exit(f"not one plain defaults write: {write}")
            result.append({
                "id": slug + "-" + re.sub(r"[^a-z0-9]+", "-", label.lower()).strip("-"),
                "os": "macos", "category": category, "title": f"{title} · {label} ({value * 15} ms)",
                "choice": label, "defaultChoice": default, "description": advice, "tested": None,
                "check": f'defaults read {domain} "{key}" 2>/dev/null | grep -qxF "{value}"',
                "set": write, "undo": undo,
            })

    # System Settings › Keyboard. Key repeat rate's stops run 120, 90, 60, 30, 12, 6, 2 from Slow to Fast, after Off;
    # Delay until repeat's run 120, 94, 68, 35, 25, 15 from Long to Short. A fresh Mac has neither key and repeats at 6
    # after 25. The ends, the middle and the default are offered, with one step past each slider's end that sources
    # agree works (0 is reported not to on Sierra and later). Off is left out: sources disagree about which key it writes.
    choices("Keyboard", "keyboard-key-repeat-rate", "Key repeat rate", "NSGlobalDomain", "KeyRepeat",
            [("Slow", 120), ("Medium", 30), ("Standard", 6), ("Fast", 2), ("Faster than Settings", 1)], "Standard",
            "How fast a held key repeats (keyboard speed), from the next sign-in. "
            "Held letters may show accents instead: see Key held down behavior.")
    choices("Keyboard", "keyboard-repeat-delay", "Delay until repeat", "NSGlobalDomain", "InitialKeyRepeat",
            [("Long", 120), ("Medium", 68), ("Standard", 25), ("Short", 15), ("Shorter than Settings", 10)], "Standard",
            "How long a key is held before it repeats (keyboard speed), from the next sign-in. "
            "Very short delays can repeat a key on an ordinary tap.")
    return result


def fingerprint(entry):
    """What published.lock records of an entry: a SHA-256 of its JSON with sorted keys, no spaces and non-ASCII escaped.
    PublishedLibraryTests computes the same."""
    text = json.dumps(entry, sort_keys=True, separators=(",", ":"), ensure_ascii=True)
    return hashlib.sha256(text.encode("ascii")).hexdigest()


def newest_versions(settings):
    newest = {}
    for t in settings:
        if t["id"] not in newest or t["version"] > newest[t["id"]]["version"]:
            newest[t["id"]] = t
    return newest


def unversioned(entry):
    return {k: v for k, v in entry.items() if k != "version"}


def merge(published, generated, sort_key):
    """Every published version stays exactly as it is. A generated tweak that isn't its newest version becomes the next
    version; one no longer generated keeps the versions it has, since a spec may pin one of them."""
    newest = newest_versions(published)
    added = []
    for t in generated:
        latest = newest.get(t["id"])
        if latest is None or unversioned(latest) != t:
            added.append({"id": t["id"], "version": latest["version"] + 1 if latest else 1, **{k: v for k, v in t.items() if k != "id"}})
    settings = published + added
    newest = newest_versions(settings)
    settings.sort(key=lambda t: (sort_key(newest[t["id"]]), t["version"]))
    dropped = sorted(set(newest) - {t["id"] for t in generated})
    return settings, added, dropped


def update_lock(library):
    lines = LOCK.read_text(encoding="utf-8").splitlines() if LOCK.exists() else []
    listed = {(kind, ref): digest for kind, ref, digest in (line.split() for line in lines if line and not line.startswith("#"))}
    new = []
    for kind in ("settings", "recipes"):
        for entry in library[kind]:
            ref, digest = f"{entry['id']}@{entry['version']}", fingerprint(entry)
            if listed.get((kind, ref), digest) != digest:
                sys.exit(f"{kind} {ref} is published and has changed; a published version never changes. Restore it and add a new version.")
            if (kind, ref) not in listed:
                new.append(f"{kind} {ref} {digest}")
    if new:
        LOCK.write_text("\n".join(lines + new) + "\n", encoding="utf-8")
    return new


def main():
    local_only = sys.argv[1:] == ["--local-only"]
    library = json.loads(OUT.read_text(encoding="utf-8"))
    if local_only or sys.argv[1:] == ["--same-sources"]:
        shas = library["sources"]
    elif sys.argv[1:]:
        sys.exit("usage: update-tweaks.py [--same-sources | --local-only]")
    else:
        shas = {MACOS: head(MACOS), WINUTIL: head(WINUTIL)}

    class Count(dict):
        def __missing__(self, key):
            return 0

    skipped = Count()
    policies = set()
    imported = ([unversioned(t) for t in newest_versions(library["settings"]).values() if "defaultChoice" not in t] if local_only
                else macos(shas[MACOS], skipped) + windows(shas[WINUTIL], skipped, policies))
    # A local macOS setting's choices stay in its sliders' order, slow to fast, rather than in the order of their names.
    mac = local_macos()
    position = {t["id"]: i for i, t in enumerate(mac)}
    generated = imported + local_windows() + mac
    ids = [t["id"] for t in generated]
    if len(ids) != len(set(ids)):
        sys.exit(f"duplicate ids: {sorted({i for i in ids if ids.count(i) > 1})}")
    if missing := [t["id"] for t in generated if not t.get("undo")]:
        sys.exit(f"no undo for: {missing}")

    settings, added, dropped = merge(library["settings"], generated, lambda t: (
        t["os"], t["category"], t["title"].split(" · ")[0] if t["id"] in position else t["title"], position.get(t["id"], 0)))
    updated = {**library, "sources": shas, "settings": settings}
    if updated != library:
        updated["serial"] = library["serial"] + 1
    OUT.write_text(json.dumps(updated, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    locked = update_lock(updated)

    newest = newest_versions(settings).values()
    print(f"{len(newest)} settings: {sum(t['os'] == 'macos' for t in newest)} macOS, {sum(t['os'] == 'windows' for t in newest)} Windows; serial {updated['serial']}")
    for t in added:
        print(f"added    {t['id']}@{t['version']}")
    for i in dropped:
        print(f"kept     {i}: " + ("writes a Policies key, so it's not offered (MachineSetting.RetiredScripts), but a spec may pin it"
                                   if i in policies else "no longer upstream, but a spec may pin it"))
    print(f"locked   {len(locked)} new versions in {LOCK.name}")
    for reason, count in sorted(skipped.items()):
        print(f"skipped {count:3}  {reason}")


if __name__ == "__main__":
    main()
