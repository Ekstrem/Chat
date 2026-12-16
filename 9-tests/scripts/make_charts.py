#!/usr/bin/env python3
"""Графики сравнения .NET, Rust и Go по отчётам и сырым данным в 9-tests.
Pillow (matplotlib в окружении нет): рендер в 2x + LANCZOS = сглаживание.
Запуск: python 9-tests/scripts/make_charts.py  ->  9-tests/charts/*.png
"""
import json
import math
import os
from pathlib import Path
from statistics import median
from PIL import Image, ImageDraw, ImageFont

S = 2  # суперсэмплинг
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.normpath(os.path.join(HERE, "..", "charts"))
FONT_R = "C:/Windows/Fonts/segoeui.ttf"
FONT_B = "C:/Windows/Fonts/segoeuib.ttf"

BG = (255, 255, 255)
PANEL = (248, 250, 252)
BORDER = (226, 232, 240)
TEXT = (15, 23, 42)
MUTED = (100, 116, 139)
GRID = (226, 232, 240)

C_NET = (99, 102, 241)      # indigo
C_SINGLE = (245, 158, 11)   # amber
C_BCQRS = (16, 185, 129)    # emerald
C_CQRS = (139, 92, 246)     # violet
C_GO = (220, 65, 87)       # rose
C_HTTP = (14, 165, 233)     # sky

NAMES = [".NET", "Rust Single", "Rust Budget CQRS", "Rust CQRS split"]
COLORS = [C_NET, C_SINGLE, C_BCQRS, C_CQRS]

# --- данные -----------------------------------------------------------------
CONC = [1, 2, 4, 8, 16, 32]

PER_LEVEL = {
    "write": {
        ".NET": [46.1, 40.4, 33.1, 39.1, 39.1, 37.4],
        "Rust Single": [132.2, 171.3, 268.0, 321.6, 297.1, 312.4],
        "Rust Budget CQRS": [154.3, 230.8, 349.0, 334.6, 346.8, 346.3],
        "Rust CQRS split": [136.1, 153.5, 240.8, 239.4, 250.4, 229.7],
    },
    "read": {
        ".NET": [86.8, 239.9, 215.9, 159.2, 190.0, 232.0],
        "Rust Single": [513.9, 1266.3, 1471.7, 1434.3, 1438.1, 1343.4],
        "Rust Budget CQRS": [564.0, 1263.1, 1382.3, 1332.0, 1302.8, 1159.2],
        "Rust CQRS split": [584.3, 1243.8, 1247.6, 1245.8, 1026.2, 1009.2],
    },
    "mixed": {
        ".NET": [29.6, 56.2, 68.5, 57.4, 54.7, 56.3],
        "Rust Single": [262.0, 497.5, 669.0, 646.8, 607.5, 547.1],
        "Rust Budget CQRS": [234.6, 389.2, 379.1, 371.0, 503.4, 516.7],
        "Rust CQRS split": [231.5, 382.9, 320.4, 289.9, 423.9, 486.8],
    },
}

# Видимость send->inbox (медианы 3 повторов, полное окно, 20 msg/s x 30 c)
VIS = [
    (".NET", 189.8, 299.4, 359.1, C_NET),
    ("Rust Single", 149.9, 256.7, 282.8, C_SINGLE),
    ("Rust Budget CQRS", 106.4, 178.2, 205.5, C_BCQRS),
    ("Rust CQRS split (inbox)", 104.4, 185.8, 209.4, C_CQRS),
    ("Rust CQRS split (реплика)", 72.8, 126.0, 138.8, (196, 181, 253)),
]
HTTP_P50 = {".NET": 18.1, "Rust Single": 8.8, "Rust Budget CQRS": 7.8,
            "Rust CQRS split (inbox)": 7.7, "Rust CQRS split (реплика)": 7.7}

# Масштабирование CPU сервиса (БД 1 CPU)
CPU_X = [0.5, 1.0, 2.0, 4.0]
SCALE = {
    "write": {".NET": [46.1, 91.4, 175.9, 174.0], "Rust Single": [321.6, 371.4, 491.9, 517.7]},
    "read": {".NET": [239.9, 495.9, 870.8, 1440.1], "Rust Single": [1471.7, 2279.1, 2280.4, 2294.8]},
}


