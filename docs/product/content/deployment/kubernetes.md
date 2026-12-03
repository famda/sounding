---
title: Set up Sounding on Kubernetes
description: Deploy Sounding on your cluster and get one of your workloads reporting live figures.
---

Start with one workload and watch its replicas appear under the nodes that run them. The agent runs inside each
container you choose to monitor, so you can begin with one service without changing the others. If you don't have
a workload ready, [try the Kubernetes demo](../get-started/kubernetes-demo.md) instead.

First deploy the dashboard and its database. After your workload reports, you can add a node agent if you also
want to see the node's network interfaces, disks, or GPUs.

**You need:** `kubectl` connected to a cluster with x86-64 or ARM64 Linux nodes using cgroup v2, and either a default
StorageClass or your own PostgreSQL 14 or later. Run the commands from the unzipped sample folder. Choose bash with
`openssl` or PowerShell where the commands differ.

{% download href="downloads/sounding-kubernetes.zip" title="Download Kubernetes sample (.zip)" description="Includes sounding.yaml, node-agent.yaml, and demo.yaml." /%}

## 1. Deploy Sounding

`sounding.yaml` creates the dashboard and bundled PostgreSQL in the `sounding` namespace. Only the dashboard uses
the database connection string. Choose one database option before applying the manifest.

### With the bundled PostgreSQL

Use this option to evaluate Sounding. It runs one PostgreSQL instance with a 5 GiB volume and no backups. Check for
a default StorageClass with `kubectl get storageclass`. Then create the namespace and secrets:

{% shell %}

```sh
password=$(openssl rand -hex 16)
kubectl create namespace sounding --save-config
kubectl -n sounding create secret generic sounding-db --from-literal=password=$password
kubectl -n sounding create secret generic sounding-dashboard \
  --from-literal=SOUNDING_CONNECTION_STRING="Host=db;Database=sounding;Username=sounding;Password=$password"
```

```powershell
$bytes = New-Object byte[] 16
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$password = -join ($bytes | ForEach-Object { $_.ToString('x2') })
kubectl create namespace sounding --save-config
kubectl -n sounding create secret generic sounding-db --from-literal=password=$password
kubectl -n sounding create secret generic sounding-dashboard `
  --from-literal=SOUNDING_CONNECTION_STRING="Host=db;Database=sounding;Username=sounding;Password=$password"
```

{% /shell %}

### Or with your own PostgreSQL

[Prepare the database](../operate/set-up-the-database.md) and make sure the dashboard pods can reach it. Remove the
three objects marked **Bundled PostgreSQL** from your copy of `sounding.yaml`: the `db` Service, StatefulSet, and
NetworkPolicy. Create the namespace and secret using your connection string:

{% shell %}

```sh
connection="Host=postgres.example.com;Database=sounding;Username=sounding;Password=your-password;SSL Mode=VerifyFull"
kubectl create namespace sounding --save-config
kubectl -n sounding create secret generic sounding-dashboard --from-literal=SOUNDING_CONNECTION_STRING="$connection"
```

```powershell
$connection = "Host=postgres.example.com;Database=sounding;Username=sounding;Password=your-password;SSL Mode=VerifyFull"
kubectl create namespace sounding --save-config
kubectl -n sounding create secret generic sounding-dashboard --from-literal=SOUNDING_CONNECTION_STRING="$connection"
```

{% /shell %}

### Deploy

```sh
kubectl apply -f sounding.yaml
kubectl -n sounding rollout status deployment/dashboard
```

Wait for the rollout to complete. If it doesn't, check `kubectl -n sounding get pods`. If `db-0` and its claim
are **Pending**, check that the cluster has a default StorageClass that can provision the volume.

## 2. Add the agent to your workload

Choose one method. Under the [restricted Pod Security Standard](#pod-security-standards), build the agent into the image.

### Build it into the image

Add these lines to the final stage of your `Dockerfile`. Use your own existing command after `/opt/sounding/run`;
see [how to preserve the original entrypoint and arguments](docker-compose.md#1-add-the-agent-to-your-image).

```dockerfile title="Dockerfile (final stage excerpt)"
COPY --from=famda/sounding:agent-latest /opt/sounding /opt/sounding
ENTRYPOINT ["/opt/sounding/run", "node", "server.js"]
```

Build and push the image to a registry your cluster can pull from. Use that image in your Deployment in step 3.

### Or copy it in when the pod starts

If you don't build the application image, an init container can copy the agent into a shared volume. Merge this
fragment into the pod template; keep the application image's original entrypoint and arguments after the launcher.
This example uses Redis. The copy runs as root to preserve permissions required by the network reader.

```yaml title="deployment.yaml (pod spec excerpt)"
spec:
  template:
    spec:
      initContainers:
        - name: sounding-agent
          image: famda/sounding:agent-latest
          command: [cp, -a, /opt/sounding/., /sounding/]
          securityContext: { runAsUser: 0 }
          volumeMounts: [{ name: sounding, mountPath: /sounding }]
      containers:
        - name: cache
          image: redis:8.2
          command: [/opt/sounding/run, docker-entrypoint.sh]
          args: [redis-server]
          volumeMounts: [{ name: sounding, mountPath: /opt/sounding }]
      volumes:
        - { name: sounding, emptyDir: {} }
