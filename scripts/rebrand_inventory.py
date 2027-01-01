#!/usr/bin/env python3
"""Inventory and classify StoryForge references for the CronusFlow rebrand (#1387).

The inventory is a discovery artifact. It scans tracked text files, records
every case-insensitive ``storyforge`` occurrence, and assigns each occurrence
to one action category. Compatibility contracts (schema IDs, wire headers,
persisted storage keys, database objects and env/config keys) are separated
from rename work so a broad replacement does not break existing installations.

Run from the repository root:

    python scripts/rebrand_inventory.py --summary
    python scripts/rebrand_inventory.py --summary --ref be8a9d13
    python scripts/rebrand_inventory.py --json /tmp/cronusflow-rebrand-inventory.json
"""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
from collections import Counter, defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MATCH = re.compile(r"storyforge", re.IGNORECASE)
TOKEN_CHARS = set("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_./:@-")
SCHEMA_ID = re.compile(r"^storyforge\.[a-z0-9-]+/[a-z0-9-]+$")
SQL_IDENTIFIER = re.compile(
    r"^(?:dbo\.)?(?:fn_)?storyforge_"
    r"(?:schema(?:_raw_store_(?:platform|tenant)|_organization)?|"
    r"tenant_app|raw_tenant_app|raw_platform_app|"
    r"raw_tenant_predicate|tenant_predicate|rawstore_owner|platform)$"
)

# Current maintained reports and acceptance templates are active and must be
# refreshed with the active docs. Other reports in docs/reports/ are dated
# historical evidence snapshots and keep the old name.
ACTIVE_REPORTS = {
    "docs/reports/external-acceptance-clean-environment-2026-12-28.md",
    "docs/reports/external-acceptance-handover-2026-12-28.md",
    "docs/reports/external-acceptance-live-calendar-2026-12-28.md",
    "docs/reports/external-acceptance-live-email-2026-12-28.md",
    "docs/reports/external-acceptance-live-webhooks-2026-12-28.md",
    "docs/reports/full-instance-backup.md",
    "docs/reports/live-provider-acceptance.md",
    "docs/reports/ui-icons.md",
    "docs/reports/vault-recovery.md",
}

# The scanner and discovery snapshot intentionally name the old brand and
# retained identifiers. They are excluded from occurrence totals.
EXCLUDED_FILES = {
    "docs/design/cronusflow-rebrand-plan.md",
    "docs/design/cronusflow-rebrand-inventory.md",
    "scripts/rebrand_inventory.py",
}

# Active maintenance documents whose purpose is to name legacy contracts.
MIGRATION_REFERENCE_FILES = {
    "docs/compatibility.md",
    "docs/cronusflow-migration.md",
    "docs/design/legacy-brand-identifiers.json",
    "tests/unit/test_brand_decision.py",
}

# Legal text stays unchanged until the owner and legal confirm the new name.
LEGAL_RETAIN_FILES = {"LICENSE", "NOTICE"}

# Dated evidence reports kept unchanged under D12; their recorded facts must
# not be rewritten with post-rebrand names.
HISTORICAL_EVIDENCE_REPORTS = {
    "docs/reports/accessibility-verification.md",
    "docs/reports/platform-calendar-interoperability-verification.md",
    "docs/reports/signing-acceptance.md",
    "docs/reports/ui-screenshots.md",
    "docs/reports/upgrade-rollback-acceptance.md",
}

# Exact compatibility helper files whose purpose is to map legacy names.
COMPATIBILITY_HELPER_FILES = {
    "dotnet/src/CronusFlow.App/Compatibility/BrandConfiguration.cs",
    "dotnet/src/CronusFlow.Core/Compatibility/BrandEnvironment.cs",
    "dotnet/tests/CronusFlow.Tests/BrandCompatibilityTests.cs",
    "src/inference/integrations/paths.py",
}

# UI tests that deliberately validate the legacy /api/info product value.
UI_LEGACY_PRODUCT_TEST_FILES = {
    "ui/src/App.test.tsx",
    "ui/src/lib/savedHost.test.ts",
    "ui/src/pages/ConnectPage.native.test.tsx",
    "ui/src/pages/LoginPage.test.tsx",
    "ui/src/pages/SettingsOperations.test.tsx",
    "ui/src/pages/SettingsPage.test.tsx",
}

