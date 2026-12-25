# -*- coding: utf-8 -*-
"""同一首歌多次 resolve，观察 CDN host 调度分布，并对每个 host 做严格 TLS 校验。

背景：MediaPlayer 复现 SourceNotSupported 的同时，.NET HttpClient 对同一 URL
报 RemoteCertificateNameMismatch。怀疑 resolve 每次调度到不同 CDN 域名，
其中部分域名的证书不覆盖自身。
"""
import socket
import ssl
import sys
from collections import Counter

from probe_playback_format import decrypt_session, music_headers
from probe_playback_http import resolve_url

FAILED_IDS = ["66709387", "829673"]
OK_IDS = ["74922996"]
ROUNDS = 8


def tls_verdict(host: str) -> str:
    context = ssl.create_default_context()
    try:
        with socket.create_connection((host, 443), timeout=10) as sock:
            with context.wrap_socket(sock, server_hostname=host) as tls:
                cert = tls.getpeercert()
        san = [v for k, v in cert.get("subjectAltName", ()) if k == "DNS"]
        return "OK san={}".format(san[:6])
    except ssl.SSLCertVerificationError as exc:
        reason = getattr(exc, "verify_message", "") or str(exc)
        return "CERT-FAIL: {}".format(reason)
    except Exception as exc:  # noqa: BLE001
        return "ERROR: {}".format(exc)


def main() -> int:
    token = decrypt_session()["music"]["token"]
    for tid in FAILED_IDS + OK_IDS:
        hosts = Counter()
        for _ in range(ROUNDS):
            url = resolve_url(tid, token)
            if not url:
                hosts["<resolve-failed>"] += 1
                continue
            hosts[url.split("/")[2]] += 1
        print("{}: {}".format(tid, dict(hosts)))
        for host in hosts:
            if host.startswith("<"):
                continue
            print("    {} -> {}".format(host, tls_verdict(host)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
