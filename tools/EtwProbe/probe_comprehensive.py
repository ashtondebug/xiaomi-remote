#!/usr/bin/env python3
"""Comprehensive candidate scan for the unsolicited mic stream.

Combines framings x packet orders x nibble order x byte transforms x decoder
state policy, scored by:
  - mean delta (flydog's sawtooth metric: wrong nibble order/alignment -> huge)
  - RMS + clipping (RemoteMapper's criterion)
  - speech-likeness: fraction of low-energy (pause) samples

Writes the top candidates as WAV for listening tests.

Usage:
  python probe_comprehensive.py [parsed.jsonl] [out_prefix]
"""
from __future__ import annotations

import json
import struct
import sys
import wave
from pathlib import Path

from decode_voice import VOICE_ATTRS, decode_adpcm, SAMPLE_RATE
from probe_autocorr import lag1_corr, rms


def decode(data: bytes, hi: bool, reset_every: int = 0) -> list[int]:
    """reset_every: reset decoder state every N bytes (0 = continuous)."""
    from decode_voice import STEP_TABLE, INDEX_TABLE
    pred, step_index = 0, 0
    out: list[int] = []
    count = 0
    for byte in data:
        nibs = (byte >> 4, byte & 0xF) if hi else (byte & 0xF, byte >> 4)
        for nibble in nibs:
            if reset_every and count and count % reset_every == 0:
                pred, step_index = 0, 0
            step = STEP_TABLE[step_index]
            diff = step >> 3
            if nibble & 1:
                diff += step >> 2
            if nibble & 2:
                diff += step >> 1
            if nibble & 4:
                diff += step
            pred = pred - diff if nibble & 8 else pred + diff
            if pred > 32767:
                pred = 32767
            elif pred < -32768:
                pred = -32768
            step_index = max(0, min(88, step_index + INDEX_TABLE[nibble & 7]))
            out.append(pred)
            count += 1
    return out


def mean_delta(samples: list[int]) -> float:
    if len(samples) < 2:
        return 0.0
    return sum(abs(samples[i + 1] - samples[i]) for i in range(len(samples) - 1)) / (len(samples) - 1)


def transform(data: bytes, kind: str) -> bytes:
    if kind == "none":
        return data
    if kind == "swap16":
        out = bytearray(data)
        for i in range(0, len(out) - 1, 2):
            out[i], out[i + 1] = out[i + 1], out[i]
        return bytes(out)
    if kind == "bitrev":
        table = [int(f"{b:08b}"[::-1], 2) for b in range(256)]
        return bytes(table[b] for b in data)
    raise ValueError(kind)


def order(packets: list[bytes], kind: str) -> list[bytes]:
    if kind == "as-is":
        return packets
    if kind == "rev4":
        out = []
        for i in range(0, len(packets), 4):
            out.extend(reversed(packets[i:i + 4]))
        return out
    if kind == "rev2":
        out = []
        for i in range(0, len(packets), 2):
            out.extend(reversed(packets[i:i + 2]))
        return out
    if kind == "rev-all":
        return list(reversed(packets))
    raise ValueError(kind)


def write_wav(path: Path, samples: list[int]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SAMPLE_RATE)
        w.writeframes(struct.pack(f"<{len(samples)}h", *samples))


def main() -> int:
    src = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture2.parsed.jsonl")
    prefix = sys.argv[2] if len(sys.argv) > 2 else "logs/voice-cand"
    rows = [json.loads(l) for l in src.read_text(encoding="utf-8").splitlines() if l.strip()]
    audio = [r for r in rows if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    packets = [bytes(int(p, 16) for p in (r.get("value") or "").split()) for r in audio]

    framings = {
        "full60": lambda p: p,
        "d54": lambda p: p[5:59],
        "d55": lambda p: p[5:60],
        "d54_noRev_trail": lambda p: p[5:59],
    }
    results = []
    for fname, ffn in (("full60", framings["full60"]), ("d54", framings["d54"]), ("d55", framings["d55"])):
        for oname in ("as-is", "rev4", "rev2"):
            pk = order(packets, oname)
            stream = b"".join(ffn(p) for p in pk)
            for tname in ("none", "swap16", "bitrev"):
                data = transform(stream, tname)
                for hi in (True, False):
                    for reset in (0, 216):  # 216 = 4 packets x 54B
                        samples = decode(data, hi, reset)
                        md = mean_delta(samples)
                        r = rms([float(s) for s in samples])
                        clip = 100.0 * sum(1 for s in samples if s >= 32767 or s <= -32768) / len(samples)
                        pause = 100.0 * sum(1 for s in samples if abs(s) < 800) / len(samples)
                        results.append((md, r, clip, pause, fname, oname, tname, hi, reset, samples))

    results.sort(key=lambda x: x[0])  # mean delta ascending
    print(f"{'mdelta':>9} {'rms':>9} {'clip%':>6} {'pause%':>7}  framing order    xform  nib state")
    for md, r, clip, pause, fname, oname, tname, hi, reset, _ in results[:20]:
        print(f"{md:9.0f} {r:9.1f} {clip:6.1f} {pause:7.1f}  {fname:<7} {oname:<9} {tname:<6} "
              f"{'hi' if hi else 'lo':<3} {'reset4' if reset else 'cont'}")

    # write top-4 distinct candidates for listening
    seen = set()
    written = 0
    for md, r, clip, pause, fname, oname, tname, hi, reset, samples in results:
        key = (fname, oname, tname, hi, reset)
        if key in seen:
            continue
        seen.add(key)
        out = Path(f"{prefix}-{fname}-{oname}-{tname}-{'hi' if hi else 'lo'}-{'r4' if reset else 'c'}.wav")
        write_wav(out, samples)
        print(f"wrote {out.name} (mdelta={md:.0f} rms={r:.0f} clip={clip:.1f} pause={pause:.1f})")
        written += 1
        if written >= 4:
            break
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
