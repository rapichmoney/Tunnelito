"""Verify the guest's Windows pktmon components against the hypervisor's Ethernet PCAP."""
import argparse
from collections import Counter
import csv
from dataclasses import dataclass
from datetime import datetime
import ipaddress
import json
from pathlib import Path
import struct
import sys


def require(ok, detail):
    if not ok:
        raise ValueError(detail)


def capture(path):
    data = path.read_bytes()
    if data.startswith(b"\xd4\xc3\xb2\xa1"):
        require(struct.unpack_from("<I", data, 20)[0] == 1, "expected Ethernet")
        pos = 24
        while pos < len(data):
            sec, micro, size, wire = struct.unpack_from("<4I", data, pos)
            pos += 16
            require(pos + size <= len(data), "partial PCAP")
            if size >= 14:
                require(size == wire, "short NIC frame")
                yield sec + micro / 1e6, data[pos:pos+size]
            pos += size
    else:
        require(data.startswith(b"\x0a\x0d\x0d\x0a"), "unsupported PCAP format")
        pos = 0
        while pos < len(data):
            kind, length = struct.unpack_from("<II", data, pos)
            require(length >= 12 and pos + length <= len(data) and
                    struct.unpack_from("<I", data, pos + length - 4)[0] == length, "partial PCAPNG")
            if kind == 6:
                _, high, low, size, wire = struct.unpack_from("<5I", data, pos+8)
                require(size == wire and size + 32 <= length, "truncated pktmon capture")
                yield ((high << 32) + low) / 1e6, data[pos+28:pos+28+size]
            pos += length


@dataclass
class Packet:
    time: float
    family: int
    src: str
    dst: str
    proto: int
    sport: int
    dport: int
    syn: bool
    payload: bytes


def packets(path, raw=False):
    for ts, pkt in capture(path):
        # pktmon exports a sing-tun miniport as raw IP even with Ethernet in the section header.
        if not raw:
            if pkt[12:14] not in (b"\x08\x00", b"\x86\xdd"):
                continue
            pkt = pkt[14:]
        family = pkt[0] >> 4
        if family == 4:
            proto, pos = pkt[9], (pkt[0] & 15)*4
            src, dst = pkt[12:16], pkt[16:20]
        elif family == 6:
            proto, pos = pkt[6], 40
            src, dst = pkt[8:24], pkt[24:40]
            while proto in (0, 43, 60):
                proto, pos = pkt[pos], pos + (pkt[pos+1] + 1)*8
        else:
            raise ValueError("unrecognized IP frame on " + path.name)
        if proto not in (6, 17) or len(pkt) < pos+8:
            continue
        sport, dport = struct.unpack_from("!HH", pkt, pos)
        syn = proto == 6 and (pkt[pos+13] & 18) == 2
        payload = pkt[pos+((pkt[pos+12] >> 4)*4 if proto == 6 else 8):]
        yield Packet(ts, family, str(ipaddress.ip_address(src)), str(ipaddress.ip_address(dst)), proto,
                     sport, dport, syn, payload)


