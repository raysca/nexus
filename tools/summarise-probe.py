#!/usr/bin/env python3
"""Merge the Task 0 probe logs into one timeline per scenario.

Reads hooks.jsonl, topology.jsonl, audio.jsonl and markers.jsonl from the probe folder
(default: %ProgramData%\\Nexus\\probe) and prints a Markdown report: for each scenario
marker, every hook call, display change and audio change after it, with the time since
the marker.

    python tools/summarise-probe.py [probe-folder] > probe-report.md
"""

from __future__ import annotations

import json
import os
import sys
from datetime import datetime
from pathlib import Path


def default_dir() -> Path:
    base = os.environ.get("ProgramData", r"C:\ProgramData")
    return Path(base) / "Nexus" / "probe"


def parse_time(value: str) -> datetime:
    # .NET writes 7 fractional digits; Python accepts at most 6.
    if "." in value:
        head, rest = value.split(".", 1)
        count = 0
        while count < len(rest) and rest[count].isdigit():
            count += 1
        digits, tz = rest[:count], rest[count:]
        value = f"{head}.{digits[:6].ljust(6, '0')}{tz}"
    return datetime.fromisoformat(value.replace("Z", "+00:00"))


def load(folder: Path, name: str) -> list[dict]:
    path = folder / name
    if not path.exists():
        return []
    entries = []
    with path.open(encoding="utf-8-sig") as handle:
        for number, line in enumerate(handle, 1):
            line = line.strip()
            if not line:
                continue
            try:
                entry = json.loads(line)
            except json.JSONDecodeError:
                print(f"<!-- skipped bad line {number} in {name} -->")
                continue
            entry["_at"] = parse_time(entry["at"])
            entries.append(entry)
    return entries


def display_label(d: dict) -> str:
    name = d.get("friendlyName") or d.get("key") or f"{d.get('adapterLuid')}:{d.get('targetId')}"
    flags = []
    if d.get("primary"):
        flags.append("primary")
    if d.get("isVirtual"):
        flags.append("virtual")
    if d.get("hdrEnabled"):
        flags.append("HDR")
    size = f"{d.get('width')}x{d.get('height')}"
    rate = ""
    if d.get("refreshDenominator"):
        rate = f"@{d['refreshNumerator'] / d['refreshDenominator']:.2f}Hz"
    return f"{name} {size}{rate}" + (f" ({', '.join(flags)})" if flags else "")


def display_key(d: dict) -> str:
    return f"{d.get('adapterLuid')}:{d.get('targetId')}"


def describe_topology(previous: dict | None, current: dict) -> list[str]:
    snap = current["snapshot"]
    if snap.get("error"):
        return [f"topology error: {snap['error']}"]
    now = {display_key(d): d for d in snap.get("displays", [])}
    if previous is None:
        lines = ["displays at start: " + " | ".join(display_label(d) for d in now.values())]
    else:
        before = {display_key(d): d for d in previous["snapshot"].get("displays", [])}
        lines = []
        for key, d in now.items():
            if key not in before:
                lines.append(f"display added: {display_label(d)}")
            elif before[key] != d:
                changed = [k for k in d if before[key].get(k) != d.get(k)]
                lines.append(f"display changed: {display_label(d)} [{', '.join(changed)}]")
        for key, d in before.items():
            if key not in now:
                lines.append(f"display removed: {display_label(d)}")
    if previous is not None and previous["snapshot"].get("powerPlan") != snap.get("powerPlan"):
        lines.append(f"power plan: {snap.get('powerPlan')}")
    return lines or ["topology changed (no display difference found)"]


def describe_audio(previous: dict | None, current: dict) -> list[str]:
    snap = current["snapshot"]
    if snap.get("error"):
        return [f"audio error: {snap['error']}"]
    now = {(e["flow"], e["role"]): e for e in snap.get("endpoints", [])}
    if previous is None:
        render = [f"{e['role']}={e.get('friendlyName')}" for e in now.values() if e["flow"] == "render"]
        return ["audio out at start: " + ", ".join(render)]
    before = {(e["flow"], e["role"]): e for e in previous["snapshot"].get("endpoints", [])}
    lines = []
    for key, e in now.items():
        old = before.get(key, {})
        if old.get("deviceId") != e.get("deviceId"):
            lines.append(f"audio {e['flow']}/{e['role']}: {old.get('friendlyName')} -> {e.get('friendlyName')}")
    return lines or ["audio changed (no endpoint difference found)"]


def describe_hook(entry: dict) -> list[str]:
    env = entry.get("env") or {}
    head = (
        f"HOOK {entry.get('verb', '?').upper()} (user {entry.get('user')}, "
        f"integrity {entry.get('integrity')}, session {entry.get('sessionId')}, "
        f"parent {entry.get('parent')}, {entry.get('elapsedMs', 0):.0f} ms)"
    )
    lines = [head]
    for name, value in env.items():
        lines.append(f"    {name}={value}")
    return lines


def main() -> int:
    folder = Path(sys.argv[1]) if len(sys.argv) > 1 else default_dir()
    hooks = load(folder, "hooks.jsonl")
    topology = load(folder, "topology.jsonl")
    audio = load(folder, "audio.jsonl")
    markers = [m for m in load(folder, "markers.jsonl") if m.get("type") == "marker"]

    events: list[tuple[datetime, str, list[str]]] = []
    prev_topology = None
    for entry in topology:
        events.append((entry["_at"], "display", describe_topology(prev_topology, entry)))
        prev_topology = entry
    prev_audio = None
    for entry in audio:
        events.append((entry["_at"], "audio", describe_audio(prev_audio, entry)))
        prev_audio = entry
    for entry in hooks:
        if entry.get("type") == "hook":
            events.append((entry["_at"], "hook", describe_hook(entry)))
        else:
            events.append((entry["_at"], "hook", [f"HOOK ERROR: {entry.get('error', '')[:300]}"]))
    events.sort(key=lambda e: e[0])

    print(f"# Apollo probe timeline\n\nSource: `{folder}`\n")
    if not events:
        print("No probe data found.")
        return 1

    sections: list[tuple[str, datetime | None, datetime | None]] = []
    if markers:
        first = markers[0]["_at"]
        if events[0][0] < first:
            sections.append(("Before the first marker", None, first))
        for index, marker in enumerate(markers):
            end = markers[index + 1]["_at"] if index + 1 < len(markers) else None
            sections.append((f"Scenario {marker['label']}", marker["_at"], end))
    else:
        sections.append(("All events (no scenario markers)", None, None))

    for title, start, end in sections:
        chosen = [e for e in events if (start is None or e[0] >= start) and (end is None or e[0] < end)]
        print(f"## {title}\n")
        if start is not None:
            print(f"Marker at {start.astimezone().strftime('%H:%M:%S.%f')[:-3]} local.\n")
        if not chosen:
            print("No events.\n")
            continue
        origin = start or chosen[0][0]
        print("| +seconds | source | event |\n| ---: | --- | --- |")
        for at, source, lines in chosen:
            offset = (at - origin).total_seconds()
            text = "<br>".join(line.replace("|", "\\|") for line in lines)
            print(f"| {offset:7.2f} | {source} | {text} |")
        print()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
