"""PostgreSQL persistence for forums, subscriptions, and messages."""

from __future__ import annotations

import uuid
from datetime import datetime
from pathlib import Path
from typing import Any

import psycopg
from psycopg.errors import UniqueViolation
from psycopg.rows import dict_row


class DomainError(Exception):
    def __init__(self, code: str):
        self.code = code
        super().__init__(code)


class Repository:
    def __init__(self, dsn: str):
        self.dsn = dsn

    async def _connection(self) -> psycopg.AsyncConnection[Any]:
        return await psycopg.AsyncConnection.connect(self.dsn, row_factory=dict_row)

    async def ensure_schema(self) -> None:
        migration = (Path(__file__).parent / "migrations" / "001_initial.sql").read_text(encoding="utf-8")
        async with await self._connection() as conn:
            await conn.execute(migration)

    async def ensure_user(self, username: str) -> None:
        async with await self._connection() as conn:
            await conn.execute("INSERT INTO users (username) VALUES (%s) ON CONFLICT (username) DO NOTHING", (username,))

    async def subscribed_forums(self, username: str) -> set[str]:
        async with await self._connection() as conn:
            cursor = await conn.execute("SELECT forum_id::text AS id FROM subscriptions WHERE username = %s", (username,))
            return {row["id"] for row in await cursor.fetchall()}

    async def is_subscribed(self, username: str, forum_id: str) -> bool:
        async with await self._connection() as conn:
            cursor = await conn.execute("SELECT 1 FROM subscriptions WHERE username = %s AND forum_id = %s", (username, forum_id))
            return await cursor.fetchone() is not None

    async def list_forums(self, order: str, limit: int) -> list[dict[str, Any]]:
        ordering = "message_count DESC, last_message_at DESC NULLS LAST, created_at DESC" if order == "commented" else "last_message_at DESC NULLS LAST, created_at DESC"
        sql = f"SELECT id::text, name, description, creator_username, created_at, last_message_at, message_count FROM forums ORDER BY {ordering} LIMIT %s"
        async with await self._connection() as conn:
            cursor = await conn.execute(sql, (limit,))
            return [self._forum(row) for row in await cursor.fetchall()]

    async def create_forum(self, username: str, name: str, description: str) -> dict[str, Any]:
        forum_id = str(uuid.uuid4())
        try:
            async with await self._connection() as conn:
                async with conn.transaction():
                    cursor = await conn.execute("INSERT INTO forums (id, name, description, creator_username) VALUES (%s, %s, %s, %s) RETURNING id::text, name, description, creator_username, created_at, last_message_at, message_count", (forum_id, name, description, username))
                    row = await cursor.fetchone()
                    await conn.execute("INSERT INTO subscriptions (username, forum_id) VALUES (%s, %s)", (username, forum_id))
        except UniqueViolation as exc:
            raise DomainError("forum_name_exists") from exc
        return self._forum(row)

    async def subscribe(self, username: str, forum_id: str) -> bool:
        async with await self._connection() as conn:
            async with conn.transaction():
                cursor = await conn.execute("SELECT 1 FROM forums WHERE id = %s", (forum_id,))
                if await cursor.fetchone() is None:
                    raise DomainError("forum_not_found")
                await conn.execute("INSERT INTO subscriptions (username, forum_id) VALUES (%s, %s) ON CONFLICT DO NOTHING", (username, forum_id))
        return True

    async def forum_history(self, forum_id: str, limit: int) -> tuple[dict[str, Any], list[dict[str, Any]]]:
        async with await self._connection() as conn:
            forum_cursor = await conn.execute("SELECT id::text, name, description, creator_username, created_at, last_message_at, message_count FROM forums WHERE id = %s", (forum_id,))
            forum = await forum_cursor.fetchone()
            if forum is None:
                raise DomainError("forum_not_found")
            message_cursor = await conn.execute("SELECT id::text, forum_id::text, author_username, body, created_at FROM (SELECT id, forum_id, author_username, body, created_at FROM messages WHERE forum_id = %s ORDER BY created_at DESC LIMIT %s) AS newest ORDER BY created_at ASC", (forum_id, limit))
            return self._forum(forum), [self._message(row) for row in await message_cursor.fetchall()]

    async def add_message(self, username: str, forum_id: str, body: str) -> dict[str, Any]:
        message_id = str(uuid.uuid4())
        async with await self._connection() as conn:
            async with conn.transaction():
                subscribed = await conn.execute("SELECT 1 FROM subscriptions WHERE username = %s AND forum_id = %s", (username, forum_id))
                if await subscribed.fetchone() is None:
                    exists = await conn.execute("SELECT 1 FROM forums WHERE id = %s", (forum_id,))
                    if await exists.fetchone() is None:
                        raise DomainError("forum_not_found")
                    raise DomainError("not_subscribed")
                cursor = await conn.execute("INSERT INTO messages (id, forum_id, author_username, body) VALUES (%s, %s, %s, %s) RETURNING id::text, forum_id::text, author_username, body, created_at", (message_id, forum_id, username, body))
                row = await cursor.fetchone()
                await conn.execute("UPDATE forums SET message_count = message_count + 1, last_message_at = %s WHERE id = %s", (row["created_at"], forum_id))
        return self._message(row)

    async def get_message(self, message_id: str) -> dict[str, Any] | None:
        async with await self._connection() as conn:
            cursor = await conn.execute("SELECT id::text, forum_id::text, author_username, body, created_at FROM messages WHERE id = %s", (message_id,))
            row = await cursor.fetchone()
            return self._message(row) if row else None

    @staticmethod
    def _timestamp(value: datetime | None) -> str | None:
        return value.isoformat() if value else None

    @classmethod
    def _forum(cls, row: dict[str, Any]) -> dict[str, Any]:
        return {"id": row["id"], "name": row["name"], "description": row["description"], "creator": row["creator_username"], "createdAt": cls._timestamp(row["created_at"]), "lastMessageAt": cls._timestamp(row["last_message_at"]), "messageCount": row["message_count"]}

    @classmethod
    def _message(cls, row: dict[str, Any]) -> dict[str, Any]:
        return {"id": row["id"], "forumId": row["forum_id"], "author": row["author_username"], "body": row["body"], "createdAt": cls._timestamp(row["created_at"])}
