"""MQTT bridge between persisted messages and connected TCP sessions."""

from __future__ import annotations

import asyncio
import json
import logging
import uuid
from typing import Awaitable, Callable

import paho.mqtt.client as mqtt

log = logging.getLogger(__name__)


class MqttBridge:
    def __init__(self, host: str, port: int, loop: asyncio.AbstractEventLoop, on_message: Callable[[str], Awaitable[None]]):
        self.loop, self.on_message = loop, on_message
        self.connected = asyncio.Event()
        self.client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=f"forum-server-{uuid.uuid4()}")
        self.client.on_connect, self.client.on_disconnect, self.client.on_message = self._on_connect, self._on_disconnect, self._on_message
        self.host, self.port = host, port

    def start(self) -> None:
        self.client.connect_async(self.host, self.port, keepalive=30)
        self.client.loop_start()

    def stop(self) -> None:
        self.client.loop_stop()
        self.client.disconnect()

    def _on_connect(self, client, userdata, flags, reason_code, properties) -> None:  # type: ignore[no-untyped-def]
        if reason_code.is_failure:
            log.error("MQTT connection rejected: %s", reason_code)
            return
        client.subscribe("forums/+/messages", qos=1)
        self.loop.call_soon_threadsafe(self.connected.set)
        log.info("connected to MQTT broker")

    def _on_disconnect(self, client, userdata, disconnect_flags, reason_code, properties) -> None:  # type: ignore[no-untyped-def]
        self.loop.call_soon_threadsafe(self.connected.clear)
        log.warning("disconnected from MQTT: %s", reason_code)

    def _on_message(self, client, userdata, message) -> None:  # type: ignore[no-untyped-def]
        try:
            message_id = json.loads(message.payload.decode("utf-8"))["messageId"]
            if not isinstance(message_id, str):
                raise ValueError
        except (UnicodeDecodeError, json.JSONDecodeError, KeyError, ValueError):
            log.warning("ignored invalid MQTT payload on %s", message.topic)
            return
        self.loop.call_soon_threadsafe(lambda: asyncio.create_task(self.on_message(message_id)))

    async def publish(self, forum_id: str, message_id: str) -> None:
        try:
            await asyncio.wait_for(self.connected.wait(), timeout=5)
        except TimeoutError as exc:
            raise RuntimeError("broker_unavailable") from exc
        info = self.client.publish(f"forums/{forum_id}/messages", json.dumps({"forumId": forum_id, "messageId": message_id}), qos=1)
        if info.rc != mqtt.MQTT_ERR_SUCCESS:
            raise RuntimeError("broker_unavailable")
