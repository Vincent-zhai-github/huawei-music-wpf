# -*- coding: utf-8 -*-
"""播放失败根因探针（只读）。

背景：playback.log 显示大量 media failed error=SourceNotSupported code=c00d001a，
且 resolve 均成功返回 playQuality=Lossless。本脚本对比"失败歌曲"与"成功歌曲"
的 CDN 文件头魔数，确认是否为下发音频格式不统一导致。

合规约束（遵循 docs/API_CONTRACT.md）：仅解析播放链接并 Range 请求前 64 字节；
不做任何解密；完整 URL 不写入任何文件，仅在终端输出文件名片段与魔数。
"""
import base64
import ctypes
import ctypes.wintypes
import json
import sys
import urllib.request
from datetime import datetime, timezone

SESSION_ENC = r"{}\HuaweiMusic\session.enc".format(__import__("os").environ["APPDATA"])
MUSIC_ENDPOINT = "https://api-drcn.music.dbankcloud.cn"
RESOLVE_PATH = "/music-play-service/v3/service/file/bycontentcode"

# 日志中 media failed（SourceNotSupported / DecodingError）的样本
FAILED_IDS = ["66709387", "94256540", "61649827", "74757328", "72094043", "829673", "104897736"]
# 日志中 opened 正常播放的样本
OK_IDS = ["74922996", "MhAPoyjje0rgANAab", "N_nF0Z83SP03tLzlk", "MWW2AGRC09ZmQpv6K", "10579095"]


def decrypt_session() -> dict:
    """用 DPAPI（当前用户）解 session.enc，返回 JSON dict。"""
    from ctypes import wintypes

    class DATA_BLOB(ctypes.Structure):
        _fields_ = [("cbData", wintypes.DWORD), ("pbData", ctypes.POINTER(ctypes.c_ubyte))]

    raw = open(SESSION_ENC, "rb").read()
    buf = (ctypes.c_ubyte * len(raw)).from_buffer_copy(raw)
    in_blob = DATA_BLOB(len(raw), ctypes.cast(buf, ctypes.POINTER(ctypes.c_ubyte)))
    out_blob = DATA_BLOB()
    ok = ctypes.windll.crypt32.CryptUnprotectData(
        ctypes.byref(in_blob), None, None, None, None, 0, ctypes.byref(out_blob))
    if not ok:
        raise RuntimeError("CryptUnprotectData failed")
    try:
        plain = bytes(ctypes.cast(out_blob.pbData, ctypes.POINTER(ctypes.c_ubyte))[: out_blob.cbData])
    finally:
        ctypes.windll.kernel32.LocalFree(out_blob.pbData)
    return json.loads(plain)


def music_headers(token: str) -> dict:
    nonce = base64.urlsafe_b64encode(__import__("os").urandom(24)).decode().rstrip("=")
    created = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    return {
        "Content-Type": "application/json",
        "Authorization": "Digest username=app-music-baseline, nonce={}, created={}, token={}".format(
            nonce, created, token),
    }


def http_json(url: str, body: dict | None, headers: dict) -> dict:
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(url, data=data, headers=headers, method="POST" if data else "GET")
    with urllib.request.urlopen(req, timeout=25) as resp:
        return json.loads(resp.read().decode("utf-8"))


def resolve(track_id: str, token: str) -> dict | None:
    try:
        data = http_json(MUSIC_ENDPOINT + RESOLVE_PATH,
                         {"contentCode": track_id, "contentType": "1", "qualityType": "3"},
                         music_headers(token))
    except Exception as exc:  # noqa: BLE001
        print("  resolve error: {}".format(exc))
        return None
    result = data.get("result") or {}
    if str(result.get("resultCode")) != "000000":
        print("  resolve resultCode={} result={}".format(result.get("resultCode"), json.dumps(result, ensure_ascii=False)[:200]))
        return None
    url = data.get("fileURL")
    play_quality = data.get("playQuality")
    file_type = data.get("type")
    return {"url": url, "quality": play_quality, "type": file_type}


def sniff(url: str) -> dict:
    req = urllib.request.Request(url, headers={"Range": "bytes=0-63", "User-Agent": "MediaProbe/1.0"})
    with urllib.request.urlopen(req, timeout=25) as resp:
        head = resp.read(64)
        ctype = resp.headers.get("Content-Type", "")
        crange = resp.headers.get("Content-Range", "")
        clength = resp.headers.get("Content-Length", "")
    hexed = head.hex(" ")
    printable = "".join(chr(b) if 32 <= b < 127 else "." for b in head)
    magic = "unknown"
    if head[:4] == b"fLaC":
        magic = "FLAC"
    elif head[:3] == b"ID3" or (head[0] == 0xFF and head[1] in (0xFB, 0xF3, 0xFA, 0xF2)):
        magic = "MP3"
    elif head[4:8] == b"ftyp":
        magic = "M4A/MP4"
    elif head[:3] == b"MAC":
        magic = "APE"
    elif head[:4] == b"OggS":
        magic = "OGG"
    elif head[:4] == b"RIFF":
        magic = "RIFF/WAVE(或WebP)"
    elif head[:4] == b"PK\x03\x04":
        magic = "ZIP容器"
    # 只输出文件名片段，不输出完整 URL
    path_tail = url.split("?")[0].rsplit("/", 1)[-1][:40]
    return {"ctype": ctype, "range": crange or clength, "magic": magic,
            "hex": hexed[:96], "ascii": printable[:32], "tail": path_tail}


def main() -> int:
    session = decrypt_session()
    token = session["music"]["token"]
    print("session ok: snsUserID={} token_len={}".format(session["music"].get("snsUserID"), len(token)))
    for group, ids in (("FAIL", FAILED_IDS), ("OK  ", OK_IDS)):
        print("=== {} ===".format(group))
        for tid in ids:
            info = resolve(tid, token)
            if not info or not info["url"]:
                print("{} | resolve 失败或无 fileURL".format(tid))
                continue
            try:
                probe = sniff(info["url"])
            except Exception as exc:  # noqa: BLE001
                print("{} | CDN 请求失败: {}".format(tid, exc))
                continue
            print("{} | playQuality={} type={} | {} | ctype={} | size={} | file={}".format(
                tid, info["quality"], info["type"], probe["magic"], probe["ctype"], probe["range"], probe["tail"]))
            print("      head64: {} | ascii: {}".format(probe["hex"], probe["ascii"]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
