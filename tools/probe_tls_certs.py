# -*- coding: utf-8 -*-
"""逐 IP 检查 CDN 节点 TLS 证书是否覆盖请求域名（诊断 RemoteCertificateNameMismatch）。"""
import socket
import ssl
import sys

CHECKS = [
    ("xz.tingmall.com", ["183.136.207.66"]),
    ("music-atsongs-drcn.dbankcdn.cn", ["112.84.185.72", "112.84.185.73"]),
    ("music-common-drcn.dbankcdn.cn", ["140.207.66.171"]),
]


def check(host: str, ip: str) -> str:
    context = ssl.create_default_context()
    try:
        with socket.create_connection((ip, 443), timeout=10) as sock:
            with context.wrap_socket(sock, server_hostname=host) as tls:
                cert = tls.getpeercert()
        san = [v for k, v in cert.get("subjectAltName", ()) if k == "DNS"]
        matched = "MATCH" if any(
            s == host or (s.startswith("*.") and host.endswith(s[1:])) for s in san) else "NO-MATCH"
        return "{}:{} OK cn={} san={} -> {}".format(
            host, ip, dict(x for x in cert.get("subject", ()) if x[0] == "commonName").get("commonName"),
            san[:6], matched)
    except ssl.SSLCertVerificationError as exc:
        return "{}:{} CERT-FAIL {}".format(host, ip, exc.verify_message if hasattr(exc, "verify_message") else exc)
    except Exception as exc:  # noqa: BLE001
        return "{}:{} ERROR {}".format(host, ip, exc)


def main() -> int:
    for host, ips in CHECKS:
        for ip in ips:
            print(check(host, ip))
    # 多次解析失败组域名，观察轮询 IP 集合
    for host in ("ty-tingmall.sched.dma.tdnsdl1.cn", "hcdnd.cbgv6.c.cdnhwc2.com"):
        seen: set[str] = set()
        for _ in range(6):
            try:
                seen.update({info[4][0] for info in socket.getaddrinfo(host, 443, proto=socket.IPPROTO_TCP)})
            except OSError:
                pass
        print("{} -> {}".format(host, sorted(seen)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
