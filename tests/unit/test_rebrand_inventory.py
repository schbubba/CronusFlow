"""Tests for the rebrand inventory scanner."""

from __future__ import annotations

import importlib.util
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCANNER = ROOT / "scripts" / "rebrand_inventory.py"


def _load_scanner():
    spec = importlib.util.spec_from_file_location("rebrand_inventory", SCANNER)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def test_inventory_reconciles_at_head(tmp_path: Path) -> None:
    output = tmp_path / "inventory.json"
    result = subprocess.run(
        [sys.executable, str(SCANNER), "--ref", "HEAD", "--json", str(output)],
        cwd=ROOT,
        capture_output=True,
        text=True,
    )
    assert result.returncode == 0, result.stderr
    data = json.loads(output.read_text(encoding="utf-8"))
    assert data["totals"]["occurrences"] == sum(
        item["occurrences"] for item in data["categories"].values()
    )
    assert data["totals"]["occurrences"] == sum(
        item["occurrences"] for item in data["files"]
    )
    assert data["totals"]["files"] == len(data["files"])
    assert all(
        item["occurrences"] == sum(item["byCategory"].values())
        for item in data["files"]
    )


def test_classification_boundaries() -> None:
    scanner = _load_scanner()
    old = "story" + "forge"
    old_title = "Story" + "Forge"
    old_upper = "STORY" + "FORGE"
    assert (
        scanner.classify(
            "integrations/media/fake-image/integration.yaml",
            f"model: {old}-fake-image-v1",
            f"{old}-fake-image-v1",
        )
        == "compatibility-retain"
    )
    assert (
        scanner.classify(
            "docs/reports/raw-store-sqlserver-evidence-2027-01-01.md",
            f"{old_title} evidence",
            old_title,
        )
        == "historical-retain"
    )
    assert (
        scanner.classify(
            "docs/reports/full-instance-backup.md",
            f"{old_title} guide",
            old_title,
        )
        == "rename-docs-active"
    )
    assert (
        scanner.classify(
            "src/inference/config.py",
            f'{old_upper}_INFERENCE_BASE_URL = "x"',
            f"{old_upper}_INFERENCE_BASE_URL",
        )
        == "compatibility-alias"
    )
    assert (
        scanner.classify(
            "dotnet/src/Host.cs",
            f"using {old_title}.App;",
            f"{old_title}.App",
        )
        == "rename-dotnet-build"
    )
