#!/usr/bin/env python3
"""Discriminate candidate payload interpretations by lag-1 autocorrelation.

Real speech/PCM (and correctly decoded ADPCM) has strong positive lag-1
autocorrelation between consecutive samples; misdecoded noise has ~0.

Candidates:
  - IMA/DVI ADPCM hi-first, header=5 (baseline, known bad by RMS)
  - IMA with bit-shift offsets 1..7 (in case framing is not byte-aligned)
  - raw u8 PCM @ 8 kHz  (8000 B/s = 8 kHz x 8 bit)
  - raw s16le @ 4 kHz   (8000 B/s = 4 kHz x 16 bit)
  - raw s16be @ 4 kHz
Usage:
  python probe_autocorr.py [parsed.jsonl]
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

from decode_voice import VOICE_ATTRS, decode_adpcm


def lag1_corr(xs: list[float]) -> float:
    n = len(xs)
    if n < 3:
        return 0.0
    mean = sum(xs) / n
    dx = [x - mean for x in xs]
    num = sum(dx[i] * dx[i + 1] for i in range(n - 1))
    den = sum(x * x for x in dx)
    return num / den if den else 0.0


def rms(xs: list[float]) -> float:
    return (sum(x * x for x in xs) / max(len(xs), 1)) ** 0.5


def bit_shift(data: bytes, shift: int) -> bytes:
    """Drop the first `shift` bits of the stream (shift in 1..7)."""
    if shift == 0:
        return data
    out = bytearray()
    acc = 0
    bits = 0
    for byte in data:
        acc = (acc << 8) | byte
        bits += 8
        if bits > shift:
            bits -= shift
            out.append((acc >> bits) & 0xFF)
            acc &= (1 << bits) - 1
            # keep only what's needed for continuation
    return bytes(out)


def report(name: str, samples: list[int]) -> None:
    if not samples:
        print(f"  {name:<34} (empty)")
        return
    corr = lag1_corr([float(s) for s in samples])
    r = rms([float(s) for s in samples])
    print(f"  {name:<34} n={len(samples):<7} lag1={corr:+.3f} rms={r:8.1f}")


def main() -> int:
    path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture.parsed.jsonl")
    rows = [json.loads(l) for l in path.read_text(encoding="utf-8").splitlines() if l.strip()]
    audio = [r for r in rows if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    packets = [bytes(int(p, 16) for p in (r.get("value") or "").split()) for r in audio]
    payloads5 = b"".join(p[5:] for p in packets)
    print(f"packets={len(packets)} payload_bytes={len(payloads5)}")

    print("IMA/DVI ADPCM variants:")
    report("hdr5 hi", decode_adpcm(payloads5))
    for shift in range(1, 8):
        report(f"hdr5 hi bitshift={shift}", decode_adpcm(bit_shift(payloads5, shift)))

    print("raw interpretations:")
    u8 = [(b - 128) << 8 for b in payloads5]
    report("u8 PCM @8kHz (as s16)", u8)
    if len(payloads5) >= 2:
        s16le = [int.from_bytes(payloads5[i:i + 2], "little", signed=True)
                 for i in range(0, len(payloads5) - 1, 2)]
        s16be = [int.from_bytes(payloads5[i:i + 2], "big", signed=True)
                 for i in range(0, len(payloads5) - 1, 2)]
        report("s16le @4kHz", s16le)
        report("s16be @4kHz", s16be)

    # reference: synthetic speech-like signal sanity check (sine)
    import math
    sine = [int(12000 * math.sin(2 * math.pi * 440 * i / 16000)) for i in range(4000)]
    report("[ref] sine 440Hz", sine)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
