"""Dump orangebox decode results as fixtures for differential-testing the C# port.

For every .bbl in the input directory, and every session inside it, this writes a
directory containing the parsed headers, the ordered field names and the raw decoded
frame values. The C# test suite replays these and asserts an exact match.

Two tiers are produced:

  sample/  a deterministic subset of frames (first N, last N, every Nth in between).
           Small enough to commit, so `dotnet test` always runs a real comparison.
  full/    every frame of every session. Big (~70 MB), so it is gitignored and
           regenerated on demand for the exhaustive test run.

Frame values are written as little-endian int64, row-major (frame-major). orangebox
yields '' for slow-frame fields before the first S frame has been seen; those are
written as the sentinel MISSING (int64 min) so the comparison stays exact rather than
depending on either side's back-fill policy.

Usage:
    python dump_oracle.py --input ../../TestData --out ../../tests/BetaflightBlackbox.Tests/fixtures
"""

from __future__ import annotations

import argparse
import gzip
import hashlib
import json
import shutil
import struct
import sys
import time
from pathlib import Path

try:
    import orangebox
    from orangebox import Parser
except ImportError:
    sys.exit("orangebox is not installed. Run: .venv/Scripts/python -m pip install orangebox")

# Sentinel for "no value yet" (orangebox emits '' for slow fields before the first S frame).
MISSING = -(2**63)

SAMPLE_HEAD = 2000
SAMPLE_TAIL = 2000
SAMPLE_STRIDE = 101


