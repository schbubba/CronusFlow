"""Database connection passwords in the managed runtime vault."""

from __future__ import annotations

import logging
from pathlib import Path

import pytest

from inference.configuration.runtime import runtime_document, with_config_version
from inference.main import create_app
from inference.storage.config import RuntimeConfigStore, remove_runtime_secrets
from inference.storage.connections import (
    ConnectionSecretMissingError,
    ConnectionSecretUnavailableError,
    DatabaseSecretService,
    database_secret_entry,
    database_secret_ref,
)
from inference.storage.database import Database
from inference.storage.keys import ApiKeyStore, ApiScope
from inference.storage.vault import SecretVault
from inference.storage.verification import IntegrationVerificationStore
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings


def _auth(token: str) -> dict[str, str]:
    return {"Authorization": f"Bearer {token}"}


def _app(tmp_path: Path, *, with_vault: bool = True):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, admin = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    _, reader = keys.create(name="reader", scopes=(ApiScope.READ,))
    settings = make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
    )
    config.save(
        with_config_version(remove_runtime_secrets(runtime_document(settings)))
    )
    vault = SecretVault(tmp_path / "inference.db") if with_vault else None
    app = create_app(
        settings,
        config_store=config,
        api_keys=keys,
        verifications=IntegrationVerificationStore(database),
        secret_store=vault,
    )
    return app, admin, reader, vault


def test_database_secret_entry_is_hashed_and_scoped(tmp_path: Path) -> None:
    entry = database_secret_entry("org_a", "dbc_one")
    assert entry.startswith("database-")
    assert len(entry) == len("database-") + 64
    assert "org_a" not in entry
    assert database_secret_entry("org_a", "dbc_one") != database_secret_entry(
        "org_a", "dbc_two"
    )
    with pytest.raises(ValueError):
        database_secret_entry("org$bad", "dbc_one")

    vault = SecretVault(tmp_path / "inference.db")
    service = DatabaseSecretService(vault)
    secret = "database-password-never-plaintext"
    assert vault.read(database_secret_ref("org_a", "dbc_one")) is None
    assert service.status("org_a", "dbc_one").secret_set is False
    status = service.set("org_a", "dbc_one", secret)
    assert status.secret_set is True
    assert service.resolve("org_a", "dbc_one") == secret
    assert (
        vault.read(database_secret_ref("org_a", "dbc_one"))
        == secret
    )
    assert secret.encode() not in (tmp_path / "secrets" / "vault.json").read_bytes()

    with pytest.raises(ConnectionSecretMissingError):
        service.resolve("org_b", "dbc_one")
    with pytest.raises(ConnectionSecretMissingError):
        service.resolve("org_a", "dbc_two")

    restarted = DatabaseSecretService(SecretVault(tmp_path / "inference.db"))
    assert restarted.resolve("org_a", "dbc_one") == secret
    removed = restarted.set("org_a", "dbc_one", None)
    assert removed.secret_set is False
    with pytest.raises(ConnectionSecretMissingError):
        restarted.resolve("org_a", "dbc_one")

    unavailable = DatabaseSecretService(None)
    assert "vault is not available" in (
        unavailable.status("org_a", "dbc_one").warning or ""
    )
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.set("org_a", "dbc_one", secret)
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.resolve("org_a", "dbc_one")


def test_database_secret_api_is_admin_only_and_never_logs_secret(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    app, admin, reader, vault = _app(tmp_path)
    assert vault is not None
    secret = "database-api-secret-never-logged"
    rotated = "database-api-rotated-never-logged"
    base = "/v1/admin/databases/connections/org_a/dbc_one/secret"
    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        with TestClient(app) as client:
            assert client.get(base).status_code == 401
            assert client.put(base, json={"secret": secret}).status_code == 401
            assert client.post(base + "/resolve").status_code == 401
            assert client.get(base, headers=_auth(reader)).status_code == 403
            assert (
                client.put(base, headers=_auth(reader), json={"secret": secret}).status_code
                == 403
            )
            assert (
                client.post(base + "/resolve", headers=_auth(reader)).status_code
                == 403
            )
            assert client.post(
                "/v1/admin/databases/connections/org$bad/dbc_one/secret/resolve",
                headers=_auth(admin),
            ).status_code == 400

            assert client.get(base, headers=_auth(admin)).json() == {
                "secret_set": False,
                "removed": False,
                "restart_required": False,
                "warning": None,
            }
            put = client.put(base, headers=_auth(admin), json={"secret": secret})
            assert put.status_code == 200
            assert secret not in put.text
            assert put.json()["secret_set"] is True
            resolved = client.post(base + "/resolve", headers=_auth(admin))
            assert resolved.status_code == 200
            assert resolved.json() == {"secret": secret}
            rotate = client.put(base, headers=_auth(admin), json={"secret": rotated})
            assert rotate.status_code == 200
            assert rotated not in rotate.text
            assert client.post(base + "/resolve", headers=_auth(admin)).json() == {
                "secret": rotated
            }
            remove = client.put(base, headers=_auth(admin), json={"secret": None})
            assert remove.status_code == 200
            assert remove.json()["secret_set"] is False
            assert remove.json()["removed"] is True
            missing = client.post(base + "/resolve", headers=_auth(admin))
            assert missing.status_code == 404
    assert secret not in caplog.text
    assert rotated not in caplog.text