CATEGORY_DESCRIPTIONS = {
    "historical-retain": (
        "Archived workflows, dated evidence reports, changelog history, "
        "legal records pending owner/legal confirmation and the superseded "
        "brand decision. Keep the historically correct StoryForge name."
    ),
    "compatibility-retain": (
        "Stable wire, schema, database, backup, vault, audit or persisted-key "
        "identifiers. Keep unchanged for compatibility."
    ),
    "compatibility-alias": (
        "Environment and configuration keys. Add CronusFlow aliases while "
        "continuing to accept the existing StoryForge names."
    ),
    "rename-dotnet-build": (
        "Renamed .NET projects, namespaces, assemblies, executable, CLI output, "
        "generated API metadata, tests and local project references."
    ),
    "rename-ui-mobile": (
        "Renamed visible UI/mobile product naming, package metadata, brand "
        "assets, screenshots and client-side tests."
    ),
    "rename-python-runtime": (
        "Renamed Python runtime package metadata, user-facing text, logs, tests "
        "and fixtures."
    ),
    "rename-workflows-integrations": (
        "Renamed active workflow/example/integration documentation and fixture "
        "product references; schema IDs stay compatible."
    ),
    "rename-release-deploy": (
        "Renamed release artifacts, CI, installers, service examples, packaging "
        "and deployment automation product names."
    ),
    "rename-docs-active": (
        "Updated active guides, design records, root policy/licence text, links "
        "and maintained documentation."
    ),
}

def _allowlist_retained_values() -> set[str]:
    """Load retained identifier values from the canonical JSON allowlist."""
    path = ROOT / "docs" / "design" / "legacy-brand-identifiers.json"
    data = json.loads(path.read_text(encoding="utf-8"))
    # Bare 'storyforge' needs context-sensitive handling below, so it is not
    # a global exemption (the data_regions provider seed uses a path rule).
    return {
        entry["value"]
        for entry in data.get("identifiers", [])
        if isinstance(entry, dict)
        and entry.get("value")
        and entry["value"] != "storyforge"
    }


RETAIN_EXACT = _allowlist_retained_values() | {
    "storyforge-bridge-secret",
    "storyforge-delegated-actor",
    "storyforge-delegation",
}

# The audit producer is a wire/storage identity in code and design docs, but
# deployment examples rename the systemd unit and example paths.
DEPLOY_SERVICE_RENAME_PATHS = {
    "docs/deploy/nginx.cronusflow.conf.example",
    "docs/deploy/nginx.storyforge.conf.example",
    "docs/deploy/cronusflow-host.service.example",
    "docs/deploy/cronusflow-runtime.service.example",
    "docs/deploy/storyforge-host.service.example",
    "docs/deploy/storyforge-runtime.service.example",
    "docs/deployment-guide.md",
    "scripts/deployment_acceptance.py",
}


def _git_paths(root: Path, ref: str) -> list[str]:
    completed = subprocess.run(
        ["git", "ls-tree", "-r", "-z", "--name-only", ref],
        cwd=root,
        capture_output=True,
        check=True,
    )
    return [part for part in completed.stdout.decode().split("\0") if part]


def _git_grep(root: Path, ref: str) -> list[tuple[str, str]]:
    completed = subprocess.run(
        ["git", "grep", "-I", "-i", "-n", "storyforge", ref],
        cwd=root,
        capture_output=True,
        check=False,
    )
    if completed.returncode not in {0, 1}:
        raise SystemExit(completed.stderr.decode().strip())
    records: list[tuple[str, str]] = []
    prefix = f"{ref}:"
    for raw in completed.stdout.decode("utf-8", errors="replace").splitlines():
        if not raw.startswith(prefix):
            continue
        rest = raw[len(prefix):]
        path, _line_number, content = rest.split(":", 2)
        if path in EXCLUDED_FILES:
            continue
        records.append((path, content))
    return records


def _is_historical(rel: str) -> bool:
    if rel.startswith("archive/"):
        return True
    if rel == "CHANGELOG.md":
        return True
    if rel in LEGAL_RETAIN_FILES:
        return True
    if rel in HISTORICAL_EVIDENCE_REPORTS:
        return True
    if rel == "docs/design/brand-decision.md":
        return True
    return rel.startswith("docs/reports/") and rel not in ACTIVE_REPORTS


def _subsystem_category(rel: str) -> str:
    if rel == "docs/design/legacy-brand-identifiers.json":
        return "compatibility-retain"
    if rel.startswith("dotnet/") or rel in {"openapi.json", "openapi.app.json"}:
        return "rename-dotnet-build"
    if rel.startswith("ui/"):
        return "rename-ui-mobile"
    if rel.startswith(("src/", "tests/")):
        return "rename-python-runtime"
    if rel.startswith(("workflows/", "integrations/", "schemas/", "samples/")):
        return "rename-workflows-integrations"
    if rel.startswith(("scripts/", ".github/", "docs/deploy/")) or rel in {
        ".gitignore",
        "pyproject.toml",
        "requirements-audit.txt",
        "requirements-build.txt",
        "requirements-ci.txt",
        "requirements-mcp.txt",
        "requirements-runtime.txt",
    }:
        return "rename-release-deploy"
    return "rename-docs-active"


