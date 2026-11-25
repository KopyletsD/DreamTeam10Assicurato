"""Async TCP server implementing the documented JSON-line forum protocol."""

from __future__ import annotations

import asyncio
import logging
import os
import re
import signal
import uuid
from collections import defaultdict
from dataclasses import dataclass, field
from datetime import datetime, timezone
from typing import Any

from database import DomainError, Repository
from metrics import Metrics
from mqtt_bridge import MqttBridge
from protocol import MAX_FRAME_BYTES, Command, ProtocolError, response

log = logging.getLogger(__name__)
USERNAME = re.compile(r"^[A-Za-z0-9_-]{1,40}$")


@dataclass(eq=False)
class Session:
    reader: asyncio.StreamReader
    writer: asyncio.StreamWriter
    username: str | None = None
    forums: set[str] = field(default_factory=set)
    write_lock: asyncio.Lock = field(default_factory=asyncio.Lock)

    async def send(self, result: str, data: Any | None = None, error: str | None = None) -> None:
        async with self.write_lock:
            self.writer.write(response(result, data, error))
            await self.writer.drain()


class ForumServer:
    def __init__(self, host: str, port: int, database_url: str, mqtt_host: str, mqtt_port: int, metrics: Metrics):
        self.host, self.port = host, port
        self.repository = Repository(database_url)
        self.metrics = metrics
        self.sessions: set[Session] = set()
        self.forum_sessions: defaultdict[str, set[Session]] = defaultdict(set)
        self.mqtt = MqttBridge(mqtt_host, mqtt_port, asyncio.get_running_loop(), self._deliver_mqtt_message)
        self.listener: asyncio.AbstractServer | None = None

    async def start(self) -> None:
        await self.repository.ensure_schema()
        self.mqtt.start()
        self.listener = await asyncio.start_server(self._accept, self.host, self.port, limit=MAX_FRAME_BYTES + 1)
        addresses = ", ".join(str(sock.getsockname()) for sock in self.listener.sockets or [])
        log.info("forum server listening on %s", addresses)

    async def stop(self) -> None:
        if self.listener:
            self.listener.close()
            await self.listener.wait_closed()
        for session in list(self.sessions):
            await self._drop(session)
        self.mqtt.stop()
        self.metrics.close()

    async def _accept(self, reader: asyncio.StreamReader, writer: asyncio.StreamWriter) -> None:
        session = Session(reader, writer)
        self.sessions.add(session)
        self.metrics.active_clients(len(self.sessions))
        peer = writer.get_extra_info("peername")
        log.info("client connected: %s", peer)
        try:
            while not reader.at_eof():
                try:
                    line = await reader.readline()
                except ValueError:
                    await session.send("error", error="frame_too_large")
                    break
                if not line:
                    break
                if len(line) > MAX_FRAME_BYTES or not line.endswith(b"\n"):
                    await session.send("error", error="frame_too_large")
                    break
                try:
                    await self._dispatch(session, Command.from_line(line[:-1]))
                except ProtocolError as exc:
                    await session.send("error", error=str(exc))
                except (ConnectionError, asyncio.IncompleteReadError):
                    break
                except Exception:
                    log.exception("unhandled command error")
                    await session.send("error", error="internal_error")
        finally:
            await self._drop(session)
            log.info("client disconnected: %s", peer)

    async def _dispatch(self, session: Session, command: Command) -> None:
        name, params = command.command_name, command.parameters_list
        if name == "Ping":
            await session.send("ok", {"serverTime": datetime.now(timezone.utc).isoformat()})
            return
        if name == "Login":
            await self._login(session, params)
            return
        if session.username is None:
            await session.send("error", error="login_required")
            return
        try:
            if name == "ListMostCommentedForums":
                await session.send("ok", {"forums": await self.repository.list_forums("commented", self._limit(params, 20, 100))})
            elif name == "ListRecentlyCommentedForums":
                await session.send("ok", {"forums": await self.repository.list_forums("recent", self._limit(params, 20, 100))})
            elif name == "CreateForum":
                await self._create_forum(session, params)
            elif name == "SubscribeForum":
                await self._subscribe(session, params)
            elif name == "PublishMessage":
                await self._publish(session, params)
            elif name == "GetForumHistory":
                await self._history(session, params)
            else:
                await session.send("error", error="unknown_command")
        except DomainError as exc:
            await session.send("error", error=exc.code)
        except ValueError as exc:
            await session.send("error", error=str(exc))

    async def _login(self, session: Session, params: list[str]) -> None:
        if session.username is not None:
            await session.send("error", error="already_logged_in")
        elif len(params) != 1 or not USERNAME.fullmatch(params[0]):
            await session.send("error", error="invalid_username")
        else:
            username = params[0]
            await self.repository.ensure_user(username)
            session.username = username
            for forum_id in await self.repository.subscribed_forums(username):
                self._track_subscription(session, forum_id)
            await session.send("ok", {"username": session.username})

    async def _create_forum(self, session: Session, params: list[str]) -> None:
        if len(params) != 2 or not 1 <= len(params[0].strip()) <= 80:
            raise ValueError("invalid_forum_name")
        if len(params[1]) > 300:
            raise ValueError("invalid_description")
        forum = await self.repository.create_forum(session.username or "", params[0].strip(), params[1].strip())
        self._track_subscription(session, forum["id"])
        await session.send("ok", {"forum": forum})

    async def _subscribe(self, session: Session, params: list[str]) -> None:
        forum_id = self._uuid_parameter(params, 1)
        await self.repository.subscribe(session.username or "", forum_id)
        self._track_subscription(session, forum_id)
        await session.send("ok", {"forumId": forum_id, "subscribed": True})

    async def _publish(self, session: Session, params: list[str]) -> None:
        forum_id = self._uuid_parameter(params[:1], 1)
        if len(params) != 2 or not 1 <= len(params[1].strip()) <= 4000:
            raise ValueError("invalid_message")
        message = await self.repository.add_message(session.username or "", forum_id, params[1].strip())
        try:
            await self.mqtt.publish(forum_id, message["id"])
        except RuntimeError:
            # The message is durable; local delivery avoids a temporary broker outage hiding it.
            await self._deliver_message(message)
            self.metrics.message_published(forum_id)
            await session.send("error", error="broker_unavailable_message_saved")
            return
        self.metrics.message_published(forum_id)
        await session.send("ok", {"message": message})

    async def _history(self, session: Session, params: list[str]) -> None:
        if not 1 <= len(params) <= 2:
            raise ValueError("invalid_parameters")
        forum_id = self._uuid_parameter(params[:1], 1)
        forum, messages = await self.repository.forum_history(forum_id, self._limit(params[1:], 100, 200))
        subscribed = await self.repository.is_subscribed(session.username or "", forum_id)
        await session.send("ok", {"forum": forum, "messages": messages, "subscribed": subscribed})

    @staticmethod
    def _limit(params: list[str], default: int, maximum: int) -> int:
        if not params:
            return default
        if len(params) != 1:
            raise ValueError("invalid_limit")
        try:
            value = int(params[0])
        except ValueError as exc:
            raise ValueError("invalid_limit") from exc
        if not 1 <= value <= maximum:
            raise ValueError("invalid_limit")
        return value

    @staticmethod
    def _uuid_parameter(params: list[str], count: int) -> str:
        if len(params) != count:
            raise ValueError("invalid_forum_id")
        try:
            return str(uuid.UUID(params[0]))
        except ValueError as exc:
            raise ValueError("invalid_forum_id") from exc

    def _track_subscription(self, session: Session, forum_id: str) -> None:
        session.forums.add(forum_id)
        self.forum_sessions[forum_id].add(session)

    async def _deliver_mqtt_message(self, message_id: str) -> None:
        message = await self.repository.get_message(message_id)
        if message:
            await self._deliver_message(message)

    async def _deliver_message(self, message: dict[str, Any]) -> None:
        targets = list(self.forum_sessions[message["forumId"]])
        if targets:
            await asyncio.gather(*(target.send("event", {"event": "message", "message": message}) for target in targets), return_exceptions=True)

    async def _drop(self, session: Session) -> None:
        if session not in self.sessions:
            return
        self.sessions.remove(session)
        for forum_id in session.forums:
            self.forum_sessions[forum_id].discard(session)
        self.metrics.active_clients(len(self.sessions))
        session.writer.close()
        try:
            await session.writer.wait_closed()
        except (ConnectionError, asyncio.CancelledError):
            pass


async def run() -> None:
    logging.basicConfig(level=os.getenv("LOG_LEVEL", "INFO"), format="%(asctime)s %(levelname)s %(name)s: %(message)s")
    metrics = Metrics(os.getenv("INFLUX_URL", ""), os.getenv("INFLUX_TOKEN", ""), os.getenv("INFLUX_ORG", ""), os.getenv("INFLUX_BUCKET", ""))
    server = ForumServer(os.getenv("SERVER_HOST", "0.0.0.0"), int(os.getenv("SERVER_PORT", "5000")), os.getenv("DATABASE_URL", "postgresql://forum:forum@localhost:5432/forum"), os.getenv("MQTT_HOST", "localhost"), int(os.getenv("MQTT_PORT", "1883")), metrics)
    await server.start()
    stop = asyncio.Event()
    loop = asyncio.get_running_loop()
    for sig in (signal.SIGINT, signal.SIGTERM):
        loop.add_signal_handler(sig, stop.set)
    await stop.wait()
    await server.stop()


if __name__ == "__main__":
    asyncio.run(run())
