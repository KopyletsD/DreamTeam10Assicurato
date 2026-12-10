# Forum Pub/Sub

A small Reddit-style forum application: users create forums, subscribe to them, and exchange messages. The downloadable Windows desktop client connects to a Python TCP server using newline-delimited UTF-8 JSON. The server persists chat in PostgreSQL, distributes live events through MQTT, and records activity in InfluxDB for Grafana.

This project deliberately keeps the UI simple: create a forum in the left panel; use the two feeds in the top main area; double-click a forum to read it; click **Subscribe** to post below. There are no extra navigation screens.

> The current login is a demo display-name identity, not password authentication. Do not expose this configuration publicly without adding TLS and proper authentication.

## Architecture

```mermaid
flowchart LR
  C[WinForms client] -- "TCP / UTF-8 JSON line" --> S[Python asyncio server]
  S -- SQL --> P[(PostgreSQL)]
  S -- "forums/<uuid>/messages" --> M[ Mosquitto MQTT ]
  M -- live event --> S
  S -- metrics --> I[(InfluxDB)]
  G[Grafana] -- queries --> I
```

The client receives live messages as server-pushed TCP `event` responses. It never connects directly to MQTT: this keeps broker access and authorization at the server, while MQTT still provides the internal Publish/Subscribe layer. Complete architecture, topic naming, PostgreSQL schema, and known boundaries are in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). The full socket protocol is in [docs/PROTOCOL.md](docs/PROTOCOL.md).

For a detailed, line-by-line explanation of the restored sample-style client, see [docs/CLIENT_GUIDE.md](docs/CLIENT_GUIDE.md).

## Repository paths

The existing layout is retained:

- `server/` — Python TCP server, database code, MQTT bridge, and migration.
- `client/Client.Core/` — small C# `Socket` protocol client and shared models.
- `client/Client.WinForms/` — Windows desktop GUI.
- `infra/` — Mosquitto and Grafana provisioning.
- `docker-compose.yml` — development infrastructure and server.

## Prerequisites

- Docker Engine with Docker Compose v2, for PostgreSQL, Mosquitto, InfluxDB, Grafana, and the containerized server.
- .NET SDK 8.0 on a Windows development computer to run or publish the WinForms client.
- Python 3.12 if running the server outside Docker.

## Start everything with Docker Compose

1. Make a private local configuration from the safe example:

   ```bash
   cp .env.example .env
   ```

2. Change every `change-me-...` value in `.env`. Keep this file out of Git.

3. Start PostgreSQL, Mosquitto, InfluxDB, Grafana, and the forum server:

   ```bash
   docker compose up --build
   ```

   The first start initializes InfluxDB using the values from `.env`; later value changes do not reinitialize an existing Influx volume.

4. Confirm the server has printed `forum server listening`. The desktop client connects to `localhost`, port `5000`. Infrastructure ports are PostgreSQL `5432`, MQTT `1883`, InfluxDB `8086`, and Grafana `3000`.

To stop it, use `docker compose down`. Add `-v` only when you intentionally want to delete local database and monitoring data.

## Run the server without Docker

First start only the infrastructure services (`docker compose up postgres mosquitto influxdb grafana`), then create a virtual environment and install the server dependencies:

```bash
python3.12 -m venv .venv
. .venv/bin/activate
pip install -r server/requirements.txt
set -a; . server/.env.example; set +a  # replace sample values first
python server/main.py
```

The shown shell commands are POSIX examples; set the same environment variables by your platform's normal method elsewhere. The server creates `server/migrations/001_initial.sql` automatically on first run.

## Run the desktop client

On Windows with .NET 8 SDK installed:

```powershell
dotnet run --project client/Client.WinForms/Client.Winforms.csproj
```

Enter a reachable server host, port, and a username. The networking class follows the reference `Socket` + `Command` + `Response` shape, but sends and receives in the background so a slow or lost connection does not freeze the GUI. Messages support Unicode, including emoji. Use Ctrl+Enter to post a message.

### Connect from a Windows client to Codespaces

