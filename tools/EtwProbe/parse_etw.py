#!/usr/bin/env python3
"""Decode BthPort ETW Event 402 (HCIRAW) captures from bth-etw.ps1.

Usage:
  python parse_etw.py <capture.etl> [--xml out.xml] [--jsonl out.jsonl]

Runs tracerpt (no admin needed) to convert the ETL to XML, then extracts
Event 402 BIP_Data payloads and decodes HCI ACL -> L2CAP -> ATT frames.
"""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone, timedelta
from pathlib import Path

EVENT_ID = 402
L2CAP_CID_ATT = 4
OPCODES = {
    0x01: "ERROR",
    0x04: "FIND_INFO_REQ",
    0x05: "FIND_INFO_RSP",
    0x06: "FIND_BY_TYPE_VALUE_REQ",
    0x07: "FIND_BY_TYPE_VALUE_RSP",
    0x08: "READ_BY_TYPE_REQ",
    0x09: "READ_BY_TYPE_RSP",
    0x0A: "READ_REQ",
    0x0B: "READ_RSP",
    0x0C: "READ_BLOB_REQ",
    0x0D: "READ_BLOB_RSP",
    0x10: "READ_BY_GROUP_TYPE_REQ",
    0x11: "READ_BY_GROUP_TYPE_RSP",
    0x12: "WRITE_REQ",
    0x13: "WRITE_RSP",
    0x1B: "NOTIFY",
    0x1D: "INDICATE",
    0x52: "WRITE_CMD",
}


def ns_strip(tag: str) -> str:
    return tag.split("}", 1)[-1]


def find_text(elem: ET.Element, name: str) -> str | None:
    for child in elem.iter():
        if ns_strip(child.tag) == name:
            return child.text or ""
    return None


def parse_hex(text: str) -> bytes:
    s = (text or "").strip()
    if s.lower().startswith("0x"):
        s = s[2:]
    cleaned = re.sub(r"[^0-9A-Fa-f]", "", s)
    if len(cleaned) % 2:
        cleaned = cleaned[:-1]
    return bytes.fromhex(cleaned)


def parse_event(xml_path: Path) -> list[dict]:
    tree = ET.parse(xml_path)
    root = tree.getroot()
    events = []
    for ev in root.iter():
        if ns_strip(ev.tag) != "Event":
            continue
        system = None
        event_data = None
        for child in ev:
            tag = ns_strip(child.tag)
            if tag == "System":
                system = child
            elif tag == "EventData":
                event_data = child
        if system is None:
            continue
        eid_text = find_text(system, "EventID") or ""
        try:
            eid = int(eid_text.strip())
        except ValueError:
            continue
        if eid != EVENT_ID:
            continue

        time_created = None
        for child in system.iter():
            if ns_strip(child.tag) == "TimeCreated":
                time_created = child.attrib.get("SystemTime")
                break

        data_map = {}
        if event_data is not None:
            for d in event_data:
                if ns_strip(d.tag) != "Data":
                    continue
                name = d.attrib.get("Name") or ""
                data_map[name] = (d.text or "").strip()
        events.append({"time_utc": time_created, "data": data_map})
    return events


def parse_event_payload(user_data: bytes) -> tuple[int, bytes] | None:
    if len(user_data) < 8:
        return None
    kind = user_data[3]
    declared = int.from_bytes(user_data[4:8], "little")
    if declared > len(user_data) - 8:
        return None
    return kind, user_data[8:8 + declared]


def parse_acl(packet: bytes) -> dict:
    out: dict = {"packet_hex": packet.hex(" "), "packet_len": len(packet)}
    if len(packet) >= 2:
        header = int.from_bytes(packet[0:2], "little")
        out["conn"] = header & 0x0FFF
        out["pb_bc"] = (header >> 12) & 0xF
    if len(packet) >= 8:
        acl_len = int.from_bytes(packet[2:4], "little")
        l2cap_len = int.from_bytes(packet[4:6], "little")
        cid = int.from_bytes(packet[6:8], "little")
        out.update({"acl_len": acl_len, "l2cap_len": l2cap_len, "cid": cid,
                    "l2cap_ok": acl_len == l2cap_len + 4})
        att = packet[8:]
        if cid == L2CAP_CID_ATT and att:
            out["att_len"] = len(att)
            out["opcode"] = att[0]
            out["opcode_name"] = OPCODES.get(att[0], f"0x{att[0]:02X}")
            if att[0] in (0x1B, 0x1D) and len(att) >= 3:
                out["attr"] = int.from_bytes(att[1:3], "little")
                out["value"] = att[3:].hex(" ")
                out["value_len"] = len(att) - 3
            elif len(att) > 1:
                out["att_payload"] = att[1:].hex(" ")
    return out


