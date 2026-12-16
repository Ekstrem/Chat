#!/usr/bin/env python3
"""Offline DO-168 review draft: render reviewed inputs to Kubernetes JSON, never apply."""

import argparse
import json

NS = "chat-sdd-pilot"
NODE = "k3s-server"
IMAGES = {
    "postgres": "docker.io/library/postgres@sha256:d0205a117858d3e6cb6b6a47fa4803c92cf14c393efd26dffb5d4f989ddd968c",
    "access": "localhost/chat.accesscontrol@sha256:177ca5204d171a7fb01072bc7d2c5b496b5405fe8c2cfa0b0bf82480f4b74b02",
    "dotnet": "localhost/chat.messages@sha256:e211e8a2a7ca2b36c348b2a646db70f9bec65cdbdfad566c71753795ac27e6fb",
    "rust": "localhost/chat-rust-sdd@sha256:9507fb3400165998d038bd6e885b35e665eb91c7be5d18efc399edf43b73ea24",
}
DB_INIT = """#!/bin/sh
(
set -eu
# The official entrypoint sources non-executable init scripts. No interpolation
# of passwords in shell arguments; psql quotes them as literals.
psql -X -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres <<'SQL'
\\getenv messages_password MESSAGES_PASSWORD
\\getenv access_password ACCESS_PASSWORD
CREATE ROLE messages_sdd LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'messages_password';
CREATE ROLE access_sdd LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'access_password';
CREATE DATABASE messages_sdd OWNER messages_sdd;
CREATE DATABASE access_sdd OWNER access_sdd;
REVOKE CONNECT ON DATABASE messages_sdd, access_sdd FROM PUBLIC;
SQL
)
"""
DB_READY = """set -eu
export PGCONNECT_TIMEOUT=2
check_db() {
    PGPASSWORD="$3" psql -X -qwAt -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 5432 \
        -U "$1" -d "$2" -c 'SELECT 1' >/dev/null
}
check_db messages_sdd messages_sdd "$MESSAGES_PASSWORD"
check_db access_sdd access_sdd "$ACCESS_PASSWORD"
"""


def item(kind, name, api="v1", namespaced=True, **fields):
    metadata = {"name": name}
    if namespaced:
        metadata["namespace"] = NS
    return {"apiVersion": api, "kind": kind, "metadata": metadata, **fields}


def labels(component):
    return {"app.kubernetes.io/part-of": NS, "app.kubernetes.io/component": component}


def ref(name, secret, key):
    return {"name": name, "valueFrom": {"secretKeyRef": {"name": secret, "key": key}}}


def env(**entries):
    return [{"name": key, "value": value} for key, value in entries.items()]


def http_probe(port):
    return {"httpGet": {"path": "/hc", "port": port}, "periodSeconds": 3, "timeoutSeconds": 2}


def container(name, image, port, variables):
    return {
        "name": name, "image": IMAGES[image], "imagePullPolicy": "Never",
        "ports": [{"containerPort": port}], "env": variables,
        "resources": {"requests": {"cpu": "100m", "memory": "128Mi"},
                      "limits": {"cpu": "1", "memory": "768Mi"}},
        "securityContext": {"allowPrivilegeEscalation": False},
    }


def deployment(component, app, *, replicas, volumes=()):
    ls = labels(component)
    pod = {"containers": [app], "nodeSelector": {"kubernetes.io/hostname": NODE},
           "automountServiceAccountToken": False, "enableServiceLinks": False,
           "securityContext": {"seccompProfile": {"type": "RuntimeDefault"}}}
    if volumes:
        pod["volumes"] = list(volumes)
    return item("Deployment", component, "apps/v1", spec={
        "replicas": replicas, "strategy": {"type": "Recreate"},
        "selector": {"matchLabels": ls}, "template": {"metadata": {"labels": ls}, "spec": pod},
    })


def svc(component, port):
    return item("Service", component, spec={"type": "ClusterIP", "selector": labels(component),
                                          "ports": [{"port": port, "targetPort": port}]})


def peer(component):
    return {"podSelector": {"matchLabels": labels(component)}}


def allow(direction, peers, *ports):
    return {direction: peers, "ports": [{"protocol": protocol, "port": number}
                                       for protocol, number in ports]}


def tcp(port):
    return "TCP", port


def policy(component, ingress=(), egress=()):
    return item("NetworkPolicy", f"{component}-flows", "networking.k8s.io/v1", spec={
        "podSelector": peer(component)["podSelector"], "policyTypes": ["Ingress", "Egress"],
        "ingress": list(ingress), "egress": list(egress),
    })


