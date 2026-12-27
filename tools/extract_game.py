#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Extract Melvor Idle 2 game data and icons from the installed game.

The Godot pack is embedded in Melvor2.exe as a PE section named `pck`
(format 4, unencrypted). This script reads it and writes:

  <out>/data/<Package>.json      data packages from Data/Packages/
  <out>/data/project.binary      Godot project settings (game version)
  <out>/icons/<res path>.webp    every imported png/svg/jpg texture, as lossless WebP
                                 (e.g. res://Assets/Items/Foo.png -> icons/Assets/Items/Foo.webp)

Usage:
  python3 -I tools/extract_game.py [--game DIR] [--out DIR] [--no-icons] [--list]

Note: the game art is copyrighted; keep extracted icons local, don't redistribute.
"""
import argparse
import os
import re
import struct
import sys

DEFAULT_GAME = "/mnt/z/SteamLibrary/steamapps/common/Melvor Idle 2"
DEFAULT_OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "cache")

# Godot CompressedTexture2D data formats
CTEX_DATA_PNG = 1
CTEX_DATA_WEBP = 2


class Pack:
    def __init__(self, exe_path):
        self.f = open(exe_path, "rb")
        base = self._find_pck_section()
        self.f.seek(base)
        header = self.f.read(40)
        if header[:4] != b"GDPC":
            raise ValueError("pck section does not start with GDPC")
        fmt, vmaj, vmin, vpat, flags = struct.unpack_from("<IIIII", header, 4)
        files_base, dir_offset = struct.unpack_from("<QQ", header, 24)
        if fmt != 4:
            print(f"warning: pack format {fmt}, script was written for 4", file=sys.stderr)
        self.godot_version = f"{vmaj}.{vmin}.{vpat}"
        rel = base if flags & 0x2 else 0  # relative file base
        self.f.seek(rel + dir_offset)
        count = struct.unpack("<I", self.f.read(4))[0]
        self.files = {}
        encrypted = 0
        for _ in range(count):
            n = struct.unpack("<I", self.f.read(4))[0]
            path = self.f.read(n).rstrip(b"\0").decode("utf-8")
            off, size = struct.unpack("<QQ", self.f.read(16))
            self.f.read(16)  # md5
            fflags = struct.unpack("<I", self.f.read(4))[0]
            if fflags & 1:
                encrypted += 1
            self.files[path] = (rel + files_base + off, size)
        if encrypted:
            print(f"warning: {encrypted} encrypted files (will be unreadable)", file=sys.stderr)

    def _find_pck_section(self):
        head = self.f.read(4096)
        pe = struct.unpack_from("<I", head, 0x3C)[0]
        nsec = struct.unpack_from("<H", head, pe + 6)[0]
        optsz = struct.unpack_from("<H", head, pe + 20)[0]
        for i in range(nsec):
            o = pe + 24 + optsz + 40 * i
            if head[o:o + 8].rstrip(b"\0") == b"pck":
                return struct.unpack_from("<I", head, o + 20)[0]  # PointerToRawData
        raise ValueError("no embedded pck section (separate .pck file?)")

    def read(self, path):
        off, size = self.files[path]
        self.f.seek(off)
        return self.f.read(size)


def ctex_image(data):
    """Return (ext, bytes) of the embedded image in a .ctex, or None if GPU-compressed."""
    if data[:4] != b"GST2":
        return None
    data_format = struct.unpack_from("<I", data, 36)[0]
    if data_format not in (CTEX_DATA_PNG, CTEX_DATA_WEBP):
        return None
    size = struct.unpack_from("<I", data, 52)[0]
    return (".png" if data_format == CTEX_DATA_PNG else ".webp"), data[56:56 + size]


def write(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as fh:
        fh.write(data)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", default=DEFAULT_GAME, help="game install folder")
    ap.add_argument("--out", default=DEFAULT_OUT, help="output folder (default: cache/)")
    ap.add_argument("--no-icons", action="store_true", help="skip texture extraction")
    ap.add_argument("--list", action="store_true", help="only list pack contents")
    args = ap.parse_args()

    pack = Pack(os.path.join(args.game, "Melvor2.exe"))
    print(f"pack: Godot {pack.godot_version}, {len(pack.files)} files", file=sys.stderr)

    if args.list:
        for path, (_, size) in sorted(pack.files.items()):
            print(size, path)
        return

    out = os.path.abspath(args.out)
    for path in pack.files:
        if path.startswith("Data/Packages/") and path.endswith(".json"):
            write(os.path.join(out, "data", os.path.basename(path)), pack.read(path))
            print("data:", path, file=sys.stderr)
    write(os.path.join(out, "data", "project.binary"), pack.read("project.binary"))

    if args.no_icons:
        return
    done = skipped = 0
    for path in pack.files:
        if not path.endswith((".png.import", ".svg.import", ".jpg.import", ".jpeg.import")):
            continue
        meta = pack.read(path).decode("utf-8", "replace")
        m = re.search(r'path(?:\.\w+)?="res://([^"]+\.ctex)"', meta)
        if not m or m.group(1) not in pack.files:
            skipped += 1
            continue
        img = ctex_image(pack.read(m.group(1)))
        if img is None:
            skipped += 1
            continue
        ext, blob = img
        source = path[:-len(".import")]
        write(os.path.join(out, "icons", os.path.splitext(source)[0] + ext), blob)
        done += 1
    print(f"icons: {done} written, {skipped} skipped", file=sys.stderr)


if __name__ == "__main__":
    main()
