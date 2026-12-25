# -*- coding: utf-8 -*-
"""播放失败根因探针第二步：URL 结构 + 系统 HTTP 栈（Schannel/curl）实测。

第一步已确认：失败与成功样本文件头均为有效 FLAC；差异在 CDN 源与 Content-Type。
本步对比两组 URL 的 host/path/query 结构，并用 curl.exe（系统 Schannel 栈）
实测 Range 请求，区分"TNS/CDN 对系统栈返回异常"与"MF handler 选择失败"。

合规约束：完整 URL 与签名参数不落盘、不打印完整值，仅打印参数名与长度。
"""
import base64
import json
import os
import subprocess
import sys
import urllib.request
from datetime import datetime, timezone
from urllib.parse import urlsplit, parse_qsl

from probe_playback_format import decrypt_session, music_headers  # noqa: F401 复用第一步实现

FAILED_IDS = ["66709387", "94256540", "61649827", "74757328", "72094043", "829673", "104897736"]
OK_IDS = ["74922996", "MhAPoyjje0rgANAab", "N_nF0Z83SP03tLzlk", "MWW2AGRC09ZmQpv6K", "10579095"]
RESOLVE_PATH = "/music-play-service/v3/service/file/bycontentcode"
MUSIC_ENDPOINT = "https://api-drcn.music.dbankcloud.cn"


def resolve_url(track_id: str, token: str) -> str | None:
    body = json.dumps({"contentCode": track_id, "contentType": "1", "qualityType": "3"}).encode()
    req = urllib.request.Request(MUSIC_ENDPOINT + RESOLVE_PATH, data=body, headers=music_headers(token))
    with urllib.request.urlopen(req, timeout=25) as resp:
        data = json.loads(resp.read().decode("utf-8"))
    if str((data.get("result") or {}).get("resultCode")) != "000000":
        return None
    return data.get("fileURL")


def describe(url: str) -> str:
    parts = urlsplit(url)
    query = parse_qsl(parts.query)
    q_desc = ",".join("{}(len={})".format(k, len(v)) for k, v in query) or "-"
    return "host={} tail={} query=[{}]".format(parts.netloc, parts.path.rsplit("/", 1)[-1][:40], q_desc)


def curl_probe(url: str) -> str:
    """用系统 curl.exe（Schannel TLS）模拟播放器的 Range 首包请求。"""
    cmd = [
        os.path.join(os.environ["SystemRoot"], "System32", "curl.exe"),
        "-sS", "-o", "NUL", "-D", "-", "--max-time", "20",
        "-H", "Range: bytes=0-1023", "-w", "\nHTTP_CODE=%{http_code} REMOTE_IP=%{remote_ip} TLS=%{ssl_verify_result}",
        url,
    ]
    try:
        done = subprocess.run(cmd, capture_output=True, text=True, timeout=30)
    except Exception as exc:  # noqa: BLE001
        return "curl 异常: {}".format(exc)
    lines = [line.strip() for line in done.stdout.splitlines() if line.strip()]
    keep = [line for line in lines if line.startswith(("HTTP/", "HTTP_CODE", "Content-", "content-"))]
    stderr = done.stderr.strip()
    return " / ".join(keep) + (" | stderr: {}".format(stderr) if stderr else "")


def main() -> int:
    token = decrypt_session()["music"]["token"]
    for group, ids in (("FAIL", FAILED_IDS), ("OK  ", OK_IDS)):
        print("=== {} ===".format(group))
        for tid in ids:
            url = resolve_url(tid, token)
            if not url:
                print("{} | resolve 失败".format(tid))
                continue
            print("{} | {}".format(tid, describe(url)))
            print("      curl(Schannel): {}".format(curl_probe(url)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
