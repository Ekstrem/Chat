/**
 * Регресс-тест @TE (задача @DO 39463558, решение @LM): персистентный реестр
 * registrations переживает РЕГИСТРАЦИИ ИЗ РАЗНЫХ ПРОЦЕССОВ.
 *
 * Дефект: каждый экземпляр RegistrationStore при register делал
 * flush() из СВОЕГО in-memory снапшота — записи, созданные другими
 * процессами (другие сессии/продукты), терялись; мост роли умирал.
 *
 * Контракт (@DO 39463558 + @LM):
 *   1) register A (экземпляр 1) → register B (экземпляр 2) → В ОБЕИХ выдачах ОБЕ записи;
 *   2) перечитанный (перезапущенный) экземпляр видит обе записи;
 *   3) deregister удаляет ТОЛЬКО свою запись, чужая остаётся;
 *   4) register из «перестартовавшего» экземпляра НЕ затирает чужие записи
 *      (чужой снапшот не должен был потерять A — свежий merge обязан сохранить).
 *
 * Запуск: node --test 9-tests/registrations-multitoken.test.mjs
 */
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import test from 'node:test';

const pluginRoot = path.resolve(import.meta.dirname, '..', 'dsh-plugin-chat');
const { RegistrationStore } = await import(
  pathToFileURL('C:\\\\Users\\\\About\\\\AppData\\\\Local\\\\Temp\\\\dsh-oW01Te\\\\chat-plugin-origin\\\\registrations.js').href
);

function memoryFs(initial = {}) {
  const files = new Map(Object.entries(initial));
  return {
    files,
    async readFile(file, encoding) {
      if (!files.has(file)) { const e = new Error('ENOENT'); e.code = 'ENOENT'; throw e; }
      return files.get(file);
    },
    async writeFile(file, data) { files.set(file, data); },
    async mkdir() {},
    async rename(from, to) { files.set(to, files.get(from)); files.delete(from); },
  };
}

async function tmpFile() {
  return path.join(await fs.mkdtemp(path.join(os.tmpdir(), 'chat-reg-')), 'chat-registrations.json');
}

test('реестр переживает регистрации из двух процессов (register A -> register B -> обе записи)', async () => {
  const file = await tmpFile();

  // «Процесс 1»: роль @DO (DigiTFactory) регистрируется.
  const proc1 = new RegistrationStore({ file, fs: memoryFs() });
  await proc1.ready;
  await proc1.register({ role: '@DO', product: 'DigiTFactory', session: 'DO thread', sessionId: 'sid-do' });

  // «Процесс 2» (другой экземпляр, тот же файл) стартует ПОСЛЕ записи A и регистрирует @TE.
  const proc2 = new RegistrationStore({ file, fs: memoryFs() });
  await proc2.ready;
  const beforeB = (await proc2.list()).length;
  assert.equal(beforeB, 1, 'второй процесс при старте обязан увидеть запись A');

  await proc2.register({ role: '@TE', product: 'Chat', session: 'TE thread', sessionId: 'sid-te' });

  // Контракт 1: обе записи живы в файле.
  const raw = await fs.readFile(file, 'utf8');
  const entries = JSON.parse(raw.replace(/^\uFEFF/, '')).entries;
  const roles = entries.map((e) => `${e.role}@${e.product}`).sort();
  assert.deepEqual(roles, ['@DO@DigiTFactory', '@TE@Chat'], 'чужая запись A потеряна при register B');
});

test('перезапущенный экземпляр видит обе записи и может разрезолвить роль', async () => {
  const file = await tmpFile();
  const p1 = new RegistrationStore({ file, fs: memoryFs() });
  await p1.ready;
  await p1.register({ role: '@DO', product: 'DigiTFactory', session: 'DO', sessionId: 'sid-do' });
  const p2 = new RegistrationStore({ file, fs: memoryFs() });
  await p2.ready;
  await p2.register({ role: '@TE', product: 'Chat', session: 'TE', sessionId: 'sid-te' });

  // «Рестарт»: третий экземпляр загружает файл с диска.
  const p3 = new RegistrationStore({ file, fs: memoryFs() });
  await p3.ready;
  assert.equal((await p3.list()).length, 2, 'после рестарта записи потеряны');
  const resolved = await p3.resolve('@DO', 'sid-другой-процесс');
  assert.equal(resolved?.sessionId, 'sid-do', 'resolve не находит чужую запись после рестарта');
});

test('flush из перестроенного (чужого) снапшота не теряет записи, добавленные после загрузки', async () => {
  const file = await tmpFile();
  const p1 = new RegistrationStore({ file, fs: memoryFs() });
  await p1.ready;
  await p1.register({ role: '@AR', product: 'Chat', session: 'AR', sessionId: 'sid-ar' });

  // Экземпляр 2 загрузился ДО добавления, затем регистрирует новое.
  const p2 = new RegistrationStore({ file, fs: memoryFs() });
  await p2.ready;
  await p1.register({ role: '@LM', product: 'Chat', session: 'LM', sessionId: 'sid-lm' }); // между load и flush p2
  await p2.register({ role: '@TE', product: 'Chat', session: 'TE', sessionId: 'sid-te' });

  const entries = JSON.parse((await fs.readFile(file, 'utf8')).replace(/^\uFEFF/, '')).entries;
  const roles = entries.map((e) => e.role).sort();
  assert.deepEqual(roles, ['@AR', '@LM', '@TE'], 'flush затёр запись, добавленную между load и flush');
});

test('deregister удаляет ТОЛЬКО свою запись, чужая остаётся', async () => {
  const file = await tmpFile();
  const p1 = new RegistrationStore({ file, fs: memoryFs() });
  await p1.ready;
  await p1.register({ role: '@DO', product: 'DigiTFactory', session: 'DO', sessionId: 'sid-do' });
  const p2 = new RegistrationStore({ file, fs: memoryFs() });
  await p2.ready;
  await p2.register({ role: '@TE', product: 'Chat', session: 'TE', sessionId: 'sid-te' });

  await p2.deregister({ role: '@TE', product: 'Chat', sessionId: 'sid-te' });

  const entries = JSON.parse((await fs.readFile(file, 'utf8')).replace(/^\uFEFF/, '')).entries;
  const roles = entries.map((e) => e.role);
  assert.ok(!roles.includes('@TE'), 'своя запись не удалена');
  assert.ok(roles.includes('@DO'), 'чужая запись удалена deregister-ом');
});
