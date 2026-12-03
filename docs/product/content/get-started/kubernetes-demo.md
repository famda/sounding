---
title: Try the Kubernetes demo
description: Follow a request through a Kubernetes Service, then see what scaling and a rollout change in Sounding.
---

Two clients call the same web Service. From either client, the destination looks the same. In Sounding you can
also open each web replica and see the calls it answers. This demo lets you watch what changes when a third replica
joins and when a rollout replaces the clients.

![Each of the two nodes runs a node agent, a client, and a web server. The sounding namespace holds the database and dashboard, which you open through kubectl port-forward.](../../assets/kubernetes-tutorial.svg)

You'll need **Docker Desktop** on x86-64 or ARM64, including Apple silicon, with its `kubectl`. Use bash with
`openssl` and `unzip`, or Windows PowerShell 5.1 or PowerShell 7. Use a demo cluster: the commands create the
`sounding`, `sounding-node`, and `demo` namespaces, and cleanup deletes all three.

## 1. Turn on Kubernetes

In Docker Desktop, open **Settings › Kubernetes**, enable Kubernetes, choose a **kind** cluster with **2 nodes**,
and select **Apply**. Check that `kubectl` is pointed at the intended cluster and both nodes are **Ready**:

```sh
kubectl config current-context
kubectl get nodes
```

The image import below uses the demo's `desktop-control-plane` and `desktop-worker` nodes.

## 2. Get the sample

{% download href="downloads/sounding-kubernetes.zip" title="Download Kubernetes sample (.zip)" description="Includes sounding.yaml, node-agent.yaml, and demo.yaml." /%}

Unzip it and run the rest of the commands from the `sounding-kubernetes` folder. You can also find the files in the
[repository sample](https://github.com/famda/sounding/tree/main/samples/kubernetes).

{% shell %}

```sh
unzip sounding-kubernetes.zip
cd sounding-kubernetes
```

```powershell
Expand-Archive sounding-kubernetes.zip .
cd sounding-kubernetes
```

{% /shell %}

## 3. Create the namespace and secrets

The dashboard and its database live in `sounding`. Only the dashboard needs the PostgreSQL connection string:
the agents send samples to the dashboard's OTLP port. Create the database password and connection secret before
applying the manifests.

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

## 4. Build the demo's images

The client and web images each have the Sounding agent built in. Docker Desktop's kind nodes can't see images
you build locally, so build them once and import the same archive into both nodes:

```sh
docker build -t sounding-demo/web:1 web
docker build -t sounding-demo/client:1 client
docker save -o demo-images.tar sounding-demo/web:1 sounding-demo/client:1
docker cp demo-images.tar desktop-control-plane:/demo-images.tar
docker exec desktop-control-plane ctr -n k8s.io images import /demo-images.tar
docker cp demo-images.tar desktop-worker:/demo-images.tar
docker exec desktop-worker ctr -n k8s.io images import /demo-images.tar
```

## 5. Deploy

```sh
kubectl apply -f sounding.yaml -f node-agent.yaml -f demo.yaml
kubectl get pods -n sounding
kubectl get pods -n sounding-node
kubectl get pods -n demo -o wide
```

Wait for the pods to be ready. In `sounding`, expect two dashboard pods and `db-0`. In `demo`, expect two `web`
and two `client` pods, with one of each on each node. The node agents in `sounding-node` report machine-level
figures. If the pods don't come up, [check the rollout](#if-something-doesnt-work) before opening the dashboard.

## 6. Open the dashboard

```sh
kubectl -n sounding port-forward svc/dashboard 8080:8080
```

Leave that command running and open [http://localhost:8080](http://localhost:8080). The two hosts in Sounding
are the two Kubernetes nodes, even though they're running on the same computer. Press **/** to find the
`demo/client` and `demo/web` containers.

Open a client and choose **Network**. In **Requests**, look for `GET /` to `web.demo.svc.cluster.local`,
at about one request every two seconds. That's the Service address, not the name of a particular web pod.
Now open a web replica and look at the requests it received. Compare it with the other replica: their rates
need not be equal, but together they handle the clients' calls. Use a host's **Network → Map** to see how the
traffic crosses nodes.

## 7. Scale and roll out

First, add a third web replica and wait for it to be ready:

```sh
kubectl -n demo scale deployment web --replicas=3
kubectl -n demo rollout status deployment/web
```

Find the third `demo/web` and check which node it runs on. Allow the request window to fill, then compare the
new replica's request rate with the other two. From the client side, the destination still looks like the same
Service.

Scale back to two replicas:

```sh
kubectl -n demo scale deployment web --replicas=2
```

The removed replica shows as **Stopped** if its agent reported the stop. It eventually leaves the live list;
that doesn't delete its history.

Now replace the clients' pods, as a rollout of a new version would:

```sh
kubectl -n demo rollout restart deployment/client
kubectl -n demo rollout status deployment/client
```

The new clients have the same display names but new pod IDs, so their charts start a new history. The old
clients' samples are still available within the history window. That's different from a container restart
inside the same pod, which keeps its history. See [how Sounding identifies pods](../concepts/kubernetes.md#hosts-and-containers).

## 8. Show your GPU (optional)

On Windows with an NVIDIA GPU, the node agent can also report the card. See
[monitor GPUs on Docker Desktop's Kubernetes](../dashboard/monitor-gpus.md#on-kubernetes).

## If something doesn't work

If a demo pod won't start, use `kubectl -n demo describe pod <pod>` and read its **Events**. For an image pull
error, check that you imported both images on the node listed for that pod. If a running pod doesn't appear
in Sounding, check `kubectl -n demo logs <pod>` and follow
[the missing-container checks](../troubleshooting/troubleshoot.md#my-container-doesnt-appear).

If port `8080` is already taken on your computer, use
`kubectl -n sounding port-forward svc/dashboard 8081:8080` and open [http://localhost:8081](http://localhost:8081).
If the Service has no ready dashboard pods, check `kubectl -n sounding get pods` before trying again.

## 9. Clean up

**This deletes the `demo`, `sounding-node`, and `sounding` namespaces, including the demo database and its history.**
Run it only on the cluster you used for this demo, and only if those namespaces contain nothing else you need.
Stop the port-forward with Ctrl+C, then run this from the sample folder:

```sh
kubectl delete -f demo.yaml -f node-agent.yaml -f sounding.yaml
```

Use `kubectl get namespaces` to confirm all three namespaces are gone.

## Next steps

To try this on your own workload, [set up Sounding on Kubernetes](../deployment/kubernetes.md). To follow a slow
or failing request in more detail, see [investigate network activity](../dashboard/investigate-network.md).
