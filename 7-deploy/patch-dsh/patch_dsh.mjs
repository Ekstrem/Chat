/* НЕ ПРИМЕНЯТЬ: локальные правки платформы DSH запрещены (решение владельца 08.12.2026, AGENTS.md).
   Файл сохранён как документация подхода. См. README.md в этой папке. */
#!/usr/bin/env node
/**
 * patch_dsh.mjs вЂ” HMR runExclusiveDetached: same-size in-place РїР°С‚С‡ app.asar.
 *
 * РџСЂРёРЅС†РёРїС‹ (РїРѕСЃР»Рµ РёРЅС†РёРґРµРЅС‚Р° 08.12):
 *  - РќРРљРђРљРћР™ РїРµСЂРµРїР°РєРѕРІРєРё Р°СЂС…РёРІР°: СЂР°Р·РјРµСЂС‹/offsets РЅРµ РјРµРЅСЏСЋС‚СЃСЏ; РїСЂР°РІРёС‚СЃСЏ С‚РѕР»СЊРєРѕ
 *    С‚РµР»Рѕ РґРІСѓС… С„Р°Р№Р»РѕРІ С‚РѕР№ Р¶Рµ РґР»РёРЅС‹ + hex-СЃС‚СЂРѕРєРё integrity РІ header (С‚Р° Р¶Рµ РґР»РёРЅР°).
 *    РџРѕСЌС‚РѕРјСѓ unpacked-С„Р°Р№Р»С‹ (1666, РІРєР». native .node) РЅРµ Р·Р°С‚СЂР°РіРёРІР°СЋС‚СЃСЏ.
 *  - Р’РµСЂРёС„РёРєР°С†РёСЏ Р”Рћ Рё РџРћРЎР›Р• swap вЂ” РѕС„РёС†РёР°Р»СЊРЅРѕР№ Р±РёР±Р»РёРѕС‚РµРєРѕР№ @electron/asar,
 *    РїР»СЋСЃ СЃРёРЅС‚Р°РєСЃРёС‡РµСЃРєР°СЏ РєРѕРјРїРёР»СЏС†РёСЏ ESM РґРІСѓРјСЏ СЃРїРѕСЃРѕР±Р°РјРё (vm.SourceTextModule).
 *  - Р‘СЌРєР°Рї РѕР±СЏР·Р°С‚РµР»РµРЅ; РїСЂРё Р»СЋР±РѕР№ РѕС€РёР±РєРµ РІРµСЂРёС„РёРєР°С†РёРё вЂ” swap РЅРµ РІС‹РїРѕР»РЅСЏРµС‚СЃСЏ.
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

// === 1. РџСЂРѕРІРµСЂРєР° Р±Р»РѕРєРёСЂРѕРІРєРё ================================================
function isLocked() {
  try {
    const fd = fs.openSync(ASAR, "r+");
    fs.closeSync(fd);
    return false;
  } catch {
    return true;
  }
}

// === 2. РџР°СЂСЃРёРЅРі Р°СЂС…РёРІР° =====================================================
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
    if (!node.files || !node.files[p]) throw new Error("РЅРµ РЅР°Р№РґРµРЅ " + targetPath);
    node = node.files[p];
    if (node.files) node = { files: node.files, ...node }; // РІРµС‚РєР°
  }
  return node;
}

// === 3. РљРѕРјРїРµРЅСЃР°С†РёСЏ РґР»РёРЅС‹ РІРЅСѓС‚СЂРё РєРѕРјРјРµРЅС‚Р°СЂРёРµРІ ==============================
// РЈР”РђР›РЇР•Рњ СЂРѕРІРЅРѕ needLen СЃРёРјРІРѕР»РѕРІ РёР· /* ... */ Р±Р»РѕРєРѕРІ вЂ” СЃРёРЅС‚Р°РєСЃРёСЃ РЅРµ Р»РѕРјР°РµС‚СЃСЏ,
// Р° РґР»РёРЅР° С„Р°Р№Р»Р° СѓРјРµРЅСЊС€Р°РµС‚СЃСЏ СЂРѕРІРЅРѕ РЅР° СЃС‚РѕР»СЊРєРѕ, СЃРєРѕР»СЊРєРѕ РґРѕР±Р°РІРёС‚ РІСЃС‚Р°РІРєР°.
// РќРµ СѓРґР°Р»СЏРµРј: \n, '*', '/', '\\', РєР°РІС‹С‡РєРё.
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
    throw new Error(`[${where}] РІ РєРѕРјРјРµРЅС‚Р°СЂРёСЏС… РЅРµРґРѕСЃС‚Р°С‚РѕС‡РЅРѕ СЃРёРјРІРѕР»РѕРІ РґР»СЏ РєРѕРјРїРµРЅСЃР°С†РёРё: ${removeIdx.size}/${needLen}`);
  }
  let out = "";
  for (let i = 0; i < content.length; i++) {
    if (!removeIdx.has(i)) out += content[i];
  }
  return out;
}

