#!/usr/bin/env python3
"""Publish a Bk3D installer into the company update feed.

The Bk3D client checks for updates in this order:
  1. BK3D_UPDATE_API override (debug only)
  2. https://app.bkerp.cn/bk3d/latest.json   (company mirror, default)
  3. https://api.github.com/repos/bobvan9/Bk3D/releases/latest   (fallback)

It downloads the installer from the intranet share first, then the mirror, then
GitHub. That means a release is only "live" once the mirror's latest.json and the
intranet share carry the new build; GitHub alone is invisible to clients.

Usage on the mirror server (site dir exists):
    python3 publish_bk3d.py <msi> <version> [notes file]

Usage from the Windows dev box (one command, does everything):
    python publish_bk3d.py <msi> <version> [notes file]
      - scp the msi + this script to the mirror server, publish there
      - copy the msi to the intranet share, delete the old ones
      - read latest.json back over https and verify tag/size/digest
    Optional: --host 120.79.209.224 --port 6000 --key C:\\Users\\hpdm\\.ssh\\id_ed25519_bkerp
              --user root --no-share  --skip-verify
"""
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import urllib.parse
import urllib.request

SITE = "/srv/app/bkupdates/site/bk3d"
UPLOAD = "/srv/app/upload/bk3d"
BASE_URL = "https://app.bkerp.cn/bk3d/"
FEED_URL = BASE_URL + "latest.json"
INTRANET_SHARE = r"\\192.168.18.9\Soft\ToolSoft\Bk3D"
PRODUCT = "Bk3D"

DEFAULT_HOST = "120.79.209.224"
DEFAULT_PORT = "6000"
DEFAULT_USER = "root"
DEFAULT_KEY = r"C:\Users\hpdm\.ssh\id_ed25519_bkerp"


def fail(msg):
    print("publish: " + msg, file=sys.stderr)
    sys.exit(1)


