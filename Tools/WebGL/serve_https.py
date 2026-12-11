#!/usr/bin/env python3
"""Serve a local Unity WebGL player build over HTTPS for dev testing.

Generates a self-signed cert (once) under ~/.webgl-run-certs/ if one isn't
already there, then serves the build directory with a plain http.server
handler wrapped in TLS. Chrome shows a self-signed-cert warning on first
visit per machine ("Advanced" -> "Proceed to localhost"); the cert isn't in
any trust store and is only meant for local testing.

Also serves Brotli-precompressed files correctly. Unity's WebGL build emits
Brotli either way; only the extension changes with the "Decompression
Fallback" Player Setting, and both need the same headers here:

  *.br       fallback OFF. No client-side decompressor exists, so the server
             MUST send Content-Encoding: br with the real underlying media
             type. Get it wrong and the build never boots at all.
  *.unityweb fallback ON (the current setting). The loader CAN decompress in
             JS, so a bare static server boots — but slowly, and the console
             prints "You can reduce startup time if you configure your web
             server to add Content-Encoding: br". Sending the header lets the
             browser decompress natively instead.

Plain SimpleHTTPRequestHandler sends neither header, so this handler adds
them for both suffixes (".unityweb" only when the client advertises
Accept-Encoding: br, which every modern browser does).

Finally it wires the remote Addressables content in: the player is built with
AddressableConfig Environment=Local / Local Remote Url=https://localhost:8443/
addressable, so the remote groups are fetched from <build>/addressable/WebGL,
which this script symlinks to the repo's ServerData/WebGL.
"""
import argparse
import http.server
import mimetypes
import os
import re
import ssl
import subprocess
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_BUILD_DIR = REPO_ROOT / "Build" / "WebGL"
SERVER_DATA_WEBGL = REPO_ROOT / "ServerData" / "WebGL"
# The Addressables profile bakes "<Local Remote Url>/[BuildTarget]" into every remote location,
# so the served tree must expose the remote content at exactly this sub-path.
ADDRESSABLE_MOUNT = Path("addressable") / "WebGL"
REMOTE_CATALOG_HASH = "catalog_0.1.0.hash"
REMOTE_CATALOG_BIN = "catalog_0.1.0.bin"
PLAYER_CATALOG_HASH = Path("StreamingAssets") / "aa" / "catalog.hash"
PLAYER_BUNDLE_DIR = Path("StreamingAssets") / "aa" / "WebGL"
BUNDLE_NAME_RE = re.compile(rb"[A-Za-z0-9_()\-]+\.bundle")
# Both suffixes hold a raw Brotli stream; which one Unity emits depends solely on the
# "Decompression Fallback" Player Setting.
BR_SUFFIXES = (".unityweb", ".br")

DEFAULT_PORT = 8443
CERT_DIR = Path.home() / ".webgl-run-certs"
CERT_FILE = CERT_DIR / "cert.pem"
KEY_FILE = CERT_DIR / "key.pem"


def strip_br_suffix(path):
    """Return the path minus its Brotli suffix, or None if it has none."""
    for suffix in BR_SUFFIXES:
        if path.endswith(suffix):
            return path[: -len(suffix)]
    return None


def ensure_cert():
    if CERT_FILE.exists() and KEY_FILE.exists():
        return
    CERT_DIR.mkdir(parents=True, exist_ok=True)
    subprocess.run(
        [
            "openssl", "req", "-x509", "-newkey", "rsa:2048",
            "-keyout", str(KEY_FILE), "-out", str(CERT_FILE),
            "-days", "3650", "-nodes", "-subj", "/CN=localhost",
        ],
        check=True,
    )


def prepare_addressables(build_dir):
    """Mount ServerData/WebGL inside the build dir and flag a stale catalog.

    Returns False only for a conflict a human must resolve; a missing or
    mismatched ServerData is a warning, since serving anyway still boots the
    player far enough to read the real error in the browser console.
    """
    mount = build_dir / ADDRESSABLE_MOUNT
    if not SERVER_DATA_WEBGL.is_dir():
        print(
            f"WARNING: {SERVER_DATA_WEBGL} not found — Addressables was never built for WebGL.\n"
            "         Window > Asset Management > Addressables > Groups > Build > New Build.",
            file=sys.stderr,
        )
        return True

    if mount.is_symlink():
        # Never repoint someone else's symlink silently — it may aim at another checkout,
        # and the breakage would surface much later as a 404 on a bundle.
        target = Path(os.path.realpath(mount))
        if target != SERVER_DATA_WEBGL.resolve():
            print(
                f"ERROR: {mount} is a symlink to {target},\n"
                f"       expected {SERVER_DATA_WEBGL.resolve()}. Remove it and re-run.",
                file=sys.stderr,
            )
            return False
    elif mount.exists():
        print(
            f"ERROR: {mount} exists and is not a symlink. Remove it and re-run.",
            file=sys.stderr,
        )
        return False
    else:
        mount.parent.mkdir(parents=True, exist_ok=True)
        mount.symlink_to(SERVER_DATA_WEBGL, target_is_directory=True)
        print(f"Linked {mount} -> {SERVER_DATA_WEBGL}", file=sys.stderr)

    check_catalog_references(build_dir)
    return True


def catalog_bundle_names(catalog_bin):
    """Bundle filenames the remote catalog references.

    Names also appear truncated in the binary (the hash-only tail, a lane name
    without its group prefix), so drop every entry that is a suffix of a longer
    one — those are re-encodings of the same bundle, not extra bundles.
    """
    found = {m.decode() for m in BUNDLE_NAME_RE.findall(catalog_bin.read_bytes())}
    return {n for n in found if not any(o != n and o.endswith(n) for o in found)}


