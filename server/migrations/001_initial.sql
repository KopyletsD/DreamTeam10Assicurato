CREATE TABLE IF NOT EXISTS users (
    username VARCHAR(40) PRIMARY KEY,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS forums (
    id UUID PRIMARY KEY,
    name VARCHAR(80) NOT NULL UNIQUE,
    description VARCHAR(300) NOT NULL DEFAULT '',
    creator_username VARCHAR(40) NOT NULL REFERENCES users(username),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    last_message_at TIMESTAMPTZ NULL,
    message_count BIGINT NOT NULL DEFAULT 0 CHECK (message_count >= 0)
);

CREATE TABLE IF NOT EXISTS subscriptions (
    username VARCHAR(40) NOT NULL REFERENCES users(username) ON DELETE CASCADE,
    forum_id UUID NOT NULL REFERENCES forums(id) ON DELETE CASCADE,
    subscribed_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (username, forum_id)
);

CREATE TABLE IF NOT EXISTS messages (
    id UUID PRIMARY KEY,
    forum_id UUID NOT NULL REFERENCES forums(id) ON DELETE CASCADE,
    author_username VARCHAR(40) NOT NULL REFERENCES users(username),
    body VARCHAR(4000) NOT NULL CHECK (length(trim(body)) > 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS messages_forum_created_idx ON messages (forum_id, created_at DESC);
CREATE INDEX IF NOT EXISTS forums_recent_idx ON forums (last_message_at DESC NULLS LAST);
CREATE INDEX IF NOT EXISTS forums_commented_idx ON forums (message_count DESC, last_message_at DESC NULLS LAST);