def analyze(root):
    log = (root / "run.log").read_text(encoding="utf-8-sig")
    require("PASS probe mismatches=0" in log and "PASS guest returned to baseline" in log and
            log.strip().endswith("DONE"), "test did not finish")
    require("No events lost" in (root / "stop.log").read_text(encoding="utf-8-sig"), "pktmon reported event loss")
    for marker in ["PASS driver verified exact path and split pid", "PASS production WFP active", "PASS both global filters remain",
                   "PASS protected reconnect", "PASS explicit stop released", "PASS exclusive guest test core"]:
        require(marker in log, "missing " + marker)
    def nic(filename, description):
        groups = json.loads((root / filename).read_text(encoding="utf-8-sig"))
        ids = [c["Id"] for g in groups for c in g["Components"]
               if c["Type"] == "Miniport" and description in c["Name"]]
        require(len(ids) == 1, "ambiguous miniport " + description)
        return ids[0]

    eth = nic("adapters.json", "PRO/1000")
    tun = nic("adapters.json", "sing-tun")
    next_tun = nic("adapters-next.json", "sing-tun")
    require(eth == nic("adapters-next.json", "PRO/1000"), "Ethernet changed")
    pcaps = {
        "nic": list(packets(root / "ethernet.pcap")),
        "ethernet": list(packets(root / f"lan-{eth}.pcapng")),
        "tun": list(packets(root / f"tun-{tun}.pcapng", True)),
    }
    if next_tun != tun:
        pcaps["next"] = list(packets(root / f"tun-{next_tun}.pcapng", True))
    rows = [json.loads(line) for line in (root / "samples.jsonl").read_text(encoding="utf-8-sig").splitlines()]
    run = rows[0]["run"]
    phases = "base forcedbase split normal again guard forcedguard lost forcedlost reconnected restored forcedrestored".split()
    require(Counter((s["phase"], s["role"]) for s in rows) ==
            Counter((phase, role) for phase in phases for role in ["Split", "Control"]), "missing phase or role")
    require(len(set(row["pid"] for row in rows)) == 2 and
            all(len(set(row["pid"] for row in rows if row["role"] == role)) == 1 for role in ["Control", "Split"]), "PID mismatch")
    issues, details, seen = [], [], set()
    allowed = set()
    dns_count = blocked = split_count = control_count = 0
    nic_times = {}
    for row in rows:
        phase, role = row["phase"], row["role"]
        required = set((k, f) for k in ["tcp", "udp", "sendto", "dns"] for f in [4, 6]
                       if k != "dns" or not phase.startswith("forced"))
        require(Counter((i["Kind"], i["Family"]) for i in row["items"]) == Counter(required), "incomplete probe")
        for sample in row["items"]:
            name, kind, family = sample["Name"], sample["Kind"], sample["Family"]
            label = name.split(".", 1)[0].lower()
            require(label == f"tl-{run}-{phase}-{role}-{family}-{kind}".lower() and label not in seen, "nonce mismatch")
            seen.add(label)
            is_dns = kind == "dns"
            external = phase in ["base", "forcedbase", "restored", "forcedrestored"]
            rejected = phase in ["forcedguard", "lost", "forcedlost"]
            direct = not is_dns and phase in ["split", "again"] and role == "Split"
            if rejected:
                blocked += int("lost" in phase)
                wanted = set()
                if kind == "tcp" and sample["Error"] != "AccessDenied":
                    issues.append(label + " WFP did not deny TCP")
            elif external:
                wanted = {"nic"} if "base" in phase else {"nic", "ethernet"}
            elif direct:
                split_count += 1
                wanted = {"nic", "ethernet"}
            else:
                dns_count += int(is_dns)
                control_count += int(not is_dns and role == "Control" and phase in ("split", "again"))
                wanted = {"next" if phase == "reconnected" and "next" in pcaps else "tun"}
            require(bool(sample["Bound"]) == phase.startswith("forced") and sample["Success"] == (not rejected),
                    label + " unexpected result")
            if not rejected and not is_dns:
                source = int(sample["Local"].rsplit(":", 1)[1])
                remote = "198.51.100.42" if family == 4 else "2001:db8:31::42"
                proto = 6 if kind == "tcp" else 17
                if "ethernet" in wanted:
                    allowed.add((remote, proto, source))
            observed = set()
            token = label.encode("ascii")
            for adapter, records in pcaps.items():
                frames = [p for p in records if token in p.payload.lower()]
                if not frames:
                    continue
                observed.add(adapter)
                if adapter not in wanted:
                    continue
                if is_dns:
                    question = bytes([len(token)]) + token + b"\x09tunnelito\x04test\x00" + struct.pack(">H", 1 if family == 4 else 28)
                    if not any(p.dport == 53 and question in p.payload.lower() for p in frames):
                        issues.append(label + " missing DNS question on " + adapter)
                else:
                    if not any(p.family == family and p.proto == proto and p.dst == remote and p.dport == 18381 and
                               p.sport == source and p.payload == token + b"\n" for p in frames):
                        issues.append(label + " outgoing tuple mismatch on " + adapter)
                    if not any(p.src == remote and p.sport == 18381 and p.dport == source for p in frames):
                        issues.append(label + " missing echo on " + adapter)
                    if proto == 6 and not any(p.syn and p.dst == remote and p.dport == 18381 and p.sport == source for p in records):
                        issues.append(label + " missing TCP SYN on " + adapter)
                if adapter == "nic":
                    nic_times.setdefault(phase, []).extend(p.time for p in frames)
            if observed != wanted:
                issues.append(f"{label} wanted {sorted(wanted)}, got {sorted(observed)}")
            details.append([phase, role, row["pid"], kind, family, sample["Local"], sample["Error"], "+".join(sorted(wanted)),
                            "+".join(sorted(observed)), name])
    for interface, records in pcaps.items():
        if interface not in ("nic", "ethernet"):
            continue
        if interface == "nic":
            require(all(p in nic_times for p in ("forcedbase", "restored")), "external capture missing brackets")
            start = max(nic_times["forcedbase"])
            end = min(nic_times["restored"])
            require(start < end, "invalid NIC time range")
            records = [p for p in records if start <= p.time <= end]
        for p in records:
            if p.dport == 18381 and (p.syn or p.payload) and (p.dst, p.proto, p.sport) not in allowed:
                issues.append(f"{interface} unexpected clear traffic {p.dst} source port {p.sport}")
        if not any(p.dport == 18388 and p.payload for p in records):
            issues.append("no VPN transport on " + interface)
    with (root / "paths.csv").open("w", newline="", encoding="utf-8-sig") as out:
        writer = csv.writer(out)
        writer.writerow("phase process pid protocol IP local error expected captured marker".split())
        writer.writerows(details)
    summary = dict(run=run, status="FAIL" if issues else "PASS", checks=len(details), splitDirect=split_count,
                   pairedControlTun=control_count, dnsViaTun=dns_count, deniedAfterCrash=blocked,
                   frames={k: len(v) for k, v in pcaps.items()}, errors=issues)
    (root / "packet-check.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(run, summary["status"], "samples",len(details),"errors",len(issues),*issues[:4], sep=" ")
    return not issues


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("folder", type=Path, nargs="+")
    args = ap.parse_args()
    sys.exit(0 if all([analyze(f) for f in args.folder]) else 1)