def _tokens(line: str):
    for match in MATCH.finditer(line):
        start, end = match.span()
        while start > 0 and line[start - 1] in TOKEN_CHARS:
            start -= 1
        while end < len(line) and line[end] in TOKEN_CHARS:
            end += 1
        yield line[start:end]


def _is_legacy_product_line(rel: str, line: str, token: str) -> bool:
    if token != "StoryForge":
        return False
    if rel == "dotnet/tests/CronusFlow.Tests/FullInstanceBackupTests.cs":
        return 'Assert.Contains("StoryForge", info' in line
    if rel == "dotnet/tests/CronusFlow.Tests/SystemApiTests.cs":
        return 'GetProperty("product")' in line and '"StoryForge"' in line
    if rel == "ui/src/lib/connect.ts":
        return (
            "'StoryForge'" in line
            and "'CronusFlow'" in line
            and ("value ==" in line or "product ==" in line)
        )
    if rel in UI_LEGACY_PRODUCT_TEST_FILES:
        return "product: 'StoryForge'" in line or "pinned answer is StoryForge" in line
    return False


def classify(rel: str, line: str, raw_token: str) -> str:
    if _is_historical(rel):
        return "historical-retain"
    if rel in MIGRATION_REFERENCE_FILES:
        return "compatibility-retain"
    if rel in COMPATIBILITY_HELPER_FILES:
        return "compatibility-retain"

    token = raw_token.rstrip(".,")
    lower = token.lower()

    # Deployment unit names share the audit producer token but are active
    # operations names and change with the product.
    if (
        token in {"storyforge-host", "storyforge-runtime"}
        and rel in DEPLOY_SERVICE_RENAME_PATHS
    ):
        return "rename-docs-active" if rel.startswith("docs/") else "rename-release-deploy"

    if token in RETAIN_EXACT or SQL_IDENTIFIER.match(token):
        return "compatibility-retain"
    if SCHEMA_ID.match(token):
        return "compatibility-retain"
    if token.startswith("storyforge://"):
        return "compatibility-retain"
    if token.startswith(
        ("https://storyforge.local", "http://storyforge.local", "storyforge.local")
    ):
        return "compatibility-retain"
    if lower.startswith("x-storyforge-"):
        return "compatibility-retain"
    if token.startswith(("storyforge.organization-onboarding", "storyforge-fake-")):
        return "compatibility-retain"
    if rel == "src/inference/mcp/uri.py" and token == "storyforge":
        return "compatibility-retain"
    if rel == "src/inference/storage/key_protection.py" and token == "StoryForge":
        return "compatibility-retain"
    if (
        rel == "tests/unit/test_catalog_overrides.py"
        and token in {"StoryForge", "storyforge"}
    ):
        return "compatibility-retain"
    if token == "@storyforge" or token.endswith("@storyforge"):
        return "compatibility-retain"
    if (
        rel.endswith("PlatformDbContext.Schema.cs")
        and token == "storyforge"
    ):
        return "compatibility-retain"
    if _is_legacy_product_line(rel, line, token):
        return "compatibility-retain"
    if rel in {"scripts/install.sh", "scripts/install.ps1"} and "StoryForge.App" in token:
        return "compatibility-retain"
    if (
        rel in {
            "dotnet/src/StoryForge.App/Web/SystemApi/SystemService.cs",
            "dotnet/src/CronusFlow.App/Web/SystemApi/SystemService.cs",
        }
        and token == "StoryForge"
        and '"StoryForge"' in line
    ):
        return "compatibility-retain"

    # User/operator configuration names gain CronusFlow aliases; old names stay accepted.
    env_token = token.removeprefix("env:")
    if env_token.startswith("STORYFORGE") and not env_token.startswith(
        ("STORYFORGE_TEST_", "STORYFORGE-FAKE")
    ):
        return "compatibility-alias"
    if token.startswith("StoryForge:"):
        return "compatibility-alias"
    if token == "StoryForge" and re.search(r'["\']StoryForge["\']\s*:', line):
        return "compatibility-alias"

    return _subsystem_category(rel)


