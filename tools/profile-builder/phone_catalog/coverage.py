"""Offline coverage for a phone inventory and its independently validated builds."""
from __future__ import annotations

from collections import Counter, defaultdict
from datetime import date


BRANCHES = {"samsung": ("samsung", 2009), "pixel": ("google_pixel", 2016),
            "xiaomi_mi": ("xiaomi", 2011), "redmi": ("xiaomi", 2013),
            "poco": ("poco", 2018)}
GROUPS = sorted({group for group, _ in BRANCHES.values()})
REGIONS = {"north_america", "latin_america", "europe", "middle_east", "africa", "south_asia",
           "mainland_china", "hong_kong_taiwan", "japan", "korea", "southeast_asia", "oceania"}
GAP_FIELDS = ("group", "branch", "year", "family_id", "generation_id", "phone_id",
              "market_name", "variant_id", "model", "region", "market", "row_id",
              "status", "reason", "missing_fields", "needed_source")
YEAR_FIELDS = ("group", "branch", "year", "through_date", "reference_models",
               "us_pixel_reference_count", "status", "evidence_ids", "expected_models",
               "phones", "verified_phones", "variants", "verified_variants", "unresolved")


def _flat(values):
    return " | ".join(sorted(set(values))) if isinstance(values, (list, set)) else values or ""


def _gap(status, reason, needed, **context):
    row = {key: context.get(key) or "" for key in GAP_FIELDS}
    row.update(status=status, reason=reason, needed_source=needed)
    return row


def _index(rows, field):
    result = {row[field]: row for row in rows}
    if len(result) != len(rows) or any(not key for key in result):
        raise ValueError(f"duplicate or empty {field}")
    return result


def _ratio(numerator, denominator):
    return numerator / denominator if denominator else None


def _has_evidence(record, inventory):
    ids = record.get("evidence_ids")
    return isinstance(ids, list) and bool(ids) and all(k in inventory.get("evidence", {}) for k in ids)


def _sale_year(windows):
    # A first-sale date can be an interval. Do not assign a cross-year interval to January.
    included = [w for w in windows if w["action"] == "include"]
    if not included:
        return None
    first = min(date.fromisoformat(w["first"]) for w in included)
    last = min(date.fromisoformat(w["last"]) for w in included)
    return first.year if first.year == last.year else None


def _years(inventory, report, by_year, blockers, gaps):
    cutoff = date.fromisoformat(inventory["cutoff_date"])
    required = {(branch, year) for branch, (_, start) in BRANCHES.items()
                for year in range(start, cutoff.year + 1)}
    records = defaultdict(list)
    for row in inventory.get("years", []):
        records[row["branch"], int(row["year"])].append(row)
    if set(records) - required or set(by_year) - required:
        blockers.add("unexpected_year")
    for branch, year in sorted(required):
        group = BRANCHES[branch][0]
        rows = records[branch, year]
        row = rows[0] if len(rows) == 1 else {}
        if not row:
            blockers.add("duplicate_year" if rows else "missing_year")
        ids = by_year.get((branch, year), set())
        phones = [report["phones"][pid] for pid in ids]
        models = row.get("expected_models") or []
        names = {p["market_name"] for p in phones}
        status = row.get("status")
        # Only an attested list of the actual phones, or an explicit attested empty
        # year, closes an interval. A reference sample is never a complete list.
        checked = ((status == "no_release" and not ids and not models) or
                   (status == "reviewed" and ids and isinstance(models, list) and
                    len(models) == len(ids) and set(models) in (ids, names)))
        through = min(cutoff, date(year, 12, 31)).isoformat()
        if not (row.get("group") == group and row.get("through_date") == through and
                _has_evidence(row, inventory) and checked):
            status = "pending"
            blockers.add("year_pending")
            if year == cutoff.year:
                blockers.add("cutoff_pending")
            gaps.append(_gap(status, "year_pending", "manufacturer_and_carrier_history",
                             group=group, branch=branch, year=year))
        verified = sum(p["status"] == "verified" for p in phones)
        report["years"].append(dict(
            group=group, branch=branch, year=year, through_date=row.get("through_date", ""),
            reference_models=_flat(row.get("reference_models")),
            us_pixel_reference_count=row.get("us_pixel_reference_count", ""), status=status,
            evidence_ids=_flat(row.get("evidence_ids")), expected_models=_flat(models),
            phones=len(phones), verified_phones=verified, variants=sum(p["variants"] for p in phones),
            verified_variants=sum(p["verified_variants"] for p in phones), unresolved=len(ids)-verified))


