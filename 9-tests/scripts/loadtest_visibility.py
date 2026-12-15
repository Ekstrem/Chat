#!/usr/bin/env python3
"""
Видимость сообщения адресату: t0 (monotonic) -> POST /messages/send -> HTTP 200 + success=true +
messageId -> первое наблюдение ЭТОГО messageId в inbox собственного тестового адресата (@TE).

Запуск на k3s-worker1 (генератор), сервис — на k3s-server. Только свой тестовый адресат,
чужие инбоксы не читаются. Опрос inbox: интервал 100 мс; дедлайн видимости 30 с от t0
(экспериментальный, согласованного SLO нет); наблюдение — до max(t0) + 30 с + 15 с (late/unseen
к концу наблюдения). inbox сам двигает read-курсор роли (свой тестовый @TE), поэтому ID
собираются из каждого ответа; пропуск контролируется счётом accepted/seen/late/unseen.
Фиксируется плановое/фактическое время отправки и отставание (lag).
"""
import argparse
import http.client
import json
import math
import threading
import time
import urllib.parse
import uuid


def pct(sorted_vals, p):
    if not sorted_vals:
        return None
    k = max(0, min(len(sorted_vals) - 1, int(math.ceil(p / 100.0 * len(sorted_vals))) - 1))
    return round(sorted_vals[k], 1)


class Client:
    def __init__(self, host, port, timeout=20):
        self.host = host
        self.port = port
        self.timeout = timeout
        self.conn = http.client.HTTPConnection(host, port, timeout=timeout)

    def reconnect(self):
        try:
            self.conn.close()
        except Exception:
            pass
        self.conn = http.client.HTTPConnection(self.host, self.port, timeout=self.timeout)

    def get(self, path):
        for attempt in range(2):
            try:
                self.conn.request("GET", path)
                r = self.conn.getresponse()
                data = r.read()
                return r.status, data
            except Exception:
                self.reconnect()
        raise RuntimeError("GET failed: " + path)

    def post(self, path, body):
        try:
            self.conn.request("POST", path, body=body,
                              headers={"Content-Type": "application/json"})
            r = self.conn.getresponse()
            data = r.read()
            return r.status, data
        except Exception:
            self.reconnect()
            raise


def parse_inbox_ids(data):
    try:
        obj = json.loads(data)
    except Exception:
        return []
    ids = []
    for m in obj.get("messages", []) or []:
        mid = m.get("messageId")
        if mid:
            ids.append(mid)
    return ids