def build_inventory(root: Path, ref: str = "HEAD") -> dict:
    category_totals: Counter[str] = Counter()
    category_files: dict[str, set[str]] = defaultdict(set)
    subsystem_totals: Counter[str] = Counter()
    retain_tokens: Counter[str] = Counter()
    alias_tokens: Counter[str] = Counter()
    per_file: dict[str, Counter[str]] = defaultdict(Counter)

    for rel, line in _git_grep(root, ref):
        for raw_token in _tokens(line):
            category = classify(rel, line, raw_token)
            per_file[rel][category] += 1
            category_totals[category] += 1
            category_files[category].add(rel)
            subsystem = rel.split("/", 1)[0] if "/" in rel else "(root)"
            subsystem_totals[subsystem] += 1
            token = raw_token.rstrip(".,")
            if category == "compatibility-retain":
                retain_tokens[token] += 1
            elif category == "compatibility-alias":
                alias_tokens[token] += 1

    files = [
        {
            "path": rel,
            "occurrences": sum(by_category.values()),
            "byCategory": dict(sorted(by_category.items())),
        }
        for rel, by_category in sorted(per_file.items())
    ]
    total_occurrences = sum(category_totals.values())
    if total_occurrences != sum(item["occurrences"] for item in files):
        raise SystemExit("inventory count mismatch")

    tracked_paths = _git_paths(root, ref)
    storyforge_paths = [rel for rel in tracked_paths if "storyforge" in rel.lower()]
    non_dotnet_paths = [
        rel for rel in storyforge_paths
        if not rel.startswith(
            (
                "dotnet/src/StoryForge",
                "dotnet/tests/StoryForge",
                "dotnet/src/CronusFlow",
                "dotnet/tests/CronusFlow",
            )
        )
    ]
    return {
        "schema": "cronusflow.rebrand-inventory/v1",
        "issue": 1387,
        "capturedAt": "2027-01-01",
        "ref": ref,
        "baseCommit": subprocess.run(
            ["git", "rev-parse", ref],
            cwd=root,
            capture_output=True,
            check=True,
            text=True,
        ).stdout.strip(),
        "scanner": "scripts/rebrand_inventory.py",
        "source": "tracked text files at the selected git ref",
        "excludedFiles": sorted(EXCLUDED_FILES),
        "categories": {
            name: {
                "action": description,
                "occurrences": category_totals.get(name, 0),
                "files": len(category_files.get(name, set())),
            }
            for name, description in CATEGORY_DESCRIPTIONS.items()
        },
        "totals": {
            "files": len(files),
            "occurrences": total_occurrences,
            "subsystems": dict(sorted(subsystem_totals.items())),
        },
        "compatibilityIdentifiers": {
            "retain": dict(sorted(retain_tokens.items())),
            "alias": dict(sorted(alias_tokens.items())),
        },
        "paths": {
            "withStoryForge": len(storyforge_paths),
            "outsideDotnetProjects": len(non_dotnet_paths),
            "outsideDotnetProjectPaths": non_dotnet_paths,
        },
        "files": files,
    }


def print_summary(inventory: dict) -> None:
    print(f"Base commit: {inventory['baseCommit']}")
    print(
        f"Total: {inventory['totals']['occurrences']} occurrences "
        f"in {inventory['totals']['files']} tracked text files"
    )
    print(
        f"StoryForge paths: {inventory['paths']['withStoryForge']} "
        f"({inventory['paths']['outsideDotnetProjects']} outside dotnet project folders)"
    )
    print("\nCategories:")
    for name, data in inventory["categories"].items():
        print(f"  {data['occurrences']:5}  {name:31} files={data['files']}")
    print("\nSubsystems:")
    for name, count in inventory["totals"]["subsystems"].items():
        print(f"  {count:5}  {name}")
    print(
        f"\nRetained compatibility identifiers: "
        f"{len(inventory['compatibilityIdentifiers']['retain'])}"
    )
    print(
        f"Aliased config/env identifiers: "
        f"{len(inventory['compatibilityIdentifiers']['alias'])}"
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--ref", default="HEAD", help="Git ref to scan (default: HEAD)")
    parser.add_argument("--json", type=Path)
    parser.add_argument("--summary", action="store_true")
    args = parser.parse_args(argv)
    inventory = build_inventory(args.root.resolve(), args.ref)
    if args.json:
        args.json.write_text(
            json.dumps(inventory, indent=2) + "\n", encoding="utf-8"
        )
        print(args.json)
    if args.summary or not args.json:
        print_summary(inventory)
    return 0


if __name__ == "__main__":
    sys.exit(main())
