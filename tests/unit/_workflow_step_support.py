"""Workflow step runtime: handlers, artifacts and the execute route."""

from __future__ import annotations

import asyncio
import base64
import json
import shutil
import subprocess
import wave
import zipfile
from datetime import UTC, datetime

import pytest

from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    ModelNotFoundError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from inference.contracts.media import (
    MediaArtifact,
    MediaExecution,
    MediaModality,
    MediaProvenance,
    MediaResponse,
)
from inference.contracts.models import FinishReason, Usage
from inference.contracts.responses import InferenceOutput, InferenceResponse
from inference.workflow import (
    ArtifactError,
    WorkflowArtifactStore,
    WorkflowStepRequest,
    WorkflowStepService,
)
from inference.workflow.contracts import MAX_CONFIGURATION_VALUE, MAX_INPUT_ITEMS
from inference.workflow.handlers import HANDLERS
from tests.support import LoopbackTestClient, make_app

PNG = base64.b64decode(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQ"
    "DwAEhQGAhKmMIQAAAABJRU5ErkJggg=="
)


def _response(text: str = "hello", *, finish=FinishReason.STOP, structured=None):
    return InferenceResponse(
        request_id="req_test",
        provider_id="fake",
        model_id="fake-1",
        output=InferenceOutput(text=text, structured=structured),
        finish_reason=finish,
        usage=Usage(),
    )


class FakeInference:
    def __init__(self, response: InferenceResponse) -> None:
        self.response = response
        self.requests = []

    async def infer(self, request):
        self.requests.append(request)
        return self.response


class FakeMedia:
    def __init__(self) -> None:
        self.requests = []

    async def generate(self, request):
        self.requests.append(request)
        artifact = MediaArtifact(
            artifact_type=request.modality.artifact_type,
            media_type="image/png"
            if request.modality is MediaModality.IMAGE
            else "audio/wav",
            file_name="asset.png"
            if request.modality is MediaModality.IMAGE
            else "asset.wav",
            content_base64=base64.b64encode(PNG).decode("ascii"),
            byte_length=len(PNG),
            width=1 if request.modality is MediaModality.IMAGE else None,
            height=1 if request.modality is MediaModality.IMAGE else None,
            duration_seconds=request.duration_seconds,
        )
        now = datetime.now(UTC)
        return MediaResponse(
            request_id=request.request_id,
            modality=request.modality,
            artifacts=[artifact],
            provenance=MediaProvenance(
                engine_id="fake-image",
                engine_version="1.0.0",
                model_id="fake-v1",
                licence="none",
                execution=MediaExecution.LOCAL,
                seed=request.seed,
                parameters=request.parameter_map(),
                inputs=request.inputs,
                started_at=now,
                completed_at=now,
            ),
        )


def _request(type_id: str, **overrides) -> WorkflowStepRequest:
    values = {
        "run_id": "run_1",
        "workflow_id": "test",
        "workflow_version": "1.0.0",
        "step_id": "step",
        "type_id": type_id,
        "type_version": "1.0.0",
        "output_name": "result",
    }
    values.update(overrides)
    return WorkflowStepRequest(**values)


def _execute_body(**overrides) -> dict:
    body = {
        "run_id": "run_1",
        "workflow_id": "test",
        "workflow_version": "1.0.0",
        "step_id": "template",
        "type_id": "template.render",
        "type_version": "1.0.0",
        "configuration": {"template": "Shot {{data.id}}"},
        "inputs": {"data": {"id": "shot-01"}},
        "output_name": "text",
    }
    body.update(overrides)
    return body


def _service(tmp_path, *, inference=None, media=None) -> WorkflowStepService:
    return WorkflowStepService(
        inference=inference or FakeInference(_response()),
        media=media or FakeMedia(),
        artifacts=WorkflowArtifactStore(tmp_path),
    )


def _run(service, request):
    return asyncio.run(service.execute(request))


class FlakyInference:
    def __init__(self) -> None:
        self.calls = 0

    async def infer(self, request):
        self.calls += 1
        if self.calls == 1:
            raise ResourceExhaustedError("busy", retry_after_seconds=0)
        return _response("after retry")


__all__ = [
    "asyncio",
    "base64",
    "json",
    "shutil",
    "subprocess",
    "wave",
    "zipfile",
    "UTC",
    "datetime",
    "pytest",
    "CapabilityNotSupportedError",
    "ModelNotFoundError",
    "ProviderUnavailableError",
    "ResourceExhaustedError",
    "MediaArtifact",
    "MediaExecution",
    "MediaModality",
    "MediaProvenance",
    "MediaResponse",
    "FinishReason",
    "Usage",
    "InferenceOutput",
    "InferenceResponse",
    "ArtifactError",
    "WorkflowArtifactStore",
    "WorkflowStepRequest",
    "WorkflowStepService",
    "MAX_CONFIGURATION_VALUE",
    "MAX_INPUT_ITEMS",
    "HANDLERS",
    "LoopbackTestClient",
    "make_app",
    "PNG",
    "_response",
    "FakeInference",
    "FakeMedia",
    "FlakyInference",
    "_request",
    "_execute_body",
    "_service",
    "_run",
]
