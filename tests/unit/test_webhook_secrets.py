"""Platform webhook signing secrets in the managed runtime vault."""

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
    WebhookSecretService,
    webhook_secret_entry,
    webhook_secret_ref,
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
    return app, admin, reader, vault, tmp_path / "inference.db"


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


def test_webhook_secret_entry_is_scoped_and_validated() -> None:
    entry = webhook_secret_entry("subscriptions", "org_a", "whs-one")
    assert entry.startswith("webhook-")
    assert len(entry) == len("webhook-") + 64
    assert webhook_secret_entry("inbound", "org_a", "whs-one") != entry
    assert webhook_secret_entry("subscriptions", "org_b", "whs-one") != entry
    assert webhook_secret_entry("subscriptions", "org_a", "whs-two") != entry
    assert webhook_secret_ref("subscriptions", "org_a", "whs-one") == (
        f"connection-{entry}"
    )
    for kind in ["", "bad", "subscriptions/other", "Inbound"]:
        with pytest.raises(ValueError):
            webhook_secret_entry(kind, "org_a", "whs-one")
    for org, webhook in [
        ("", "whs-one"),
        ("org/bad", "whs-one"),
        ("org$bad", "whs-one"),
        ("org_a", ""),
        ("org_a", "whs/one"),
        ("org_a", "a" * 129),
    ]:
        with pytest.raises(ValueError):
            webhook_secret_entry("subscriptions", org, webhook)


def test_webhook_secret_uses_managed_vault_across_restart_and_kinds(
    tmp_path: Path,
) -> None:
    vault = SecretVault(tmp_path / "inference.db")
    service = WebhookSecretService(vault)
    secret = "platform-webhook-signing-secret"
    entry = webhook_secret_entry("subscriptions", "org_a", "whs-one")
    assert entry.startswith("webhook-")
    assert vault.read(webhook_secret_ref("subscriptions", "org_a", "whs-one")) is None

    status = service.status("subscriptions", "org_a", "whs-one")
    assert status.secret_set is False
    assert status.warning is None
    status = service.set("subscriptions", "org_a", "whs-one", secret)
    assert status.secret_set is True
    assert service.resolve("subscriptions", "org_a", "whs-one") == secret
    assert (
        vault.read(webhook_secret_ref("subscriptions", "org_a", "whs-one"))
        == secret
    )
    assert secret.encode() not in (tmp_path / "secrets" / "vault.json").read_bytes()

    # Entries are scoped by kind, organization and resource id.
    with pytest.raises(ConnectionSecretMissingError):
        service.resolve("inbound", "org_a", "whs-one")
    with pytest.raises(ConnectionSecretMissingError):
        service.resolve("subscriptions", "org_b", "whs-one")
    with pytest.raises(ConnectionSecretMissingError):
        service.resolve("subscriptions", "org_a", "whs-two")

    restarted = WebhookSecretService(SecretVault(tmp_path / "inference.db"))
    assert restarted.resolve("subscriptions", "org_a", "whs-one") == secret
    removed = restarted.set("subscriptions", "org_a", "whs-one", None)
    assert removed.secret_set is False
    with pytest.raises(ConnectionSecretMissingError):
        restarted.resolve("subscriptions", "org_a", "whs-one")

    unavailable = WebhookSecretService(None)
    status = unavailable.status("subscriptions", "org_a", "whs-one")
    assert status.secret_set is False
    assert "vault is not available" in (status.warning or "")
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.set("subscriptions", "org_a", "whs-one", secret)
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.resolve("subscriptions", "org_a", "whs-one")


