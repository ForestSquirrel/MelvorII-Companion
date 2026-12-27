#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Decode a Melvor Idle 2 .sav (raw Brotli, no end marker) or export string.

Usage:
  python3 -I tools/decode_save.py [SAVE] [-o OUT.bin]

With no SAVE, picks the newest save_*.sav under the Windows APPDATA save folders.
Prints the size and save version (int32 at offset 0; see SaveVersion enum in
ref/decompiled/GamesByMalcs.Melvor2.Saves/SaveVersion.cs). Never touches data/jwt.dat.
"""
import argparse, base64, glob, os, struct, sys
import brotli

SAVE_GLOB = "/mnt/c/Users/*/AppData/Roaming/Games By Malcs/Melvor Idle 2/steam/*/saves/save_*.sav"


def decompress(raw):
    # The game calls Flush() without disposing BrotliStream, so the stream has no
    # end marker. process() returns only part of the output; keep draining.
    d = brotli.Decompressor()
    out = bytearray(d.process(raw))
    while True:
        try:
            chunk = d.process(b"")
        except brotli.error:
            break
        if not chunk:
            break
        out += chunk
    return bytes(out)


def load(path):
    raw = open(path, "rb").read()
    try:  # export string = base64 of the .sav bytes
        text = raw.decode("ascii").strip()
        raw = base64.b64decode(text, validate=True)
    except (UnicodeDecodeError, ValueError):
        pass
    return decompress(raw)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("save", nargs="?")
    ap.add_argument("-o", "--out")
    a = ap.parse_args()
    path = a.save or max(glob.glob(SAVE_GLOB), key=os.path.getmtime, default=None)
    if not path:
        sys.exit("no save found")
    data = load(path)
    print(f"{path}\n{len(data)} bytes decoded, version {struct.unpack_from('<i', data)[0]}")
    if a.out:
        open(a.out, "wb").write(data)


if __name__ == "__main__":
    main()
