# Demo deployment

A single-node, ACL-restricted setup for Codespaces and public demos. The full
guide is in `docs/demo.md`.

| File | Purpose |
| --- | --- |
| `docker-compose.yml` | Broker with anonymous access limited to `demo/#`, rate limits and memory storage |
| `docker-compose.public.yml` | Public override: Caddy on 80/443, dashboard on loopback, broker ports unpublished |
| `Caddyfile` | TLS termination and `/mqtt` WebSocket proxy |

## Local or Codespaces

```bash
docker compose -f deploy/demo/docker-compose.yml up -d --build
```

Dashboard: <http://localhost:8080>, user `admin`, password `nextmqtt-demo`.
MQTT: `mqtt://localhost:1883`, WebSocket: `ws://localhost:8083/mqtt`.

Anonymous clients can only publish and subscribe under `demo/#`.

## Public

```bash
DEMO_HOST=demo.example.com \
NEXTMQTT_ADMIN_PASSWORD='<strong-password>' \
docker compose -f deploy/demo/docker-compose.yml \
               -f deploy/demo/docker-compose.public.yml up -d
```

Allow only 80/443 (and SSH) in the firewall. The public endpoint is
`wss://demo.example.com/mqtt`; the dashboard stays on `127.0.0.1:8080`.

This profile is a demo, not a production template.
