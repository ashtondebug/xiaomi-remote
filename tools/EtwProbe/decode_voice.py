#!/usr/bin/env python3
"""Decode the ATVV mic stream from a parse (voice-capture.parsed.jsonl) to WAV.

Framing (observed on this remote, RC003-class firmware, MTU~64):
  each NOTIFY on attr 0x0040/0x0044/0x0048 carries 60 bytes:
    [01][b1][ad][00][00] + 55 bytes payload
  b1 cycles 08 -> 38 -> c8 -> f8 globally across the three handles;
  arrival order == stream order, so concatenating payloads in file order
  reconstructs the bitstream.

Codec (per RemoteMapper/QL-4 field notes, to be verified by listening):
  IMA/DVI ADPCM, 4 bit/sample, high nibble first, 16 kHz mono,
  decoder state continuous across the whole stream, init pred=0 step=0.

Usage:
  python decode_voice.py [parsed.jsonl] [out.wav]
"""
from __future__ import annotations

import json
import struct
import sys
import wave
from pathlib import Path

VOICE_ATTRS = {0x0040, 0x0044, 0x0048}
SAMPLE_RATE = 16000
HEADER_LEN = 5

STEP_TABLE = [
    7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31,
    34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
    157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658,
    724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024,
    3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
    15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
]
INDEX_TABLE = [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8]


def decode_adpcm(data: bytes) -> list[int]:
    pred = 0
    step_index = 0
    out: list[int] = []
    for byte in data:
        for nibble in (byte >> 4, byte & 0x0F):  # hi-nibble first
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
            if step_index < 0:
                step_index = 0
            elif step_index > 88:
                step_index = 88
            out.append(pred)
    return out


def main() -> int:
    src = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("logs/voice-capture.parsed.jsonl")
    dst = Path(sys.argv[2]) if len(sys.argv) > 2 else Path("logs/voice-decode-1.wav")

    rows = []
    with src.open(encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if line:
                try:
                    rows.append(json.loads(line))
                except json.JSONDecodeError:
                    pass

    audio = [r for r in rows
             if r.get("attr") in VOICE_ATTRS and r.get("opcode_name") == "NOTIFY"]
    if not audio:
        print("no audio packets found")
        return 1

    # sanity: header pattern + counter cycle
    payloads: list[bytes] = []
    bad_hdr = 0
    counters: list[int] = []
    for r in audio:
        parts = (r.get("value") or "").split()
        raw = bytes(int(p, 16) for p in parts)
        if len(raw) < HEADER_LEN + 1 or raw[0] != 0x01 or raw[2] != 0xAD:
            bad_hdr += 1
            continue
        counters.append(raw[1])
        payloads.append(raw[HEADER_LEN:])

    stream = b"".join(payloads)
    print(f"packets={len(audio)} bad_header={bad_hdr} payload_bytes={len(stream)}")
    print(f"counter cycle: {' '.join(f'{c:02x}' for c in counters[:16])} ...")

    samples = decode_adpcm(stream)
    duration = len(samples) / SAMPLE_RATE
    print(f"decoded samples={len(samples)} duration={duration:.3f}s rate="
          f"{len(stream) / max(duration, 1e-6):.0f} B/s payload")

    # simple stats to sanity-check a real signal (not silence, not clipping storm)
    peak = max(abs(s) for s in samples) if samples else 0
    rms = int((sum(s * s for s in samples) / max(len(samples), 1)) ** 0.5) if samples else 0
    print(f"peak={peak} rms={rms}")

    dst.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(dst), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SAMPLE_RATE)
        w.writeframes(struct.pack(f"<{len(samples)}h", *samples))
    print(f"wrote {dst.resolve()}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
