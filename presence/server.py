#!/usr/bin/env python3
"""Счётчик запущенных копий Zwmenu.

Свой каталог и свой порт. Чужие боты, их службы и сайт не трогает.
Ключ берётся из окружения PRESENCE_KEY, в файл кода он не пишется.
"""
from __future__ import annotations

import hmac
import json
import os
import re
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parent
DATA = ROOT / "data" / "seen.json"
KEY = os.environ.get("PRESENCE_KEY", "").strip()
PORT = int(os.environ.get("PRESENCE_PORT", "8791"))
# Отметка при запуске и раз в два часа. Без новой отметки компьютер сходит со списка через три часа.
ONLINE_SEC = 3 * 3600
DAY_SEC = 24 * 3600
KEEP_SEC = 14 * DAY_SEC
LOCK = threading.Lock()
STATE: dict = {}
HITS: dict[str, list[float]] = {}
BORN: dict[str, list[float]] = {}
TOMB: dict[str, int] = {}
ID_RE = re.compile(r"^[0-9a-f]{32}$")
VER_RE = re.compile(r"^[0-9]+(\.[0-9]+){0,3}$")


def boot() -> None:
    global STATE
    try:
        loaded = json.loads(DATA.read_text("utf-8"))
        STATE = loaded if isinstance(loaded, dict) else {}
    except Exception:
        STATE = {}


def flush_raw(raw: str) -> None:
    DATA.parent.mkdir(parents=True, exist_ok=True)
    tmp = DATA.with_suffix(".tmp")
    tmp.write_text(raw, "utf-8")
    tmp.replace(DATA)


def seen_at(row: object) -> int:
    if not isinstance(row, dict):
        return 0
    try:
        return int(row.get("seen", 0) or 0)
    except (TypeError, ValueError):
        return 0


def key_ok(got: str) -> bool:
    try:
        return hmac.compare_digest(got.encode("utf-8"), KEY.encode("utf-8"))
    except Exception:
        return False


def sweep_maps(now: float) -> None:
    for bucket, window in ((HITS, 60.0), (BORN, 3600.0)):
        stale = []
        for ip, times in bucket.items():
            times[:] = [t for t in times if now - t < window]
            if not times:
                stale.append(ip)
        for ip in stale:
            bucket.pop(ip, None)
        if len(bucket) > 4000:
            for ip in list(bucket)[: len(bucket) - 3000]:
                bucket.pop(ip, None)


def clean_name(raw: object) -> str:
    text = str(raw or "").strip()
    out = []
    for ch in text:
        if ch.isprintable() and ch not in "\r\n\t":
            out.append(ch)
        if len(out) >= 32:
            break
    name = "".join(out).strip()
    return name or "Компьютер"


def clean_ver(raw: object) -> str:
    text = str(raw or "").strip()[:16]
    return text if VER_RE.fullmatch(text) else ""


def allow(ip: str) -> bool:
    now = time.time()
    sweep_maps(now)
    hits = HITS.get(ip)
    if hits is None:
        if len(HITS) >= 4000:
            return False
        hits = []
        HITS[ip] = hits
    if len(hits) >= 30:
        return False
    hits.append(now)
    return True


def allow_new(ip: str) -> bool:
    now = time.time()
    born = BORN.setdefault(ip, [])
    born[:] = [t for t in born if now - t < 3600]
    if len(born) >= 30:
        return False
    born.append(now)
    return True


def prune(now: int) -> None:
    dead = [key for key, row in STATE.items() if now - seen_at(row) > KEEP_SEC]
    for key in dead:
        STATE.pop(key, None)
    if len(STATE) <= 5000:
        return
    oldest = sorted(STATE.items(), key=lambda item: seen_at(item[1]))
    for key, _ in oldest[: len(STATE) - 4000]:
        STATE.pop(key, None)


def snapshot(now: int) -> dict:
    online = []
    day = 0
    for mid, row in STATE.items():
        if not isinstance(row, dict) or not ID_RE.fullmatch(str(mid)):
            continue
        ago = now - seen_at(row)
        if ago < 0:
            ago = 0
        if ago <= DAY_SEC:
            day += 1
        if ago <= ONLINE_SEC:
            online.append({
                "id": mid,
                "name": clean_name(row.get("name")),
                "version": clean_ver(row.get("version")),
                "ago": ago,
            })
    online.sort(key=lambda item: item["ago"])
    shown = online[:200]
    return {"online": len(online), "day": day, "machines": shown}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "presence"
    timeout = 8

    def version_string(self) -> str:
        return "presence"

    def log_message(self, fmt: str, *args) -> None:
        return

    def do_GET(self) -> None:
        self.route("GET")

    def do_POST(self) -> None:
        self.route("POST")

    def route(self, method: str) -> None:
        path = self.path.split("?", 1)[0]
        if path not in ("/online", "/beat", "/bye") or not key_ok(self.headers.get("X-Zwmenu-Key", "")):
            self.finish_empty(404)
            return
        body = None
        if method == "POST":
            body = self.read_body()
            if body is None:
                self.finish_empty(400)
                return
        ip = self.client_address[0]
        payload = None
        empty = 0
        with LOCK:
            if not allow(ip):
                empty = 429
            else:
                now = int(time.time())
                for key, until in list(TOMB.items()):
                    if until <= now:
                        TOMB.pop(key, None)
                if method == "GET" and path == "/online":
                    payload = snapshot(now)
                elif method != "POST" or path not in ("/beat", "/bye"):
                    empty = 404
                else:
                    mid = str(body.get("id") or "") if body else ""
                    if not ID_RE.fullmatch(mid):
                        empty = 400
                    else:
                        changed = False
                        if path == "/bye":
                            TOMB[mid] = now + 3
                            if STATE.pop(mid, None) is not None:
                                changed = True
                        elif TOMB.get(mid, 0) > now:
                            pass
                        else:
                            TOMB.pop(mid, None)
                            name = clean_name(body.get("name") if body else "")
                            ver = clean_ver(body.get("version") if body else "")
                            row = STATE.get(mid)
                            if not isinstance(row, dict):
                                if not allow_new(ip):
                                    empty = 429
                                else:
                                    STATE[mid] = {"name": name, "version": ver, "seen": now}
                                    changed = True
                            elif now - seen_at(row) >= 15:
                                row["name"] = name
                                row["version"] = ver
                                row["seen"] = now
                                changed = True
                        if empty == 0:
                            if changed:
                                prune(now)
                                try:
                                    flush_raw(json.dumps(STATE, ensure_ascii=False, separators=(",", ":")))
                                except Exception:
                                    pass
                            payload = snapshot(now)
        if payload is not None:
            self.finish_json(payload)
        else:
            self.finish_empty(empty or 400)

    def read_body(self) -> dict | None:
        try:
            length = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            return None
        if length <= 0 or length > 480:
            return None
        try:
            raw = self.rfile.read(length)
            body = json.loads(raw.decode("utf-8"))
        except Exception:
            return None
        return body if isinstance(body, dict) else None

    def finish_json(self, obj: dict) -> None:
        raw = json.dumps(obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(raw)

    def finish_empty(self, code: int) -> None:
        self.send_response(code)
        self.send_header("Content-Length", "0")
        self.send_header("Connection", "close")
        self.end_headers()


def main() -> None:
    if len(KEY) < 16:
        raise SystemExit("PRESENCE_KEY missing")
    boot()
    DATA.parent.mkdir(parents=True, exist_ok=True)
    server = ThreadingHTTPServer(("0.0.0.0", PORT), Handler)
    print(f"zwmenu presence {PORT}", flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
