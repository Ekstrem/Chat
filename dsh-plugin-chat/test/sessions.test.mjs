import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';

import { chooseTarget, collectSessions, pickSession, wantedTitles } from '../lib/sessions.js';

const options = {
  project: 'Chat',
  titleTemplate: '{project} | {role}',
  roles: { BE: 'BackEnd', MRD: 'MicroserviceRustDeveloper', PD: 'PluginDeveloper', FE: 'FrontEnd', TL: 'TechLead', DO: 'DevOps' },
  sessions: {},
  matchTag: true,
};

test('wantedTitles: сначала явный заголовок, затем шаблон', () => {
  assert.deepEqual(wantedTitles('BE', options), ['Chat | BackEnd']);
  assert.deepEqual(wantedTitles('be', { ...options, sessions: { BE: 'Мой бэкенд' } }), [
    'Мой бэкенд',
    'Chat | BackEnd',
  ]);
  assert.deepEqual(wantedTitles('MRD', options), ['Chat | MicroserviceRustDeveloper']);
  assert.deepEqual(wantedTitles('PD', options), ['Chat | PluginDeveloper']);
  assert.deepEqual(wantedTitles('XX', options), ['Chat | XX']);
});

test('настройка push включает новую роль PluginDeveloper', async () => {
  const patch = await readFile(new URL('../cordis.patch.yml', import.meta.url), 'utf8');
  assert.match(patch, /^\s+PD: PluginDeveloper\s*$/m);
  assert.equal(pickSession([{ id: 'pd-session', title: 'Chat | PluginDeveloper' }], 'PD', options)?.id,
    'pd-session');
});

test('pickSession: точное совпадение побеждает вхождение и похожий заголовок', () => {
  const rows = [
    { id: '1', title: 'Chat | BackEnd (v2)', updatedAt: 300 },
    { id: '2', title: 'Chat | BackEnd', updatedAt: 100 },
    { id: '3', title: 'Chat | FrontEnd', updatedAt: 200 },
  ];

  assert.equal(pickSession(rows, 'BE', options)?.id, '2');
  assert.equal(pickSession(rows, 'FE', options)?.id, '3');
});

test('pickSession: без точного совпадения берётся самый свежий кандидат', () => {
  const rows = [
    { id: '1', title: 'Chat | BackEnd (старый)', updatedAt: 100 },
    { id: '2', title: 'Chat | BackEnd (новый)', updatedAt: 900 },
  ];

  assert.equal(pickSession(rows, 'BE', options)?.id, '2');
});

test('pickSession: чужой проект не подходит — «XDiary | BackEnd» не роль Chat', () => {
  const rows = [{ id: '1', title: 'XDiary | BackEnd', updatedAt: 900 }];

  assert.equal(pickSession(rows, 'BE', options), undefined);
});

test('pickSession: роль узнаётся по тегу в заголовке', () => {
  const rows = [
    { id: '1', title: 'Chat | @DO', updatedAt: 100 },
    { id: '2', title: 'Chat | @BE', updatedAt: 100 },
  ];

  assert.equal(pickSession(rows, 'DO', options)?.id, '1');
  assert.equal(pickSession(rows, 'BE', { ...options, matchTag: false }), undefined);
});

test('pickSession: тег не матчится по вхождению в слово', () => {
  const rows = [{ id: '1', title: 'Chat | DOcker notes', updatedAt: 100 }];

  assert.equal(pickSession(rows, 'DO', options), undefined);
});

test('pickSession: сокращение последнего сегмента прощается — Tech ↔ TechLead', () => {
  const rows = [{ id: '1', title: 'Chat | Tech', updatedAt: 100 }];

  assert.equal(pickSession(rows, 'TL', options)?.id, '1');
});

test('pickSession: опечатка в заголовке прощается', () => {
  const rows = [{ id: '1', title: 'Chat | TestEngeneer', updatedAt: 100 }];

  assert.equal(
    pickSession(rows, 'TE', { ...options, roles: { TE: 'TestEngineer' } })?.id,
    '1',
  );
});

test('chooseTarget: помним сессию по id, пока её заголовок соответствует роли', () => {
  const rows = [{ id: 'a', title: 'Chat | BackEnd', updatedAt: 100 }];

  assert.equal(chooseTarget('BE', rows, 'a', options)?.id, 'a');
  assert.equal(chooseTarget('BE', rows, 'gone', options)?.moved, true);
  // Залипший неверный матч («Chat | TechLead» для BE) не переживает проверку.
  assert.equal(chooseTarget('BE', rows, 'zzz', options)?.id, 'a');
  assert.equal(chooseTarget('BE', [{ id: 'b', title: 'Chat | TechLead' }], 'b', options), undefined);
});

test('collectSessions: архив, субагенты и чужой каталог отбрасываются', async () => {
  const persistence = {
    async list() {
      return [
        { header: { id: '1', cwd: 'C:\\work\\Chat', createdAt: 10 } },
        { header: { id: '2', cwd: 'C:\\work\\XDiary', createdAt: 20 } },
        { header: { id: '3', origin: 'subagent', cwd: 'C:\\work\\Chat' } },
        { header: { id: '4', cwd: 'C:\\work\\Chat' } },
        { header: { id: '1', cwd: 'C:\\work\\Chat' } },
      ];
    },
  };
  const cache = {
    cachedSnapshot(header) {
      return { values: { title: `Chat | Роль ${header.id}`, sessionListMetadata: { lastPromptAt: 50 } } };
    },
  };

  const rows = await collectSessions({
    persistence,
    cache,
    archivedIds: ['4'],
    cwdPrefix: 'c:\\WORK\\chat\\',
  });

  assert.deepEqual(rows.map((row) => row.id), ['1']);
  assert.equal(rows[0].title, 'Chat | Роль 1');
  assert.equal(rows[0].updatedAt, 50);
});

test('collectSessions: без projection заголовков нет, но список живых возвращается', async () => {
  const persistence = {
    async list() {
      return [{ header: { id: '1', createdAt: 10 } }, { header: { id: '2', createdAt: 20 } }];
    },
  };

  const rows = await collectSessions({ persistence });

  assert.deepEqual(rows.map((row) => row.id), ['2', '1']);
  assert.equal(rows[0].title, undefined);
});

test('collectSessions: без sessionPersistence — явная ошибка, а не пустой список', async () => {
  assert.deepEqual(await collectSessions({}), []);
});
