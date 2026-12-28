"""Email connection secrets in the managed runtime vault."""

from __future__ import annotations

import json
import logging
from pathlib import Path

import httpx
import pytest

from inference.audit import AuditEmitter
from inference.configuration.runtime import runtime_document, with_config_version
from inference.main import create_app
from inference.storage.config import RuntimeConfigStore, remove_runtime_secrets
from inference.storage.connections import (
    ConnectionSecretMissingError,
    ConnectionSecretUnavailableError,
    EmailSecretService,
    email_secret_entry,
    email_secret_ref,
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


def _audited_app(tmp_path: Path):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    verifications = IntegrationVerificationStore(database)
    _, admin = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    _, reader = keys.create(name="reader", scopes=(ApiScope.READ,))
    settings = make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
    )
    config.save(
        with_config_version(remove_runtime_secrets(runtime_document(settings)))
    )
    events: list[dict] = []
    mode = {"unavailable": False, "event_failure": False}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.method == "GET":
            return httpx.Response(503 if mode["unavailable"] else 200)
        if mode["unavailable"]:
            return httpx.Response(503)
        payload = json.loads(request.content)
        if request.url.path.endswith("/events/preflight"):
            return httpx.Response(204)
        if mode["event_failure"]:
            return httpx.Response(503)
        events.append(payload)
        return httpx.Response(201, json={"sequence": len(events)})

    emitter = AuditEmitter(
        "http://127.0.0.1:5555/v1",
        "runtime-token",
        transport=httpx.MockTransport(handler),
    )
    vault = SecretVault(tmp_path / "inference.db")
    app = create_app(
        settings,
        config_store=config,
        api_keys=keys,
        verifications=verifications,
        secret_store=vault,
        audit_emitter=emitter,
    )
    return app, admin, reader, vault, events, mode


def test_email_secret_entry_is_scoped_and_validated() -> None:
    entry = email_secret_entry("org_a", "emc-one")
    assert entry.startswith("email-")
    assert len(entry) == len("email-") + 64
    assert email_secret_entry("org_b", "emc-one") != entry
    assert email_secret_entry("org_a", "emc-two") != entry
    assert email_secret_ref("org_a", "emc-one") == f"connection-{entry}"
    for org, connection in [
        ("", "emc-one"),
        ("org/bad", "emc-one"),
        ("org$bad", "emc-one"),
        ("org_a", ""),
        ("org_a", "emc/one"),
        ("org_a", "a" * 129),
    ]:
        with pytest.raises(ValueError):
            email_secret_entry(org, connection)


def test_email_secret_uses_managed_vault_and_fails_closed(tmp_path: Path) -> None:
    vault = SecretVault(tmp_path / "inference.db")
    service = EmailSecretService(vault)
    secret = "email-app-password-bundle"
    email_secret_entry("org_a", "emc-one")
    assert vault.read(email_secret_ref("org_a", "emc-one")) is None

    status = service.status("org_a", "emc-one")
    assert status.secret_set is False
    assert status.warning is None
    status = service.set("org_a", "emc-one", secret)
    assert status.secret_set is True
    assert service.resolve("org_a", "emc-one") == secret
    assert vault.read(email_secret_ref("org_a", "emc-one")) == secret
    assert secret.encode() not in (tmp_path / "secrets" / "vault.json").read_bytes()

    with pytest.raises(ConnectionSecretMissingError):
        service.resolve("org_b", "emc-one")
    with pytest.raises(ConnectionSecretMissingError):
        service.resolve("org_a", "emc-two")

    restarted = EmailSecretService(SecretVault(tmp_path / "inference.db"))
    assert restarted.resolve("org_a", "emc-one") == secret
    removed = restarted.set("org_a", "emc-one", None)
    assert removed.secret_set is False
    with pytest.raises(ConnectionSecretMissingError):
        restarted.resolve("org_a", "emc-one")

    unavailable = EmailSecretService(None)
    status = unavailable.status("org_a", "emc-one")
    assert status.secret_set is False
    assert "vault is not available" in (status.warning or "")
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.set("org_a", "emc-one", secret)
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.resolve("org_a", "emc-one")


