import json
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).parent.parent))
from protocol import Command, ProtocolError, response  # noqa: E402


def test_command_preserves_reference_object_shape_and_unicode():
    command = Command.from_line(
        b'{"CommandName":"PublishMessage","ParametersList":["forum-id","Ciao \xf0\x9f\x91\x8b"]}'
    )
    assert command.command_name == "PublishMessage"
    assert command.parameters_list == ["forum-id", "Ciao 👋"]


@pytest.mark.parametrize(
    "line,error",
    [(b"not json", "invalid_json"), (b"[]", "invalid_command"), (b'{"CommandName":"Ping","ParametersList":"bad"}', "invalid_parameters")],
)
def test_invalid_commands_are_rejected(line, error):
    with pytest.raises(ProtocolError, match=error):
        Command.from_line(line)


def test_response_is_a_single_newline_terminated_json_frame():
    frame = response("event", {"event": "message", "message": {"body": "Ciao 👋"}})
    assert frame.endswith(b"\n")
    assert frame.count(b"\n") == 1
    assert json.loads(frame) == {"Result": "event", "Data": {"event": "message", "message": {"body": "Ciao 👋"}}}
