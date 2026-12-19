#!/usr/bin/env python3
"""Probe decode variants (header length / nibble order / state reset) on a capture
and report RMS + clipping for each, so the correct framing can be picked empirically
(same methodology as RemoteMapper: correct decode = low RMS, ~0% clipping).

Usage:
  python probe_variants.py [parsed.jsonl]
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

from decode_voice import STEP_TABLE, INDEX_TABLE, VOICE_ATTRS


def decode(data: bytes, lo_first: bool, reset_per_packet: bool, packets: list[bytes]) -> list[int]:
    pred = 0
    step_index = 0
    out: list[int] = []

    def nibbles(byte: int):
        return (byte & 0x0F, byte >> 4) if lo_first else (byte >> 4, byte & 0x0F)

    def step_decode(chunks: list[bytes]) -> list[int]:
        nonlocal pred, step_index
        res = []
        for chunk in chunks:
            for byte in chunk:
                for nibble in nibbles(byte):
                    step = STEP_TABLE[step_index]
                    diff = step >> 3
                    if nibble & 1:
                        diff += step >> 2
                    if nibble & 2:
                        diff += step >> 1
                    if nibble & 4:
                        diff += step
                    if nibble & 8:
                        pred -= diff
                    else:
                        pred += diff
                    if pred > 32767:
                        pred = 32767
                    elif pred < -32768:
                        pred = -32768
                    step_index += INDEX_TABLE[nibble]
                    step_index = max(0, min(88, step_index))
                    res.append(pred)
        return res

    if reset_per_packet:
        for p in packets:
            pred, step_index = 0, 0
            out.extend(step_decode([p]))
        return out
    return step_decode([data])


def stats(samples: list[int]) -> tuple[int, int, float]:
    if not samples:
        return 0, 0, 0.0
    peak = max(abs(s) for s in samples)
    rms = int((sum(s * s for s in samples) / len(samples)) ** 0.5)
    clipped = sum(1 for s in samples if s >= 32767 or s <= -32768)
    return peak, rms, 100.0 * clipped / len(samples)


def main() -> int:
    path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture.parsed.jsonl")
    rows = [json.loads(l) for l in path.read_text(encoding="utf-8").splitlines() if l.strip()]
    audio = [r for r in rows if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    packets = [bytes(int(p, 16) for p in (r.get("value") or "").split()) for r in audio]
    print(f"packets={len(packets)} lens={sorted(set(len(p) for p in packets))}")

    results = []
    for header in (0, 3, 4, 5, 6):
        chunks = [p[header:] for p in packets if len(p) > header]
        stream = b"".join(chunks)
        for lo in (False, True):
            for reset in (False, True):
                samples = decode(stream, lo, reset, chunks)
                peak, rms, clip = stats(samples)
                results.append((header, lo, reset, len(samples), peak, rms, clip))

    print(f"{'hdr':>3} {'nib':>4} {'reset':>5} {'samples':>8} {'peak':>6} {'rms':>6} {'clip%':>6}")
    for header, lo, reset, n, peak, rms, clip in results:
        print(f"{header:>3} {'lo' if lo else 'hi':>4} {str(reset):>5} {n:>8} {peak:>6} {rms:>6} {clip:>6.1f}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