def test_email_secret_api_is_admin_only_status_and_never_logs_value(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    app, admin, reader, vault = _app(tmp_path)
    assert vault is not None
    secret = "email-secret-never-returned-or-logged"
    rotated = "email-secret-rotated-never-logged"
    base = "/v1/admin/email/connections/org_a/emc-one/secret"
    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        with TestClient(app) as client:
            assert client.get(base).status_code == 401
            assert client.put(base, json={"secret": secret}).status_code == 401
            assert client.post(base + "/resolve").status_code == 401
            assert (
                client.put(base, headers=_auth(reader), json={"secret": secret}).status_code
                == 403
            )
            assert client.get(base, headers=_auth(reader)).status_code == 403
            assert client.post(base + "/resolve", headers=_auth(reader)).status_code == 403
            assert vault.read(email_secret_ref("org_a", "emc-one")) is None

            for method, path in [
                ("get", "/v1/admin/email/connections/org$bad/emc-one/secret"),
                ("put", "/v1/admin/email/connections/org_a/emc$one/secret"),
                ("post", "/v1/admin/email/connections/org_a/emc$one/secret/resolve"),
            ]:
                request = getattr(client, method)
                kwargs = {"json": {"secret": secret}} if method == "put" else {}
                invalid = request(path, headers=_auth(admin), **kwargs)
                assert invalid.status_code == 400
                assert secret not in invalid.text

            for payload in [{"secret": "   "}, {}]:
                missing = client.put(base, headers=_auth(admin), json=payload)
                assert missing.status_code == 422
                assert secret not in missing.text

            before = client.get(base, headers=_auth(admin))
            assert before.status_code == 200
            assert before.json()["secret_set"] is False
            assert secret not in before.text

            stored = client.put(base, headers=_auth(admin), json={"secret": secret})
            assert stored.status_code == 200
            assert stored.json()["secret_set"] is True
            assert stored.json()["removed"] is False
            assert secret not in stored.text
            assert vault.read(email_secret_ref("org_a", "emc-one")) == secret

            resolved = client.post(base + "/resolve", headers=_auth(admin))
            assert resolved.status_code == 200
            assert resolved.json() == {"secret": secret}

            rotated_response = client.put(base, headers=_auth(admin), json={"secret": rotated})
            assert rotated_response.status_code == 200
            assert rotated not in rotated_response.text
            assert vault.read(email_secret_ref("org_a", "emc-one")) == rotated

            removed = client.put(base, headers=_auth(admin), json={"secret": None})
            assert removed.status_code == 200
            assert removed.json()["secret_set"] is False
            assert removed.json()["removed"] is True
            assert vault.read(email_secret_ref("org_a", "emc-one")) is None
            assert client.post(base + "/resolve", headers=_auth(admin)).status_code == 404

            delete_again = client.put(base, headers=_auth(admin), json={"secret": None})
            assert delete_again.status_code == 200
            assert delete_again.json()["removed"] is False

    combined = "\n".join(record.getMessage() for record in caplog.records)
    assert secret not in combined
    assert rotated not in combined


def test_email_secret_api_audits_credentials_events_without_secret(tmp_path: Path) -> None:
    app, admin, _, _, events, _ = _audited_app(tmp_path)
    secret = "email-audited-secret-value"
    base = "/v1/admin/email/connections/org_a/emc-one/secret"
    with TestClient(app) as client:
        assert client.put(base, headers=_auth(admin), json={"secret": secret}).status_code == 200
        assert client.put(base, headers=_auth(admin), json={"secret": None}).status_code == 200

    assert any(event["eventType"] == "email.secret.updated" for event in events)
    assert any(event.get("category") == "credentials" for event in events)
    assert all(secret not in json.dumps(event) for event in events)


def test_email_secret_api_audit_failures_fail_closed_and_roll_back(tmp_path: Path) -> None:
    app, admin, _, vault, events, mode = _audited_app(tmp_path)
    assert vault is not None
    secret = "email-rollback-secret-value"
    base = "/v1/admin/email/connections/org_a/emc-one/secret"
    with TestClient(app) as client:
        mode["unavailable"] = True
        unavailable = client.put(base, headers=_auth(admin), json={"secret": secret})
        assert unavailable.status_code == 503
        assert vault.read(email_secret_ref("org_a", "emc-one")) is None
        mode["unavailable"] = False

        mode["event_failure"] = True
        failed = client.put(base, headers=_auth(admin), json={"secret": secret})
        assert failed.status_code == 503
        assert vault.read(email_secret_ref("org_a", "emc-one")) is None
        assert not any(event.get("eventType") == "email.secret.updated" for event in events)
        mode["event_failure"] = False

        assert client.put(base, headers=_auth(admin), json={"secret": secret}).status_code == 200
        events.clear()
        mode["event_failure"] = True
        failed_rotate = client.put(
            base, headers=_auth(admin), json={"secret": "replacement-secret"}
        )
        assert failed_rotate.status_code == 503
        assert vault.read(email_secret_ref("org_a", "emc-one")) == secret
        mode["event_failure"] = False


def test_email_secret_api_without_a_vault_fails_closed(tmp_path: Path) -> None:
    app, admin, _, _ = _app(tmp_path, with_vault=False)
    base = "/v1/admin/email/connections/org_a/emc-one/secret"
    with TestClient(app) as client:
        status = client.get(base, headers=_auth(admin))
        assert status.status_code == 200
        assert status.json()["secret_set"] is False
        assert "vault is not available" in (status.json().get("warning") or "")
        write = client.put(base, headers=_auth(admin), json={"secret": "nope"})
        assert write.status_code == 503
        resolve = client.post(base + "/resolve", headers=_auth(admin))
        assert resolve.status_code == 503
