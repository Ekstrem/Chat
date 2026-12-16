#!/usr/bin/env python3
"""
Нагрузочный прогон Chat MS (стенд chat-k3s, AuthMode=bypass).
@TE, 2026-12-14. Запускается на k3s-server (там же, где стенд): python3 loadtest_k3s.py.

Измеряет: пропускную способность (сообщений/сек), латентность p50/p95/p99,
ошибки, CPU/троттлинг подов (cgroup cpu.stat) на каждом уровне конкурентности.

Режимы:
  write — POST /messages/send (обмен сообщениями: запись)
  read  — GET  /messages/recent?limit=5&product=Chat (чтение ленты из матпредставления)
  mixed — 50/50 write/read (реальный обмен: отправка + чтение ленты)
"""
import argparse
import http.client
import json
import math
import statistics
import subprocess
import sys
import threading
import time
import uuid

NS = "chat-k3s"


def cgroup_stat(pod_selector):
    """usage_usec, nr_throttled, throttled_usec для пода."""
    try:
        pod = subprocess.check_output(
            ["sudo", "-n", "k3s", "kubectl", "-n", NS, "get", "pod", "-l", f"app={pod_selector}",
             "-o", "jsonpath={.items[0].metadata.name}"], text=True).strip()
        raw = subprocess.check_output(
            ["sudo", "-n", "k3s", "kubectl", "-n", NS, "exec", pod, "--", "cat",
             "/sys/fs/cgroup/cpu.stat"], text=True)
        d = {}
        for line in raw.splitlines():
            parts = line.split()
            if len(parts) == 2:
                d[parts[0]] = int(parts[1])
        return d
    except Exception as e:  # noqa: BLE001
        return {"_error": str(e)}


def percentile(sorted_vals, p):
    if not sorted_vals:
        return 0.0
    k = max(0, min(len(sorted_vals) - 1, int(math.ceil(p / 100.0 * len(sorted_vals))) - 1))
    return sorted_vals[k]


