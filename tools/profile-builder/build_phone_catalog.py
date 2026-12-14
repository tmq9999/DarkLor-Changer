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


def write_inventory(lock: Path, root: Path, out: Path) -> dict:
    if os.path.lexists(out):
        raise FileExistsError(f"output already exists: {out}")
    if out.resolve().is_relative_to(root.resolve()):
        raise ValueError("output must be outside the source directory")
    summary, candidates = inventory(lock, root)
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
    command = commands.add_parser("inventory", help="validate sources and list candidates offline")
    for option in ("--lock", "--root", "--out"):
        command.add_argument(option, type=Path, required=True)
    args = parser.parse_args()
    try:
        counts = write_inventory(args.lock, args.root, args.out)
    except (ValueError, OSError, csv.Error) as exc:
        print(f"inventory: {exc}", file=sys.stderr)
        return 1
    print(f"{counts['snapshot']}: {counts['candidate_records']} distinct candidate records "
          f"({counts['candidate_occurrences']} occurrences) in {args.out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
