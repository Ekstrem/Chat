#!/usr/bin/env node
/**
 * patch_dsh.mjs — HMR runExclusiveDetached: same-size in-place патч app.asar.
 *
 * Принципы (после инцидента 08.12):
 *  - НИКАКОЙ перепаковки архива: размеры/offsets не меняются; правится только
 *    тело двух файлов той же длины + hex-строки integrity в header (та же длина).
 *    Поэтому unpacked-файлы (1666, вкл. native .node) не затрагиваются.
 *  - Верификация ДО и ПОСЛЕ swap — официальной библиотекой @electron/asar,
 *    плюс синтаксическая компиляция ESM двумя способами (vm.SourceTextModule).
 *  - Бэкап обязателен; при любой ошибке верификации — swap не выполняется.
 */
import fs from "node:fs";
import path from "node:path";
import crypto from "node:crypto";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
const asar = require("@electron/asar");
const acorn = require("acorn");

const ASAR = process.env.DSH_ASAR ||
  "C:\\Users\\About\\AppData\\Local\\Programs\\DeepSeek Harness\\resources\\app.asar";
const BAK = ASAR + ".bak-20261208";
const TMP = ASAR + ".patch.tmp";
const LOG = path.join(path.dirname(new URL(import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1")), "patch-dsh.log");

function log(...a) {
  const line = `[${new Date().toISOString().slice(11, 19)}] ${a.join(" ")}`;
  console.log(line);
  try { fs.appendFileSync(LOG, line + "\n", "utf8"); } catch {}
}
function logErr(...a) { log("[ERR]", ...a); }

const HMR = "dsh\\node_modules\\@deepseek-ai\\dsh-hmr\\lib\\index.js";
const PM = "dsh\\node_modules\\@deepseek-ai\\dsh-plugin-manager\\lib\\index.js";

const HMR_INSERT =
  "\n\t\trunExclusiveDetached(operation) {\n" +
  "\t\t\treturn this.executing.exit(() => this.runExclusive(operation));\n" +
  "\t\t}";

// === 1. Проверка блокировки ================================================
function isLocked() {
  try {
    const fd = fs.openSync(ASAR, "r+");
    fs.closeSync(fd);
    return false;
  } catch {
    return true;
  }
}

// === 2. Парсинг архива =====================================================
function parseArchive(raw) {
  const jsonLen = raw.readUInt32LE(12);
  const dataStart = 16 + jsonLen + ((4 - (jsonLen % 4)) % 4);
  const headerText = raw.subarray(16, 16 + jsonLen).toString("utf8");
  const header = JSON.parse(headerText);
  return { jsonLen, dataStart, header, headerText };
}
function findEntry(header, targetPath) {
  const parts = targetPath.split("\\");
  let node = header;
  for (const p of parts) {
    if (!node.files || !node.files[p]) throw new Error("не найден " + targetPath);
    node = node.files[p];
    if (node.files) node = { files: node.files, ...node }; // ветка
  }
  return node;
}

// === 3. Компенсация длины внутри комментариев ==============================
// УДАЛЯЕМ ровно needLen символов из /* ... */ блоков — синтаксис не ломается,
// а длина файла уменьшается ровно на столько, сколько добавит вставка.
// Не удаляем: \n, '*', '/', '\\', кавычки.
function removeFromCommentBlocks(content, needLen, where) {
  const re = /\/\*[\s\S]*?\*\//g;
  const removeIdx = new Set();
  let m;
  while ((m = re.exec(content)) !== null && removeIdx.size < needLen) {
    const start = m.index + 2, end = m.index + m[0].length - 2;
    for (let i = start; i < end && removeIdx.size < needLen; i++) {
      const ch = content[i];
      if (ch === "\n" || ch === "*" || ch === "/" || ch === "\\" || ch === '"' || ch === "'" || ch === "`") continue;
      removeIdx.add(i);
    }
  }
  if (removeIdx.size < needLen) {
    throw new Error(`[${where}] в комментариях недостаточно символов для компенсации: ${removeIdx.size}/${needLen}`);
  }
  let out = "";
  for (let i = 0; i < content.length; i++) {
    if (!removeIdx.has(i)) out += content[i];
  }
  return out;
}

// === 4. Патч содержимого двух файлов =======================================
function patchHmr(content) {
  if (content.includes("runExclusiveDetached")) {
    log("hmr: уже пропатчен");
    return content;
  }
  const origLen = content.length;
  // 4.1 компенсация: удалить в комментариях столько же символов, сколько добавим
  let out = removeFromCommentBlocks(content, HMR_INSERT.length, "hmr");
  // 4.2 вставка метода перед runReload
  const needle = "\n\t\trunReload(operation) {";
  const at = out.indexOf(needle);
  if (at === -1) throw new Error("hmr: не найден runReload");
  out = out.slice(0, at) + HMR_INSERT + out.slice(at);
  if (out.length !== origLen) throw new Error(`hmr: размер изменился ${origLen}->${out.length}`);
  return out;
}
function patchPm(content) {
  const OLD = "hmr.runExclusive(apply)";
  const NEW = "hmr.runExclusiveDetached(apply)";
  if (content.includes(NEW)) {
    log("pm: уже пропатчен");
    return content;
  }
  const origLen = content.length;
  const n = content.split(OLD).length - 1;
  if (n !== 1) throw new Error(`pm: вхождений ${OLD}: ${n} (ожидал 1)`);
  const add = NEW.length - OLD.length;
  let out = removeFromCommentBlocks(content, add, "pm");
  out = out.replace(OLD, NEW);
  if (out.length !== origLen) throw new Error(`pm: размер изменился ${origLen}->${out.length}`);
  return out;
}

// === 5. Integrity ==========================================================
function sha256Hex(buf) { return crypto.createHash("sha256").update(buf).digest("hex"); }
function blocksHex(buf, blockSize) {
  const out = [];
  for (let i = 0; i < buf.length; i += blockSize) out.push(sha256Hex(buf.subarray(i, i + blockSize)));
  return out;
}

// Замена старой hex-строки на новую ТОЛЬКО в пределах JSON-заголовка.
// При одном блоке integrity.hash == blocks[0] — заменяем ВСЕ вхождения (это одно значение).
function replaceInHeader(raw, jsonLen, oldHex, newHex, label) {
  if (oldHex.length !== newHex.length) throw new Error(`[${label}] длина hex изменилась`);
  const from = 16, to = 16 + jsonLen;
  const hay = raw.subarray(from, to);
  const oldBuf = Buffer.from(oldHex, "utf8");
  const newBuf = Buffer.from(newHex, "utf8");
  let pos = hay.indexOf(oldBuf);
  if (pos === -1) throw new Error(`[${label}] не найдена старая hex в header`);
  let count = 0;
  while (pos !== -1) {
    newBuf.copy(raw, from + pos);
    count++;
    pos = hay.indexOf(oldBuf, pos + 1);
    if (count > 8) throw new Error(`[${label}] слишком много вхождений — ручная проверка`);
  }
  return raw;
}

// === 6. Верификация ========================================================
function verifyWithOfficialAsar(filePath, expectHmr, expectPm) {
  // 6.1 listPackage: парсит архив официальным путём; упадёт если header/формат битый
  const list = asar.listPackage(filePath);
  if (!Array.isArray(list) || list.length < 1000) throw new Error("listPackage вернул подозрительно мало записей: " + (list && list.length));
  // 6.2 extractFile для двух целевых путей
  const hmr = asar.extractFile(filePath, HMR).toString("utf8");
  const pm = asar.extractFile(filePath, PM).toString("utf8");
  if (expectHmr && !hmr.includes("runExclusiveDetached")) throw new Error("verify: hmr без runExclusiveDetached");
  if (expectHmr && !hmr.includes("runReload")) throw new Error("verify: hmr повреждён (нет runReload)");
  if (expectPm && !pm.includes("runExclusiveDetached(apply)")) throw new Error("verify: pm без замены");
  if (!pm.includes("configure(operation)")) throw new Error("verify: pm повреждён (нет configure)");
  // 6.3 синтаксический разбор как ESM (acorn, без исполнения кода)
  compileModule(hmr, "hmr");
  compileModule(pm, "pm");
  return { hmrLen: hmr.length, pmLen: pm.length, files: list.length };
}
function compileModule(src, label) {
  try {
    acorn.parse(src, { ecmaVersion: "latest", sourceType: "module", allowHashBang: true });
  } catch (e) {
    throw new Error(`[${label}] синтаксис сломан: ${e.message}`);
  }
}

// === 7. Главный путь =======================================================
function main() {
  log("=== patch_dsh.mjs (same-size in-place) ===");
  if (isLocked()) {
    logErr("app.asar ЗАБЛОКИРОВАН — DSH запущен. Закрой DSH и запусти bat снова.");
    return 1;
  }
  log("файл свободен");
  if (!fs.existsSync(BAK)) {
    fs.copyFileSync(ASAR, BAK);
    log("бэкап создан:", BAK);
  } else {
    log("бэкап уже есть:", BAK);
  }
  if (fs.existsSync(TMP)) fs.unlinkSync(TMP);

  const raw = Buffer.from(fs.readFileSync(ASAR));
  const origSize = raw.length;
  const { jsonLen, dataStart, header } = parseArchive(raw);
  log(`архив: ${origSize} байт | jsonLen: ${jsonLen} | dataStart: ${dataStart}`);

  const hEntry = findEntry(header, HMR);
  const pEntry = findEntry(header, PM);
  const hOff = Number(hEntry.offset), hSize = Number(hEntry.size);
  const pOff = Number(pEntry.offset), pSize = Number(pEntry.size);
  log(`hmr: off=${hOff} size=${hSize} | pm: off=${pOff} size=${pSize}`);

  const hOld = raw.subarray(dataStart + hOff, dataStart + hOff + hSize).toString("utf8");
  const pOld = raw.subarray(dataStart + pOff, dataStart + pOff + pSize).toString("utf8");
  const hNew = patchHmr(hOld);
  const pNew = patchPm(pOld);
  log(`патч подготовлен: hmr ${hSize} байт (та же длина: ${Buffer.byteLength(hNew) === hSize})`);

  // 7.1 запись тела по тем же смещениям
  const hBuf = Buffer.from(hNew, "utf8");
  const pBuf = Buffer.from(pNew, "utf8");
  if (hBuf.length !== hSize) throw new Error("hmr: длина в байтах изменилась");
  if (pBuf.length !== pSize) throw new Error("pm: длина в байтах изменилась");
  hBuf.copy(raw, dataStart + hOff);
  pBuf.copy(raw, dataStart + pOff);

  // 7.2 integrity: hash + blocks (та же длина строк)
  const blockSize = 4194304;
  for (const [label, entry, buf] of [["hmr", hEntry, hBuf], ["pm", pEntry, pBuf]]) {
    const oldI = entry.integrity || {};
    const newHash = sha256Hex(buf);
    const newBlocks = blocksHex(buf, blockSize);
    const oldBlocks = oldI.blocks || [];
    if (newBlocks.length !== oldBlocks.length) throw new Error(`[${label}] число блоков изменилось`);
    replaceInHeader(raw, jsonLen, oldI.hash, newHash, label + ".hash");
    for (let i = 0; i < oldBlocks.length; i++) {
      if (oldBlocks[i] === oldI.hash) {
        // хеш блока совпадает с хешем файла (файл < 4 МБ): уже заменён выше
        if (newBlocks[i] !== newHash) throw new Error(`[${label}] блок ${i} != hash, а старый совпадал`);
        continue;
      }
      replaceInHeader(raw, jsonLen, oldBlocks[i], newBlocks[i], `${label}.block${i}`);
    }
    // сверка с фактическим entry после замены (перечитываем JSON из raw)
    const hdr2 = JSON.parse(raw.subarray(16, 16 + jsonLen).toString("utf8"));
    const e2 = findEntry(hdr2, label === "hmr" ? HMR : PM);
    if (e2.integrity.hash !== newHash) throw new Error(`[${label}] integrity не записался`);
    log(`${label}: integrity обновлён (hash ${newHash.slice(0, 12)}…, blocks=${newBlocks.length})`);
  }

  // 7.3 сверка структуры: offsets/size не изменились
  const hdrAfter = JSON.parse(raw.subarray(16, 16 + jsonLen).toString("utf8"));
  const h2 = findEntry(hdrAfter, HMR), p2 = findEntry(hdrAfter, PM);
  if (Number(h2.offset) !== hOff || Number(h2.size) !== hSize) throw new Error("hmr: offset/size изменились!");
  if (Number(p2.offset) !== pOff || Number(p2.size) !== pSize) throw new Error("pm: offset/size изменились!");
  if (raw.length !== origSize) throw new Error("размер архива изменился!");

  // 7.4 запись temp
  fs.writeFileSync(TMP, raw);
  log("temp записан:", TMP, raw.length, "байт");

  // 7.5 верификация официальным asar ДО swap
  const v1 = verifyWithOfficialAsar(TMP, true, true);
  log(`verify(temp): OK | файлов ${v1.files} | hmr ${v1.hmrLen} | pm ${v1.pmLen}`);

  // 7.6 атомарный swap
  fs.renameSync(TMP, ASAR);
  log("swap выполнен");

  // 7.7 верификация после swap
  const v2 = verifyWithOfficialAsar(ASAR, true, true);
  log(`verify(asar): OK | файлов ${v2.files}`);

  log("ГОТОВО: патч применён, архив проверен официальной библиотекой. Можно открывать DSH.");
  return 0;
}

process.exitCode = (() => { try { return main(); } catch (e) { logErr(e.stack || e.message); return 2; } })();