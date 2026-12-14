#!/usr/bin/env python3
"""Приватный TCP-прокси входа Board-пилота: 127.0.0.1:18081 -> ClusterIP сервиса board-pilot.

Зачем: `kubectl port-forward` привязан к конкретному pod и умирает при его замене
(rollout restart) — клиент получает curl 52 / connection refused. Прокси ходит на
стабильный ClusterIP Service, поэтому замена pod не ломает адрес; systemd
перезапускает процесс при сбое (Restart=always). Credentials не использует и
не содержит.
"""
import os
import socket
import threading

LISTEN = ("127.0.0.1", int(os.environ.get("LISTEN_PORT", "18081")))
UPSTREAM = (
    os.environ.get("UPSTREAM_HOST", "127.0.0.1"),
    int(os.environ.get("UPSTREAM_PORT", "8080")),
)


def pipe(src: socket.socket, dst: socket.socket) -> None:
    try:
        while True:
            data = src.recv(65536)
            if not data:
                break
            dst.sendall(data)
    except OSError:
        pass
    finally:
        try:
            dst.shutdown(socket.SHUT_WR)
        except OSError:
            pass


def handle(client: socket.socket) -> None:
    try:
        upstream = socket.create_connection(UPSTREAM, timeout=5)
    except OSError:
        client.close()
        return
    t1 = threading.Thread(target=pipe, args=(client, upstream), daemon=True)
    t2 = threading.Thread(target=pipe, args=(upstream, client), daemon=True)
    t1.start()
    t2.start()
    t1.join()
    t2.join()
    client.close()
    upstream.close()


def main() -> None:
    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(LISTEN)
    srv.listen(128)
    print(f"listening {LISTEN} -> {UPSTREAM}", flush=True)
    while True:
        client, _ = srv.accept()
        threading.Thread(target=handle, args=(client,), daemon=True).start()


if __name__ == "__main__":
    main()
