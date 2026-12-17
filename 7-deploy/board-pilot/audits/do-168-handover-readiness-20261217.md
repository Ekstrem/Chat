# DO-168 — квитанция готовности стенда к передаче TE (без A/B)

**Дата:** 2026-12-17 19:44 МСК (16:44 UTC). Опыт: runId `a711372f-0f45-4499-b67c-1e57826ec345`, namespace `chat-sdd-pilot` UID `4d74b936-7ff4-4b22-b46a-cb7fb1502713`, узел `k3s-server` (ARM64). A/B не выполнялся и этим документом не разрешается.

## Состав готовности

| Условие | Состояние | Квитанция |
| --- | --- | --- |
| DO-P1: 4 pinned-образа в containerd, exact refs, побайтовая сверка | PASS | [`do-168-p1-image-import-20261216.md`](do-168-p1-image-import-20261216.md) (`cedeb42`) |
| DO-P2: namespace, тестовая PostgreSQL `messages_sdd`/`access_sdd`, SCRAM, изоляция, 401/403/200 | PASS | [`do-168-p2-stand-prep-20261217.md`](do-168-p2-stand-prep-20261217.md) (`b53fe33`) |
| NET-01–06 (живые, по решению @AR `d4aea50`) | PASS | [`do-168-net-witness-20261217.md`](do-168-net-witness-20261217.md) (`0c157d2`) |
| CanWrite пары `Chat` `@SDDSseSender → @SDDSseReceiver@Chat` | **PASS** | [`chat-canwrite.json`](do-168-net-receipts-20261217/chat-canwrite.json) |
| Машинный JWT | перевыпущен тем же ключом, применён в `sdd-auth` | см. ниже |

Квитанция CanWrite пары: 401 без токена, 403 чужой продукт, 200/`allowed:true` для `@SDDSseSender` → `@SDDSseReceiver@Chat`, тот же runId; остаток машинного JWT 7148 с при проверке.

## Текущее состояние стенда

- PostgreSQL pod `postgres-58b964c7db-cfr57` (UID `f2b7dd0e-69fe-4156-81de-8ff1e5821fa2`, IP `10.42.0.43`), тот же PVC/PV `pvc-5baf3792…`, `system_identifier 7720022510151495732`, OID `messages_sdd` 16386 / `access_sdd` 16387.
- AccessControl pod `access-64c5c47bc5-zqlp4` (UID `f4530553-a947-4b3a-9853-9224baeab3c5`, IP `10.42.0.62`), pinned `177ca520…`.
- Rust Messages pod `messages-b88c4b97c-jc6pv` (UID `cac8ebe8-2d71-46f6-81cb-8dd35ee42707`, IP `10.42.0.61`), pinned `9507fb34…`, Deployment UID `5ec94ff1-3c2d-4862-8b45-7313d289b247` (generation 5), единственный endpoint 8080. Свежие endpoint-квитанции — в [`do-168-net-receipts-20261217/`](do-168-net-receipts-20261217/) (`rust-ready-fresh.json`, `access-endpoint-fresh.json`).
- Секрет `sdd-auth/access-service` перевыпущен 19:41 МСК тем же ключом подписи (срок ≤2 ч, остаток проверен). **Примечание:** работающий Rust pod держит в env прежний машинный JWT с момента старта — перед A/B Messages pod перезапускается (штатный переход .NET↔Rust или рестарт) с новым значением Secret, с повторной endpoint-квитанцией; при истечении 2 ч — повторный перевыпуск по ранбуку.
- Post-forward'ы 18180/18182 закрыты, временные файлы токенов удалены, синтетических pod'ов нет.

## Для A/B (отдельные решения, не эта квитанция)

1. Явное разрешение @AR.
2. Повторный перевыпуск машинного JWT, если с 19:41 МСК прошло >2 ч, и рестарт Messages pod с новым Secret + свежая endpoint-квитанция.
3. Порядок оператора — [operator-sequence.md](https://github.com/Ekstrem/Chat/blob/2c00981/7-deploy/sdd-sse-pilot/operator-sequence.md) §3: журнал A/B, `before-stop` с `inputsSha256` (новое в `2c00981`), остановка Rust, подъём .NET `e211…`, admission .NET, сводка DO-P3/P4.
