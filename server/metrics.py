"""Best-effort InfluxDB usage metrics; forum traffic must not depend on metrics."""

from __future__ import annotations

import asyncio
import logging
from datetime import datetime, timezone

from influxdb_client import InfluxDBClient, Point, WritePrecision

log = logging.getLogger(__name__)


class Metrics:
    def __init__(self, url: str, token: str, org: str, bucket: str):
        self.bucket = bucket
        self.client = InfluxDBClient(url=url, token=token, org=org) if url and token and org and bucket else None
        self.writer = self.client.write_api() if self.client else None

    def _write(self, point: Point) -> None:
        if not self.writer:
            return
        try:
            self.writer.write(bucket=self.bucket, record=point, write_precision=WritePrecision.S)
        except Exception:
            log.exception("could not write InfluxDB metric")

    def message_published(self, forum_id: str) -> None:
        point = Point("messages_published").tag("forum_id", forum_id).field("count", 1).time(datetime.now(timezone.utc))
        asyncio.create_task(asyncio.to_thread(self._write, point))

    def active_clients(self, count: int) -> None:
        point = Point("active_clients").field("count", count).time(datetime.now(timezone.utc))
        asyncio.create_task(asyncio.to_thread(self._write, point))

    def close(self) -> None:
        if self.client:
            self.client.close()
