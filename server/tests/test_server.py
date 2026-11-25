import socket
import sys
import threading
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent.parent))
from main import Server  # noqa: E402


def start_server():
    srv = Server(port=0)
    threading.Thread(target=srv.serve, daemon=True).start()
    return srv


def connect(port):
    c = socket.create_connection(("127.0.0.1", port))
    return c, c.makefile("r", encoding="utf-8")


def say(c, r, line):
    c.sendall((line + "\n").encode())
    return r.readline().strip()


def test_publish_reaches_subscriber():
    srv = start_server()
    (pub, pr), (sub, sr) = connect(srv.port), connect(srv.port)
    assert say(pub, pr, "LOGIN alice") == "OK"
    assert say(sub, sr, "LOGIN bob") == "OK"
    assert say(sub, sr, "SUBSCRIBE alice") == "OK"
    assert say(pub, pr, "PUBLISH hello") == "OK"
    assert sr.readline().strip() == "MSG alice hello"


def test_login_required():
    srv = start_server()
    c, r = connect(srv.port)
    assert say(c, r, "PUBLISH x") == "ERR login required"


def test_username_taken():
    srv = start_server()
    (a, ar), (b, br) = connect(srv.port), connect(srv.port)
    assert say(a, ar, "LOGIN alice") == "OK"
    assert say(b, br, "LOGIN alice") == "ERR username taken"