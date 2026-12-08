#!/usr/bin/env python3
"""patch_dsh.py — локальный патч DSH app.asar (HMR runExclusiveDetached).
Спека: dsh-hmr/lib/index.js вставка runExclusiveDetached; dsh-plugin-manager/lib/index.js
hmr.runExclusive(apply) -> hmr.runExclusiveDetached(apply).
Формат asar (выведен по байтам оригинала):
  [0:4]=4  [4:8]=8+json_len+pad  [8:12]=4+json_len+pad  [12:16]=json_len
  [16:16+json_len]=json  pad=(4-json_len%4)%4  затем data.
Каждый шаг пишется в лог-файл рядом (patch-dsh.log) — диагностика без угадываний.
"""
import json, struct, hashlib, os, sys, shutil, time

ASAR = r"C:\Users\About\AppData\Local\Programs\DeepSeek Harness\resources\app.asar"
BAK = ASAR + ".bak-20261208"
TMP = ASAR + ".patch.tmp"
LOG = os.path.join(os.path.dirname(os.path.abspath(__file__)), "patch-dsh.log")

HMR = "dsh\\node_modules\\@deepseek-ai\\dsh-hmr\\lib\\index.js"
PM = "dsh\\node_modules\\@deepseek-ai\\dsh-plugin-manager\\lib\\index.js"

def log(*a):
    msg = " ".join(str(x) for x in a)
    line = f"[{time.strftime('%H:%M:%S')}] {msg}"
    print(line, flush=True)
    try:
        with open(LOG, "a", encoding="utf-8") as f:
            f.write(line + "\n")
    except Exception:
        pass

def verify_closed():
    try:
        h = os.open(ASAR, os.O_RDWR)
        os.close(h)
        return True
    except OSError as e:
        log("  locked:", e)
        return False

def parse(raw):
    json_len = struct.unpack("<I", raw[12:16])[0]
    data_start = 16 + json_len + ((4 - json_len % 4) % 4)
    header = json.loads(raw[16:16 + json_len].decode("utf-8"))
    return data_start, header

def walk(node, path=""):
    for name, child in node.items():
        p = path + "\\" + name if path else name
        if "files" in child:
            yield from walk(child["files"], p)
        else:
            yield p, child

def integrity(data):
    blocks = [hashlib.sha256(data[i:i + 4194304]).hexdigest()
              for i in range(0, len(data), 4194304)]
    return {"algorithm": "SHA256", "hash": hashlib.sha256(data).hexdigest(),
            "blockSize": 4194304, "blocks": blocks}

def patch_hmr(content):
    if "runExclusiveDetached" in content:
        log("hmr: уже запроплен")
        return content
    needle = "\n\t\trunReload(operation) {"
    insert = ("\n\t\trunExclusiveDetached(operation) {\n"
              "\t\t\treturn this.executing.exit(() => this.runExclusive(operation));\n"
              "\t\t}")
    idx = content.find(needle)
    if idx == -1:
        raise SystemExit("FAIL: маркер 'runReload' не найден в hmr")
    content = content[:idx] + insert + content[idx:]
    log("hmr: runExclusiveDetached вставлен (runReload @" + str(idx) + ")")
    return content

def patch_pm(content):
    old = "hmr.runExclusive(apply)"
    new = "hmr.runExclusiveDetached(apply)"
    if new in content:
        log("pm: уже запроплен")
        return content
    n = content.count(old)
    if n != 1:
        raise SystemExit(f"FAIL: pm содержит {n} вхождений '{old}' (ожидал 1)")
    content = content.replace(old, new, 1)
    log("pm: runExclusive(apply) -> runExclusiveDetached(apply)")
    return content

# ИСПРАВЛЕННАЯ ФУНКЦИЯ СБОРКИ
def build(raw):
    log("чтение заголовка asar...")
    data_start, header = parse(raw)
    out_parts = []
    pos = 0

    # Рекурсивная функция для обхода дерева и обновления данных
    def process_files(files_node, path=""):
        nonlocal pos
        for name, child in files_node.items():
            p = path + "\\" + name if path else name
            if "files" in child:
                process_files(child["files"], p)
            else:
                if child.get("unpacked"):
                    continue
                
                o, s = int(child["offset"]), int(child["size"])
                data = bytes(raw[data_start + o: data_start + o + s])
                
                if p == HMR:
                    data = patch_hmr(data.decode("utf-8", "replace")).encode("utf-8")
                elif p == PM:
                    data = patch_pm(data.decode("utf-8", "replace")).encode("utf-8")
                
                # Обновляем метаданные прямо в дереве
                child["offset"] = str(pos)
                child["size"] = len(data)
                child["integrity"] = integrity(data)
                out_parts.append(data)
                pos += len(data)

    # Запускаем обход
    process_files(header.get("files", {}))
    
    # Сохраняем ИСХОДНУЮ структуру дерева, а не плоский список
    new_json = json.dumps(header, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    pad = (4 - len(new_json) % 4) % 4
    json_pad = new_json + b"\x00" * pad
    header_body = struct.pack("<I", 4 + len(json_pad)) + struct.pack("<I", len(new_json)) + json_pad
    archive = struct.pack("<I", 4) + struct.pack("<I", len(header_body)) + header_body + b"".join(out_parts)
    
    log("новый архив собран:", len(archive), "байт")
    return archive

def verify(path):
    raw = open(path, "rb").read()
    data_start, header = parse(raw)
    n = sum(1 for _ in walk(header.get("files", {})))
    ok_hmr = ok_pm = False
    for p, c in walk(header.get("files", {})):
        if c.get("unpacked"):
            continue
        seg = bytes(raw[data_start + int(c["offset"]): data_start + int(c["offset"]) + int(c["size"])])
        if p == HMR and b"runExclusiveDetached" in seg:
            ok_hmr = True
        elif p == PM and b"runExclusiveDetached(apply)" in seg:
            ok_pm = True
    log("verify:", os.path.basename(path), "| файлов:", n, "| hmr:", ok_hmr, "| pm:", ok_pm)
    return ok_hmr and ok_pm

def main():
    log("=== patch_dsh.py start ===")
    log("проверка: DSH закрыт?")
    if not verify_closed():
        log("ОШИБКА: app.asar ЗАБЛОКИРОВАН — DeepSeek Harness ещё запущен.")
        return 1
    log("OK, файл свободен.")
    
    if not os.path.exists(BAK):
        log("создание бэкапа:", BAK)
        shutil.copy2(ASAR, BAK)
        log("бэкап создан")
    else:
        log("бэкап уже есть:", BAK)
        
    log("сборка патченого в temp...")
    patched = build(open(ASAR, "rb").read())
    
    log("запись temp:", TMP, f"({len(patched)} байт)")
    with open(TMP, "wb") as w:
        w.write(patched)
        
    log("верификация temp до swap...")
    if not verify(TMP):
        os.remove(TMP)
        log("FAIL: temp не прошёл верификацию — swap НЕ выполнен, aborted (rc=2)")
        return 2
        
    log("swap: temp -> app.asar")
    os.replace(TMP, ASAR)
    
    log("верификация после swap...")
    if not verify(ASAR):
        log("FAIL: верификация после swap не сошлась — возврат бэкапа")
        shutil.copy2(BAK, ASAR)
        return 3
        
    log("ГОТОВО: патч применён и проверен. Можно открывать DeepSeek Harness. (rc=0)")
    return 0

if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as e:
        log("ИСКЛЮЧЕНИЕ:", type(e).__name__, str(e))
        sys.exit(99)