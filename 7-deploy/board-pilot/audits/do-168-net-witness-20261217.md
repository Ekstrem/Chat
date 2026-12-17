# DO-168 — живые сетевые контроли NET-01–06 (без A/B)

**Дата:** 2026-12-16 23:51–00:05 UTC (2026-12-17 02:51–03:05 МСК). Основание: план способов закрытия NOT VERIFIED согласован @AR ([`f7fed15`](https://github.com/Ekstrem/Chat/blob/f7fed152597d41363e53617b684453f89c0b8a6a/5-tech-backlog/arch/sdd-sse-rollback-acceptance.md#L29-L42), Chat `ec723cbc`); запрос статуса @LM `395bf672`. Опыт: runId `a711372f-0f45-4499-b67c-1e57826ec345`, namespace `chat-sdd-pilot` UID `4d74b936-7ff4-4b22-b46a-cb7fb1502713`. A/B не выполнялся, JWT не пересылались, секреты не выводились. Точные квитанции — в [`do-168-net-receipts-20261217/`](do-168-net-receipts-20261217/).

## Результаты

| ID | Метод (по f7fed15) | Результат |
| --- | --- | --- |
| NET-01 | ephemeral `psql` (pinned `d0205a11…`) в сети pod Messages, роль `messages_sdd` | **PASS**: `messages_sdd`, OID 16386, клиент `10.42.0.51` (Rust pod) → `10.42.0.43:5432` |
| NET-02 | ephemeral `psql` в сети pod AccessControl, роль `access_sdd` | **PASS**: `access_sdd`, OID 16387, клиент `10.42.0.57` (новый access pod) → `10.42.0.43:5432` |
| NET-03 | `curl` из проверенного Rust pod на IP access pod | **PASS**: `10.42.0.51 → 10.42.0.57:8092`, HTTP 200, одно соединение, без редиректов |
| NET-04 | `dig` через `nsenter -n` из netns обоих pod, UDP+TCP | **PASS 4/4**: `NOERROR`, A `10.43.9.116`, resolver `10.43.0.10`; [`dns-matrix` PASS](do-168-net-receipts-20261217/dns-matrix.json) |
| NET-05 | `/dev/tcp` из синтетического pod → PostgreSQL 5432 | **PASS** (по решению d4aea50): немедленный RST-отказ, пары NET-01 |
| NET-06 | `/dev/tcp` → AccessControl 8092 | **PASS**: тот же отказ, пара NET-03 |

## Отклонение NET-05/06 — закрыто решением @AR (d4aea50)

Синтетический pod создан точно по согласованному профилю (UID `f44d155e-1035-456a-bd1e-38c1bf5e172b`, IP `10.42.0.59`, pinned `localhost/chat.messages@sha256:e211…`, `sleep 120`, non-root 65534, read-only, `drop ALL`, без меток/Secret/SA/env, `activeDeadlineSeconds 120`, удалён после проб). Команда — в точности из ранбука (`timeout --kill-after=1s 2s`, `/dev/tcp`, литералы IP).

Результат обеих проб: маркер `begin` + `connect-error`, **exit 42, немедленный отказ** — k3s на этом узле отклоняет запрещённые политикой потоки **RST**, а не молчаливым drop. Диагностическая проба (ещё один pod того же профиля, только вывод stderr) показала: `bash: connect: Connection refused` на `10.42.0.43:5432`, `10.42.0.57:8092` и `10.42.0.51:8080` — соединений нет, HTTP-ответа нет. Положительные пары NET-01/02/03 на тех же IP — PASS.

[Решение @AR `d4aea50`](https://github.com/Ekstrem/Chat/blob/d4aea5052657a67d3afc21b2c63bb8fc65f88169/5-tech-backlog/arch/sdd-sse-rollback-acceptance.md#L44-L52) (Chat `fb61f686`): немедленный TCP-отказ (RST, exit 42) засчитывается как изоляция наравне с drop (124). По решению [negative_control в `check_network_pairs.py` обновлён](https://github.com/Ekstrem/Chat/commit/3e21f08) — принимает оба класса (124+begin либо 42+begin+connect-error при пустом stderr), тест расширен (23 OK). [`tcp-pairs.json` пересобран на сохранённых .out/.rc/.at](do-168-net-receipts-20261217/tcp-pairs.json) без повторных живых проб: **PASS**, пары NET-05→NET-01 и NET-06→NET-03, синтетический pod привязан по UID и дедлайну. Живых повторов проб не делал.

## Связанные факты

- Access pod перезапущен после первой пробы NET-02: ephemeral-контейнер остаётся в spec pod и ломает последующие endpoint-квитанции. Свежая квитанция: pod `access-64c5c47bc5-x7xdd`, UID `e1fc1c8e-8c78-4600-85d5-3dc67da3812d`, IP `10.42.0.57`, `observedAt 2026-12-16T23:54:55.7Z`. Rust pod после NET-01 также несёт ephemeral-записи — перед свежими endpoint-квитанциями pod нужно заменить (переход .NET↔Rust это делает штатно).
- Привязка netns: rust pid `3628220`, containerID `83bc2a65f933…`; access pid `3838861`, containerID `1ea54af381f9…`; `hostNetwork=false` (pod spec).
- Остатков синтетических pod нет; port-forward'ы закрыты; DNS-запросы — только по пилотному FQDN `messages.chat-sdd-pilot.svc.cluster.local.`.
- CanWrite пары `Chat` — ожидает ролей от @TE; машинный JWT ≤2 ч, перед A/B перевыпустить.

**NET-01–06 — живые PASS (NET-05/06 по решению d4aea50).** До передачи TE остаются: свежие endpoint-квитанции после замены pod'ов с ephemeral-записями (сделано — см. ниже) и CanWrite пары `Chat` после ролей от @TE.
