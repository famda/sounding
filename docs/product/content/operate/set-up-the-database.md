---
title: Set up the database
description: Prepare the PostgreSQL database where the Sounding dashboard keeps its data, and connect to it safely.
---

Use this guide to connect an existing PostgreSQL database or estimate storage for your deployment.
Only the dashboard connects to the database; the agents send their data to the dashboard. It can run anywhere the
dashboard can reach: on the same machine, on another server, or in the cloud.

## Create the database

You need **PostgreSQL 14 or later**.

Create a database and a user for Sounding, and make the user the database's owner. The dashboard creates Sounding's
tables when it first starts and keeps them up to date when you upgrade it, so its user needs permission to create tables
as well as to read and write data.

```sql
CREATE USER sounding WITH PASSWORD 'choose-a-password';
CREATE DATABASE sounding OWNER sounding;
```

A dedicated database keeps Sounding's tables apart from your application's data, and makes it easy to
[remove Sounding](remove-sounding.md) later.

## Connect to it

Point the dashboard to the database with the `SOUNDING_CONNECTION_STRING` setting. When you run several dashboards,
give them all the same database.

```text
Host=db.example.com;Port=5432;Database=sounding;Username=sounding;Password=choose-a-password
```

The format is that of Npgsql, the PostgreSQL client Sounding uses; see the
[list of connection string parameters](https://www.npgsql.org/doc/connection-string-parameters.html). If your password
contains `;` or `=`, put it in single quotes: `Password='pa;ss'`.

> [!IMPORTANT]
> Inside a container, `localhost` is the container itself, not your machine. Use a host name the dashboard can
> reach: the database's service name in the same Compose file, its Service name on Kubernetes, or its address on your
> network.

Keep the connection string out of your source code: put them in an `.env` file excluded from version control, or in your
platform's secret store.

## Protect the connection

Sounding encrypts the connection whenever the database supports it. The `SSL Mode` setting in the connection string
decides what it accepts:

| `SSL Mode` | Encrypted | Server checked | Use |
|---|---|---|---|
| `Prefer` (default) | When the server supports it | No | A database on a network you trust. |
| `Require` | Always | No | Refuses unencrypted connections, but doesn't stop a machine pretending to be your server. |
| `VerifyFull` | Always | Yes: its certificate must be signed by a CA you trust and name the host you connect to | A database reached over a network you don't control, such as a managed service. |

For `VerifyFull`, the dashboard needs the certificate of the CA that signed the server's certificate. It looks in its
image's CA store; for a CA of your own, give the dashboard the CA certificate, for example from a mounted file, and
name it in the connection string:

```text
Host=db.example.com;Database=sounding;Username=sounding;Password=choose-a-password;SSL Mode=VerifyFull;Root Certificate=/etc/sounding/db-ca.pem
```

Your database provider publishes its CA certificate. Check that the dashboard connects after the change: if it can't
verify the server, it isn't ready, and its log says why.

## Connection poolers

A connection pooler such as PgBouncer works in **session** mode. Don't use **transaction** mode: each dashboard keeps a
connection open to hear about new data and packet capture requests, which transaction mode doesn't keep.

## How big it gets

The dashboard stores about one row of figures per container per second, and the database keeps 24 hours of history by default.
That takes about 50 MB of disk per container, about 5 MB more for each process it runs, and about 70 MB per host: a
hundred containers running ten processes each need about 10 GB. To use less, keep less history or measure less often; see
[configuration settings](../reference/configuration.md#sampling-and-history).

If the database is unreachable, your applications keep running. The dashboard refuses the agents' data until the
database is back, and each agent keeps measuring and holds its figures in memory, by default for 15 minutes
(`SOUNDING_BUFFER_MINUTES`), then sends them again.
Figures older than that are dropped, oldest first, and their charts show a gap.

## Next steps

- [Show the host's network, disks, and GPUs](show-host-network-disk-and-gpu.md)
- [Secure Sounding](secure-sounding.md)
- [Configuration settings](../reference/configuration.md)
