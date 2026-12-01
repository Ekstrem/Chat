-- repair-2026-12-01-inbox-product.sql — ремонт данных ReadModel.inbox (prod, Chat DB).
--
-- Симптом: GET /messages/inbox?role=@X → 500 InvalidCastException «Column 'Product'
-- is null» (ReadInbox.cs:43): 43 из 45 строк inbox имели NULL Product, при этом
-- ReadModel.messages — 0 NULL (значение продукта подтверждено DISTINCT = 'Chat').
--
-- Применён идемпотентно на prod 2026-12-01 (@DO), инбокс восстановлен (200).
-- Повторный запуск безопасен. Координация с @BE — чат 760e6566.
--
-- Корневая причина (для @BE): проекция inbox не писала Product на части строк
-- (исторические записи); после исправления проекции патч можно не повторять.

UPDATE "ReadModel".inbox SET "Product" = 'Chat' WHERE "Product" IS NULL;

-- Контроль (ожидание: 0)
SELECT count(*) AS null_product_rows FROM "ReadModel".inbox WHERE "Product" IS NULL;
