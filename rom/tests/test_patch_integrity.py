from __future__ import annotations

import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PATCHES_DIR = ROOT / "patches"

HUNK_RE = re.compile(r"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")


def _iter_all_patches() -> list[Path]:
    patches = sorted(PATCHES_DIR.rglob("*.patch"))
    assert patches, f"No .patch files found under {PATCHES_DIR}"
    return patches


def _parse_patch_file_hunks(patch_path: Path) -> list[tuple[str, int, int, int, int, int]]:
    """
    Validate every unified-diff hunk in patch_path and return a list of:
    (target_rel_path, header_line_no, old_start, old_count, new_start, new_count)
    """
    text = patch_path.read_text(encoding="utf-8")
    lines = text.splitlines()
    current_file = "<unknown>"
    hunks: list[tuple[str, int, int, int, int, int]] = []
    i = 0
    while i < len(lines):
        line = lines[i]
        if line.startswith("diff --git "):
            parts = line.split()
            if len(parts) >= 4 and parts[3].startswith("b/"):
                current_file = parts[3][2:]
            i += 1
            continue
        if line.startswith("+++ b/"):
            current_file = line[6:].strip()
            i += 1
            continue
        if line.startswith("@@ "):
            m = HUNK_RE.match(line)
            assert m, f"{patch_path.relative_to(ROOT)}:{i + 1}: invalid hunk header {line!r}"
            old_start = int(m.group(1))
            old_count = int(m.group(2)) if m.group(2) is not None else 1
            new_start = int(m.group(3))
            new_count = int(m.group(4)) if m.group(4) is not None else 1

            j = i + 1
            act_old = 0
            act_new = 0
            while j < len(lines) and not lines[j].startswith(
                ("diff --git ", "@@ ", "--- ", "+++ ", "index ", "new file ", "deleted file ", "-- ")
            ):
                ch = lines[j][:1]
                assert ch in ("+", "-", " ", "\\"), (
                    f"{patch_path.relative_to(ROOT)}:{j + 1}: invalid diff prefix in {current_file}: {lines[j]!r}"
                )
                if ch == "+":
                    act_new += 1
                elif ch == "-":
                    act_old += 1
                elif ch == " ":
                    act_old += 1
                    act_new += 1
                j += 1

            assert (act_old, act_new) == (old_count, new_count), (
                f"{patch_path.relative_to(ROOT)}:{i + 1} ({current_file}): "
                f"hunk header=({old_count},{new_count}) != actual=({act_old},{act_new})"
            )
            hunks.append((current_file, i + 1, old_start, old_count, new_start, new_count))
            i = j
            continue
        i += 1
    assert hunks, f"{patch_path.relative_to(ROOT)} contains zero unified-diff hunks"
    return hunks


def test_all_rom_patches_use_pure_lf_and_exact_hunk_line_counts():
    errors: list[str] = []
    for p in _iter_all_patches():
        raw = p.read_bytes()
        if b"\r\n" in raw:
            errors.append(f"{p.relative_to(ROOT)} contains CRLF line endings")
        try:
            _parse_patch_file_hunks(p)
        except AssertionError as exc:
            errors.append(str(exc))
    assert not errors, "Patch integrity errors:\n  - " + "\n  - ".join(errors)


def test_no_duplicate_or_colliding_target_files_across_patches_in_same_repo_dir():
    """
    Prevent intra-repo patch collisions: inside any single rom/patches/<repo>/
    directory, each target file (e.g. TelephonyManager.java in frameworks_base)
    must belong to at most ONE numbered .patch file so sequential git apply
    never suffers line-offset drift or hunk collisions.
    """
    duplicates: list[str] = []
    for repo_dir in sorted(d for d in PATCHES_DIR.iterdir() if d.is_dir()):
        patches = sorted(repo_dir.glob("*.patch"))
        if len(patches) < 2:
            continue
        owners_by_file: dict[str, list[str]] = {}
        for p in patches:
            text = p.read_text(encoding="utf-8")
            targets = sorted(
                {
                    m.group(1).strip()
                    for m in re.finditer(r"^\+\+\+ b/(.+)$", text, re.MULTILINE)
                    if m.group(1).strip() != "/dev/null"
                }
            )
            for rel_file in targets:
                owners_by_file.setdefault(rel_file, []).append(p.name)
        for rel_file, owners in sorted(owners_by_file.items()):
            if len(owners) > 1:
                duplicates.append(f"{repo_dir.name}: {rel_file} patched in multiple files: {owners}")
    assert not duplicates, "Duplicate target files across patches in same repo:\n  - " + "\n  - ".join(duplicates)