def test_webhook_secret_api_is_admin_only_status_and_never_logs_value(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    app, admin, reader, vault, _ = _app(tmp_path)
    assert vault is not None
    secret = "platform-webhook-never-returned-or-logged"
    rotated = "platform-webhook-rotated-never-logged"
    base = "/v1/admin/webhooks/subscriptions/org_a/whs-one/secret"
    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        with TestClient(app) as client:
            assert client.get(base).status_code == 401
            assert client.put(base, json={"secret": secret}).status_code == 401
            assert client.post(base + "/resolve").status_code == 401
            read_only = client.put(
                base, headers=_auth(reader), json={"secret": secret}
            )
            assert read_only.status_code == 403
            assert client.get(base, headers=_auth(reader)).status_code == 403
            assert (
                client.post(base + "/resolve", headers=_auth(reader)).status_code
                == 403
            )
            assert (
                vault.read(webhook_secret_ref("subscriptions", "org_a", "whs-one"))
                is None
            )

            for method, path in [
                ("put", "/v1/admin/webhooks/bad/org_a/whs-one/secret"),
                (
                    "put",
                    "/v1/admin/webhooks/subscriptions/org$bad/whs-one/secret",
                ),
                (
                    "put",
                    "/v1/admin/webhooks/subscriptions/org_a/whs$one/secret",
                ),
                ("post", "/v1/admin/webhooks/bad/org_a/whs-one/secret/resolve"),
                ("get", "/v1/admin/webhooks/inbound/org$bad/whs-one/secret"),
            ]:
                request = getattr(client, method)
                kwargs = (
                    {"json": {"secret": secret}} if method == "put" else {}
                )
                invalid = request(path, headers=_auth(admin), **kwargs)
                assert invalid.status_code == 400
                assert secret not in invalid.text
                assert "whs$one" not in invalid.text

            for body in [
                {"secret": "   "},
                {},
                {"secret": 42},
                {"secret": secret, "extra": True},
            ]:
                response = client.put(base, headers=_auth(admin), json=body)
                assert response.status_code == 422
                assert secret not in response.text

            initial = client.get(base, headers=_auth(admin))
            assert initial.status_code == 200
            assert initial.json() == {
                "secret_set": False,
                "removed": False,
                "restart_required": False,
                "warning": None,
            }

            updated = client.put(base, headers=_auth(admin), json={"secret": secret})
            assert updated.status_code == 200
            assert secret not in updated.text
            assert updated.json() == {
                "secret_set": True,
                "removed": False,
                "restart_required": False,
                "warning": None,
            }
            status = client.get(base, headers=_auth(admin))
            assert status.status_code == 200
            assert status.json() == updated.json()
            assert secret not in status.text
            assert client.post(base + "/resolve", headers=_auth(admin)).json() == {
                "secret": secret
            }
            for other in [
                "/v1/admin/webhooks/inbound/org_a/whs-one/secret/resolve",
                "/v1/admin/webhooks/subscriptions/org_b/whs-one/secret/resolve",
                "/v1/admin/webhooks/subscriptions/org_a/whs-two/secret/resolve",
            ]:
                missing = client.post(other, headers=_auth(admin))
                assert missing.status_code == 404
                assert secret not in missing.text

            rotated_response = client.put(
                base, headers=_auth(admin), json={"secret": rotated}
            )
            assert rotated_response.status_code == 200
            assert secret not in rotated_response.text
            assert rotated not in rotated_response.text
            assert client.post(base + "/resolve", headers=_auth(admin)).json() == {
                "secret": rotated
            }

            removed = client.put(base, headers=_auth(admin), json={"secret": None})
            assert removed.status_code == 200
            assert removed.json()["secret_set"] is False
            assert removed.json()["removed"] is True
            assert (
                client.get(base, headers=_auth(admin)).json()["secret_set"] is False
            )
            assert client.post(base + "/resolve", headers=_auth(admin)).status_code == 404
            missing_remove = client.put(
                base, headers=_auth(admin), json={"secret": None}
            )
            assert missing_remove.status_code == 200
            assert missing_remove.json()["removed"] is False
    assert secret not in caplog.text
    assert rotated not in caplog.text
    updates = [
        record
        for record in caplog.records
        if record.getMessage() == "Webhook secret updated through the admin API"
    ]
    assert len(updates) == 4
    assert updates[0].kind == "subscriptions"
    assert updates[0].organization_id == "org_a"
    assert updates[0].webhook_id == "whs-one"
    assert updates[0].credential_action == "set"
    assert updates[1].credential_action == "rotated"
    assert updates[2].credential_action == "removed"
    assert all(secret not in repr(record.__dict__) for record in caplog.records)
    assert all(rotated not in repr(record.__dict__) for record in caplog.records)


def test_webhook_secret_api_audits_credentials_events_without_secret(
    tmp_path: Path,
) -> None:
    app, admin, _, _, events, _ = _audited_app(tmp_path)
    secret = "webhook-audit-secret-never-leaked"
    rotated = "webhook-audit-rotated-never-leaked"
    base = "/v1/admin/webhooks/subscriptions/org_a/whs-one/secret"
    inbound = "/v1/admin/webhooks/inbound/org_a/whe-one/secret"
    with TestClient(app) as client:
        assert client.put(base, headers=_auth(admin), json={"secret": secret}).status_code == 200
        assert client.get(base, headers=_auth(admin)).status_code == 200
        assert client.post(base + "/resolve", headers=_auth(admin)).status_code == 200
        assert client.put(inbound, headers=_auth(admin), json={"secret": secret}).status_code == 200
        assert client.put(base, headers=_auth(admin), json={"secret": rotated}).status_code == 200
        assert client.put(base, headers=_auth(admin), json={"secret": None}).status_code == 200

    webhook_events = [
        event for event in events if event["eventType"] == "webhook.secret.updated"
    ]
    assert len(webhook_events) == 4
    assert all(event["category"] == "credentials" for event in webhook_events)
    assert [event["target"]["type"] for event in webhook_events] == [
        "webhook_subscription",
        "webhook_endpoint",
        "webhook_subscription",
        "webhook_subscription",
    ]
    assert webhook_events[0]["target"]["id"] == "org_a/whs-one"
    assert webhook_events[0]["action"] == "set"
    assert webhook_events[0]["metadata"] == {
        "kind": "subscriptions",
        "credentialAction": "set",
        "secretSet": True,
        "removed": False,
        "restartRequired": False,
    }
    assert webhook_events[1]["metadata"]["kind"] == "inbound"
    assert webhook_events[2]["action"] == "rotate"
    assert webhook_events[2]["metadata"]["credentialAction"] == "rotated"
    assert webhook_events[3]["action"] == "remove"
    assert webhook_events[3]["metadata"]["credentialAction"] == "removed"
    assert webhook_events[3]["metadata"]["removed"] is True
    serialized = json.dumps(events)
    assert secret not in serialized
    assert rotated not in serialized


def test_webhook_secret_api_audit_failures_fail_closed_and_roll_back(
    tmp_path: Path,
) -> None:
    app, admin, _, vault, _, mode = _audited_app(tmp_path)
    base = "/v1/admin/webhooks/subscriptions/org_a/whs-one/secret"
    previous = "previous-webhook-secret"
    replacement = "replacement-webhook-secret"
    with TestClient(app) as client:
        mode["unavailable"] = True
        assert (
            client.put(base, headers=_auth(admin), json={"secret": previous}).status_code
            == 503
        )
        assert vault.read(webhook_secret_ref("subscriptions", "org_a", "whs-one")) is None
        mode["unavailable"] = False

        assert (
            client.put(base, headers=_auth(admin), json={"secret": previous}).status_code
            == 200
        )
        mode["event_failure"] = True
        failed = client.put(base, headers=_auth(admin), json={"secret": replacement})
        assert failed.status_code == 503
        assert replacement not in failed.text
        assert (
            vault.read(webhook_secret_ref("subscriptions", "org_a", "whs-one"))
            == previous
        )
        mode["event_failure"] = False
        resolved = client.post(base + "/resolve", headers=_auth(admin))
        assert resolved.status_code == 200
        assert resolved.json() == {"secret": previous}


def test_webhook_secret_api_without_a_vault_and_when_corrupt(
    tmp_path: Path,
) -> None:
    app, admin, _, vault, _ = _app(tmp_path, with_vault=False)
    assert vault is None
    base = "/v1/admin/webhooks/inbound/org_a/whe-one/secret"
    with TestClient(app) as client:
        status = client.get(base, headers=_auth(admin))
        update = client.put(
            base, headers=_auth(admin), json={"secret": "no-vault-secret"}
        )
        resolve = client.post(base + "/resolve", headers=_auth(admin))
    assert status.status_code == 200
    assert status.json()["secret_set"] is False
    assert "vault is not available" in status.json()["warning"]
    assert update.status_code == 503
    assert "no-vault-secret" not in update.text
    assert resolve.status_code == 503
    assert "no-vault-secret" not in resolve.text

    corrupt_dir = tmp_path / "corrupt"
    corrupt_dir.mkdir()
    app, admin, _, vault, _ = _app(corrupt_dir)
    assert vault is not None
    base = "/v1/admin/webhooks/inbound/org_a/whe-one/secret"
    vault.set(webhook_secret_ref("inbound", "org_a", "whe-one"), "before-corrupt")
    (corrupt_dir / "secrets" / "vault.json").write_text("{corrupt", encoding="utf-8")
    with TestClient(app) as client:
        for response in (
            client.get(base, headers=_auth(admin)),
            client.put(base, headers=_auth(admin), json={"secret": "new-value"}),
            client.post(base + "/resolve", headers=_auth(admin)),
        ):
            assert response.status_code == 500
            assert "before-corrupt" not in response.text
            assert "new-value" not in response.text
            assert response.json()["error"]["code"] == "secret_vault_error"