def _markets(inventory, report, market_phones, market_variants, blockers, gaps):
    seen, regions = set(), defaultdict(set)
    cutoff = inventory["cutoff_date"]
    for row in sorted(inventory.get("markets", []),
                      key=lambda r: (r["group"], r["region"], r.get("market") or "")):
        group, region, code = row["group"], row["region"], row["market"]
        key = (group, code)
        if group not in GROUPS or (code and key in seen):
            raise ValueError("unknown group or duplicate market")
        seen.add(key)
        regions[group].add(region)
        pids, vids = market_phones[key], market_variants[key]
        status = row.get("status")
        if not (code and row.get("reviewed_through") == cutoff and _has_evidence(row, inventory)
                and (status == "reviewed" or (status == "no_sales" and not pids))):
            status = "pending"
            blockers.update(["market_pending", "cutoff_pending"])
            gaps.append(_gap(status, "market_pending", "regional_sales_and_carriers",
                             group=group, region=region, market=code))
        report["markets"].append(dict(
            group=group, region=region, market=code, status=status,
            reviewed_through=row.get("reviewed_through"), phones=len(pids), variants=len(vids),
            verified_phones=sum(report["phones"][p]["status"] == "verified" for p in pids),
            verified_variants=sum(report["variants"][v]["status"] == "verified" for v in vids)))
    for group in GROUPS:
        for region in sorted(REGIONS - regions[group]):
            blockers.update(["missing_region", "cutoff_pending"])
            gaps.append(_gap("pending", "missing_region", "market_list", group=group, region=region))
    for group, code in sorted(set(market_phones) - seen):
        blockers.update(["missing_market", "cutoff_pending"])
        gaps.append(_gap("pending", "missing_market", "market_list", group=group, market=code))


def _sources(inventory, report, blockers, gaps):
    by_id = _index(inventory.get("decisions", []), "row_id")
    counts = Counter()
    known_ids = set(inventory.get("source_ids", [])) | set(inventory.get("evidence", {}))
    unproven = 0
    for rid, row in by_id.items():
        action, count = row["action"], row["occurrences"]
        if action not in ("include", "exclude", "review") or type(count) is not int or count <= 0:
            raise ValueError("invalid source accounting")
        counts[action] += count
        refs = row.get("evidence_ids")
        unsupported = (not row.get("reason") or not isinstance(refs, list)
                       or not refs or not set(refs) <= known_ids)
        if unsupported and action != "review":
            unproven += count
        if action == "review" or unsupported:
            phone = report["phones"].get(row.get("phone_id"), {})
            info = {k: phone.get(k) for k in ("branch", "family_id", "generation_id", "year")}
            reason = "source_unproven" if unsupported and action != "review" else row.get("reason")
            gaps.append(_gap("review", reason or "source_unproven", "device_and_market_documentation",
                             group=row.get("group"), row_id=rid, phone_id=row.get("phone_id"),
                             market_name=row.get("raw_name"), model=row.get("model"), **info))
    if "counts" in inventory and counts != Counter(inventory["counts"]):
        raise ValueError("source totals do not reconcile")
    total = sum(counts.values())
    decided = total - counts["review"] - unproven
    if not total or counts["review"] or unproven:
        blockers.add("source_pending")
    report["sources"] = dict(total=total, decided=decided, review=counts["review"], unproven=unproven,
                             include=counts["include"], exclude=counts["exclude"],
                             ratio=_ratio(decided, total))


