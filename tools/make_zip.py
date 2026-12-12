"""Writes the release zip from the staged build folder so that it carries zero metadata from the build PC.

  python -I tools/make_zip.py BUILD_DIR OUT.zip

Every entry receives a fixed timestamp (no build time of day or time zone), '/' separators,
sorted deterministic order, plain MS-DOS archive attribute (0x20), and no extra fields.
"""
import os
import sys
import zipfile

FIXED = (2026, 1, 1, 0, 0, 0)


def walk_sorted(root):
    for dp, dns, fns in os.walk(root):
        dns.sort()
        for f in sorted(fns):
            p = os.path.join(dp, f)
            yield p, os.path.relpath(p, root).replace(os.sep, "/")


def main(build_dir: str, out_zip: str):
    count = 0
    with zipfile.ZipFile(out_zip, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for full_path, arc_name in walk_sorted(build_dir):
            with open(full_path, "rb") as fh:
                data = fh.read()
            zi = zipfile.ZipInfo(arc_name, date_time=FIXED)
            zi.compress_type = zipfile.ZIP_DEFLATED
            zi.create_system = 0
            zi.external_attr = 0x20
            zf.writestr(zi, data)
            count += 1
    print(f"zip entries: {count}")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
