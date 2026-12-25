# -*- coding: utf-8 -*-
"""从 %APPDATA%\\HuaweiMusic\\session.enc 解出 refresh_token（仅本机输出，不落盘）。

用法（任意 Python 3，无需第三方依赖）:
    python tools/extract_refresh_token.py

说明:
- session.enc 由 WPF 客户端经 DPAPI (CurrentUser) 加密写入，只能在加密时的
  同一 Windows 账户下解密。
- 脚本只在控制台输出 refresh_token 供粘贴到 refresh-probe.http 执行，
  不写入任何文件；请勿把输出结果提交或发送给他人。
"""
import ctypes
import json
import os
import sys
from ctypes import wintypes


class DATA_BLOB(ctypes.Structure):
    _fields_ = [
        ("cbData", wintypes.DWORD),
        ("pbData", ctypes.POINTER(ctypes.c_char)),
    ]


def dpapi_unprotect(data: bytes) -> bytes:
    blob_in = DATA_BLOB(len(data), ctypes.create_string_buffer(data, len(data)))
    blob_out = DATA_BLOB()
    ok = ctypes.windll.crypt32.CryptUnprotectData(
        ctypes.byref(blob_in), None, None, None, None, 0, ctypes.byref(blob_out)
    )
    if not ok:
        raise OSError("CryptUnprotectData failed (code=%d)" % ctypes.GetLastError())
    try:
        return ctypes.string_at(blob_out.pbData, blob_out.cbData)
    finally:
        ctypes.windll.kernel32.LocalFree(blob_out.pbData)


def main() -> int:
    path = os.path.join(
        os.environ.get("APPDATA", ""), "HuaweiMusic", "session.enc"
    )
    if not os.path.isfile(path):
        print("session.enc not found: %s" % path)
        print("请先在 WPF 客户端完成扫码登录再运行本脚本。")
        return 1

    with open(path, "rb") as handle:
        payload = handle.read()

    try:
        raw = dpapi_unprotect(payload)
    except OSError as error:
        print("DPAPI 解密失败: %s" % error)
        print("仅支持在加密时的同一 Windows 账户下运行。")
        return 1

    try:
        session = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        print("解密后的内容不是合法 JSON: %s" % error)
        return 1

    refresh_token = (session.get("oauth") or {}).get("refreshToken")
    if not refresh_token:
        print("session.enc 中没有 oauth.refreshToken（当前会话未存刷新令牌）。")
        print("音乐凭据字段: %s" % sorted((session.get("music") or {}).keys()))
        return 1

    print("refresh_token (整行复制, 去掉首尾引号):")
    print(refresh_token)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as error:  # noqa: BLE001 - 诊断脚本, 全量兜底
        print("unexpected error: %r" % (error,))
        sys.exit(1)
