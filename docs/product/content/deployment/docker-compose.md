---
title: Set up Sounding with Docker Compose
description: Get your first Compose service reporting live figures in the Sounding dashboard.
---

Pick one service you know well. If a web server is getting slow, for example, start with that server: send it a
request and watch what happens to its CPU and memory. You don't need to instrument the whole stack to get a useful
first look.

Start with an application that already runs in Compose. You'll add the agent to its image and run the dashboard
on the same Compose network. Check the [requirements](../get-started/getting-started.md#requirements), or
[try the Docker demo](../get-started/docker-demo.md) if you don't want to change an application yet.

## 1. Add the agent to your image

Copy the agent into the final stage of your `Dockerfile`. If your image starts with a `CMD` and no `ENTRYPOINT`,
add the launcher and keep the existing command:

```dockerfile title="Dockerfile (final stage excerpt)"
COPY --from=famda/sounding:agent-latest /opt/sounding /opt/sounding
ENTRYPOINT ["/opt/sounding/run"]
CMD ["node", "server.js"]
```

If you already have an `ENTRYPOINT`, put `"/opt/sounding/run"` at the start of its list and keep the original
arguments and `CMD`. For an inherited entrypoint, inspect the base image first, for example:

```sh
docker pull redis:8.2
docker inspect --format '{{json .Config.Entrypoint}} {{json .Config.Cmd}}' redis:8.2
```

## 2. Connect your application and start the dashboard

In `.env` next to `compose.yaml`, set `SOUNDING_DB_PASSWORD=replacewithastrongpassword` to your own password
using letters and numbers. Keep `.env` out of version control.

Merge the following into `compose.yaml`. Replace `your-app` with your service name and keep its existing settings.
If it uses custom networks, also attach it to `default` so it can reach `dashboard`.

```yaml title="compose.yaml"
x-sounding: &sounding
  SOUNDING_OTLP_ENDPOINT: http://dashboard:4318

services:
  your-app:
    build: .
    environment:
      <<: *sounding
      SOUNDING_HOST_DISPLAY_NAME: my-host

  dashboard:
    image: famda/sounding:dashboard-latest
    ports: ["127.0.0.1:8080:8080"]
    environment:
      SOUNDING_CONNECTION_STRING: "Host=db;Database=sounding;Username=sounding;Password=${SOUNDING_DB_PASSWORD}"
    depends_on:
      db:
        condition: service_healthy
    restart: unless-stopped

  db:
    image: postgres:18-alpine
    environment:
      POSTGRES_DB: sounding
      POSTGRES_USER: sounding
      POSTGRES_PASSWORD: ${SOUNDING_DB_PASSWORD:?set SOUNDING_DB_PASSWORD in .env}
    volumes:
      - sounding-db:/var/lib/postgresql
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U sounding -d sounding"]
      interval: 2s
      timeout: 3s
      retries: 30
    restart: unless-stopped

volumes:
  sounding-db:
```

The dashboard has no sign-in. This example keeps the web port on loopback and leaves port `4318` inside the Compose
network. See [secure Sounding](../operate/secure-sounding.md) before opening either port to other machines.

## 3. Build and open the dashboard

```sh
docker compose up -d --build
```

Open [http://localhost:8080](http://localhost:8080) and select your container under **my-host**. Open **CPU** or
**Memory**, choose **1m**, and watch a few samples arrive. Then send a request or run a small job. Even if the
change is too small to see, the chart should keep updating. If the container doesn't appear, see
[troubleshooting](../troubleshooting/troubleshoot.md#my-container-doesnt-appear).

## Connect existing infrastructure

If you already run PostgreSQL, remove the `db` service, `sounding-db` volume, and dashboard `depends_on` block.
Set `SOUNDING_CONNECTION_STRING` on the dashboard as described in [set up the database](../operate/set-up-the-database.md).
The agent still reports to the dashboard, regardless of where PostgreSQL runs.

If you already run an OpenTelemetry collector, follow the
[collector setup](../operate/opentelemetry-tools.md#the-dashboard-and-your-tools). For this Compose example,
set `SOUNDING_DASHBOARD_URL` on the monitored service to `http://dashboard:4318` for captures. Make sure
both the service and the collector can reach the dashboard on that Docker network.

## Next steps

Once the first service reports, [add another container](../get-started/monitor-containers-and-hosts.md) so you
can compare what each one does when the same request comes in.
