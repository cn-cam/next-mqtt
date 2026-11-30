# Demo environment

A single-node, locked-down instance for trying NextMQTT without a production
deployment. Anonymous clients can only use `demo/#`, the dashboard needs the
admin password, and storage is memory-only, so everything is lost when the
container is recreated.

## GitHub Codespaces

[Open the repository in a codespace](https://codespaces.new/cn-cam/next-mqtt).
The devcontainer builds `deploy/demo/docker-compose.yml` and starts it on the
first boot.

- Dashboard: forwarded port 8080, user `admin`, password `nextmqtt-demo`.
- MQTT over WebSocket: port 8083, path `/mqtt`.
- MQTT over TCP: port 1883, reachable from the codespace terminal only.

To connect from outside the codespace, copy the forwarded address of port 8083
from the Ports tab and use `wss://<address>/mqtt`. Codespaces ports are private
by default; make one public only for a demo you are willing to expose.

## What runs

| Port | Purpose |
| --- | --- |
| 1883 | MQTT over TCP, inside the codespace or the Docker network |
| 8080 | Dashboard and management API |
| 8083 | MQTT over WebSocket at `/mqtt` |

Anonymous access is limited by ACL and rate limits:

- publish and subscribe only under `demo/#`; everything else is rejected;
- 10 CONNECTs per second per IP, burst 20;
- 20 PUBLISHes per second per client, burst 40;
- 64 KiB maximum packet and 200 queued messages per session.

## Try it

Open the Dashboard, go to the Debugger page and connect to
`wss://<address>/mqtt` with any client id. Subscribe to `demo/#`, then publish
to `demo/hello`.

For a terminal inside the codespace, download the NextMQTT CLI:

```bash
curl -L -o nextmqtt.tar.gz \
  https://github.com/cn-cam/next-mqtt/releases/latest/download/nextmqtt-linux-x64.tar.gz
tar -xzf nextmqtt.tar.gz -C .
./cli/nextmqtt sub --host 127.0.0.1 --topic 'demo/#' --qos 1
./cli/nextmqtt pub --host 127.0.0.1 --topic demo/hello --message hi --qos 1
```

## Public demo

To expose MQTT over WebSocket without publishing the broker ports, use the
public override. Caddy terminates TLS and forwards `/mqtt` to the WebSocket
listener; the dashboard stays on host loopback for an SSH tunnel.

```bash
DEMO_HOST=demo.example.com \
NEXTMQTT_ADMIN_PASSWORD='<strong-password>' \
docker compose -f deploy/demo/docker-compose.yml \
               -f deploy/demo/docker-compose.public.yml up -d
```

Allow only 80/443 (and SSH) in the host firewall. The dashboard is reachable at
`http://127.0.0.1:8080` on the host, for example through
`ssh -L 8080:127.0.0.1:8080 user@host`.

## Security notes

- The demo is not hardened for production: memory storage, anonymous access and
  a published default password.
- Change `NEXTMQTT_ADMIN_PASSWORD` before exposing anything; the public override
  refuses to start without it.
- Do not publish port 8080; the admin API can disconnect clients and change
  broker state.
- A Codespaces port stays private until you change its visibility.
