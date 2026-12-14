#!/usr/bin/env python3
"""R4 (ADR-005/ARCH-TD-002): замер steady-state поллинга реестра в Prometheus.

Критерий R4: при живом SSE поллинг реестра = 0 rps ≥5 минут (baseline 2026-12-14: 2.81 rps).
Дополнительно печатает event_type-счётчики SSE (R5) и трафик сообщений для контекста.

Использование:
  python measure-r4-registry.py [--minutes 5] [--url http://10.10.30.10:3000] [--user admin --password ...]
"""
import argparse, base64, json, sys, time, urllib.parse, urllib.request

sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")

PROM_UID = "prometheus"


def grafana_query(host, auth, expr):
    path = f"/api/datasources/proxy/uid/{PROM_UID}/api/v1/query?query=" + urllib.parse.quote(expr)
    req = urllib.request.Request(host + path)
    req.add_header("Authorization", "Basic " + auth)
    with urllib.request.urlopen(req, timeout=30) as r:
        return json.loads(r.read().decode())["data"]["result"]


def scalar(host, auth, expr):
    res = grafana_query(host, auth, expr)
    return round(float(res[0]["value"][1]), 3) if res else 0.0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--url", default="http://10.10.30.10:3000")
    ap.add_argument("--user", default="admin")
    ap.add_argument("--password", default="HUFiCt1VIKWudREWbtme")
    ap.add_argument("--minutes", type=int, default=5)
    ap.add_argument("--interval", type=int, default=60)
    args = ap.parse_args()
    auth = base64.b64encode(f"{args.user}:{args.password}".encode()).decode()

    reg = 'sum(rate(http_server_request_duration_seconds_count{service="chat", http_route=~"agents.*"}[2m]))'
    msg = 'sum(rate(http_server_request_duration_seconds_count{service="chat", http_route=~"messages.*"}[2m]))'
    sse_events = ('sum by (event_type) (increase(chat_sse_events_total{service="chat"}[15m]))')

    print(f"R4: замер {args.minutes} мин, интервал {args.interval}s (критерий: 0 rps)")
    samples = []
    start = time.time()
    deadline = start + args.minutes * 60
    while True:
        rps = scalar(args.url, auth, reg)
        m = scalar(args.url, auth, msg)
        samples.append(rps)
        print(f"  {time.strftime('%H:%M:%S')}  поллинг реестра = {rps:6.2f} rps  |  messages = {m:6.2f} rps")
        remaining = deadline - time.time()
        if remaining <= 1:
            break
        time.sleep(min(args.interval, remaining))

    mx = max(samples) if samples else 0
    ok = mx == 0
    print(f"\nИТОГ R4: max={mx:.2f} rps, samples={len(samples)} -> {'PASS (0 rps)' if ok else 'FAIL (поллинг > 0)'}")

    try:
        ev = grafana_query(args.url, auth, sse_events)
        if ev:
            print("\nR5: SSE-события по типам за 15 мин:")
            for x in ev:
                print(f"  {x['metric'].get('event_type', '?'):28s} {float(x['value'][1]):.0f}")
        else:
            print("\nR5: метрики chat_sse_events_total{event_type} ещё нет (ожидается после внедрения @BE)")
    except Exception as e:
        print("R5: метрика недоступна:", str(e)[:120])

    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
