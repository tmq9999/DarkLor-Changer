#!/usr/bin/env python3
"""Build a reproducible phone inventory from local source snapshots."""
from __future__ import annotations

import argparse
import csv
import json
import os
from pathlib import Path
import sys
import tempfile

from phone_catalog.inventory import load_rules, resolve_inventory, write_review
from phone_catalog.sources import inventory
from phone_catalog.offline import load_snapshot
from phone_catalog.bundle import build, reviewed_delta, verify_bundle
from phone_catalog.summary import write_summary


def write_inventory(lock: Path, root: Path, out: Path) -> dict:
    if os.path.lexists(out):
        raise FileExistsError(f"output already exists: {out}")
    if out.resolve().is_relative_to(root.resolve()):
        raise ValueError("output must be outside the source directory")
    summary, candidates = inventory(lock, root)
    if "inputs" in json.loads(lock.read_bytes()):
        resolved, _, _, _ = load_snapshot(lock, root, (summary, candidates))
    else:
        aliases, markets, decisions = load_rules(lock, root, summary["cutoff_date"])
        resolved = resolve_inventory(candidates, aliases, markets, decisions)
        resolved["snapshot"] = summary["snapshot"]
        resolved["source_ids"] = sorted(summary["sources"])
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent, prefix=".phone-inventory-") as temp:
        staged = Path(temp) / "inventory"
        staged.mkdir()
        write_review(staged / "review.csv", resolved["decisions"])
        for name, value in [("candidates.json", candidates), ("source-counts.json", summary),
                            ("inventory.json", resolved)]:
            with (staged / name).open("w", encoding="utf-8", newline="\n") as stream:
                json.dump(value, stream, indent=2, sort_keys=True, ensure_ascii=False)
                stream.write("\n")
        if os.path.lexists(out):
            raise FileExistsError(f"output already exists: {out}")
        staged.rename(out)
    return summary


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for name in ("inventory", "build", "summary"):
        command = commands.add_parser(name)
        for option in ("--lock", "--root", "--out"):
            command.add_argument(option, type=Path, required=True)
        if name == "summary":
            command.add_argument("--bundle", type=Path, required=True)
    verify = commands.add_parser("verify")
    verify.add_argument("--bundle", type=Path, required=True)
    verify.add_argument("--require-complete", action="store_true")
    verify.add_argument("--previous", type=Path)
    verify.add_argument("--changes", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "verify":
            if args.changes and not args.previous:
                raise ValueError("--changes requires --previous")
            errors = verify_bundle(args.bundle)
            if errors:
                raise ValueError(", ".join(errors))
            if args.previous:
                delta = reviewed_delta(args.previous, args.bundle, args.changes)
                print(json.dumps(delta, ensure_ascii=False, sort_keys=True))
                if delta["unexplained"]:
                    raise ValueError("unexplained losses")
            report = json.loads((args.bundle/"coverage.json").read_bytes())
            print(json.dumps({"valid":True, "complete":report["complete"],
                              "blockers":report["blockers"]}))
            return 2 if args.require_complete and not report["complete"] else 0
        if args.command == "summary":
            print(write_summary(args.bundle,args.lock,args.root,args.out))
        elif args.command == "build":
            print(build(args.lock, args.root, args.out))
        else:
            counts = write_inventory(args.lock, args.root, args.out)
            print(f"{counts['snapshot']}: {counts['candidate_records']} distinct candidate records "
                  f"({counts['candidate_occurrences']} occurrences) in {args.out}")
        return 0
    except (ValueError, OSError, csv.Error) as exc:
        print(f"{args.command}: {exc}", file=sys.stderr)
        return 1
    except (KeyError, AttributeError, IndexError, TypeError):
        print(f"{args.command}: invalid catalog structure", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