The `https://<codespace>-5000.app.github.dev` address is an HTTP(S) URL and cannot carry this raw TCP protocol. On the Windows computer running the client, authenticate GitHub CLI and create a local TCP bridge. Keep this PowerShell command running:

```powershell
gh auth login
gh codespace ports forward 5000:5000 -c <codespace-name>
```

Then enter `127.0.0.1`, port `5000`, and a username in the client. In the Codespace, confirm the server is alive with `docker compose logs server`. Keep port `5000` private: the CLI tunnel is authenticated and does not require the port to be public.

## Monitoring in Grafana

Open `http://localhost:3000`, sign in with `GRAFANA_ADMIN_USER` / `GRAFANA_ADMIN_PASSWORD` from `.env`, and open **Dashboards → Forum Pub/Sub → Forum Pub/Sub Activity**. The data source and dashboard are provisioned automatically.

The data source is explicitly configured for InfluxDB 2 / Flux, with the Docker-network address `http://influxdb:8086`, org, bucket, and token. Grafana runs in a separate container, so `localhost:8086` would incorrectly point to Grafana itself. The dashboard queries the exact measurements written by the server: `active_clients` and `messages_published`.

If the dashboard is empty, use these checks in order:

```bash
docker compose up -d --build
docker compose ps
docker compose logs influxdb grafana server
docker compose exec influxdb sh -lc 'influx bucket list --host http://localhost:8086 --org "$DOCKER_INFLUXDB_INIT_ORG" --token "$DOCKER_INFLUXDB_INIT_ADMIN_TOKEN"'
```

Then connect a client and create a forum/message. Refresh the dashboard and set its time range to **Last 1 hour**. If `server` logs `could not write InfluxDB metric`, the server token, org, or bucket does not match the already-initialized InfluxDB volume. For a development-only reset (this deletes local PostgreSQL, InfluxDB, Grafana, and MQTT data), run:

```bash
docker compose down -v
docker compose up -d --build
```

The pre-provisioned panels use these Flux queries if you prefer to recreate them manually:

**Active clients** (Stat panel):

```flux
from(bucket: "forum_metrics")
  |> range(start: -1h)
  |> filter(fn: (r) => r._measurement == "active_clients" and r._field == "count")
  |> last()
```

**Messages per minute** (Time series panel):

```flux
from(bucket: "forum_metrics")
  |> range(start: -1h)
  |> filter(fn: (r) => r._measurement == "messages_published" and r._field == "count")
  |> aggregateWindow(every: 1m, fn: sum, createEmpty: false)
```

**Messages by forum** (Bar chart/table):

```flux
from(bucket: "forum_metrics")
  |> range(start: -24h)
  |> filter(fn: (r) => r._measurement == "messages_published" and r._field == "count")
  |> group(columns: ["forum_id"])
  |> sum()
```

The server treats monitoring writes as best effort: a monitoring outage is logged but does not prevent messages being stored or delivered.

## GitHub releases: downloading client and server

Pushing a tag such as `v1.0.0` runs the GitHub Actions workflow. It tests the server, publishes a self-contained `ForumClient-win-x64.exe`, and attaches it plus `forum-server-v1.0.0.tar.gz` to the GitHub Release.

For users of a release:

1. Open the repository's **Releases** page and download `ForumClient-win-x64.exe` for Windows. Run it and enter the server address supplied by the operator.
2. Server operators download `forum-server-v*.tar.gz`, extract it, create `.env` from `.env.example`, then run `docker compose up --build` from the extracted folder. Docker is required on the server host.

## Verify locally

```bash
python3 -m compileall server
python3 -m pytest server/tests
dotnet build client/Client.WinForms/Client.Winforms.csproj
```

The Python tests validate the newline-delimited protocol without services. The release workflow installs all server dependencies, compiles the server, and runs those tests. Integration testing requires the Compose services running.

## Remaining production work

- Add account authentication, authorization/moderation, TLS, rate limiting, and secret management.
- Add retry/outbox semantics for the narrow window after PostgreSQL commits but before MQTT accepts a publish.
- Add PostgreSQL/MQTT/Influx integration tests in CI; the current source has unit/static verification and Compose-based manual integration setup.
