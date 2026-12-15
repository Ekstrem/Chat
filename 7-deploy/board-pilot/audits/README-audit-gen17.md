# Audit export Board gen17 — checksum и концы строк

Артефакт: `board-gen17-export-20261215T060024Z.json` (ветка `audit/board-gen17-export`).

## Канонические bytes

- Размер: **5603 байта**, LF.
- SHA-256: `0b9958228d8df067dba92ec55f6bd24513badc506bb64b476f93394622c94725`.
- Это же значение лежит в `board-gen17-export-20261215T060024Z.json.sha256`.
- Проверка по исходному Git-объекту: `git cat-file blob <commit>:7-deploy/board-pilot/audits/board-gen17-export-20261215T060024Z.json | wc -c` → 5603; sha256 → `0b9958…`.
- Проверка через `git archive` в этой ветке (после правила `eol=lf` ниже) также даёт 5603 / `0b9958…`.

## Что дало расхождение 5749 / `3a8cc5…`

До фикса атрибутов общий `* text=auto` + Windows `core.autocrlf=true` при `git archive` перекодировал LF → CRLF (146 пар), поэтому извлечённый файл был 5749 байт и SHA-256 `3a8cc542aa92ec97abdfe8d536dd7d90054da552712e989a30bed25722a63e1e`.
Это не другое содержимое и не подмена данных: после нормализации CRLF→LF bytes = 5603, SHA-256 = `0b9958…`.

Чтобы машинная проверка была переносимой, в этой audit-ветке добавлено правило:

`7-deploy/board-pilot/audits/* text eol=lf`

После него `git archive` и рабочее дерево на этой ветке должны давать LF/5603/`0b9958…`. Теневой Board, manifest, ref и RulesEpoch этим не затрагиваются.