def check_catalog_references(build_dir):
    """Report bundles the remote catalog names but nobody can serve.

    A remote catalog newer than the player is normal — that is the hot-update
    path. What breaks is a LOCAL group rebuilt after the player: the catalog
    then points at a local bundle filename the player does not ship.
    """
    catalog_bin = SERVER_DATA_WEBGL / REMOTE_CATALOG_BIN
    if not catalog_bin.is_file():
        return
    served_remotely = {p.name for p in SERVER_DATA_WEBGL.glob("*.bundle")}
    player_bundles = build_dir / PLAYER_BUNDLE_DIR
    missing = sorted(
        name for name in catalog_bundle_names(catalog_bin)
        if name not in served_remotely and not (player_bundles / name).is_file()
    )
    if missing:
        listed = "\n".join(f"           {name}" for name in missing)
        print(
            "ERROR: the content catalog references local bundles the player does not contain —\n"
            "       rebuild the Player. Missing from "
            f"{build_dir / PLAYER_BUNDLE_DIR}:\n{listed}",
            file=sys.stderr,
        )
        return
    if catalogs_differ(build_dir):
        print(
            "INFO: content catalog is newer than the player's; remote groups will hot-update.",
            file=sys.stderr,
        )


def catalogs_differ(build_dir):
    player_hash = build_dir / PLAYER_CATALOG_HASH
    remote_hash = SERVER_DATA_WEBGL / REMOTE_CATALOG_HASH
    if not player_hash.is_file() or not remote_hash.is_file():
        return False
    return player_hash.read_text().strip() != remote_hash.read_text().strip()


class CachingHandler(http.server.SimpleHTTPRequestHandler):
    def send_head(self):
        # Flag the request here, not in end_headers: send_error() funnels through end_headers
        # too, and a 404's HTML body is not Brotli even when the URL ends in .br. GET and HEAD
        # both route through here, so they cannot disagree on the encoding.
        path = self.path.split("?")[0]
        self._brotli = self.should_declare_br(path) and os.path.isfile(self.translate_path(path))
        return super().send_head()

    def should_declare_br(self, path):
        # ".br" unconditionally: no JS decompressor exists, so declaring the encoding is the only
        # thing that can work. ".unityweb" only when the client asked for br — otherwise the bytes
        # go out undeclared and Unity's bundled JS decompressor handles them, slowly but correctly.
        if path.endswith(".br"):
            return True
        return path.endswith(".unityweb") and "br" in self.headers.get("Accept-Encoding", "")

    # Without Cache-Control, Unity's WebGL UnityCache layer revalidates every bundle on every
    # scene load — a round trip each, which is why "local" content still shows a loading popup.
    # Safe here: one run serves one fixed build snapshot, never mutated underneath a session.
    def end_headers(self):
        self.send_header("Cache-Control", "public, max-age=31536000, immutable")
        if getattr(self, "_brotli", False):
            self._brotli = False
            self.send_header("Content-Encoding", "br")
            # The .unityweb branch is content-negotiated, so caches must key on the request header.
            self.send_header("Vary", "Accept-Encoding")
        super().end_headers()

    def guess_type(self, path):
        # The real media type is whatever sits under the compression suffix. Generic octet-stream
        # is not enough: the wasm one must arrive as application/wasm or streaming instantiation
        # rejects it. A hashed name (WebGL.data.ae01058a.unityweb) still leaves a ".data" tail.
        underlying = strip_br_suffix(path)
        if underlying is not None:
            if underlying.endswith(".wasm"):
                return "application/wasm"
            guessed, _ = mimetypes.guess_type(underlying)
            return guessed or "application/octet-stream"
        return super().guess_type(path)


def parse_args(argv=None):
    parser = argparse.ArgumentParser(
        description="Serve a Unity WebGL build over HTTPS with Brotli and Addressables wired up.",
    )
    parser.add_argument(
        "dir", nargs="?", default=str(DEFAULT_BUILD_DIR),
        help=f"WebGL build directory to serve (default: {DEFAULT_BUILD_DIR})",
    )
    parser.add_argument(
        "--port", type=int, default=DEFAULT_PORT,
        help=f"TCP port to listen on (default: {DEFAULT_PORT})",
    )
    parser.add_argument(
        "--no-addressables", action="store_true",
        help="Skip the ServerData/WebGL symlink and the catalog reference check.",
    )
    return parser.parse_args(argv)


def main(argv=None):
    args = parse_args(argv)
    build_dir = Path(args.dir).expanduser().resolve()
    if not (build_dir / "index.html").is_file():
        print(f"ERROR: {build_dir}/index.html not found — build the Player first.", file=sys.stderr)
        return 1
    if not args.no_addressables and not prepare_addressables(build_dir):
        return 1

    ensure_cert()
    os.chdir(build_dir)
    # ThreadingHTTPServer, not plain HTTPServer — Addressables can fire several bundle requests
    # concurrently on a scene preload, and a single-threaded server would serialize them.
    httpd = http.server.ThreadingHTTPServer(("127.0.0.1", args.port), CachingHandler)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(certfile=str(CERT_FILE), keyfile=str(KEY_FILE))
    httpd.socket = ctx.wrap_socket(httpd.socket, server_side=True)
    print(f"Serving {build_dir} on https://localhost:{args.port}/", file=sys.stderr)
    httpd.serve_forever()
    return 0


if __name__ == "__main__":
    sys.exit(main())
