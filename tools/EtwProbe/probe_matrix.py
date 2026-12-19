#!/usr/bin/env python3
"""Full matrix: header length (0..7 bytes) x bit offset (0..7 bits) on the payload
stream, scored by lag-1 autocorrelation + clipping. Shortlist candidates for
listening tests.

Usage:
  python probe_matrix.py [parsed.jsonl]
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

from decode_voice import VOICE_ATTRS, decode_adpcm
from probe_autocorr import lag1_corr, rms, bit_shift


def score(samples: list[int]) -> tuple[float, float, float]:
    if not samples:
        return 0.0, 0.0, 100.0
    corr = lag1_corr([float(s) for s in samples])
    r = rms([float(s) for s in samples])
    clip = 100.0 * sum(1 for s in samples if s >= 32767 or s <= -32768) / len(samples)
    return corr, r, clip


def main() -> int:
    path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture.parsed.jsonl")
    rows = [json.loads(l) for l in path.read_text(encoding="utf-8").splitlines() if l.strip()]
    audio = [r for r in rows if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    packets = [bytes(int(p, 16) for p in (r.get("value") or "").split()) for r in audio]

    results = []
    for header in range(0, 8):
        stream = b"".join(p[header:] for p in packets if len(p) > header)
        for shift in range(0, 8):
            data = bit_shift(stream, shift) if shift else stream
            samples = decode_adpcm(data)
            corr, r, clip = score(samples)
            results.append((header, shift, corr, r, clip))

    # plausible-signal filter: strong correlation, sane loudness, no clipping storm
    print(f"{'hdr':>3} {'shift':>5} {'lag1':>7} {'rms':>9} {'clip%':>6}  verdict")
    plausible = []
    for header, shift, corr, r, clip in results:
        ok = 0.70 <= corr <= 0.999 and 200 <= r <= 12000 and clip < 2.0
        mark = " <== plausible" if ok else ""
        if ok:
            plausible.append((header, shift, corr, r, clip))
        if ok or (header, shift) in ((5, 0), (5, 1), (5, 2)):
            print(f"{header:>3} {shift:>5} {corr:>+7.3f} {r:9.1f} {clip:6.1f}{mark}")
    if not plausible:
        print("(no variant passed the plausible filter)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
