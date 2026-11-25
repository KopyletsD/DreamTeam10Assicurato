import logging
import queue
import socket
import threading
import time

from protocol import MAX_LINE, parse

HOST, PORT = "0.0.0.0", 5000
IDLE_TIMEOUT = 90  # seconds without any line from the client

log = logging.getLogger("server")
threading.stack_size(512 * 1024)  # many threads, keep the memory per thread small


class Session:
    def __init__(self, conn):
        self.conn = conn
        self.user = None
        self.subscriptions = set()
        self.out = queue.Queue()

    def send(self, line):
        self.out.put(line)

    def write_loop(self):
        """The only place that writes to the socket, so lines never interleave."""
        try:
            while (line := self.out.get()) is not None:
                self.conn.sendall((line + "\n").encode())
        except OSError:
            self.conn.close()  # wakes up the reader, which cleans up


class Server:
    def __init__(self, host=HOST, port=PORT):
        self.sock = socket.socket()
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.sock.bind((host, port))
        self.sock.listen(1024)
        self.port = self.sock.getsockname()[1]

        self.lock = threading.Lock()  # guards everything below
        self.sessions = set()
        self.users = {}        # username -> Session
        self.subscribers = {}  # publisher -> set of Sessions
        self.delivered = 0

    def serve(self):
        threading.Thread(target=self.log_stats, daemon=True).start()
        log.info("listening on port %d", self.port)
        while True:
            conn, _ = self.sock.accept()
            conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            conn.settimeout(IDLE_TIMEOUT)
            s = Session(conn)
            with self.lock:
                self.sessions.add(s)
            threading.Thread(target=s.write_loop, daemon=True).start()
            threading.Thread(target=self.handle, args=(s,), daemon=True).start()

    def handle(self, s):
        reader = s.conn.makefile("r", encoding="utf-8", errors="replace", newline="\n")
        try:
            while line := reader.readline(MAX_LINE):
                if not line.endswith("\n"):
                    s.send("ERR line too long")
                    break
                cmd, arg = parse(line)
                if cmd == "QUIT":
                    break
                self.dispatch(s, cmd, arg)
        except OSError:
            pass  # idle timeout, reset, or closed by the writer
        finally:
            self.drop(s)

    def dispatch(self, s, cmd, arg):
        if cmd == "PING":
            s.send("PONG")
        elif cmd == "LOGIN":
            self.login(s, arg)
        elif s.user is None:
            s.send("ERR login required")
        elif cmd == "SUBSCRIBE" and arg:
            with self.lock:
                self.subscribers.setdefault(arg, set()).add(s)
                s.subscriptions.add(arg)
            s.send("OK")
        elif cmd == "PUBLISH" and arg:
            self.publish(s, arg)
        else:
            s.send("ERR bad command")

    def login(self, s, user):
        if s.user:
            return s.send("ERR already logged in")
        if not user or " " in user:
            return s.send("ERR invalid username")
        with self.lock:
            taken = user in self.users
            if not taken:
                self.users[user] = s
        if taken:
            return s.send("ERR username taken")
        s.user = user
        s.send("OK")

    def publish(self, s, text):
        with self.lock:
            targets = list(self.subscribers.get(s.user, ()))
            self.delivered += len(targets)
        for t in targets:
            t.send(f"MSG {s.user} {text}")
        s.send("OK")

    def drop(self, s):
        with self.lock:
            self.sessions.discard(s)
            if s.user:
                self.users.pop(s.user, None)
            for publisher in s.subscriptions:
                self.subscribers[publisher].discard(s)
        s.out.put(None)  # stops the writer thread
        s.conn.close()

    def log_stats(self):
        last = 0
        while True:
            time.sleep(5)
            with self.lock:
                conns, delivered = len(self.sessions), self.delivered
            log.info("connections=%d delivered/s=%.0f", conns, (delivered - last) / 5)
            last = delivered


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s")
    Server().serve()