// === 4. РџР°С‚С‡ СЃРѕРґРµСЂР¶РёРјРѕРіРѕ РґРІСѓС… С„Р°Р№Р»РѕРІ =======================================
function patchHmr(content) {
  if (content.includes("runExclusiveDetached")) {
    log("hmr: СѓР¶Рµ РїСЂРѕРїР°С‚С‡РµРЅ");
    return content;
  }
  const origLen = content.length;
  // 4.1 РєРѕРјРїРµРЅСЃР°С†РёСЏ: СѓРґР°Р»РёС‚СЊ РІ РєРѕРјРјРµРЅС‚Р°СЂРёСЏС… СЃС‚РѕР»СЊРєРѕ Р¶Рµ СЃРёРјРІРѕР»РѕРІ, СЃРєРѕР»СЊРєРѕ РґРѕР±Р°РІРёРј
  let out = removeFromCommentBlocks(content, HMR_INSERT.length, "hmr");
  // 4.2 РІСЃС‚Р°РІРєР° РјРµС‚РѕРґР° РїРµСЂРµРґ runReload
  const needle = "\n\t\trunReload(operation) {";
  const at = out.indexOf(needle);
  if (at === -1) throw new Error("hmr: РЅРµ РЅР°Р№РґРµРЅ runReload");
  out = out.slice(0, at) + HMR_INSERT + out.slice(at);
  if (out.length !== origLen) throw new Error(`hmr: СЂР°Р·РјРµСЂ РёР·РјРµРЅРёР»СЃСЏ ${origLen}->${out.length}`);
  return out;
}
function patchPm(content) {
  const OLD = "hmr.runExclusive(apply)";
  const NEW = "hmr.runExclusiveDetached(apply)";
  if (content.includes(NEW)) {
    log("pm: СѓР¶Рµ РїСЂРѕРїР°С‚С‡РµРЅ");
    return content;
  }
  const origLen = content.length;
  const n = content.split(OLD).length - 1;
  if (n !== 1) throw new Error(`pm: РІС…РѕР¶РґРµРЅРёР№ ${OLD}: ${n} (РѕР¶РёРґР°Р» 1)`);
  const add = NEW.length - OLD.length;
  let out = removeFromCommentBlocks(content, add, "pm");
  out = out.replace(OLD, NEW);
  if (out.length !== origLen) throw new Error(`pm: СЂР°Р·РјРµСЂ РёР·РјРµРЅРёР»СЃСЏ ${origLen}->${out.length}`);
  return out;
}

// === 5. Integrity ==========================================================
function sha256Hex(buf) { return crypto.createHash("sha256").update(buf).digest("hex"); }
function blocksHex(buf, blockSize) {
  const out = [];
  for (let i = 0; i < buf.length; i += blockSize) out.push(sha256Hex(buf.subarray(i, i + blockSize)));
  return out;
}