def add_go_results():
    raw = Path(HERE).parent / "loadtest-go"
    name = "Go Budget CQRS"
    stages = [json.loads(line) for line in (raw / "throughput.jsonl").read_text(encoding="utf-8").splitlines()]
    for mode, series in PER_LEVEL.items():
        rows = [r for r in stages if r.get("mode") == mode and "concurrency" in r]
        if [r["concurrency"] for r in rows] != CONC:
            raise ValueError(f"Incomplete Go throughput series: {mode}")
        series[name] = [r["rps"] for r in rows]
    summaries = [json.loads((raw / f"visibility-r{i}.json").read_text(encoding="utf-8"))["summary"]
                 for i in range(1, 4)]
    VIS.insert(3, (name, *(median(r[f"vis_p{p}_ms"] for r in summaries) for p in (50, 95, 99)), C_GO))
    HTTP_P50[name] = median(r["http_p50_ms"] for r in summaries)
    NAMES.insert(3, name)
    COLORS.insert(3, C_GO)


# --- helpers ----------------------------------------------------------------
def font(size, bold=False, scale=S):
    return ImageFont.truetype(FONT_B if bold else FONT_R, int(round(size * scale)))


def canvas(w, h):
    img = Image.new("RGB", (w * S, h * S), BG)
    return img, ImageDraw.Draw(img)


