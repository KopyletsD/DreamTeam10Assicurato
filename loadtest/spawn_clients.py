import argparse
import asyncio
import time


async def open_client(host, port, name):
    reader, writer = await asyncio.open_connection(host, port)
    writer.write(f"LOGIN {name}\n".encode())
    await writer.drain()
    if (await reader.readline()).strip() != b"OK":
        raise ConnectionError("login refused")
    return reader, writer


async def connect_subscriber(i, args):
    try:
        reader, writer = await open_client(args.host, args.port, f"sub{i}")
        writer.write(b"SUBSCRIBE pub\n")
        await writer.drain()
        await reader.readline()  # OK
        return reader, writer
    except (OSError, ConnectionError):
        return None


async def listen(reader, latencies):
    try:
        while line := await reader.readline():
            if line.startswith(b"MSG "):
                sent = int(line.split()[2])
                latencies.append((time.perf_counter_ns() - sent) / 1e6)
    except (OSError, ValueError):
        pass


def percentile(sorted_values, p):
    return sorted_values[min(len(sorted_values) - 1, int(len(sorted_values) * p / 100))]


async def run(args):
    sem = asyncio.Semaphore(args.ramp)

    async def limited(i):
        async with sem:
            return await connect_subscriber(i, args)

    t0 = time.perf_counter()
    results = await asyncio.gather(*(limited(i) for i in range(args.clients)))
    subs = [r for r in results if r]
    print(f"connected   {len(subs)}/{args.clients} in {time.perf_counter() - t0:.2f}s")

    latencies = []
    tasks = [asyncio.create_task(listen(r, latencies)) for r, _ in subs]

    pub_reader, pub_writer = await open_client(args.host, args.port, "pub")
    tasks.append(asyncio.create_task(listen(pub_reader, [])))  # drain the OK replies

    t1 = time.perf_counter()
    for _ in range(args.messages):
        pub_writer.write(f"PUBLISH {time.perf_counter_ns()}\n".encode())
        await pub_writer.drain()
        await asyncio.sleep(1 / args.rate)
    await asyncio.sleep(args.settle)
    elapsed = time.perf_counter() - t1 - args.settle

    expected = len(subs) * args.messages
    print(f"delivered   {len(latencies)}/{expected}")
    if latencies:
        latencies.sort()
        print(
            f"latency ms  p50={percentile(latencies, 50):.1f}  "
            f"p95={percentile(latencies, 95):.1f}  max={latencies[-1]:.1f}"
        )
        print(f"throughput  {len(latencies) / elapsed:.0f} msg/s delivered")

    for t in tasks:
        t.cancel()
    for _, w in subs:
        w.close()
    pub_writer.close()


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--host", default="127.0.0.1")
    p.add_argument("--port", type=int, default=5000)
    p.add_argument("--clients", type=int, default=100, help="number of subscribers")
    p.add_argument("--messages", type=int, default=100, help="messages the publisher sends")
    p.add_argument("--rate", type=float, default=20, help="publish rate, msg/s")
    p.add_argument("--ramp", type=int, default=100, help="max simultaneous connection attempts")
    p.add_argument("--settle", type=float, default=2, help="seconds to wait for stragglers")
    asyncio.run(run(p.parse_args()))