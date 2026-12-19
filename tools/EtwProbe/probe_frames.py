#!/usr/bin/env python3
"""Frame structure probe for the unsolicited ATVV-like stream.

1. verify counter cycle (08,38,c8,f8) -> detect lost/reordered packets
2. byte-position constancy analysis (ByteUnique method) over candidate frame
   sizes to reveal embedded per-frame headers:
     - 55/110/165/220 (payload units, 220 = 4-packet counter group)
     - 120/240/440 (ATVV v0.4 frame_size=120 family)
3. report positions whose byte value is constant across frames

Usage:
  python probe_frames.py [parsed.jsonl]
"""
from __future__ import annotations

import json
import sys
from collections import Counter
from pathlib import Path

from decode_voice import VOICE_ATTRS

COUNTER_CYCLE = [0x08, 0x38, 0xC8, 0xF8]
HEADER_LEN = 5


def main() -> int:
    path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture2.parsed.jsonl")
    rows = [json.loads(l) for l in path.read_text(encoding="utf-8").splitlines() if l.strip()]
    audio = [r for r in rows if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    packets = [bytes(int(p, 16) for p in (r.get("value") or "").split()) for r in audio]
    print(f"packets={len(packets)}")

    # 1) counter cycle / loss
    counters = [p[1] for p in packets if len(p) > 1]
    bad_pos = [i for i, c in enumerate(counters) if c != COUNTER_CYCLE[i % 4]]
    print(f"counter mismatches vs strict cycle: {len(bad_pos)}")
    if bad_pos:
        for i in bad_pos[:20]:
            print(f"  idx={i} expect={COUNTER_CYCLE[i % 4]:02x} got={counters[i]:02x} "
                  f"t={audio[i]['time_local'][11:23]} attr=0x{audio[i]['attr']:04X}")
    # header static bytes check
    static = []
    for pos in range(HEADER_LEN):
        vals = Counter(p[pos] for p in packets if len(p) > pos)
        static.append(vals.most_common(1)[0])
    print(f"packet header byte constancy: {[(v, n) for v, n in static]}")

    # 2) payload + frame reshaping
    payload = b"".join(p[HEADER_LEN:] for p in packets)
    print(f"payload bytes={len(payload)}")

    def constancy(data: bytes, unit: int, max_report: int = 8) -> None:
        frames = [data[i:i + unit] for i in range(0, len(data) - unit + 1, unit)]
        if len(frames) < 4:
            print(f"  unit={unit}: only {len(frames)} frames, skip")
            return
        hits = []
        for pos in range(unit):
            vals = Counter(f[pos] for f in frames if len(f) > pos)
            top_val, top_n = vals.most_common(1)[0]
            if top_n >= max(4, int(0.9 * len(frames))):
                hits.append((pos, top_val, top_n, len(frames)))
        if hits:
            print(f"  unit={unit}: {len(frames)} frames -> constant positions: "
                  + ", ".join(f"[@{p}=0x{v:02x} {n}/{tot}]" for p, v, n, tot in hits[:max_report]))
        else:
            # show the most-constant positions for context
            best = []
            for pos in range(unit):
                vals = Counter(f[pos] for f in frames if len(f) > pos)
                top_val, top_n = vals.most_common(1)[0]
                best.append((top_n, pos, top_val))
            best.sort(reverse=True)
            print(f"  unit={unit}: {len(frames)} frames -> no constant position "
                  f"(best: " + ", ".join(f"@{p}=0x{v:02x} {n}/{len(frames)}" for n, p, v in best[:3]) + ")")

    print("constancy by frame size (payload):")
    for unit in (55, 110, 165, 220, 120, 240, 440):
        constancy(payload, unit)

    # also try alignments: start offsets 0..5 for unit=120 and 220
    print("constancy for unit=120 with start offsets:")
    for off in range(0, 6):
        constancy(payload[off:], 120, max_report=4)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
