"""The JSON-line protocol shared by the TCP server and desktop client."""

from __future__ import annotations

import json
from dataclasses import dataclass, field
from typing import Any

MAX_FRAME_BYTES = 64 * 1024


class ProtocolError(ValueError):
    """A client sent an invalid JSON-line frame."""


@dataclass(slots=True)
class Command:
    command_name: str
    parameters_list: list[str] = field(default_factory=list)

    @classmethod
    def from_line(cls, line: bytes) -> "Command":
        try:
            raw = json.loads(line.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise ProtocolError("invalid_json") from exc
        if not isinstance(raw, dict):
            raise ProtocolError("invalid_command")
        name = raw.get("CommandName")
        parameters = raw.get("ParametersList", [])
        if not isinstance(name, str) or not name.strip():
            raise ProtocolError("invalid_command")
        if not isinstance(parameters, list) or not all(isinstance(item, str) for item in parameters):
            raise ProtocolError("invalid_parameters")
        return cls(name.strip(), parameters)


def response(result: str, data: Any | None = None, error: str | None = None) -> bytes:
    """Encode one response followed by the protocol's newline delimiter."""
    payload: dict[str, Any] = {"Result": result}
    if data is not None:
        payload["Data"] = data
    if error is not None:
        payload["Error"] = error
    return (json.dumps(payload, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")
