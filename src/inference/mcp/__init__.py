"""Inbound MCP stdio and loopback-bridge gateway for CronusFlow.

The gateway is an optional process that translates MCP calls into existing
CronusFlow host API requests. It owns no workflow catalog, run state, database,
or credential.
"""

from __future__ import annotations

from .configuration import (
    McpConfigurationError,
    McpSettings,
    load_bridge_secret,
    load_bridge_settings,
    load_settings,
)

__all__ = [
    "McpConfigurationError",
    "McpSettings",
    "load_bridge_secret",
    "load_bridge_settings",
    "load_settings",
]
