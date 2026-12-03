# Observability on the VPS

Separate Compose project `hudhudnest-observability` in `/opt/hudhudnest/observability/`. Design and reasons:
`docs/infrastructure/completion-audit/03-observability-architecture.md`.

```
api ──OTLP gRPC (http://otel-collector:4317, hudhudnest_edge)──► otel-collector ──► tempo (traces, 72 h)
caddy :9180/metrics ◄── scrape ── otel-collector ──:8889──► prometheus (15 d / 3 GB) ──► alertmanager ──► e-mail
host /proc,/sys,/ (read-only) ──► otel-collector hostmetrics
docker-socket-proxy (GET /containers only) ──► otel-collector docker_stats
grafana (127.0.0.1:3000 only) ──► prometheus, tempo
```

Nothing is published to the internet. Grafana from your PC:

```bash
ssh -L 3000:127.0.0.1:3000 deploy@179.198.203.81   # then open http://localhost:3000 (user admin)
sudo cat /opt/hudhudnest/observability/grafana-admin-password   # on the server, to read the password
```

## Files on the server

| Path in `/opt/hudhudnest/observability/` | Source in this repository |
|---|---|
| `docker-compose.yml`, `otel-collector.yaml`, `prometheus.yml`, `tempo.yaml` | `deploy/observability/` |
| `rules/hudhudnest-infrastructure-alerts.yml` | `deploy/observability/rules/` |
| `rules/*.yml` (the 6 application rule files) | `observability/prometheus/rules/` |
| `grafana/provisioning/` | `observability/grafana/provisioning/` (without `alerting/`; empty `alerting/` and `plugins/` dirs are created so Grafana does not log errors) |
| `grafana/dashboards/` | `observability/grafana/dashboards/*.json`, `observability/dashboards/hudhudnest-redis.json`, `deploy/observability/grafana/hudhudnest-infrastructure.json` |
| `grafana-admin-password` | generated on the server (`openssl rand`), owner 472, mode 400; never committed |
| `alertmanager.yml` | generated on the server with `observability/alertmanager/render-config.sh` (holds the SMTP secret), owner 65534, mode 600; never committed |

## Operate

```bash
cd /opt/hudhudnest/observability
docker compose ps
docker compose logs --tail 100 otel-collector
docker compose restart prometheus        # after changing rules (the lifecycle API is off)
docker compose down                      # stops monitoring only; the API keeps running and just drops telemetry
```

## Connect the API

The API image must contain the private-network exception in `HudhudNestApiObservabilityValidator` (plain HTTP
is accepted in Production only for a single-label host, loopback or a private address). Then add to
`/opt/hudhudnest/api.env`:

```
Observability__Otlp__Endpoint=http://otel-collector:4317
Observability__Otlp__Protocol=grpc
Observability__Environment=Production
```

and `docker compose up -d api`. Remove those three lines and run the same command to disconnect.

## Caddy metrics

`deploy/Caddyfile` enables `metrics` and an internal `:9180` site. Port 9180 is not published.
The Caddyfile is bind-mounted as a single file: edit it **in place** (`cat new > Caddyfile`), never with
`install`/`mv`, or the container keeps the old inode and `caddy reload` changes nothing. A new inode needs
`docker compose up -d --force-recreate --no-deps caddy` (measured: no failed public request).

## Known limits

- PostgreSQL (Supabase) and Redis (Upstash) are managed: monitored from the API side (Npgsql and
  StackExchange.Redis instrumentation, pool and dependency latency). Database size, locks and slow queries stay
  in the Supabase dashboard.
- Logs stay in Docker's json-file logs (10 MB x 3 per container); every line carries the TraceId.
- Collector image is 0.142.0: 0.132.0's docker_stats receiver lists containers with Docker API 1.25, which
  Docker 29 refuses (minimum 1.40).