def base():
    postgres = container("postgres", "postgres", 5432, [
        *env(POSTGRES_USER="sdd_admin", POSTGRES_DB="postgres", PGDATA="/var/lib/postgresql/data/pgdata",
             POSTGRES_INITDB_ARGS="--auth-host=scram-sha-256 --auth-local=scram-sha-256",
             POSTGRES_HOST_AUTH_METHOD="scram-sha-256"),
        ref("POSTGRES_PASSWORD", "sdd-db", "admin"),
        ref("MESSAGES_PASSWORD", "sdd-db", "messages"),
        ref("ACCESS_PASSWORD", "sdd-db", "access"),
    ])
    postgres["volumeMounts"] = [
        {"name": "data", "mountPath": "/var/lib/postgresql/data"},
        {"name": "init", "mountPath": "/docker-entrypoint-initdb.d", "readOnly": True},
    ]
    # Real TCP logins also reject a partly initialized PVC after a restart.
    postgres["readinessProbe"] = {"exec": {"command": ["sh", "-ec", DB_READY]},
                                  "periodSeconds": 5, "timeoutSeconds": 4}
    access_dsn = "Host=postgres;Database=access_sdd;Username=access_sdd;Password=$(PG_PASSWORD)"
    access = container("access", "access", 8092, [ref("PG_PASSWORD", "sdd-db", "access"),
        ref("Jwt__SigningKey", "sdd-auth", "signing-key"), *env(AuthMode="required",
        ASPNETCORE_URLS="http://0.0.0.0:8092", ConnectionStrings__CommandDb=access_dsn,
        ConnectionStrings__ReadDb=access_dsn)])
    access["readinessProbe"] = http_probe(8092)
    dns = {"namespaceSelector": {"matchLabels": {"kubernetes.io/metadata.name": "kube-system"}},
           "podSelector": {"matchLabels": {"k8s-app": "kube-dns"}}}
    return [
        item("Namespace", NS, namespaced=False),
        item("NetworkPolicy", "default-deny", "networking.k8s.io/v1", spec={
            "podSelector": {}, "policyTypes": ["Ingress", "Egress"], "ingress": [], "egress": [],
        }),
        policy("postgres", [allow("from", [peer("access"), peer("messages")], tcp(5432))]),
        policy("access", [allow("from", [peer("messages")], tcp(8092))], [
            allow("to", [peer("postgres")], tcp(5432)), allow("to", [dns], ("UDP", 53), tcp(53)),
        ]),
        policy("messages", egress=[allow("to", [peer("postgres")], tcp(5432)),
            allow("to", [peer("access")], tcp(8092)), allow("to", [dns], ("UDP", 53), tcp(53))]),
        item("PersistentVolumeClaim", "postgres", spec={
            "accessModes": ["ReadWriteOnce"], "storageClassName": "local-path",
            "resources": {"requests": {"storage": "2Gi"}},
        }),
        item("ConfigMap", "postgres-init", data={"01-sdd.sh": DB_INIT}),
        deployment("postgres", postgres, replicas=0, volumes=[
            {"name": "data", "persistentVolumeClaim": {"claimName": "postgres"}},
            {"name": "init", "configMap": {"name": "postgres-init", "defaultMode": 0o644}},
        ]),
        svc("postgres", 5432), svc("access", 8092), svc("messages", 8080),
        deployment("access", access, replicas=0),
    ]


def messages(implementation):
    common = [ref("PG_PASSWORD", "sdd-db", "messages"),
              ref("Jwt__SigningKey", "sdd-auth", "signing-key"),
              ref("Services__AccessControlToken", "sdd-auth", "access-service"),
              *env(AuthMode="required", Services__AccessControl="http://access:8092/")]
    if implementation == "dotnet":
        dsn = "Host=postgres;Database=messages_sdd;Username=messages_sdd;Password=$(PG_PASSWORD)"
        # Pinned e211 reads "Urls" from its own appsettings (8090). Only the
        # unprefixed URLS variable overrides it on this image; ASPNETCORE_URLS
        # alone leaves the legacy port and the 8080 probes fail.
        common += env(ASPNETCORE_URLS="http://0.0.0.0:8080", URLS="http://0.0.0.0:8080",
                      ConnectionStrings__CommandDb=dsn, ConnectionStrings__ReadDb=dsn)
    elif implementation == "rust":
        dsn = "postgresql://messages_sdd:$(PG_PASSWORD)@postgres:5432/messages_sdd?sslmode=disable"
        common += env(DEPLOYMENT_PROFILE="BudgetCqrs", CHAT_LISTEN_ADDR="0.0.0.0:8080",
                      CHAT_POSTGRES_URL=dsn, CHAT_READ_POSTGRES_URL=dsn)
    else:
        raise ValueError("unsupported Messages implementation")
    app = container("messages", implementation, 8080, common)
    app["readinessProbe"] = http_probe(8080)
    app["startupProbe"] = {**http_probe(8080), "failureThreshold": 60}
    # Every rendered Messages phase is inert. Scaling above zero is a separate
    # operator milestone after the paired review and a no-old-pod check.
    return deployment("messages", app, replicas=0)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("phase", choices=["base", "bootstrap", "dotnet", "rust"])
    args = parser.parse_args()
    if args.phase == "bootstrap":
        # Create the namespace separately; a multi-object create may continue
        # after AlreadyExists and write resources into a foreign namespace.
        objects = [obj for obj in base() if obj["kind"] != "Namespace"]
    else:
        objects = base() if args.phase == "base" else [messages(args.phase)]
    print(json.dumps({"apiVersion": "v1", "kind": "List", "items": objects}, indent=2))


if __name__ == "__main__":
    main()