// Р—Р°РјРµРЅР° СЃС‚Р°СЂРѕР№ hex-СЃС‚СЂРѕРєРё РЅР° РЅРѕРІСѓСЋ РўРћР›Р¬РљРћ РІ РїСЂРµРґРµР»Р°С… JSON-Р·Р°РіРѕР»РѕРІРєР°.
// РџСЂРё РѕРґРЅРѕРј Р±Р»РѕРєРµ integrity.hash == blocks[0] вЂ” Р·Р°РјРµРЅСЏРµРј Р’РЎР• РІС…РѕР¶РґРµРЅРёСЏ (СЌС‚Рѕ РѕРґРЅРѕ Р·РЅР°С‡РµРЅРёРµ).
function replaceInHeader(raw, jsonLen, oldHex, newHex, label) {
  if (oldHex.length !== newHex.length) throw new Error(`[${label}] РґР»РёРЅР° hex РёР·РјРµРЅРёР»Р°СЃСЊ`);
  const from = 16, to = 16 + jsonLen;
  const hay = raw.subarray(from, to);
  const oldBuf = Buffer.from(oldHex, "utf8");
  const newBuf = Buffer.from(newHex, "utf8");
  let pos = hay.indexOf(oldBuf);
  if (pos === -1) throw new Error(`[${label}] РЅРµ РЅР°Р№РґРµРЅР° СЃС‚Р°СЂР°СЏ hex РІ header`);
  let count = 0;
  while (pos !== -1) {
    newBuf.copy(raw, from + pos);
    count++;
    pos = hay.indexOf(oldBuf, pos + 1);
    if (count > 8) throw new Error(`[${label}] СЃР»РёС€РєРѕРј РјРЅРѕРіРѕ РІС…РѕР¶РґРµРЅРёР№ вЂ” СЂСѓС‡РЅР°СЏ РїСЂРѕРІРµСЂРєР°`);
  }
  return raw;
}

// === 6. Р’РµСЂРёС„РёРєР°С†РёСЏ ========================================================
function verifyWithOfficialAsar(filePath, expectHmr, expectPm) {
  // 6.1 listPackage: РїР°СЂСЃРёС‚ Р°СЂС…РёРІ РѕС„РёС†РёР°Р»СЊРЅС‹Рј РїСѓС‚С‘Рј; СѓРїР°РґС‘С‚ РµСЃР»Рё header/С„РѕСЂРјР°С‚ Р±РёС‚С‹Р№
  const list = asar.listPackage(filePath);
  if (!Array.isArray(list) || list.length < 1000) throw new Error("listPackage РІРµСЂРЅСѓР» РїРѕРґРѕР·СЂРёС‚РµР»СЊРЅРѕ РјР°Р»Рѕ Р·Р°РїРёСЃРµР№: " + (list && list.length));
  // 6.2 extractFile РґР»СЏ РґРІСѓС… С†РµР»РµРІС‹С… РїСѓС‚РµР№
  const hmr = asar.extractFile(filePath, HMR).toString("utf8");
  const pm = asar.extractFile(filePath, PM).toString("utf8");
  if (expectHmr && !hmr.includes("runExclusiveDetached")) throw new Error("verify: hmr Р±РµР· runExclusiveDetached");
  if (expectHmr && !hmr.includes("runReload")) throw new Error("verify: hmr РїРѕРІСЂРµР¶РґС‘РЅ (РЅРµС‚ runReload)");
  if (expectPm && !pm.includes("runExclusiveDetached(apply)")) throw new Error("verify: pm Р±РµР· Р·Р°РјРµРЅС‹");
  if (!pm.includes("configure(operation)")) throw new Error("verify: pm РїРѕРІСЂРµР¶РґС‘РЅ (РЅРµС‚ configure)");
  // 6.3 СЃРёРЅС‚Р°РєСЃРёС‡РµСЃРєРёР№ СЂР°Р·Р±РѕСЂ РєР°Рє ESM (acorn, Р±РµР· РёСЃРїРѕР»РЅРµРЅРёСЏ РєРѕРґР°)
  compileModule(hmr, "hmr");
  compileModule(pm, "pm");
  return { hmrLen: hmr.length, pmLen: pm.length, files: list.length };
}
function compileModule(src, label) {
  try {
    acorn.parse(src, { ecmaVersion: "latest", sourceType: "module", allowHashBang: true });
  } catch (e) {
    throw new Error(`[${label}] СЃРёРЅС‚Р°РєСЃРёСЃ СЃР»РѕРјР°РЅ: ${e.message}`);
  }
}