def done(img, name):
    img = img.resize((img.width // S, img.height // S), Image.LANCZOS)
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, name)
    img.save(path, optimize=True)
    print("saved", path)


def mix(c1, c2, t):
    return tuple(int(round(c1[i] + (c2[i] - c1[i]) * t)) for i in range(3))


def dash_line(d, x1, y1, x2, y2, color, width=1, dash=5, gap=5):
    length = math.hypot(x2 - x1, y2 - y1)
    for start in range(0, math.ceil(length), dash + gap):
        end = min(start + dash, length)
        d.line([((x1 + (x2 - x1) * v / length) * S, (y1 + (y2 - y1) * v / length) * S)
                for v in (start, end)], fill=color, width=max(1, int(width * S)))


def fmt(v):
    try:
        f = float(v)
    except Exception:
        return str(v)
    if abs(f - round(f)) < 1e-9:
        return f"{int(round(f)):,}".replace(",", "\u00a0")
    return f"{f:,.1f}".replace(",", "\u00a0")


def title(d, text, sub=None, x=64, y=44, size=34):
    d.text((x * S, y * S), text, font=font(size, True), fill=TEXT, anchor="la")
    if sub:
        d.text((x * S, (y + size + 16) * S), sub, font=font(17), fill=MUTED, anchor="la")


def legend(d, items, y, x=None, W=1600, size=15):
    # items: (color, label) — кружок + текст, горизонтально по центру
    fs = font(size)
    widths = []
    for color, label in items:
        widths.append(20 + 8 + d.textlength(label, font=fs) / S)
    total = sum(widths) + 30 * (len(items) - 1)
    cx = x if x is not None else (W - total) / 2
    for (color, label), w in zip(items, widths):
        cy = y
        d.ellipse([cx * S, (cy - 7) * S, (cx + 14) * S, (cy + 7) * S], fill=color)
        d.text(((cx + 22) * S, cy * S), label, font=fs, fill=TEXT, anchor="lm")
        cx += w + 30


def panel(d, x0, y0, x1, y1, title_text, sub_text=None):
    d.rounded_rectangle([x0 * S, y0 * S, x1 * S, y1 * S], radius=18 * S, fill=PANEL, outline=BORDER, width=S)
    d.text(((x0 + 22) * S, (y0 + 16) * S), title_text, font=font(21, True), fill=TEXT, anchor="la")
    if sub_text:
        d.text(((x0 + 22) * S, (y0 + 48) * S), sub_text, font=font(14), fill=MUTED, anchor="la")


def y_grid(d, ax_x, right_x, top, bottom, vmax, ticks=4):
    for i in range(ticks + 1):
        v = vmax * i / ticks
        y = bottom - (bottom - top) * i / ticks
        if i == 0:
            d.line([(ax_x * S, y * S), (right_x * S, y * S)], fill=(203, 213, 225), width=S)
        else:
            dash_line(d, ax_x, y, right_x, y, GRID, 1, 4, 5)
        d.text(((ax_x - 8) * S, y * S), fmt(v), font=font(12), fill=MUTED, anchor="rm")
    return vmax


def bars(d, ax_x, right_x, top, bottom, values, colors, max_val, labels=None, val_size=14):
    n = len(values)
    slot = (right_x - ax_x) / n
    bw = slot * 0.56
    for i, (v, c) in enumerate(zip(values, colors)):
        cx = ax_x + slot * (i + 0.5)
        bh = (bottom - top) * (v / max_val)
        y = bottom - bh
        d.rounded_rectangle([(cx - bw / 2) * S, y * S, (cx + bw / 2) * S, bottom * S], radius=6 * S, fill=c)
        d.text((cx * S, (y - 7) * S), fmt(v), font=font(val_size, True), fill=TEXT, anchor="mb")
        if labels:
            d.text((cx * S, (bottom + 10) * S), labels[i], font=font(12), fill=MUTED, anchor="ma")


def panel_axes(x0, y0, x1, y1, pad_l=64, pad_b=52, pad_t=84):
    return x0 + pad_l, x1 - 14, y0 + pad_t, y1 - pad_b  # ax_x, right_x, top, bottom


def nice_max(v):
    if v <= 0:
        return 1
    exp = math.floor(math.log10(v))
    base = v / (10 ** exp)
    for b in (1, 1.2, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10):
        if base <= b:
            return b * (10 ** exp)
    return 10 ** (exp + 1)


# --- 1. пики ----------------------------------------------------------------
def chart_peaks():
    W, H = 1600, 860
    img, d = canvas(W, H)
    title(d, "Пиковая пропускная способность: .NET, Rust и Go",
          "Сервис 0.5 CPU, PostgreSQL 1 CPU · исключение: Rust CQRS split — 2 сервиса и 3 экземпляра PostgreSQL по 0.5 CPU")
    specs = [
        ("write", "Запись (send), msg/s", 400),
        ("read", "Чтение (recent), rps", 1600),
        ("mixed", "Смесь 50/50, rps", 750),
    ]
    gap = 28
    pw = (W - 128 - 2 * gap) / 3
    for idx, (key, ttl, ymax) in enumerate(specs):
        x0 = 64 + idx * (pw + gap)
        x1 = x0 + pw
        y0, y1 = 150, 760
        ratio = max(PER_LEVEL[key]["Go Budget CQRS"]) / max(PER_LEVEL[key][".NET"])
        panel(d, x0, y0, x1, y1, ttl, f"Go Budget CQRS к .NET: ×{ratio:.1f}")
        axx, rx, top, bottom = panel_axes(x0, y0, x1, y1)
        vals = [max(PER_LEVEL[key][n]) for n in NAMES]
        ym = nice_max(max(ymax, max(vals) * 1.07))
        y_grid(d, axx, rx, top, bottom, ym)
        bars(d, axx, rx, top, bottom, vals, COLORS, ym,
             labels=[".NET", "Rust Single", "Rust BCQRS", "Go BCQRS", "Rust CQRS"])
    legend(d, [(c, n) for c, n in zip(COLORS, NAMES)], y=810, W=W, size=16)
    done(img, "01-throughput-peaks.png")


# --- 2. кривые по конкуренции -----------------------------------------------
def chart_concurrency():
    W, H = 1600, 900
    img, d = canvas(W, H)
    title(d, "Пропускная способность по числу соединений",
          "Уровни 1→32, по 15 с · сервис 0.5 CPU / PostgreSQL 1 CPU, кроме Rust CQRS split (лимиты указаны в отчёте)")
    specs = [
        ("write", "Запись (send), msg/s", 420),
        ("read", "Чтение (recent), rps", 1600),
        ("mixed", "Смесь 50/50, rps", 750),
    ]
    gap = 28
    pw = (W - 128 - 2 * gap) / 3
    for idx, (key, ttl, ymax) in enumerate(specs):
        x0 = 64 + idx * (pw + gap)
        x1 = x0 + pw
        y0, y1 = 150, 780
        panel(d, x0, y0, x1, y1, ttl)
        axx, rx, top, bottom = panel_axes(x0, y0, x1, y1)
        ym = nice_max(max(ymax, max(map(max, PER_LEVEL[key].values())) * 1.07))
        y_grid(d, axx, rx, top, bottom, ym)
        n = len(CONC)
        for i, xv in enumerate(CONC):
            cx = axx + (rx - axx) * i / (n - 1)
            d.line([(cx * S, (bottom - 6) * S), (cx * S, (bottom + 4) * S)], fill=(148, 163, 184), width=S)
            d.text((cx * S, (bottom + 10) * S), str(xv), font=font(12), fill=MUTED, anchor="ma")
        d.text(((axx + rx) / 2 * S, (bottom + 34) * S), "соединений", font=font(12), fill=MUTED, anchor="ma")
        for si, name in enumerate(NAMES):
            color = COLORS[si]
            series = PER_LEVEL[key][name]
            pts = []
            for i, v in enumerate(series):
                cx = axx + (rx - axx) * i / (n - 1)
                cy = bottom - (bottom - top) * (v / ym)
                pts.append((cx, cy))
            d.line([(x * S, y * S) for x, y in pts], fill=color, width=int(2.6 * S), joint="curve")
            for (x, y), v in zip(pts, series):
                r = 4.6
                d.ellipse([(x - r) * S, (y - r) * S, (x + r) * S, (y + r) * S], fill=BG, outline=color, width=int(2.2 * S))
    legend(d, [(c, n) for c, n in zip(COLORS, NAMES)], y=845, W=W, size=15)
    done(img, "02-throughput-vs-concurrency.png")


# --- 3. видимость -----------------------------------------------------------
def chart_visibility():
    W, H = 1400, 780
    img, d = canvas(W, H)
    title(d, "Видимость сообщения адресату: send → первое появление ID",
          "Цель 20 msg/s × 30 с · 3 повтора · дедлайн 30 с · опрос inbox с паузой 100 мс · доля наблюдений — в отчёте")
    x0, y0, x1, y1 = 64, 150, W - 64, 660
    panel(d, x0, y0, x1, y1, "Send → видимость (медианы 3 повторов), мс", "Inbox тестового получателя; последняя группа — recent на реплике, не inbox")
    axx, rx, top, bottom = panel_axes(x0, y0, x1, y1, pad_b=64, pad_t=96)
    ymax = nice_max(max(400, max(row[3] for row in VIS) * 1.07))
    y_grid(d, axx, rx, top, bottom, ymax)
    groups = VIS
    # percentile series (p50, p95, p99) — 3 бара на группу, оттенки цвета группы
    n = len(groups)
    slot = (rx - axx) / n
    bw = slot * 0.2
    shades = [1.0, 0.62, 0.34]  # к белому: p50 тёмный, p95, p99 светлее
    for gi, (name, p50, p95, p99, color) in enumerate(groups):
        gx = axx + slot * (gi + 0.5)
        vals = [p50, p95, p99]
        for pi, v in enumerate(vals):
            c = mix(color, BG, 1 - shades[pi])
            bx = gx + (pi - 1) * bw * 1.08
            bh = (bottom - top) * (v / ymax)
            yy = bottom - bh
            d.rounded_rectangle([(bx - bw / 2) * S, yy * S, (bx + bw / 2) * S, bottom * S], radius=5 * S, fill=c)
            d.text((bx * S, (yy - 6) * S), str(int(round(v))), font=font(12, True), fill=TEXT, anchor="mb")
        # x label
        lines = name.split(" (")
        if len(lines) == 2:
            d.text((gx * S, (bottom + 10) * S), lines[0], font=font(13, True), fill=TEXT, anchor="ma")
            d.text((gx * S, (bottom + 28) * S), "(" + lines[1], font=font(12), fill=MUTED, anchor="ma")
        else:
            d.text((gx * S, (bottom + 10) * S), name, font=font(13, True), fill=TEXT, anchor="ma")
    # легенда перцентилей
    lx = W - 64 - 300
    for i, (lab, shade) in enumerate([("p50", 1.0), ("p95", 0.62), ("p99", 0.34)]):
        c = mix(C_NET, BG, 1 - shade)
        d.rounded_rectangle([(lx + i * 100) * S, (y0 + 20) * S, (lx + i * 100 + 16) * S, (y0 + 36) * S], radius=4 * S, fill=c)
        d.text(((lx + i * 100 + 22) * S, (y0 + 28) * S), lab, font=font(14), fill=TEXT, anchor="lm")
    done(img, "03-visibility.png")


# --- 4. HTTP vs видимость ---------------------------------------------------
def chart_http_vs_vis():
    W, H = 1200, 740
    img, d = canvas(W, H)
    title(d, "HTTP-ответ ≠ доставка: p50, мс",
          "Send → подтверждение HTTP и send → первое наблюдение ID (inbox или recent на реплике)")
    rows = VIS
    x0, y0, x1, y1 = 64, 150, W - 64, 620
    panel(d, x0, y0, x1, y1, "Где заканчивается HTTP и начинается видимость",
          "Заданный поток 20 msg/s; в одном повторе .NET фактически 16 msg/s")
    axx = 390
    rx = x1 - 80
    top = y0 + 96
    bottom = y1 - 40
    vmax = nice_max(max(200, max(row[1] for row in rows) * 1.15, max(HTTP_P50.values()) * 1.15))
    # вертикальные gridlines
    for i in range(6):
        v = vmax * i / 5
        x = axx + (rx - axx) * v / vmax
        dash_line(d, x, top, x, bottom, GRID, 1, 4, 5)
        d.text((x * S, (bottom + 10) * S), fmt(v), font=font(12), fill=MUTED, anchor="ma")
    d.text(((axx + rx) / 2 * S, (bottom + 34) * S), "мс", font=font(12), fill=MUTED, anchor="ma")
    n = len(rows)
    slot = (bottom - top) / n
    barh = 16
    for i, (name, p50, p95, p99, color) in enumerate(rows):
        cy = top + slot * (i + 0.5)
        hv = HTTP_P50.get(name, 0)
        for k, (v, c) in enumerate([(hv, C_HTTP), (p50, color)]):
            by = cy + k * (barh + 2) - barh
            bw = (rx - axx) * v / vmax
            d.rounded_rectangle([axx * S, by * S, (axx + bw) * S, (by + barh) * S], radius=4 * S, fill=c)
            d.text(((axx + bw + 8) * S, (by + barh / 2) * S), fmt(v), font=font(12, True), fill=TEXT, anchor="lm")
        d.text(((axx - 14) * S, (cy - 2) * S), name, font=font(13, True), fill=TEXT, anchor="rm")
    # легенда внизу: HTTP — голубой; видимость — цвет конфигурации
    ly = 690
    cx = 64
    d.ellipse([cx * S, (ly - 7) * S, (cx + 14) * S, (ly + 7) * S], fill=C_HTTP)
    d.text(((cx + 22) * S, ly * S), "HTTP ack", font=font(15), fill=TEXT, anchor="lm")
    cx += 150
    d.text((cx * S, ly * S), "видимость ID — цвет конфигурации (светлый — recent на реплике)",
           font=font(15), fill=MUTED, anchor="lm")
    done(img, "04-http-vs-visibility.png")


# --- 5. масштабирование CPU -------------------------------------------------
def chart_scaling():
    W, H = 1400, 740
    img, d = canvas(W, H)
    title(d, "Масштабирование по CPU сервиса: .NET vs Rust Single",
          "БД 1 CPU (общая для обоих) · write/read — пики по уровням · 0 ошибок · потолок у обоих — Postgres")
    specs = [("write", "Запись (send), msg/s", 600), ("read", "Чтение (recent), rps", 2600)]
    gap = 28
    pw = (W - 128 - gap) / 2
    for idx, (key, ttl, ymax) in enumerate(specs):
        x0 = 64 + idx * (pw + gap)
        x1 = x0 + pw
        y0, y1 = 150, 620
        panel(d, x0, y0, x1, y1, ttl)
        axx, rx, top, bottom = panel_axes(x0, y0, x1, y1)
        ym = nice_max(ymax)
        y_grid(d, axx, rx, top, bottom, ym)
        n = len(CPU_X)
        for i, xv in enumerate(CPU_X):
            cx = axx + (rx - axx) * i / (n - 1)
            d.line([(cx * S, (bottom - 6) * S), (cx * S, (bottom + 4) * S)], fill=(148, 163, 184), width=S)
            d.text((cx * S, (bottom + 10) * S), str(xv).replace(".0", ""), font=font(12), fill=MUTED, anchor="ma")
        d.text(((axx + rx) / 2 * S, (bottom + 34) * S), "CPU сервиса", font=font(12), fill=MUTED, anchor="ma")
        for si, (name, color) in enumerate([(".NET", C_NET), ("Rust Single", C_SINGLE)]):
            series = SCALE[key][name]
            pts = []
            for i, v in enumerate(series):
                cx = axx + (rx - axx) * i / (n - 1)
                cy = bottom - (bottom - top) * (v / ym)
                pts.append((cx, cy))
            d.line([(x * S, y * S) for x, y in pts], fill=color, width=int(2.8 * S), joint="curve")
            for (x, y), v in zip(pts, series):
                r = 4.8
                d.ellipse([(x - r) * S, (y - r) * S, (x + r) * S, (y + r) * S], fill=BG, outline=color, width=int(2.3 * S))
                d.text((x * S, (y - 12) * S), fmt(v), font=font(11), fill=TEXT, anchor="mb")
    legend(d, [(C_NET, ".NET"), (C_SINGLE, "Rust Single")], y=680, W=W, size=15)
    done(img, "05-cpu-scaling.png")


if __name__ == "__main__":
    add_go_results()
    chart_peaks()
    chart_concurrency()
    chart_visibility()
    chart_http_vs_vis()
    chart_scaling()
