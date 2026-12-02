#!/usr/bin/env python3
"""CLI runner for the PicoArena 4-Tier Opaque-Box E2E Test Suite."""

from __future__ import annotations

import argparse
import json
import sys
import time
import unittest
from pathlib import Path
from typing import Dict, List, Tuple

THIS_DIR = Path(__file__).resolve().parent
PROJECT_ROOT = THIS_DIR.parents[1]
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

TIER_MODULES: Dict[str, str] = {
    "1": "tests.e2e.test_tier1_features",
    "2": "tests.e2e.test_tier2_boundaries",
    "3": "tests.e2e.test_tier3_pairwise",
    "4": "tests.e2e.test_tier4_scenarios",
}


def run_tier(tier_key: str, verbosity: int) -> Tuple[str, unittest.TestResult, float]:
    loader = unittest.TestLoader()
    suite = loader.loadTestsFromName(TIER_MODULES[tier_key])
    runner = unittest.TextTestRunner(stream=sys.stdout, verbosity=verbosity)
    t0 = time.monotonic()
    result = runner.run(suite)
    dt = time.monotonic() - t0
    return tier_key, result, dt


def main(argv: List[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="PicoArena 4-Tier Opaque-Box E2E Runner")
    parser.add_argument(
        "--tier",
        choices=("1", "2", "3", "4", "all"),
        default="all",
        help="Test tier to run (default: all)",
    )
    parser.add_argument("-v", "--verbose", action="store_true", help="Verbose unittest output")
    parser.add_argument("--json-report", type=Path, default=None, help="Optional JSON summary output path")
    args = parser.parse_args(argv)

    tiers = ["1", "2", "3", "4"] if args.tier == "all" else [args.tier]
    verbosity = 2 if args.verbose else 1

    summary_rows = []
    total_run = 0
    total_fail = 0
    total_err = 0
    total_skip = 0

    for t in tiers:
        print(f"\n=== Running Tier {t} ({TIER_MODULES[t]}) ===")
        _, res, dt = run_tier(t, verbosity)
        passed = res.testsRun - len(res.failures) - len(res.errors) - len(res.skipped)
        total_run += res.testsRun
        total_fail += len(res.failures)
        total_err += len(res.errors)
        total_skip += len(res.skipped)
        summary_rows.append(
            {
                "tier": t,
                "module": TIER_MODULES[t],
                "total": res.testsRun,
                "passed": passed,
                "failures": len(res.failures),
                "errors": len(res.errors),
                "skipped": len(res.skipped),
                "durationSec": round(dt, 2),
                "failedTests": [tcase.id() for tcase, _ in res.failures + res.errors],
            }
        )

    print("\n=== E2E Tier Summary ===")
    for row in summary_rows:
        print(
            f"Tier {row['tier']}: total={row['total']} passed={row['passed']} "
            f"failures={row['failures']} errors={row['errors']} skipped={row['skipped']} ({row['durationSec']}s)"
        )
    print(
        f"TOTAL: run={total_run} passed={total_run - total_fail - total_err - total_skip} "
        f"failures={total_fail} errors={total_err} skipped={total_skip}"
    )

    if args.json_report is not None:
        args.json_report.parent.mkdir(parents=True, exist_ok=True)
        args.json_report.write_text(json.dumps({"tiers": summary_rows}, indent=2), encoding="utf-8")

    return 0 if (total_run > 0 and total_fail == 0 and total_err == 0 and total_skip == 0) else 1


if __name__ == "__main__":
    sys.exit(main())