def measure(inventory: dict, builds: dict) -> dict:
    """Measure distinct in-period items. Unknown sales remain separately visible and blocking."""
    families = _index(inventory["families"], "family_id")
    generations = _index(inventory["generations"], "generation_id")
    phones = _index(inventory["phones"], "phone_id")
    variants = _index(inventory["variants"], "variant_id")
    report = dict(groups={}, branches={}, families={}, generations={}, phones={}, variants={},
                  years=[], markets=[], gaps=[], cutoff_date=inventory["cutoff_date"])
    blockers, gaps = set(), report["gaps"]
    by_phone, by_gen, by_family = defaultdict(set), defaultdict(set), defaultdict(set)
    by_year, market_phones, market_variants = defaultdict(set), defaultdict(set), defaultdict(set)
    records = defaultdict(lambda: defaultdict(list))
    for category in ("stable", "conflicts", "beta", "partial"):
        for build in builds.get(category, []):
            vid = build.get("variant_id")
            if vid not in variants:
                raise ValueError("unknown build variant")
            records[vid][category].append(build)
    for vid, variant in variants.items():
        if variant["phone_id"] not in phones:
            raise ValueError("unknown variant parent")
        by_phone[variant["phone_id"]].add(vid)
    for gid, generation in generations.items():
        if generation["family_id"] not in families:
            raise ValueError("unknown generation parent")
        by_family[generation["family_id"]].add(gid)

    for pid, phone in sorted(phones.items()):
        group, branch = phone["group"], phone["branch"]
        fid, gid = phone["family_id"], phone["generation_id"]
        if (BRANCHES.get(branch, (None,))[0] != group or generations.get(gid, {}).get("family_id") != fid
                or families[fid]["branch"] != branch or families[fid]["group"] != group
                or set(phone.get("variant_ids", by_phone[pid])) != by_phone[pid]):
            raise ValueError("inconsistent phone references")
        if phone.get("scope") == "exclude":
            continue
        by_gen[gid].add(pid)
        vids = {v for v in by_phone[pid] if variants[v].get("scope") != "exclude"}
        windows = [*phone.get("sale_windows", []),
                   *(w for v in vids for w in variants[v].get("sale_windows", []))]
        year = _sale_year(windows)
        context = dict(group=group, branch=branch, family_id=fid, generation_id=gid, phone_id=pid,
                       market_name=phone["market_name"], year=year)
        pending = phone.get("scope", "include") != "include"
        known = {v for v in vids if not pending and variants[v].get("scope", "include") == "include"}
        if pending:
            blockers.add("phone_pending")
            gaps.append(_gap("review", "sale_unverified", "commercial_sale_date", **context))
        elif not year:
            blockers.add("unknown_sale_year")
            gaps.append(_gap("review", "unknown_sale_year", "first_sale_interval", **context))
        else:
            by_year[branch, year].add(pid)
        open_markets = {w["market"] for w in windows if w["action"] == "review"}
        for market in sorted(open_markets):
            blockers.add("sale_window_pending")
            gaps.append(_gap("review", "sale_window_pending", "first_sale_interval",
                             market=market, **context))
        if not pending:
            for window in windows:
                if window["action"] == "include":
                    market_phones[group, window["market"]].add(pid)
        for vid in sorted(vids):
            variant, results = variants[vid], records[vid]
            countries = sorted(set(variant.get("markets", [])))
            for code in countries:
                if vid in known:
                    market_phones[group, code].add(pid)
                    market_variants[group, code].add(vid)
            status = next((state for key, state in (("stable", "verified"), ("conflicts", "conflict"),
                           ("beta", "beta_only"), ("partial", "partial")) if results[key]), "missing")
            if vid not in known or not countries:
                status = "review"
            info = dict(**context, variant_id=vid, market=_flat(countries), model=variant.get("model"))
            report["variants"][vid] = dict(**info, status=status, in_scope=vid in known,
                                            stable_builds=len(results["stable"]))
            if results["conflicts"]:
                blockers.add("conflict")
                gaps.append(_gap("conflict", "conflicting_values", "resolve_conflict", **info))
            if status not in ("verified", "conflict"):
                reasons = {r for b in results["partial"] for r in b.get("reasons", [])}
                missing = {f for b in results["partial"] for f in b.get("missing_fields", [])}
                source = "commercial_sale_date" if status == "review" else "manufacturer_stable_release"
                gaps.append(_gap(status, _flat(reasons) or status, source,
                                 missing_fields=_flat(missing), **info))
            if status != "verified":
                blockers.add("variant_pending")
        n = sum(report["variants"][v]["status"] == "verified" for v in known)
        mapped = (bool(known) and known == vids and not open_markets
                  and phone.get("variants_complete") is True)
        if not pending and not mapped:
            blockers.add("variant_map_pending")
            gaps.append(_gap("review", "variant_map_pending", "hardware_and_carrier_list", **context))
        verified = mapped and n == len(known)
        status = "review" if pending else "verified" if verified else "missing" if not known else "partial"
        report["phones"][pid] = dict(**context, status=status, in_scope=not pending,
                                     variants=len(known), verified_variants=n,
                                     variant_ratio=_ratio(n, len(known)), variants_complete=mapped)

    def aggregate(pids, gids=(), fids=()):
        children = [report["phones"][p] for p in pids]
        stats = dict(candidate_phones=len(children), phones=sum(p["in_scope"] for p in children),
                     verified_phones=sum(p["status"] == "verified" for p in children),
                     variants=sum(p["variants"] for p in children),
                     verified_variants=sum(p["verified_variants"] for p in children),
                     unresolved_maps=sum(p["in_scope"] and not p["variants_complete"] for p in children))
        for field, items in (("generations", gids), ("families", fids)):
            stats[field] = len(items)
            stats["verified_" + field] = sum(report[field][i]["complete"] for i in items)
        for key in ("phone", "variant", "generation", "family"):
            field = "families" if key == "family" else key + "s"
            stats[key + "_ratio"] = _ratio(stats["verified_" + field], stats[field])
        return stats

    for gid, generation in sorted(generations.items()):
        fid = generation["family_id"]
        pids = by_gen[gid]
        expected = set(generation.get("expected_phone_ids", pids))
        stats = aggregate(pids)
        done = (generation.get("phones_complete") is True and bool(pids) and pids == expected
                and len(pids) == stats["verified_phones"])
        report["generations"][gid] = dict(**stats, family_id=fid, complete=done)
        if not done:
            blockers.add("generation_pending")
            gaps.append(_gap("pending", "generation_pending", "model_list_and_coverage",
                             family_id=fid, generation_id=gid, group=families[fid]["group"],
                             branch=families[fid]["branch"]))
        for pid in sorted(expected - pids):
            blockers.add("missing_phone")
            gaps.append(_gap("missing", "missing_phone", "model_list", family_id=fid, phone_id=pid,
                             generation_id=gid, group=families[fid]["group"],
                             branch=families[fid]["branch"]))
    for fid, family in sorted(families.items()):
        gids = by_family[fid]
        stats = aggregate(set().union(*(by_gen[g] for g in gids)), gids)
        expected = set(family.get("expected_generation_ids", gids))
        done = (family.get("generations_complete") is True and bool(gids) and expected == gids
                and len(gids) == stats["verified_generations"])
        group, branch = family["group"], family["branch"]
        report["families"][fid] = dict(**stats, group=group, branch=branch, complete=done)
        if not done:
            blockers.add("family_pending")
            gaps.append(_gap("pending", "family_pending", "generation_list_and_coverage",
                             group=group, branch=branch, family_id=fid))
        for gid in sorted(expected - gids):
            blockers.add("missing_generation")
            gaps.append(_gap("missing", "missing_generation", "generation_list", group=group,
                             branch=branch, family_id=fid, generation_id=gid))

    def summary(fids):
        gids = set().union(*(by_family[f] for f in fids))
        return aggregate(set().union(*(by_gen[g] for g in gids)), gids, fids)

    for field, section, labels in (("group", "groups", GROUPS), ("branch", "branches", sorted(BRANCHES))):
        for label in labels:
            stats = summary({f for f in families if families[f][field] == label})
            report[section][label] = stats
            if not stats["phones"] or not stats["variants"]:
                blockers.add("empty_" + field)
    report["totals"] = summary(families)
    _years(inventory, report, by_year, blockers, gaps)
    _markets(inventory, report, market_phones, market_variants, blockers, gaps)
    _sources(inventory, report, blockers, gaps)
    years = sum(y["status"] != "pending" for y in report["years"])
    report["totals"].update(years=len(report["years"]), reviewed_years=years,
                            year_ratio=_ratio(years, len(report["years"])))
    report["blockers"] = sorted(blockers)
    report["complete"] = not blockers
    gaps.sort(key=lambda g: tuple(str(g[k]) for k in GAP_FIELDS))
    return report
