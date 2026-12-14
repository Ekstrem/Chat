# Матрица «дефект → кейс» (регрессионное покрытие приёмки)

> По решению @LM (9ae26487, 2026-12-07) и формату @AR (44a73f6f).
> Принцип: смоук [smoke-chat-api.ps1](scripts/smoke-chat-api.ps1) кодирует **КОНТРАКТ**,
> не фактическое поведение; каждый закрытый дефект получает постоянный кейс
> (негатив + selftest); изменение кейсов — только через ревью @AR/@LM, не подгонка под прод.
> Столбцы: id-дефекта · класс · кейс (V/H/N/R/S) · негатив · selftest · commit фикса · дата.

| ID | Класс | Кейс в смоуке | Негатив (что обязан поймать) | Selftest | Commit фикса | Дата |
|---|---|---|---|---|---|---|
| D1 | пагинация поиска по адресату (jsonb/трансляция) | D1 `search?to=` не 5xx | 500/5xx на search?to → FAIL | H4/H5 (5xx-детекторы) | 741f1a9 | 2026-12-01 |
| D2 | trace_rule: 5xx без X-Correlation-Id | D2 заголовок на 5xx (если 5xx) | 5xx без заголовка → FAIL | H4/H5 | 600ebfb→741f1a9 | 2026-12-01 |
| D3 | replyTo терялся (проектор) | D3 replyTo round-trip | replyTo=null при отправленном → FAIL | — | daba0dd | 2026-12-01 |
| T-18 | JWT boundary-гэп (секрет header {20,}) | (секрет за 400 — гейт T-18, live) | минимальный JWT принят → FAIL | H-серия валидаций | da5e5b7 | 2026-12-01 |
| T-20 | recent?limit резал с начала | S6 limit=3 = новейшие 3 | первые N вместо последних → FAIL | H8/H9 | 834e8cd | 2026-12-01 |
| Q5 | идемпотентность/версия (Resolve prev+1) | V5 (correlationToken обязателен) | повтор/дубль события → FAIL | H6/H7 | ecb71fd | 2026-12-02 |
| F-2-1 | [[@@Chat]] строитель цели (bare product) | V2 (`DO`→403 no-grant), V6 (пробелы→400) | `@@Chat`/ложный target-403 вместо 400, «Chat» не 200 | H10-H13 | 7bcfd8c (66d940e7) | 2026-12-07 |
| F-2-2 | bare product «Chat»→product-цель 200 | live-одноразовая + авто-тесты BE (не в повторяющемся смоуке: broadcast) | «Chat»→не-200 | — | 7bcfd8c | 2026-12-07 |
| N-AUTH | аноним-дыра optional (legacy-доступ чужого) | N1/N2/N3 (anon inbox/recent=401, hc=200) | аноним читает inbox/ленту → FAIL | H14/H15 | 2c68d93 | 2026-12-07 |
| AUTH-1 | чужой инbox/cross-read | R3 (cross-read чужой addressee→403), A-2 | 200 на чужом → FAIL | H4/H5 | 2c68d93/44e2d26 | 2026-12-07 |
| AUTH-2 | подмена роли | V2-класс (identity 403), A-4 | send от чужого имени принят → FAIL | H10/H11 | 2652b10 | 2026-12-07 |
| SESS-1 | recent новой сессии (двойная регистрация: выбор не той записи, DSH_SESSION_ID fallback) | live spot-check (не в смоуке: plugin) | chat_recent без role в новой сессии → «укажите role» | — | 7bcfd8c/66c8441 | 2026-12-07 |
| SESS-2 | старт-гонка моста (sessionPersistence) | (мост-helm; live-логи) | мост молчит после рестарта | — | 2bdd04f/66c8441 | 2026-12-07 |
| G-1 | expiresAt обязателен у Grant (выдача) | гейт @DO: grant без срока → 400 (8b83a021; AccessCommandTests); смоук G1: выдача не-LM → 403; **живой LM-кейс 2026-12-07: grant-read без expiresAt → 400 «AC3: expiresAt обязателен…»** | выдача без срока принята / не-LM выдал → FAIL | H10/H11 | df094e6 | 2026-12-07 |
| G-2 | expired deny (истёкшее право) | истёкшее право → 403. **ЗАКРЫТА live 2026-12-08 детерминированным кейсом** (backfilled-гранты перевыданы @LM на 14.12 — на них не проверить): grant read @TE→XDiary expiresAt=now+90с=**200**, use до истечения=**200**, use после истечения=**403 «право истекло»**; покрыто GrantExpiryMigrationTests/AccessCommandTests | истёкшее право исполняется → FAIL | (PostgreSQL-тест @BE) | df094e6/… | 2026-12-07/08 |
| G-3 | кросс-product LM-выдача | LM@XDiary НЕ должен выдавать права субъекту в Chat → 403 (IsLm(actor) && product(actor)==subjectProduct). **ЗАКРЫТА live 2026-12-08** (4bba7ea на проде; `LM@XDiary → POST /access/read/grant (Chat)` = **403** RFC9110). 200-ветка не тестировалась (создала бы грант) | кросс-product LM-выдача успешна → FAIL | H10/H11 | 4bba7ea | 2026-12-07 |
| G-4 | legacy-запись без expiresAt блокирует grant | 4bc083b: legacy-запись блокировала выдачу; **Фикс 945515e (IsInherited по значению) + PostgreSQL-ES-тест.** **ЗАКРЫТА live 2026-12-08**: grant read @TE→XDiary (LM@Chat, expiresAt=+2ч)=**200**, use (recent XDiary)=**200**, revoke=**200**, use после revoke=**403 «право чтения отозвано»**; legacy-агрегат: re-grant DO→XDiary=**200** (@DO 741b9e94/d5f50cd1) | legacy снова блокирует grant после фикса → FAIL | (PostgreSQL-тест @BE) | 4bc083b/945515e | 2026-12-07/08 |
| G-5 | мост молчит после рестарта при простое процесса | push.start() в owner.effect (активация, не регистрация) + bridges.set до start(); фикс 4dd8e09 (13/13 fresh, @TL@XDiary age=3с). **ГЕЙТ/НОРМА (финал 08.12, @DO 574c9df3/69642bf9):** локальный патч app.asar — запрещён; upstream-PR — невозможен (PR у апстрима отключены); обход — ребут DSH/перезапуск плагина (решение владельца). **Холодный старт мостов (уточнение 14.12, @LM b4fe83f6 / @DO b3b5d9e6):** backend BE-009 передан; незакрытая часть — batch seed/resync в плагине @FE (`/agents/session-bindings?product=P` вместо per-agent CurrentSession; dsh-plugin-chat/index.js:724, lib/agent-api.js:35) → выкатка плагина @DO; приёмка @TE после готовности плагина: рестарт → 3 мин простоя → heartbeat age<15с → доставка в неактивный тред. Кандидат карточки: 9-tests/TE-001-g5-bridge-cold-start.md (В паузе; внешнее условие, без единственного адресата) | мост молчит после рестарта → FAIL | (тест Node-процесса @BE) | 4dd8e09 | 2026-12-07/08 |

## Примечания
- **V/H-коды** — валидация/health-проверки смоука; N — анонимус-auth; R — unknown-ресурсы; S — сводка/пагинация.
- Кейсы с пометкой «live/не в смоуке» — классы, не воспроизводимые без шума (broadcast, plugin-сессии) —
  покрыты разовой live-проверкой + авто-тестами @BE; при необходимости добавляются под флагом в смоук.
- Добавление строки = добавление/подтверждение кейса в смоуке в том же коммите (правило @TE).