class Stage:
    def __init__(self, mode, concurrency, secs, base_host, base_port, product, role, to,
                 write_ratio, text_size, read_host=None, read_port=None, validate_send=False):
        self.mode = mode
        self.concurrency = concurrency
        self.secs = secs
        self.host = base_host
        self.port = base_port
        self.read_host = read_host or base_host
        self.read_port = read_port or base_port
        self.product = product
        self.role = role
        self.to = to
        self.write_ratio = write_ratio
        self.text_size = text_size
        self.validate_send = validate_send
        self.stop = threading.Event()
        self.lats = []
        self.err_codes = {}
        self.ok = 0
        self.err = 0
        self.lock = threading.Lock()
        self.runid = uuid.uuid4().hex[:8]

    def _request(self, conn, rnd):
        if self.mode == "write" or (self.mode == "mixed" and rnd < self.write_ratio):
            body = json.dumps({
                "correlationToken": str(uuid.uuid4()),
                "product": self.product,
                "role": self.role,
                "to": self.to,
                "text": ("loadtest " + self.runid + " " + ("x" * max(0, self.text_size - 30)))[: self.text_size],
            })
            conn.request("POST", "/messages/send", body=body,
                         headers={"Content-Type": "application/json", "Connection": "keep-alive"})
        else:
            path = f"/messages/recent?limit=5&product={self.product}"
            conn.request("GET", path, headers={"Connection": "keep-alive"})
        r = conn.getresponse()
        data = r.read()
        return r.status, data

    def worker(self, tid):
        conn = http.client.HTTPConnection(self.host, self.port, timeout=20)
        rconn = http.client.HTTPConnection(self.read_host, self.read_port, timeout=20)
        rnd = (tid * 7919) % 1000 / 1000.0
        while not self.stop.is_set():
            rnd = (rnd + 0.61803398875) % 1.0
            do_write = self.mode == "write" or (self.mode == "mixed" and rnd < self.write_ratio)
            use = conn if do_write else rconn
            t0 = time.perf_counter()
            try:
                status, data = self._request(use, rnd)
                dt = (time.perf_counter() - t0) * 1000.0
                outcome = status
                if status == 200 and do_write and self.validate_send:
                    try:
                        payload = json.loads(data)
                        if payload.get("success") is not True or not uuid.UUID(payload["messageId"]).int:
                            outcome = "send:rejected"
                    except (ValueError, KeyError, TypeError, AttributeError):
                        outcome = "send:invalid-result"
                with self.lock:
                    if outcome == 200:
                        self.ok += 1
                        self.lats.append(dt)
                    else:
                        self.err += 1
                        self.err_codes[outcome] = self.err_codes.get(outcome, 0) + 1
            except Exception as e:  # noqa: BLE001
                dt = (time.perf_counter() - t0) * 1000.0
                with self.lock:
                    self.err += 1
                    key = "exc:" + type(e).__name__
                    self.err_codes[key] = self.err_codes.get(key, 0) + 1
                try:
                    use.close()
                except Exception:  # noqa: BLE001
                    pass
                if do_write:
                    conn = http.client.HTTPConnection(self.host, self.port, timeout=20)
                else:
                    rconn = http.client.HTTPConnection(self.read_host, self.read_port, timeout=20)

    def run(self):
        before_msg = cgroup_stat("chat-messages")
        before_pg = cgroup_stat("chat-pg")
        threads = []
        self.start_ts = time.perf_counter()
        for i in range(self.concurrency):
            t = threading.Thread(target=self.worker, args=(i,), daemon=True)
            t.start()
            threads.append(t)
        time.sleep(self.secs)
        self.stop.set()
        for t in threads:
            t.join(timeout=25)
        elapsed = time.perf_counter() - self.start_ts
        after_msg = cgroup_stat("chat-messages")
        after_pg = cgroup_stat("chat-pg")

        lats = sorted(self.lats)
        res = {
            "mode": self.mode, "concurrency": self.concurrency, "secs": round(elapsed, 1),
            "ok": self.ok, "err": self.err, "rps": round(self.ok / elapsed, 1),
            "p50_ms": round(percentile(lats, 50), 1), "p95_ms": round(percentile(lats, 95), 1),
            "p99_ms": round(percentile(lats, 99), 1),
            "max_ms": round(lats[-1], 1) if lats else 0,
            "err_codes": self.err_codes,
        }
        # CPU/троттлинг читаем, только если есть доступ к kubectl (запуск на k3s-server);
        # с клиента на другом узле (k3s-worker1) поля пропускаются.
        if not any("_error" in x for x in (before_msg, after_msg, before_pg, after_pg)):
            res.update({
                "msg_cpu_cores": round((after_msg.get("usage_usec", 0) - before_msg.get("usage_usec", 0)) / 1e6 / elapsed, 2),
                "msg_throttled": after_msg.get("nr_throttled", 0) - before_msg.get("nr_throttled", 0),
                "pg_cpu_cores": round((after_pg.get("usage_usec", 0) - before_pg.get("usage_usec", 0)) / 1e6 / elapsed, 2),
                "pg_throttled": after_pg.get("nr_throttled", 0) - before_pg.get("nr_throttled", 0),
            })
        return res


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", default="10.43.96.172")
    ap.add_argument("--port", type=int, default=8090)
    ap.add_argument("--read-host", default="")
    ap.add_argument("--read-port", type=int, default=0)
    ap.add_argument("--mode", default="write", choices=["write", "read", "mixed"])
    ap.add_argument("--levels", default="1,2,4,8,16,32")
    ap.add_argument("--secs", type=float, default=15)
    ap.add_argument("--product", default="Chat")
    ap.add_argument("--role", default="@TE")
    ap.add_argument("--to", default="@TE")
    ap.add_argument("--write-ratio", type=float, default=0.5)
    ap.add_argument("--text-size", type=int, default=60)
    ap.add_argument("--pause", type=float, default=3)
    ap.add_argument("--validate-send", action="store_true", help="Require send success and a nonzero UUID, not just HTTP 200")
    args = ap.parse_args()

    levels = [int(x) for x in args.levels.split(",") if x.strip()]
    print(json.dumps({"event": "plan", "mode": args.mode, "levels": levels, "secs": args.secs,
                      "write_ratio": args.write_ratio, "text_size": args.text_size,
                      "validate_send": args.validate_send,
                      "host": args.host, "port": args.port,
                      "read_host": args.read_host or args.host,
                      "read_port": args.read_port or args.port}), flush=True)
    for i, lvl in enumerate(levels):
        s = Stage(args.mode, lvl, args.secs, args.host, args.port, args.product, args.role, args.to,
                  args.write_ratio, args.text_size,
                  args.read_host or None, args.read_port or None, args.validate_send)
        res = s.run()
        print(json.dumps(res), flush=True)
        if i < len(levels) - 1:
            time.sleep(args.pause)


if __name__ == "__main__":
    main()