def run_one(args, repeat_index):
    host, port = args.host, args.port
    role_q = urllib.parse.quote(args.role, safe="")
    prod_q = urllib.parse.quote(args.product, safe="")
    inbox_path = f"/messages/inbox?role={role_q}&product={prod_q}"

    flush = Client(host, port)
    try:
        flush.get(inbox_path)  # сбросить накопленное до прогона (курсор @TE -> текущий)
    except Exception:
        pass

    n = int(args.rate * args.seconds)
    run_id = uuid.uuid4().hex[:8]
    sent = {}          # messageId -> {"t0":..., "t_http":..., "http_ms":..., "seq":...}
    attempts = []      # каждый send: dict
    seen = {}          # messageId -> t_seen (monotonic), inbox @TE на Command (primary)
    seen_rep = {}      # messageId -> t_seen, Query recent (replica)
    lock = threading.Lock()
    stop = threading.Event()
    sender_done = threading.Event()
    err = {"poll": 0, "send": 0, "poll_rep": 0}
    replica_host = getattr(args, "replica_host", "") or ""
    replica_port = getattr(args, "replica_port", 0) or 0
    replica_path = None
    if replica_host:
        since0 = int(time.time() * 1000) - 2000
        replica_path = f"/messages/recent?since={since0}&limit=1000&product={prod_q}"

    def poller():
        c = Client(host, port)
        while not stop.is_set():
            try:
                st, data = c.get(inbox_path)
                t = time.perf_counter()
                if st == 200:
                    ids = parse_inbox_ids(data)
                    with lock:
                        for mid in ids:
                            if mid not in seen:
                                seen[mid] = t
                else:
                    err["poll"] += 1
            except Exception:
                t = time.perf_counter()
                err["poll"] += 1
                c.reconnect()
            time.sleep(args.poll_interval)

    def poller_rep():
        c = Client(replica_host, replica_port)
        while not stop.is_set():
            try:
                st, data = c.get(replica_path)
                t = time.perf_counter()
                if st == 200:
                    ids = parse_inbox_ids(data)
                    with lock:
                        for mid in ids:
                            if mid not in seen_rep:
                                seen_rep[mid] = t
                else:
                    err["poll_rep"] += 1
            except Exception:
                err["poll_rep"] += 1
                c.reconnect()
            time.sleep(args.poll_interval)

    th = threading.Thread(target=poller, daemon=True)
    th.start()
    th_rep = None
    if replica_path:
        th_rep = threading.Thread(target=poller_rep, daemon=True)
        th_rep.start()
    time.sleep(0.2)

    t_start = time.perf_counter()
    c = Client(host, port)
    for i in range(n):
        target = t_start + i / args.rate
        dt = target - time.perf_counter()
        if dt > 0:
            time.sleep(dt)
        t0 = time.perf_counter()
        body = json.dumps({
            "correlationToken": str(uuid.uuid4()),
            "product": args.product,
            "role": args.role,
            "to": args.to,
            "text": f"vis {run_id} {i}",
        })
        rec = {"seq": i, "sched_ms": round((target - t_start) * 1000.0, 1),
               "lag_ms": round((t0 - target) * 1000.0, 1), "t0": t0,
               "messageId": None, "status": None, "success": False, "http_ms": None}
        try:
            st, data = c.post("/messages/send", body)
            t_http = time.perf_counter()
            rec["status"] = st
            rec["http_ms"] = round((t_http - t0) * 1000.0, 1)
            if st == 200:
                try:
                    obj = json.loads(data)
                except Exception:
                    obj = {}
                if obj.get("success") is True and obj.get("messageId"):
                    rec["success"] = True
                    rec["messageId"] = obj["messageId"]
                    with lock:
                        sent[obj["messageId"]] = {"t0": t0, "t_http": t_http, "seq": i}
            else:
                err["send"] += 1
        except Exception:
            err["send"] += 1
            c.reconnect()
        attempts.append(rec)
        # если уже всё отправлено — не ждём
    sender_done.set()

    # Наблюдение — до max(t0) + deadline + drain (полное окно, без раннего выхода):
    # так late/unseen классифицируются к концу наблюдения, а не по раннему all_seen.
    t_last = attempts[-1]["t0"] if attempts else time.perf_counter()
    deadline_ts = t_last + args.deadline_sec + args.drain_sec
    while time.perf_counter() < deadline_ts:
        time.sleep(0.05)
    stop.set()
    th.join(timeout=5)
    if th_rep is not None:
        th_rep.join(timeout=5)

    accepted = [a for a in attempts if a["success"]]
    # классификация по дедлайну (t_seen - t0 <= deadline_sec)
    seen_cat = {"by_deadline": [], "late": [], "unseen_by_end": []}
    lat = []
    rep_cat = {"by_deadline": [], "late": [], "unseen_by_end": []}
    rep_lat = []
    with lock:
        for a in accepted:
            mid = a["messageId"]
            t0 = sent[mid]["t0"]
            if mid in seen:
                d = (seen[mid] - t0) * 1000.0
                lat.append(d)
                if d <= args.deadline_sec * 1000.0:
                    seen_cat["by_deadline"].append(mid)
                else:
                    seen_cat["late"].append(mid)
            else:
                seen_cat["unseen_by_end"].append(mid)
            if mid in seen_rep:
                rd = (seen_rep[mid] - t0) * 1000.0
                rep_lat.append(rd)
                if rd <= args.deadline_sec * 1000.0:
                    rep_cat["by_deadline"].append(mid)
                else:
                    rep_cat["late"].append(mid)
            else:
                rep_cat["unseen_by_end"].append(mid)
    lat.sort()
    rep_lat.sort()
    http_ms = sorted([a["http_ms"] for a in accepted if a["http_ms"] is not None])
    lags = sorted([a["lag_ms"] for a in attempts if a.get("lag_ms") is not None])
    lag_over_1 = sum(1 for x in lags if x > 1.0)
    http_over_50 = sum(1 for x in http_ms if x > 50.0)
    n_attempts = len(attempts)
    n_accepted = len(accepted)
    actual_rate = round(n_attempts / max(0.001, (attempts[-1]["t0"] - t_start + 0.001)) if attempts else 0.0, 1)
    res = {
        "repeat": repeat_index,
        "run_id": run_id,
        "profile": args.profile or f"{args.host}:{args.port}",
        "offered_rate_per_s": args.rate, "seconds": args.seconds,
        "actual_send_rate_per_s": actual_rate,
        "planned_last_t0_rel_ms": round((n - 1) / args.rate * 1000.0, 1) if n else None,
        "last_t0_rel_ms": round((attempts[-1]["t0"] - t_start) * 1000.0, 1) if attempts else None,
        "send_lag_max_ms": round(lags[-1], 1) if lags else None,
        "send_lag_mean_ms": round(sum(lags) / len(lags), 1) if lags else None,
        "send_lag_p95_ms": pct(lags, 95),
        "sends_lag_over_1ms": lag_over_1,
        "http_over_50ms": http_over_50,
        "observation_end_rel_ms": round((t_last - t_start) * 1000.0 + (args.deadline_sec + args.drain_sec) * 1000.0, 1),
        "attempts": n_attempts,
        "accepted": n_accepted,
        "seen_by_deadline": len(seen_cat["by_deadline"]),
        "late": len(seen_cat["late"]),
        "unseen_by_end": len(seen_cat["unseen_by_end"]),
        "seen_total": len(lat),
        "deadline_sec": args.deadline_sec,
        "poll_interval_ms": round(args.poll_interval * 1000.0, 1),
        "http_p50_ms": pct(http_ms, 50), "http_p95_ms": pct(http_ms, 95), "http_p99_ms": pct(http_ms, 99),
        "vis_p50_ms": pct(lat, 50), "vis_p95_ms": pct(lat, 95), "vis_p99_ms": pct(lat, 99),
        "vis_min_ms": round(lat[0], 1) if lat else None,
        "vis_max_ms": round(lat[-1], 1) if lat else None,
        "vis_denominator": f"seen {len(lat)} of accepted {n_accepted} (timeouts: late {len(seen_cat['late'])}, unseen {len(seen_cat['unseen_by_end'])})",
        "replica_mode": bool(replica_path),
        "replica_seen_by_deadline": len(rep_cat["by_deadline"]) if replica_path else None,
        "replica_late": len(rep_cat["late"]) if replica_path else None,
        "replica_unseen_by_end": len(rep_cat["unseen_by_end"]) if replica_path else None,
        "replica_vis_p50_ms": pct(rep_lat, 50) if replica_path else None,
        "replica_vis_p95_ms": pct(rep_lat, 95) if replica_path else None,
        "replica_vis_p99_ms": pct(rep_lat, 99) if replica_path else None,
        "replica_vis_denominator": (f"seen {len(rep_lat)} of accepted {n_accepted} (timeouts: late {len(rep_cat['late'])}, unseen {len(rep_cat['unseen_by_end'])})" if replica_path else None),
        "poll_rep_errors": err["poll_rep"],
        "poll_errors": err["poll"], "send_errors": err["send"],
    }
    if args.raw:
        with open(args.raw, "w", encoding="utf-8") as f:
            json.dump({
                "summary": res,
                "messages": [
                    {"seq": a["seq"], "messageId": a["messageId"], "status": a["status"],
                     "success": a["success"], "http_ms": a["http_ms"],
                     "sched_ms": a.get("sched_ms"), "lag_ms": a.get("lag_ms"),
                     "t0_rel_ms": round((a["t0"] - t_start) * 1000.0, 1),
                     "seen_rel_ms": round((seen[a["messageId"]] - t_start) * 1000.0, 1)
                     if a["messageId"] in seen else None,
                     "vis_ms": round((seen[a["messageId"]] - a["t0"]) * 1000.0, 1)
                     if a["messageId"] in seen else None,
                     "replica_seen_rel_ms": round((seen_rep[a["messageId"]] - t_start) * 1000.0, 1)
                     if a["messageId"] in seen_rep else None,
                     "replica_vis_ms": round((seen_rep[a["messageId"]] - a["t0"]) * 1000.0, 1)
                     if a["messageId"] in seen_rep else None}
                    for a in attempts
                ],
                "unseen_ids": seen_cat["unseen_by_end"],
                "late_ids": seen_cat["late"],
                "replica_unseen_ids": rep_cat["unseen_by_end"],
                "replica_late_ids": rep_cat["late"],
            }, f, ensure_ascii=False)
    return res


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", default="10.43.96.172")
    ap.add_argument("--port", type=int, default=8090)
    ap.add_argument("--profile", default="")
    ap.add_argument("--product", default="Chat")
    ap.add_argument("--role", default="@TE")
    ap.add_argument("--to", default="@TE")
    ap.add_argument("--rate", type=float, default=20.0)
    ap.add_argument("--seconds", type=float, default=30.0)
    ap.add_argument("--deadline-sec", type=float, default=30.0)
    ap.add_argument("--drain-sec", type=float, default=15.0)
    ap.add_argument("--poll-interval", type=float, default=0.1)
    ap.add_argument("--repeats", type=int, default=1)
    ap.add_argument("--raw", default="")
    ap.add_argument("--replica-host", default="")
    ap.add_argument("--replica-port", type=int, default=0)
    args = ap.parse_args()
    print(json.dumps({"event": "plan", "profile": args.profile, "host": args.host, "port": args.port,
                      "rate": args.rate, "seconds": args.seconds, "repeats": args.repeats,
                      "deadline_sec": args.deadline_sec, "drain_sec": args.drain_sec,
                      "poll_interval_ms": round(args.poll_interval * 1000), "role": args.role}), flush=True)
    for i in range(args.repeats):
        raw = args.raw if args.repeats == 1 else (args.raw + f".{i + 1}" if args.raw else "")
        res = run_one(args, i + 1)
        if raw:
            res["raw_file"] = raw
        print(json.dumps(res, ensure_ascii=False), flush=True)
        if i < args.repeats - 1:
            time.sleep(2)


if __name__ == "__main__":
    main()