def sha256_of(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def decode_session(path: Path, log_index: int):
    """Decode one session. Returns (field_names, headers, rows, truncated, error).

    orangebox raises when a log ends mid-frame (common: power cut at landing). We catch
    it and keep every frame decoded up to that point, recording that it happened -- the
    C# port is expected to reproduce exactly this frame count and set Truncated=true.
    """
    parser = Parser.load(str(path), log_index)
    rows = []
    truncated = False
    error = None
    it = parser.frames()
    while True:
        try:
            frame = next(it)
        except StopIteration:
            break
        except Exception as exc:  # noqa: BLE001 - any decode failure ends the session
            truncated = True
            error = f"{type(exc).__name__}: {exc}"
            break
        rows.append(frame.data)
    return parser.field_names, parser.headers, rows, truncated, error


def encode_rows(rows, indices, field_count: int) -> bytes:
    """Pack selected rows as little-endian int64, row-major."""
    out = bytearray()
    packer = struct.Struct("<q").pack
    for i in indices:
        row = rows[i]
        if len(row) != field_count:
            raise ValueError(f"row {i} has {len(row)} values, expected {field_count}")
        for v in row:
            if isinstance(v, bool):
                out += packer(int(v))
            elif isinstance(v, int):
                out += packer(v)
            elif isinstance(v, float):
                out += packer(int(v))
            else:
                # '' -> not yet populated (slow frame fields before the first S frame)
                out += packer(MISSING)
    return bytes(out)


def sample_indices(n: int) -> list[int]:
    if n <= SAMPLE_HEAD + SAMPLE_TAIL:
        return list(range(n))
    keep = set(range(min(SAMPLE_HEAD, n)))
    keep.update(range(max(0, n - SAMPLE_TAIL), n))
    keep.update(range(0, n, SAMPLE_STRIDE))
    return sorted(keep)


def jsonable(value):
    """Headers hold ints, strings and lists of those; make them JSON round-trippable."""
    if isinstance(value, (list, tuple)):
        return [jsonable(v) for v in value]
    return value


def write_session(out_dir: Path, name: str, field_names, headers, rows, indices,
                  truncated: bool, error, source: Path, source_sha: str,
                  log_index: int, log_count: int, total_frames: int):
    session_dir = out_dir / name
    session_dir.mkdir(parents=True, exist_ok=True)

    payload = encode_rows(rows, indices, len(field_names))
    with gzip.open(session_dir / "frames.bin.gz", "wb", compresslevel=6) as f:
        f.write(payload)

    with gzip.open(session_dir / "indices.bin.gz", "wb", compresslevel=6) as f:
        f.write(struct.pack(f"<{len(indices)}i", *indices))

    (session_dir / "fields.json").write_text(json.dumps(field_names, indent=1), encoding="utf-8")
    (session_dir / "headers.json").write_text(
        json.dumps({k: jsonable(v) for k, v in headers.items()}, indent=1, sort_keys=True),
        encoding="utf-8",
    )
    meta = {
        "source": source.name,
        "sourceSha256": source_sha,
        "logIndex": log_index,
        "logCount": log_count,
        "totalFrames": total_frames,
        "dumpedFrames": len(indices),
        "fieldCount": len(field_names),
        "truncated": truncated,
        "error": error,
        "missingSentinel": MISSING,
        "orangeboxVersion": getattr(orangebox, "__version__", "unknown"),
    }
    (session_dir / "meta.json").write_text(json.dumps(meta, indent=1), encoding="utf-8")
    return meta


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    here = Path(__file__).resolve().parent
    ap.add_argument("--input", type=Path, default=here / ".." / ".." / "TestData")
    ap.add_argument("--out", type=Path,
                    default=here / ".." / ".." / "tests" / "BetaflightBlackbox.Tests" / "fixtures")
    ap.add_argument("--tier", choices=["sample", "full", "both"], default="both")
    ap.add_argument("--file", help="only process files whose name contains this string")
    ap.add_argument("--session", type=int, help="only process this 1-based session index")
    args = ap.parse_args()

    input_dir = args.input.resolve()
    out_root = args.out.resolve()
    if not input_dir.is_dir():
        sys.exit(f"input directory not found: {input_dir}")

    logs = sorted(p for p in input_dir.iterdir()
                  if p.suffix.lower() in (".bbl", ".bfl", ".txt"))
    if args.file:
        logs = [p for p in logs if args.file.lower() in p.name.lower()]
    if not logs:
        sys.exit(f"no log files found in {input_dir}")

    tiers = ["sample", "full"] if args.tier == "both" else [args.tier]
    for tier in tiers:
        tier_dir = out_root / tier
        if tier_dir.exists() and not (args.file or args.session):
            shutil.rmtree(tier_dir)
        tier_dir.mkdir(parents=True, exist_ok=True)

    manifest = {"generated": time.strftime("%Y-%m-%dT%H:%M:%S"),
                "orangeboxVersion": getattr(orangebox, "__version__", "unknown"),
                "sessions": {}}

    for path in logs:
        source_sha = sha256_of(path)
        try:
            probe = Parser.load(str(path))
            log_count = probe.reader.log_count
        except Exception as exc:  # noqa: BLE001
            print(f"  {path.name}: LOAD FAILED {type(exc).__name__}: {exc}")
            continue

        indices_to_do = [args.session] if args.session else range(1, log_count + 1)
        for log_index in indices_to_do:
            if log_index < 1 or log_index > log_count:
                continue
            t0 = time.time()
            field_names, headers, rows, truncated, error = decode_session(path, log_index)
            elapsed = time.time() - t0
            name = f"{path.stem}__s{log_index}"
            flag = "truncated" if truncated else "ok"
            print(f"  {name}: {len(rows)} frames, {len(field_names)} fields, "
                  f"{flag}, {elapsed:.2f}s")

            for tier in tiers:
                idx = list(range(len(rows))) if tier == "full" else sample_indices(len(rows))
                meta = write_session(out_root / tier, name, field_names, headers, rows, idx,
                                     truncated, error, path, source_sha,
                                     log_index, log_count, len(rows))
                if tier == "sample":
                    manifest["sessions"][name] = {
                        "source": meta["source"],
                        "sourceSha256": source_sha,
                        "logIndex": log_index,
                        "logCount": log_count,
                        "totalFrames": len(rows),
                        "fieldCount": len(field_names),
                        "truncated": truncated,
                    }

    if not (args.file or args.session):
        (out_root / "manifest.json").write_text(json.dumps(manifest, indent=1, sort_keys=True),
                                                encoding="utf-8")
        print(f"\nmanifest: {len(manifest['sessions'])} sessions -> {out_root / 'manifest.json'}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