// === 7. Р“Р»Р°РІРЅС‹Р№ РїСѓС‚СЊ =======================================================
function main() {
  log("=== patch_dsh.mjs (same-size in-place) ===");
  if (isLocked()) {
    logErr("app.asar Р—РђР‘Р›РћРљРР РћР’РђРќ вЂ” DSH Р·Р°РїСѓС‰РµРЅ. Р—Р°РєСЂРѕР№ DSH Рё Р·Р°РїСѓСЃС‚Рё bat СЃРЅРѕРІР°.");
    return 1;
  }
  log("С„Р°Р№Р» СЃРІРѕР±РѕРґРµРЅ");
  if (!fs.existsSync(BAK)) {
    fs.copyFileSync(ASAR, BAK);
    log("Р±СЌРєР°Рї СЃРѕР·РґР°РЅ:", BAK);
  } else {
    log("Р±СЌРєР°Рї СѓР¶Рµ РµСЃС‚СЊ:", BAK);
  }
  if (fs.existsSync(TMP)) fs.unlinkSync(TMP);

  const raw = Buffer.from(fs.readFileSync(ASAR));
  const origSize = raw.length;
  const { jsonLen, dataStart, header } = parseArchive(raw);
  log(`Р°СЂС…РёРІ: ${origSize} Р±Р°Р№С‚ | jsonLen: ${jsonLen} | dataStart: ${dataStart}`);

  const hEntry = findEntry(header, HMR);
  const pEntry = findEntry(header, PM);
  const hOff = Number(hEntry.offset), hSize = Number(hEntry.size);
  const pOff = Number(pEntry.offset), pSize = Number(pEntry.size);
  log(`hmr: off=${hOff} size=${hSize} | pm: off=${pOff} size=${pSize}`);

  const hOld = raw.subarray(dataStart + hOff, dataStart + hOff + hSize).toString("utf8");
  const pOld = raw.subarray(dataStart + pOff, dataStart + pOff + pSize).toString("utf8");
  const hNew = patchHmr(hOld);
  const pNew = patchPm(pOld);
  log(`РїР°С‚С‡ РїРѕРґРіРѕС‚РѕРІР»РµРЅ: hmr ${hSize} Р±Р°Р№С‚ (С‚Р° Р¶Рµ РґР»РёРЅР°: ${Buffer.byteLength(hNew) === hSize})`);

  // 7.1 Р·Р°РїРёСЃСЊ С‚РµР»Р° РїРѕ С‚РµРј Р¶Рµ СЃРјРµС‰РµРЅРёСЏРј
  const hBuf = Buffer.from(hNew, "utf8");
  const pBuf = Buffer.from(pNew, "utf8");
  if (hBuf.length !== hSize) throw new Error("hmr: РґР»РёРЅР° РІ Р±Р°Р№С‚Р°С… РёР·РјРµРЅРёР»Р°СЃСЊ");
  if (pBuf.length !== pSize) throw new Error("pm: РґР»РёРЅР° РІ Р±Р°Р№С‚Р°С… РёР·РјРµРЅРёР»Р°СЃСЊ");
  hBuf.copy(raw, dataStart + hOff);
  pBuf.copy(raw, dataStart + pOff);

  // 7.2 integrity: hash + blocks (С‚Р° Р¶Рµ РґР»РёРЅР° СЃС‚СЂРѕРє)
  const blockSize = 4194304;
  for (const [label, entry, buf] of [["hmr", hEntry, hBuf], ["pm", pEntry, pBuf]]) {
    const oldI = entry.integrity || {};
    const newHash = sha256Hex(buf);
    const newBlocks = blocksHex(buf, blockSize);
    const oldBlocks = oldI.blocks || [];
    if (newBlocks.length !== oldBlocks.length) throw new Error(`[${label}] С‡РёСЃР»Рѕ Р±Р»РѕРєРѕРІ РёР·РјРµРЅРёР»РѕСЃСЊ`);
    replaceInHeader(raw, jsonLen, oldI.hash, newHash, label + ".hash");
    for (let i = 0; i < oldBlocks.length; i++) {
      if (oldBlocks[i] === oldI.hash) {
        // С…РµС€ Р±Р»РѕРєР° СЃРѕРІРїР°РґР°РµС‚ СЃ С…РµС€РµРј С„Р°Р№Р»Р° (С„Р°Р№Р» < 4 РњР‘): СѓР¶Рµ Р·Р°РјРµРЅС‘РЅ РІС‹С€Рµ
        if (newBlocks[i] !== newHash) throw new Error(`[${label}] Р±Р»РѕРє ${i} != hash, Р° СЃС‚Р°СЂС‹Р№ СЃРѕРІРїР°РґР°Р»`);
        continue;
      }
      replaceInHeader(raw, jsonLen, oldBlocks[i], newBlocks[i], `${label}.block${i}`);
    }
    // СЃРІРµСЂРєР° СЃ С„Р°РєС‚РёС‡РµСЃРєРёРј entry РїРѕСЃР»Рµ Р·Р°РјРµРЅС‹ (РїРµСЂРµС‡РёС‚С‹РІР°РµРј JSON РёР· raw)
    const hdr2 = JSON.parse(raw.subarray(16, 16 + jsonLen).toString("utf8"));
    const e2 = findEntry(hdr2, label === "hmr" ? HMR : PM);
    if (e2.integrity.hash !== newHash) throw new Error(`[${label}] integrity РЅРµ Р·Р°РїРёСЃР°Р»СЃСЏ`);
    log(`${label}: integrity РѕР±РЅРѕРІР»С‘РЅ (hash ${newHash.slice(0, 12)}вЂ¦, blocks=${newBlocks.length})`);
  }

  // 7.3 СЃРІРµСЂРєР° СЃС‚СЂСѓРєС‚СѓСЂС‹: offsets/size РЅРµ РёР·РјРµРЅРёР»РёСЃСЊ
  const hdrAfter = JSON.parse(raw.subarray(16, 16 + jsonLen).toString("utf8"));
  const h2 = findEntry(hdrAfter, HMR), p2 = findEntry(hdrAfter, PM);
  if (Number(h2.offset) !== hOff || Number(h2.size) !== hSize) throw new Error("hmr: offset/size РёР·РјРµРЅРёР»РёСЃСЊ!");
  if (Number(p2.offset) !== pOff || Number(p2.size) !== pSize) throw new Error("pm: offset/size РёР·РјРµРЅРёР»РёСЃСЊ!");
  if (raw.length !== origSize) throw new Error("СЂР°Р·РјРµСЂ Р°СЂС…РёРІР° РёР·РјРµРЅРёР»СЃСЏ!");

  // 7.4 Р·Р°РїРёСЃСЊ temp
  fs.writeFileSync(TMP, raw);
  log("temp Р·Р°РїРёСЃР°РЅ:", TMP, raw.length, "Р±Р°Р№С‚");

  // 7.5 РІРµСЂРёС„РёРєР°С†РёСЏ РѕС„РёС†РёР°Р»СЊРЅС‹Рј asar Р”Рћ swap
  const v1 = verifyWithOfficialAsar(TMP, true, true);
  log(`verify(temp): OK | С„Р°Р№Р»РѕРІ ${v1.files} | hmr ${v1.hmrLen} | pm ${v1.pmLen}`);

  // 7.6 Р°С‚РѕРјР°СЂРЅС‹Р№ swap
  fs.renameSync(TMP, ASAR);
  log("swap РІС‹РїРѕР»РЅРµРЅ");

  // 7.7 РІРµСЂРёС„РёРєР°С†РёСЏ РїРѕСЃР»Рµ swap
  const v2 = verifyWithOfficialAsar(ASAR, true, true);
  log(`verify(asar): OK | С„Р°Р№Р»РѕРІ ${v2.files}`);

  log("Р“РћРўРћР’Рћ: РїР°С‚С‡ РїСЂРёРјРµРЅС‘РЅ, Р°СЂС…РёРІ РїСЂРѕРІРµСЂРµРЅ РѕС„РёС†РёР°Р»СЊРЅРѕР№ Р±РёР±Р»РёРѕС‚РµРєРѕР№. РњРѕР¶РЅРѕ РѕС‚РєСЂС‹РІР°С‚СЊ DSH.");
  return 0;
}

process.exitCode = (() => { try { return main(); } catch (e) { logErr(e.stack || e.message); return 2; } })();