def sha256_of(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def is_newer_msi(name, keep):
    low = name.lower()
    return (low.startswith(PRODUCT.lower() + "-") and low.endswith(".msi")
            and name != keep)


def replace_in_place(src, dst):
    """Copy via .part + rename so nginx never serves a half written file."""
    part = dst + ".part"
    shutil.copyfile(src, part)
    os.replace(part, dst)


def write_atomic(path, text):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(text, f, ensure_ascii=False, indent=4)
        f.write("\n")
    os.replace(tmp, path)


def publish_on_server(msi, version, notes):
    name = os.path.basename(msi)
    if not os.path.isdir(SITE):
        fail("no such site directory: " + SITE)
    os.makedirs(UPLOAD, exist_ok=True)
    for d in (SITE, UPLOAD):
        target = os.path.join(d, name)
        if os.path.abspath(msi) != os.path.abspath(target):
            replace_in_place(msi, target)
        os.chmod(target, 0o644)
    size = os.path.getsize(os.path.join(SITE, name))
    digest = sha256_of(os.path.join(SITE, name))

    for d in (SITE, UPLOAD):
        for fn in os.listdir(d):
            if is_newer_msi(fn, name):
                try:
                    os.remove(os.path.join(d, fn))
                except OSError:
                    pass
        for fn in os.listdir(d):
            low = fn.lower()
            if low.startswith("bk3d-") and low.endswith("-notes.txt") and fn != "bk3d-%s-notes.txt" % version:
                try:
                    os.remove(os.path.join(d, fn))
                except OSError:
                    pass

    doc = {
        "tag_name": "v" + version,
        "name": PRODUCT + " " + version,
        "body": notes.replace("\r\n", "\n").strip(),
        "html_url": BASE_URL,
        "intranet_share": INTRANET_SHARE,
        "assets": [{
            "name": name,
            "size": size,
            "browser_download_url": BASE_URL + urllib.parse.quote(name),
            "content_type": "application/octet-stream",
            "digest": "sha256:" + digest,
        }],
    }
    for d in (SITE, UPLOAD):
        write_atomic(os.path.join(d, "latest.json"), doc)
        os.chmod(os.path.join(d, "latest.json"), 0o644)
    notes_path = os.path.join(UPLOAD, "bk3d-%s-notes.txt" % version)
    with open(notes_path, "w", encoding="utf-8") as f:
        f.write(doc["body"] + "\n")
    print("published %s %s (%s, %d bytes, sha256 %s)" % (PRODUCT, version, name, size, digest))
    return size, digest


def run(cmd):
    p = subprocess.run(cmd, capture_output=True, text=True)
    if p.returncode != 0:
        fail("command failed (%d): %s\n%s%s" % (p.returncode, " ".join(cmd), p.stdout, p.stderr))
    return p.stdout


def publish_from_windows(msi, version, notes_path, host, port, user, key, do_share, verify):
    ssh_target = "%s@%s" % (user, host)
    ssh_base = ["-i", key, "-p", port, "-o", "StrictHostKeyChecking=no", "-o", "BatchMode=yes"]
    # scp spells the port -P; -p means "preserve times" and would eat the port number as a file.
    scp_base = ["-i", key, "-P", port, "-o", "StrictHostKeyChecking=no", "-o", "BatchMode=yes"]
    name = os.path.basename(msi)
    remote_msi = "/tmp/" + name
    remote_notes = "/tmp/bk3d-%s-notes.txt" % version
    remote_script = "/tmp/publish_bk3d.py"

    print("uploading %s (%d bytes) ..." % (name, os.path.getsize(msi)))
    run(["scp"] + scp_base + [msi, "%s:%s" % (ssh_target, remote_msi)])
    run(["scp"] + scp_base + [os.path.abspath(__file__), "%s:%s" % (ssh_target, remote_script)])
    remote_cmd = "python3 %s %s %s" % (remote_script, remote_msi, version)
    if notes_path:
        run(["scp"] + scp_base + [notes_path, "%s:%s" % (ssh_target, remote_notes)])
        remote_cmd += " " + remote_notes
    out = run(["ssh"] + ssh_base + [ssh_target, "set -e; " + remote_cmd + "; rm -f " + remote_msi + " " + remote_notes])
    sys.stdout.write(out)

    if do_share:
        if not os.path.isdir(INTRANET_SHARE):
            print("publish: intranet share unreachable, skipped: " + INTRANET_SHARE, file=sys.stderr)
        else:
            dst = os.path.join(INTRANET_SHARE, name)
            replace_in_place(msi, dst)
            for fn in os.listdir(INTRANET_SHARE):
                if is_newer_msi(fn, name):
                    try:
                        os.remove(os.path.join(INTRANET_SHARE, fn))
                    except OSError:
                        pass
            local = sha256_of(msi)
            if sha256_of(dst) != local:
                fail("intranet share copy does not match the local installer")
            print("copied to " + INTRANET_SHARE)

    if verify:
        with urllib.request.urlopen(FEED_URL + "?t=" + str(os.getpid()), timeout=60) as r:
            feed = json.loads(r.read().decode("utf-8"))
        asset = (feed.get("assets") or [{}])[0]
        ok = (feed.get("tag_name") == "v" + version
              and asset.get("size") == os.path.getsize(msi)
              and str(asset.get("digest", "")).lower() == "sha256:" + sha256_of(msi))
        print("verify: %s %s | asset %s %s bytes" % (feed.get("tag_name"), "OK" if ok else "MISMATCH",
                                                    asset.get("name"), asset.get("size")))
        if not ok:
            fail("published feed does not match the installer")


def main(argv):
    args = []
    opts = {"host": DEFAULT_HOST, "port": DEFAULT_PORT, "user": DEFAULT_USER,
            "key": DEFAULT_KEY, "share": True, "verify": True}
    i = 1
    while i < len(argv):
        a = argv[i]
        if a == "--host":
            opts["host"] = argv[i + 1]; i += 2
        elif a == "--port":
            opts["port"] = argv[i + 1]; i += 2
        elif a == "--user":
            opts["user"] = argv[i + 1]; i += 2
        elif a == "--key":
            opts["key"] = argv[i + 1]; i += 2
        elif a == "--no-share":
            opts["share"] = False; i += 1
        elif a == "--skip-verify":
            opts["verify"] = False; i += 1
        else:
            args.append(a); i += 1
    if len(args) < 2:
        fail("usage: publish_bk3d.py <msi> <version> [notes file] [--host H] [--port P] [--key K] [--no-share] [--skip-verify]")
    msi, version = args[0], args[1].strip().lstrip("vV")
    if not os.path.isfile(msi):
        fail("no such file: " + msi)
    if not version or not all(ch.isdigit() or ch == "." for ch in version):
        fail("bad version: " + version)
    notes = ""
    if len(args) > 2:
        with open(args[2], encoding="utf-8") as f:
            notes = f.read()

    if os.path.isdir(SITE):
        publish_on_server(msi, version, notes)
    elif os.name == "nt":
        publish_from_windows(msi, version, args[2] if len(args) > 2 else None,
                             opts["host"], opts["port"], opts["user"], opts["key"],
                             opts["share"], opts["verify"])
    else:
        fail("cannot find %s; run this on the mirror server or from the Windows dev box" % SITE)


if __name__ == "__main__":
    main(sys.argv)
