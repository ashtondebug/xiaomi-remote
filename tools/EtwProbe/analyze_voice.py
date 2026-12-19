#!/usr/bin/env python3
"""Analyze a voice-capture parse (voice-capture.parsed.jsonl) for the ATVV mic stream.

Usage:
  python analyze_voice.py [parsed.jsonl]

Reports:
  - all (conn, opcode, attr) groups with counts, lengths, first/last time
  - voice key (attr 0x002E) edges with usages and timestamps
  - audio window: duration, bytes, packets/s, bytes/s (vs 8000 B/s realtime need)
  - per-handle audio header bytes (b0,b1,b2..b4) sequences
  - any non-NOTIFY ATT operations (writes / CCCD writes) -> handshake evidence
"""
from __future__ import annotations

import json
import sys
from collections import Counter, defaultdict
from pathlib import Path

VOICE_ATTRS = {0x003C, 0x0040, 0x0044, 0x0048}
KEY_ATTR = 0x002E
MOUSE_ATTRS = {0x0018, 0x001D}


def parse_time(s: str) -> float:
    # "2026-12-18 21:00:18.312" local
    from datetime import datetime
    return datetime.strptime(s, "%Y-%m-%d %H:%M:%S.%f").timestamp()


def main() -> int:
    path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture.parsed.jsonl")
    rows = []
    with path.open(encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                rows.append(json.loads(line))
            except json.JSONDecodeError:
                pass
    print(f"records: {len(rows)}")

    # 1) group inventory
    groups: dict[tuple, dict] = {}
    for r in rows:
        key = (r.get("conn"), r.get("opcode_name"), r.get("attr"), r.get("value_len"))
        g = groups.setdefault(key, {"n": 0, "first": None, "last": None})
        t = r.get("time_local")
        g["n"] += 1
        if g["first"] is None:
            g["first"] = t
        g["last"] = t

    print("\n== groups (conn, opcode, attr, len) ==")
    for key in sorted(groups, key=lambda k: (k[0] or 0, k[2] or 0, k[1] or "")):
        conn, op, attr, ln = key
        g = groups[key]
        if attr in MOUSE_ATTRS:
            continue  # mouse noise, skip detail
        print(f"  conn=0x{conn:04X} {op:<10} attr=0x{(attr or 0):04X} len={ln:<4} n={g['n']:<5} {g['first']} .. {g['last']}")

    # 2) non-NOTIFY operations (handshake / CCCD evidence)
    print("\n== non-NOTIFY ATT operations ==")
    non_notify = [r for r in rows if r.get("opcode_name") not in ("NOTIFY", "INDICATE")]
    if not non_notify:
        print("  (none)")
    for r in non_notify[:60]:
        val = (r.get("value") or "").replace(" ", "")
        print(f"  {r['time_local']} conn=0x{r.get('conn', 0):04X} {r.get('opcode_name')} "
              f"attr=0x{(r.get('attr') or 0):04X} len={r.get('value_len')} val={val[:48]}")

    # 3) voice key edges
    print("\n== voice key (attr 0x002E) edges ==")
    edges = []
    for r in rows:
        if r.get("attr") != KEY_ATTR:
            continue
        parts = (r.get("value") or "").split()
        usages = [p for p in parts[2:] if p not in ("00",)]
        edges.append((r["time_local"], usages, r.get("conn")))
    for t, us, conn in edges[:40]:
        print(f"  {t} conn=0x{conn:04X} usages={us if us else '(release)'}")

    # 4) audio window stats
    audio = [r for r in rows if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    print(f"\n== audio frames: {len(audio)} ==")
    if audio:
        t0 = parse_time(audio[0]["time_local"])
        t1 = parse_time(audio[-1]["time_local"])
        dur = max(t1 - t0, 1e-6)
        total = sum(r.get("value_len") or 0 for r in audio)
        print(f"  window: {audio[0]['time_local']} .. {audio[-1]['time_local']}  duration={dur:.3f}s")
        print(f"  bytes={total}  rate={total/dur:.0f} B/s (realtime need ~8000 B/s)  "
              f"packets/s={len(audio)/dur:.1f}")

        # per-handle detail + header sequence
        print("\n== audio header bytes per handle (first 24 each) ==")
        by_handle: dict[int, list] = defaultdict(list)
        for r in audio:
            by_handle[r["attr"]].append(r)
        for attr in sorted(by_handle):
            rs = by_handle[attr]
            print(f"  attr=0x{attr:04X} n={len(rs)} lens={sorted(set(x['value_len'] for x in rs))}")
            for r in rs[:24]:
                parts = (r.get("value") or "").split()
                hdr = " ".join(parts[:5])
                print(f"    {r['time_local'][11:23]} hdr=[{hdr}] len={r['value_len']}")

        # byte1 value distribution across all audio
        b1 = Counter()
        b0 = Counter()
        b2 = Counter()
        for r in audio:
            parts = (r.get("value") or "").split()
            if len(parts) >= 5:
                b0[parts[0]] += 1
                b1[parts[1]] += 1
                b2[parts[2]] += 1
        print(f"\n  byte0 values: {dict(b0)}")
        print(f"  byte1 values: {dict(sorted(b1.items(), key=lambda kv: -kv[1]))}")
        print(f"  byte2 values: {dict(b2)}")

        # inter-arrival histogram (ms buckets)
        times = [parse_time(r["time_local"]) for r in audio]
        gaps = [(times[i + 1] - times[i]) * 1000 for i in range(len(times) - 1)]
        if gaps:
            buckets = Counter()
            for g in gaps:
                buckets[min(int(g // 5) * 5, 100)] += 1
            print(f"\n  inter-arrival ms (bucket:count): {dict(sorted(buckets.items()))}")

        # does concatenation of consecutive 60B chunks form 120B frames?
        print("\n== first 8 audio packets raw (value) ==")
        for r in audio[:8]:
            print(f"  {r['time_local'][11:23]} attr=0x{r['attr']:04X} {(r.get('value') or '')[:119]}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