```

## 3. Configure the agents and deploy

The examples use the existing namespace `my-app` and a Deployment named `web`. Substitute your namespace, Deployment,
and container names throughout.

### Let the namespace reach the dashboard

The sample's NetworkPolicy allows pods in namespaces labelled `sounding-agents=true` to reach the dashboard on
`4318`, not its web port. Label the workload namespace:

```sh
kubectl label namespace my-app sounding-agents=true
```

### Set the cluster's ranges

Get the pod and Service CIDRs from your provider's console or cluster configuration. On clusters set up with kubeadm,
including Docker Desktop's, look for `--cluster-cidr` and `--service-cluster-ip-range` in `kubectl cluster-info dump`.
These ranges let Sounding distinguish cluster traffic from internet traffic.

Save this ConfigMap, substituting your CIDRs:

```yaml title="sounding-agent.yaml"
apiVersion: v1
kind: ConfigMap
metadata: { name: sounding-agent, namespace: my-app }
data:
  SOUNDING_OTLP_ENDPOINT: http://dashboard.sounding:4318
  SOUNDING_CLUSTER_NETWORKS: "10.244.0.0/16,10.96.0.0/16"
```

If the agents send through a collector, follow the [collector setup](../operate/opentelemetry-tools.md#the-dashboard-and-your-tools)
instead of pointing `SOUNDING_OTLP_ENDPOINT` at the dashboard. Use `http://dashboard.sounding:4318` for both
the collector's Sounding exporter and the agents' `SOUNDING_DASHBOARD_URL` for captures. Apply the same
namespace label to the collector's namespace.

Apply the ConfigMap:

```sh
kubectl apply -f sounding-agent.yaml
```

### Add the settings and deploy

Add the ConfigMap and Downward API settings to the monitored container. Set `SOUNDING_POD_CONTAINER` to that container's
name in the pod spec. Keep the image, command, and mounts from the method you chose in step 2.

```yaml title="deployment.yaml (container excerpt)"
envFrom: [{ configMapRef: { name: sounding-agent } }]
env:
  - { name: SOUNDING_HOST_ID, valueFrom: { fieldRef: { fieldPath: spec.nodeName } } }
  - { name: SOUNDING_POD_NAMESPACE, valueFrom: { fieldRef: { fieldPath: metadata.namespace } } }
  - { name: SOUNDING_POD_NAME, valueFrom: { fieldRef: { fieldPath: metadata.name } } }
  - { name: SOUNDING_POD_UID, valueFrom: { fieldRef: { fieldPath: metadata.uid } } }
  - { name: SOUNDING_POD_CONTAINER, value: web }
```

```sh
kubectl -n my-app apply -f deployment.yaml
kubectl -n my-app rollout status deployment/web
```

For pods with multiple monitored containers, set `SOUNDING_SAMPLE_NETWORK=false` on all but one so the shared network
isn't counted twice. See [sampling settings](../reference/configuration.md#sampling-and-history).

## 4. Open the dashboard and check

```sh
kubectl -n sounding port-forward svc/dashboard 8080:8080
```

