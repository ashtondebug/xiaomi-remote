#!/usr/bin/env python3
"""Decode using the 54-byte data field (dropping the trailing 0x00 pad byte
that probe_frames found at payload offset 54 of every 55-byte unit).

Usage:
  python probe_data.py [parsed.jsonl] [out_prefix]
"""
from __future__ import annotations

import json
import struct
import sys
import wave
from pathlib import Path

from decode_voice import VOICE_ATTRS, decode_adpcm, SAMPLE_RATE
from probe_autocorr import lag1_corr, rms, bit_shift


def stats(samples: list[int]) -> tuple[float, float, float]:
    if not samples:
        return 0.0, 0.0, 100.0
    corr = lag1_corr([float(s) for s in samples])
    r = rms([float(s) for s in samples])
    clip = 100.0 * sum(1 for s in samples if s >= 32767 or s <= -32768) / len(samples)
    return corr, r, clip


def write_wav(path: Path, samples: list[int]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SAMPLE_RATE)
        w.writeframes(struct.pack(f"<{len(samples)}h", *samples))


def main() -> int:
    src = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture2.parsed.jsonl")
    prefix = sys.argv[2] if len(sys.argv) > 2 else "logs/voice-decode-2"
    rows = [json.loads(l) for l in src.read_text(encoding="utf-8").splitlines() if l.strip()]
    audio = [r for r in rows if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    packets = [bytes(int(p, 16) for p in (r.get("value") or "").split()) for r in audio]

    # sanity: trailer constancy
    trailers = {p[59] for p in packets if len(p) >= 60}
    print(f"packets={len(packets)} trailer_values={sorted(trailers)}")

    data54 = b"".join(p[5:59] for p in packets)
    print(f"data54 bytes={len(data54)}")

    best: list[tuple] = []
    for name, stream in (("data54", data54),):
        for shift in range(0, 8):
            d = bit_shift(stream, shift) if shift else stream
            samples = decode_adpcm(d)
            corr, r, clip = stats(samples)
            print(f"  {name} hi shift={shift}: lag1={corr:+.3f} rms={r:9.1f} clip={clip:5.1f}%")
            best.append((corr, r, clip, shift, samples))
        # lo-nibble too (data only, no shift)
        from probe_variants import decode as vdecode  # reuse variant decoder
        samples = vdecode(stream, lo_first=True, reset_per_packet=False, packets=[stream])
        corr, r, clip = stats(samples)
        print(f"  {name} lo shift=0: lag1={corr:+.3f} rms={r:9.1f} clip={clip:5.1f}%")
        best.append((corr, r, clip, -1, samples))

    # pick by: corr in speech range, no clipping storm, sane rms
    plausible = [b for b in best if 0.70 <= b[0] <= 0.999 and b[2] < 2.0 and 100 <= b[1] <= 15000]
    plausible.sort(key=lambda b: -b[0])
    print(f"plausible candidates: {len(plausible)}")
    for corr, r, clip, shift, _ in plausible[:5]:
        print(f"  shift={shift} lag1={corr:+.3f} rms={r:.1f} clip={clip:.1f}%")

    # always write top-3 by (plausible first, else by lowest clip) for listening
    candidates = plausible[:3] if plausible else sorted(best, key=lambda b: b[2])[:3]
    for i, (corr, r, clip, shift, samples) in enumerate(candidates, 1):
        out = Path(f"{prefix}-s{shift}.wav")
        write_wav(out, samples)
        print(f"  wrote {out.resolve()} (lag1={corr:+.3f} rms={r:.1f} clip={clip:.1f}%)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
