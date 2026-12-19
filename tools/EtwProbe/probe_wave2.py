#!/usr/bin/env python3
"""Wave-2 structural hypotheses for the unsolicited mic stream:
  1. each handle (0x40/0x44/0x48) is an independent substream -> decode per handle
  2. handles form striped substreams -> concat per-handle streams
  3. byte order reversed within each 54B unit
  4. even/odd packet split
Scored by mean delta / RMS / clipping.

Usage: python probe_wave2.py [parsed.jsonl]
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

from decode_voice import VOICE_ATTRS
from probe_comprehensive import decode, mean_delta
from probe_autocorr import rms


def report(name: str, samples: list[int]) -> None:
    md = mean_delta(samples)
    r = rms([float(s) for s in samples])
    clip = 100.0 * sum(1 for s in samples if s >= 32767 or s <= -32768) / len(samples)
    flag = " <== LOOKS GOOD" if (md < 5000 and clip < 5 and r < 15000) else ""
    print(f"  {name:<46} mdelta={md:8.0f} rms={r:8.1f} clip={clip:5.1f}%{flag}")


def main() -> int:
    src = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture2.parsed.jsonl")
    rows = [json.loads(l) for l in src.read_text(encoding="utf-8").splitlines() if l.strip()]
    audio = [r for r in rows if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    packets = [bytes(int(p, 16) for p in (r.get("value") or "").split()) for r in audio]
    handles = sorted({r["attr"] for r in audio})

    def d54(pk: list[bytes]) -> bytes:
        return b"".join(p[5:59] for p in pk)

    # 1) per-handle independent streams
    for h in handles:
        pk = [p for r, p in zip(audio, packets) if r["attr"] == h]
        data = d54(pk)
        for hi in (True, False):
            report(f"per-handle 0x{h:04X} n={len(pk)} hi={hi}", decode(data, hi))

    # 2) striped: concat handles in first-appearance order
    order_handles = []
    for r in audio:
        if r["attr"] not in order_handles:
            order_handles.append(r["attr"])
    for combo in (order_handles, sorted(handles)):
        data = b"".join(d54([p for r, p in zip(audio, packets) if r["attr"] == h]) for h in combo)
        report(f"concat-handles {'/'.join(f'{h:04X}' for h in combo)} hi", decode(data, True))

    # 3) byte reversal within each 54B unit
    rev = b"".join(p[5:59][::-1] for p in packets)
    report("per-packet byte-reverse hi", decode(rev, True))
    report("per-packet byte-reverse lo", decode(rev, False))
    rev60 = b"".join(p[::-1] for p in packets)
    report("full-packet byte-reverse hi", decode(rev60, True))

    # 4) even/odd split
    evens = d54(packets[0::2])
    odds = d54(packets[1::2])
    report("evens-then-odds hi", decode(evens + odds, True))
    report("odds-then-evens hi", decode(odds + evens, True))

    # 5) per-packet byte-reverse with reset per 54B
    report("per-packet byte-reverse hi reset54", decode(rev, True, reset_every=108))  # 54B=108 samples
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