Open [http://localhost:8080](http://localhost:8080) and find `my-app/web` under the nodes running its replicas.
Each replica has its own figures even though it has the same display name. Open one and check that **CPU** has
live figures and **Events** shows **Started** with no `identity` warning.
If nothing appears, see [troubleshoot a missing container](../troubleshooting/troubleshoot.md#my-container-doesnt-appear).

## 5. Add the node agent (optional)

To see node network interfaces, more disks, or GPUs, deploy the node agent. It runs with read-only mounts of each
node's `/proc`, `/sys`, and disk, in its own privileged namespace.

```sh
kubectl apply -f node-agent.yaml
```

After it starts, set `SOUNDING_SAMPLE_HOST: "false"` in the `sounding-agent` ConfigMap in each workload namespace.
Apply the ConfigMap and restart the workloads, for example `kubectl -n my-app rollout restart deployment/web`.
For GPU access, see [monitor GPUs on Kubernetes](../dashboard/monitor-gpus.md#on-kubernetes).

## Security

### Dashboard access

The dashboard has no sign-in. Keep using `kubectl port-forward` for administrator access. For team access, put
the web endpoint behind TLS and authentication and allow only the proxy to reach `8080`. Don't publish the OTLP
port to users. See [secure Sounding](../operate/secure-sounding.md).

### Check the NetworkPolicy

NetworkPolicies only work if your cluster's network plugin enforces them. After verifying the dashboard works
via port-forward and the workload reports, run this check from the labelled workload namespace:

```sh
kubectl -n my-app run policy-check --rm -i --restart=Never --image=busybox:1.37 -- sh -c 'wget -q -T 5 -O /dev/null http://dashboard.sounding:8080/ && echo reachable || echo blocked'
```

Expect **blocked** for the web port. If you see **reachable**, check policy enforcement before relying on
the sample's isolation. This checks access from the pod, not from cluster nodes.

If exposing the web endpoint through an authenticating proxy, add an ingress policy for that proxy. This example
assumes a proxy in the `ingress-nginx` namespace with pods labelled `app.kubernetes.io/component: controller`;
check the labels on your proxy's pods and adjust the selector.

```yaml title="sounding.yaml (addition)"
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata: { name: dashboard-from-proxy, namespace: sounding }
spec:
  podSelector: { matchLabels: { app: dashboard } }
  policyTypes: [Ingress]
  ingress:
    - from:
        - namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: ingress-nginx } }
          podSelector: { matchLabels: { app.kubernetes.io/component: controller } }
      ports: [{ port: 8080 }]
```

### OTLP port, database, and connection string

Label only namespaces that need to send data, as in [step 3](#let-the-namespace-reach-the-dashboard). Limit database
access to the dashboard and administrators, and keep the connection string in your secret store.

### Pod Security Standards

Keep the policy your workload already uses unless you need data it doesn't allow. Even without packet
inspection, Sounding can still show connections and traffic totals.

| Namespace policy | What changes for Sounding |
|---|---|
| **Restricted** | Build the agent into the image; no root init container or packet inspection. |
| **Baseline** | Packet inspection can work when the runtime leaves `NET_RAW` available. |
| **Privileged** | The optional node agent needs this so it can read node resources. |

[Packet inspection](../operate/allow-packet-inspection-and-process-details.md#network-traffic) adds decoded
requests, DNS lookups, and captures. If you run the node agent, keep its namespace separate and restrict who
can create pods there rather than relaxing policy for the whole application.

## Before production

The sample includes two dashboard replicas with health probes and resource requests, but its bundled PostgreSQL
instance is for evaluation. For production, use a database you back up and size for your fleet. As you add
workloads, watch resource use on both the dashboard and the database.

[Pin matching agent and dashboard versions](../operate/upgrade-sounding.md#choose-an-image-tag) so you decide when
to update. Before opening the dashboard to a team, confirm that your cluster enforces the NetworkPolicy and
that users reach the dashboard only through your chosen access point.

## Next steps

- [Sounding on Kubernetes](../concepts/kubernetes.md)
- [Upgrade Sounding](../operate/upgrade-sounding.md#on-kubernetes) or [remove it](../operate/remove-sounding.md#on-kubernetes)
