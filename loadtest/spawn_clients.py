"""Simple JSON-line load test for the forum server."""

import argparse
import asyncio
import json
import time
import uuid


class Client:
    def __init__(self, host, port):
        self.host, self.port = host, port
        self.reader = self.writer = None
        self.responses = asyncio.Queue()
        self.messages = asyncio.Queue()
        self.reader_task = None

    async def connect(self, username):
        self.reader, self.writer = await asyncio.open_connection(self.host, self.port)
        self.reader_task = asyncio.create_task(self._read())
        await self.command("Login", username)

    async def command(self, name, *parameters):
        request = {"CommandName": name, "ParametersList": list(parameters)}
        self.writer.write((json.dumps(request) + "\n").encode("utf-8"))
        await self.writer.drain()
        response = await self.responses.get()
        if response["Result"] != "ok":
            raise RuntimeError(response.get("Error", "server_error"))
        return response.get("Data", {})

    async def _read(self):
        try:
            while line := await self.reader.readline():
                response = json.loads(line)
                if response.get("Result") == "event":
                    message = response.get("Data", {}).get("message")
                    if message:
                        self.messages.put_nowait((message, time.perf_counter_ns()))
                else:
                    self.responses.put_nowait(response)
        except (OSError, json.JSONDecodeError):
            pass

    async def close(self):
        if self.writer:
            self.writer.close()
            await self.writer.wait_closed()
        if self.reader_task:
            self.reader_task.cancel()


def percentile(values, percent):
    return values[min(len(values) - 1, int(len(values) * percent / 100))]


async def run(args):
    suffix = uuid.uuid4().hex[:8]
    owner = Client(args.host, args.port)
    await owner.connect(f"owner_{suffix}")
    forum = (await owner.command("CreateForum", f"loadtest-{suffix}", "temporary load-test forum"))["forum"]

    subscribers = [Client(args.host, args.port) for _ in range(args.clients)]
    for index, client in enumerate(subscribers):
        await client.connect(f"sub_{suffix}_{index}")
        await client.command("SubscribeForum", forum["id"])

    publisher = Client(args.host, args.port)
    await publisher.connect(f"pub_{suffix}")
    await publisher.command("SubscribeForum", forum["id"])

    started = time.perf_counter()
    for _ in range(args.messages):
        await publisher.command("PublishMessage", forum["id"], str(time.perf_counter_ns()))
        await asyncio.sleep(1 / args.rate)
    await asyncio.sleep(args.settle)

    latencies = []
    for client in subscribers + [publisher]:
        while not client.messages.empty():
            message, received_at = client.messages.get_nowait()
            latencies.append((received_at - int(message["body"])) / 1_000_000)

    expected = (len(subscribers) + 1) * args.messages
    print(f"delivered   {len(latencies)}/{expected}")
    if latencies:
        latencies.sort()
        elapsed = time.perf_counter() - started - args.settle
        print(f"latency ms  p50={percentile(latencies, 50):.1f}  p95={percentile(latencies, 95):.1f}  max={latencies[-1]:.1f}")
        print(f"throughput  {len(latencies) / elapsed:.0f} delivered messages/s")

    await asyncio.gather(owner.close(), publisher.close(), *(client.close() for client in subscribers))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=5000)
    parser.add_argument("--clients", type=int, default=20, help="number of subscribers")
    parser.add_argument("--messages", type=int, default=20)
    parser.add_argument("--rate", type=float, default=10, help="messages per second")
    parser.add_argument("--settle", type=float, default=2, help="seconds to wait for live events")
    asyncio.run(run(parser.parse_args()))