def to_local(iso: str | None) -> str:
    """tracerpt renders SystemTime in local clock time with a bogus offset (+07:59);
    keep the wall-clock part and normalize to milliseconds."""
    if not iso:
        return ""
    try:
        m = re.match(r"^(\d{4}-\d{2}-\d{2})[T ](\d{2}:\d{2}:\d{2})(?:\.(\d+))?", iso)
        if not m:
            return iso
        frac = (m.group(3) or "")[:3].ljust(3, "0")
        return f"{m.group(1)} {m.group(2)}.{frac}"
    except Exception:
        return iso


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("etl")
    ap.add_argument("--xml", default="")
    ap.add_argument("--jsonl", default="")
    ap.add_argument("--all", action="store_true", help="print non-notification frames too")
    args = ap.parse_args()

    etl = Path(args.etl).resolve()
    if not etl.exists():
        print(f"ETL not found: {etl}", file=sys.stderr)
        return 2
    xml_path = Path(args.xml).resolve() if args.xml else etl.with_suffix(".events.xml")
    jsonl_path = Path(args.jsonl).resolve() if args.jsonl else etl.with_suffix(".parsed.jsonl")

    proc = subprocess.run(
        ["tracerpt", str(etl), "-of", "XML", "-o", str(xml_path), "-y"],
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
        encoding="mbcs", errors="replace",
    )
    if proc.returncode != 0 or not xml_path.exists():
        print("tracerpt failed", proc.returncode, proc.stdout[:1000], file=sys.stderr)
        return 3

    raw_events = parse_event(xml_path)
    print(f"Event {EVENT_ID} records: {len(raw_events)}")
    if raw_events and not any(raw_events[0]["data"].values()):
        print("WARNING: EventData is empty in the first event")

    records = []
    notif_count = 0
    full8_count = 0
    for ev in raw_events:
        data = ev["data"]
        bip_data = data.get("BIP_Data", "")
        bip_type = data.get("BIP_Type", "")
        bip_len = data.get("BIP_DataLen", "")
        if not bip_data:
            # tracerpt sometimes emits named fields differently; collect all
            bip_data = " ".join(v for k, v in data.items() if v)
        user_data = parse_hex(bip_data)
        rec = {
            "time_utc": ev["time_utc"],
            "time_local": to_local(ev["time_utc"]),
            "bip_type": bip_type,
            "bip_len": bip_len,
            "user_len": len(user_data),
            "user_hex": user_data.hex(" "),
        }
        # In tracerpt's XML output, BIP_Data already is the raw HCI ACL packet
        # (BIP_Type=3). Fall back to the EVENT_RECORD UserData layout (kind at
        # byte 3, length at bytes 4..8, packet at 8..) only if the direct ACL
        # parse yields nothing.
        packet = user_data
        parsed_acl = parse_acl(packet)
        if "cid" not in parsed_acl:
            parsed = parse_event_payload(user_data)
            if parsed is not None:
                rec["kind"], packet = parsed
                rec["declared_len"] = len(packet)
                parsed_acl = parse_acl(packet)
        rec.update(parsed_acl)
        records.append(rec)

    with jsonl_path.open("w", encoding="utf-8") as f:
        for r in records:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")

    for r in records:
        is_notif = r.get("opcode") in (0x1B, 0x1D)
        interesting = is_notif or r.get("cid") == L2CAP_CID_ATT and r.get("conn") is not None
        if not args.all and not interesting:
            continue
        if is_notif:
            notif_count += 1
            if r.get("value_len") == 8:
                full8_count += 1
            flag = ""
            if r.get("attr") == 0x0064:
                flag = " <== KEY REPORT ATTR"
            print(f"[{r['time_local']}] conn=0x{r.get('conn', 0):04X} {r.get('opcode_name', '?'):8} "
                  f"attr=0x{r.get('attr', 0):04X} len={r.get('value_len')} val={r.get('value', '')}{flag}")
        else:
            print(f"[{r['time_local']}] conn=0x{r.get('conn', 0):04X} cid=0x{r.get('cid', 0):04X} "
                  f"{r.get('opcode_name', '?')} payload={r.get('att_payload', '')}")

    print(f"\nTotal decoded records: {len(records)}; notifications/indications: {notif_count}; "
          f"8-byte-key notifications: {full8_count}")
    print(f"JSONL: {jsonl_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
