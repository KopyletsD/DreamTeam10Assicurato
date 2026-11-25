"""Line-based text protocol: one command per line, UTF-8, terminated by \n.

Client -> server            Server -> client
LOGIN <user>                OK | ERR <reason>
SUBSCRIBE <publisher>       OK | ERR <reason>
PUBLISH <text>              OK | ERR <reason>
PING                        PONG
QUIT                        (connection closed)
                            MSG <publisher> <text>   (pushed to subscribers)
"""

MAX_LINE = 4096


def parse(line: str) -> tuple[str, str]:
    cmd, _, arg = line.strip().partition(" ")
    return cmd.upper(), arg.strip()