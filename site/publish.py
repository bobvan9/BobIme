#!/usr/bin/env python3
"""Publish a BobIme installer into the company update feed.

Usage: publish.py <installer exe> <version> [notes file]
The installer file must already be named BobIme-Setup-<version>.exe.
"""
import hashlib
import json
import os
import shutil
import sys
import urllib.parse

SITE = "/srv/app/bkupdates/site/bobime"
BASE_URL = "https://app.bkerp.cn/bobime/"


def fail(msg):
    print("publish: " + msg, file=sys.stderr)
    sys.exit(1)


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def main(argv):
    if len(argv) < 3:
        fail("usage: publish.py <installer exe> <version> [notes file]")
    installer, version = argv[1], argv[2].strip().lstrip("vV")
    if not os.path.isfile(installer):
        fail("no such file: " + installer)
    if not version or not all(part.isdigit() for part in version.split(".")):
        fail("bad version: " + version)

    name = "BobIme-Setup-" + version + ".exe"
    if os.path.basename(installer).lower() != name.lower():
        fail("installer name must be " + name)

    notes = ""
    if len(argv) > 3:
        with open(argv[3], encoding="utf-8") as f:
            notes = f.read()

    os.makedirs(SITE, exist_ok=True)
    target = os.path.join(SITE, name)
    if os.path.abspath(installer) != os.path.abspath(target):
        shutil.copyfile(installer, target + ".part")
        os.replace(target + ".part", target)
    size = os.path.getsize(target)
    sha256 = sha256_file(target)

    for fn in os.listdir(SITE):
        low = fn.lower()
        if low.startswith("bobime-setup-") and low.endswith(".exe") and low != name.lower():
            try:
                os.remove(os.path.join(SITE, fn))
            except OSError:
                pass

    doc = {
        "tag_name": "v" + version,
        "name": "Bob 五笔 " + version,
        "body": notes.replace("\r\n", "\n").replace("\r", "\n").strip(),
        "html_url": BASE_URL,
        "assets": [{
            "name": name,
            "size": size,
            "digest": "sha256:" + sha256,
            "browser_download_url": BASE_URL + urllib.parse.quote(name),
            "content_type": "application/octet-stream",
        }],
    }
    tmp = os.path.join(SITE, "latest.json.tmp")
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(doc, f, ensure_ascii=False, indent=2)
        f.write("\n")
    os.replace(tmp, os.path.join(SITE, "latest.json"))
    print("published BobIme " + version + " (" + name + ", " + str(size) + " bytes, sha256 " + sha256 + ")")


if __name__ == "__main__":
    main(sys.argv)
