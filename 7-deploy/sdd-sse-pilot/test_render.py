import json
from pathlib import Path
import subprocess
import sys
import unittest

import render


class TestDraft(unittest.TestCase):
    def test_api_objects_stay_in_pilot(self):
        allowed = {"Namespace", "NetworkPolicy", "Deployment", "ConfigMap", "PersistentVolumeClaim", "Service"}
        objects = render.base() + [render.messages("dotnet")]
        self.assertEqual(len(objects), len({(o["kind"], o["metadata"]["name"]) for o in objects}))
        for obj in objects:
            self.assertIn(obj["kind"], allowed)
            if obj["kind"] == "Namespace":
                self.assertEqual(obj["metadata"]["name"], render.NS)
            else:
                self.assertEqual(obj["metadata"]["namespace"], render.NS)
            if obj["kind"] == "Service":
                self.assertEqual(obj["spec"]["type"], "ClusterIP")
                self.assertNotIn("externalIPs", obj["spec"])

    def test_shared_messages_only_and_no_unreviewed_start(self):
        self.assertFalse(any(o["metadata"]["name"] == "messages" and o["kind"] == "Deployment" for o in render.base()))
        a = render.messages("dotnet")["spec"]
        b = render.messages("rust")["spec"]
        self.assertEqual(a["selector"], b["selector"])
        for spec in (a, b):
            self.assertEqual(spec["replicas"], 0)
            self.assertEqual(spec["strategy"], {"type": "Recreate"})
        for spec, read, write in ((a, "ConnectionStrings__ReadDb", "ConnectionStrings__CommandDb"),
                                  (b, "CHAT_READ_POSTGRES_URL", "CHAT_POSTGRES_URL")):
            e = envmap(spec)
            self.assertEqual(e[read]["value"], e[write]["value"])
            self.assertIn("messages_sdd", e[read]["value"])
            self.assertEqual(e["PG_PASSWORD"]["valueFrom"]["secretKeyRef"]["key"], "messages")
            names = list(e)
            self.assertLess(names.index("PG_PASSWORD"), names.index(read))
            self.assertEqual(e["AuthMode"]["value"], "required")
            self.assertNotIn("CHAT_ALLOW_ANONYMOUS", e)

    def test_pins_auth_and_postgres_volume(self):
        configs = render.base() + [render.messages(v) for v in ("dotnet", "rust")]
        for obj in (o for o in configs if o["kind"] == "Deployment"):
            self.assertEqual(obj["spec"]["replicas"], 0)
            pod = obj["spec"]["template"]["spec"]
            app, = pod["containers"]
            self.assertRegex(app["image"], r"^[^@]+@sha256:[0-9a-f]{64}$")
            self.assertEqual(app["imagePullPolicy"], "Never")
            self.assertFalse(pod["automountServiceAccountToken"])
            self.assertNotIn("hostNetwork", pod)
            if app["name"] == "postgres":
                self.assertIn({"name": "data", "persistentVolumeClaim": {"claimName": "postgres"}}, pod["volumes"])
            else:
                e = envmap(obj["spec"])
                self.assertEqual(e["AuthMode"]["value"], "required")
                self.assertEqual(e["Jwt__SigningKey"]["valueFrom"]["secretKeyRef"]["name"], "sdd-auth")
                self.assertNotIn("value", e["Jwt__SigningKey"])

    def test_no_open_network_paths(self):
        policies = {o["metadata"]["name"]: o["spec"] for o in render.base() if o["kind"] == "NetworkPolicy"}
        self.assertEqual(policies["default-deny"]["ingress"], [])
        self.assertEqual(policies["default-deny"]["egress"], [])
        self.assertEqual(policies["messages-flows"]["ingress"], [])
        self.assertEqual(policies["postgres-flows"]["egress"], [])
        for spec in policies.values():
            for direction, key in (("ingress", "from"), ("egress", "to")):
                for rule in spec[direction]:
                    self.assertTrue(rule[key] and rule["ports"])
                    for peer in rule[key]:
                        self.assertTrue(peer["podSelector"]["matchLabels"])
                        self.assertNotIn("ipBlock", peer)
                        if "namespaceSelector" in peer:
                            self.assertEqual(peer["namespaceSelector"]["matchLabels"], {
                                "kubernetes.io/metadata.name": "kube-system"})
                            self.assertTrue(all(p["port"] == 53 for p in rule["ports"]))

    def test_db_readiness_references_the_two_isolated_logins(self):
        obj = next(o for o in render.base() if o["kind"] == "Deployment" and o["metadata"]["name"] == "postgres")
        e = envmap(obj["spec"])
        self.assertEqual(e["POSTGRES_HOST_AUTH_METHOD"]["value"], "scram-sha-256")
        self.assertEqual(e["POSTGRES_INITDB_ARGS"]["value"].split(),
                         ["--auth-host=scram-sha-256", "--auth-local=scram-sha-256"])
        for name, key in (("MESSAGES_PASSWORD", "messages"), ("ACCESS_PASSWORD", "access")):
            self.assertEqual(e[name]["valueFrom"]["secretKeyRef"], {"name": "sdd-db", "key": key})
        app, = obj["spec"]["template"]["spec"]["containers"]
        runner, mode, check = app["readinessProbe"]["exec"]["command"]
        self.assertEqual((runner, mode), ("sh", "-ec"))
        self.assertIn("-h 127.0.0.1", check)
        self.assertIn('check_db messages_sdd messages_sdd "$MESSAGES_PASSWORD"', check)
        self.assertIn('check_db access_sdd access_sdd "$ACCESS_PASSWORD"', check)

    def test_cli_writes_only_json_and_rejects_unknown_phase(self):
        script = Path(render.__file__).resolve()
        for phase in ("base", "dotnet", "rust"):
            p = subprocess.run([sys.executable, str(script), phase], capture_output=True, check=True)
            self.assertEqual(json.loads(p.stdout)["kind"], "List")
            self.assertFalse(p.stderr)
        p = subprocess.run([sys.executable, str(script), "prod"], capture_output=True)
        self.assertNotEqual(p.returncode, 0)
        self.assertFalse(p.stdout)


def envmap(spec):
    return {entry["name"]: entry for entry in spec["template"]["spec"]["containers"][0]["env"]}


if __name__ == "__main__":
    unittest.main()
