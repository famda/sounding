<p align="center"><img src="docs/product/assets/logo.svg" width="88" alt=""></p>
<h1 align="center">Sounding</h1>

**See what your containers and hosts are doing, live and over the last 24 hours.** · [Documentation](https://famda.github.io/sounding/)

A service can slow down even when its host has plenty of room. Sounding lets you check whether the container is
hitting a limit, find the process using its CPU or memory, and see who it's talking to. The agent runs alongside
your application, without a host daemon, sidecar, or Docker socket.

![Machines and their containers](docs/product/assets/overview.gif)

## Get your first container reporting

You need Docker Compose v2 and x86-64 or ARM64 Linux containers (Linux or Docker Desktop). To try Sounding without
changing your application, [run the Docker demo](docs/product/content/get-started/docker-demo.md) instead.

In this setup, the agent in your application container sends measurements to the dashboard, and only the dashboard
connects to PostgreSQL. You can start with one application and keep the same dashboard as you add more.

![Sounding agents inside your containers send data over OpenTelemetry to the dashboard, which stores it in PostgreSQL and shows every host and container.](docs/product/assets/how-it-works.svg)

### 1. Add the agent

Copy the agent into your image and put `/opt/sounding/run` before the existing entrypoint. Keep the original
arguments and `CMD`. For example:

```dockerfile
FROM redis:8.2
COPY --from=famda/sounding:agent-latest /opt/sounding /opt/sounding
ENTRYPOINT ["/opt/sounding/run", "docker-entrypoint.sh"]
CMD ["redis-server"]
```

### 2. Run the dashboard

Save this as `compose.yaml`, with a `.env` file beside it containing `SOUNDING_DB_PASSWORD=replacewithastrongpassword`.
Choose your own password using letters and numbers and keep `.env` out of version control.

```yaml
services:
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
      - db:/var/lib/postgresql
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U sounding -d sounding"]
      interval: 2s
      timeout: 3s
      retries: 30
    restart: unless-stopped

volumes:
  db:

networks:
  default:
    name: sounding
```

Run `docker compose up -d`. The dashboard has no sign-in, so this example keeps it on loopback and doesn't publish
the agents' port, `4318`. See [how to enable remote access safely](docs/product/content/operate/secure-sounding.md).

### 3. Connect your container

In your application's own Compose file, merge this fragment into the monitored service. Use your existing service
name and keep its other settings. If it already declares networks, add `sounding` alongside them instead of replacing
them; `default` below preserves the application's implicit Compose network.

```yaml
services:
  your-app:
    environment:
      SOUNDING_OTLP_ENDPOINT: http://dashboard:4318
    networks:
      - default
      - sounding

networks:
  sounding:
    name: sounding
    external: true
```

Rebuild and deploy your application. Open [http://localhost:8080](http://localhost:8080), select its container,
and check that the CPU and memory figures update.

You can [connect your own PostgreSQL database](docs/product/content/operate/set-up-the-database.md) instead of running
the one above. If you already collect telemetry, [send Sounding data to your OpenTelemetry tools](docs/product/content/operate/opentelemetry-tools.md)
with or without the dashboard.

For Kubernetes or Aspire, [choose a deployment guide](docs/product/content/get-started/getting-started.md#choose-where-to-start).
For a pinned release, see [image tags](docs/product/content/operate/upgrade-sounding.md#choose-an-image-tag).

## Run the repository samples

Copy `example.env` to `.env`, set `SOUNDING_DB_PASSWORD`, then run `.\platform.ps1 start`. This builds and starts the
dashboard, PostgreSQL, and a simulated shop with several services, including Ollama on hosts with an NVIDIA GPU.
Open [http://localhost:8080](http://localhost:8080).

Use `-NoBuild` to reuse built images, or `-Clean` to delete the sample and dashboard volumes before starting.
`.\platform.ps1 stop` stops the solution's containers without deleting their volumes or touching other projects.

## Generate the documentation site

See the [documentation sources](docs/README.md) for product and technical documentation. With Docker Compose and
PowerShell available, run `.\platform.ps1 docs generate` to regenerate the screenshots and build the static site.
Run `.\platform.ps1 docs start` to preview it locally. Node.js and npm run inside the build container.
