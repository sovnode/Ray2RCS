"""Repository privacy audit before public GitHub commits, pushes, or release archives.

Scans git-tracked files (both staged index and working tree), optional release .zip archives
(including UTF-16LE string literals inside compiled .NET / native .dll and .exe binaries),
and optional full git commit history (every blob, commit message, author/committer identity,
and UTC-midnight timestamp requirement).

Exit code 0 if clean, 1 if any PII / private / machine-identifying data is found.

Usage:
  python tools/privacy_check.py [--repo DIR] [--zip FILE.zip ...] [--dir FOLDER ...] [--history]
"""
import argparse
import io
import os
import re
import subprocess
import sys
import zipfile

ALLOW_EMAIL = re.compile(
    r"(@users\.noreply\.github\.com|^noreply@anthropic\.com|^noreply@github\.com|@example\.(com|org|net))$",
    re.I,
)
EMAIL = re.compile(rb"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}")
USERPATH = re.compile(
    rb"[A-Za-z]:[\\/]+(?:Users|Documents and Settings)[\\/]+(?!Public\b|Default\b|<|%|\{|\$)[^\\/\s\"'<>]+",
    re.I,
)
DRIVEPATH = re.compile(rb"(?<![A-Za-z0-9])[A-Za-z]:[\\/]+[A-Za-z0-9 _.()-]{2,}")
GENERIC_DRIVEPATH = re.compile(
    r"^[A-Za-z]:[\\/]+(Program Files|Program Files \(x86\)|Windows|ProgramData|Scans|Projects|Output|Example|Path|Folder)\b"
    r"|^[A-Za-z]:[\\/]+Users$",
    re.I,
)
UNC = re.compile(rb"(?<![\\A-Za-z0-9])\\\\(?![.\\]\\pipe\\)[A-Za-z0-9.-]{3,}\\[A-Za-z0-9$ _.-]+")
IPV4 = re.compile(rb"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])")
IGNORE_IP = {b"0.0.0.0", b"127.0.0.1", b"255.255.255.255"}

NEVER = re.compile(
    r"(^|/)(install\.json|presets\.json|settings\.json|install-record\.json|direct_url\.json|"
    r"denylist\.txt|allow\.txt|pyvenv\.cfg|(site|user)customize\.py|[^/]*\.(jsonl|lnk|log|pth|pyc|pdb)|"
    r"[^/]*\.private\.[^/]*|private/.*|AGENTS\.md|CLAUDE\.md|GEMINI\.md)$",
    re.I,
)
MEDIA = re.compile(
    r"\.(jpe?g|png|gif|heic|heif|webp|dng|tiff?|mp4|mov|m4v|mkv|webm|avi|insv|insp|360|lrv|msg|zip|7z|"
    r"pcd|ply|las|laz|e57|rcs|rcp|bag|amap|amx|dwg|dxf)$",
    re.I,
)
TEXT_EXT = {
    ".py", ".pyw", ".ps1", ".cmd", ".bat", ".vbs", ".cs", ".csproj", ".sln", ".cpp", ".h", ".hpp",
    ".txt", ".md", ".json", ".pth", ".cfg", ".toml", ".ini", ".yml", ".yaml", ".html", ".xml",
    ".csv", ".tcl", ".sh", ".gitignore", ".gitattributes", ""
}

def needs_word_boundary(term: str) -> bool:
    return term.isalpha() and len(term) <= 8


def norm(b: bytes) -> bytes:
    return re.sub(rb"[\\/]+", b"/", b.lower())


def load_terms(repo_root: str):
    raw_terms = []
    denylist_path = os.path.join(repo_root, "private", "denylist.txt")
    if os.path.exists(denylist_path):
        with io.open(denylist_path, encoding="utf-8") as fh:
            for line in fh:
                s = line.strip()
                if s and not s.startswith("#"):
                    raw_terms.append(s)

    for var in ("USERNAME", "COMPUTERNAME", "USERDOMAIN", "USERDNSDOMAIN"):
        v = os.environ.get(var, "").strip()
        if len(v) >= 3 and v.upper() not in ("WORKGROUP", "NT AUTHORITY"):
            raw_terms.append(v)

    seen = set()
    unique_terms = []
    for t in raw_terms:
        kl = t.lower()
        if kl not in seen:
            seen.add(kl)
            unique_terms.append(t)

    variants = []
    for t in unique_terms:
        forms = {t}
        if " " in t:
            forms |= {t.replace(" ", r) for r in ("", "_", "-", ".", "+", "%20", "  ")}
        variants.append((t, sorted(forms)))
    return variants


def _contains_term(hay_utf8_norm: bytes, data_lower_raw: bytes, form: str, word_bounded: bool):
    f_low = form.lower()
    needle8 = norm(f_low.encode("utf-8"))
    if word_bounded:
        pat = rb"(?<![a-z0-9])" + re.escape(needle8) + rb"(?![a-z0-9])"
        if re.search(pat, hay_utf8_norm):
            return ("utf-8", form)
    else:
        if needle8 in hay_utf8_norm:
            return ("utf-8", form)

    for enc in ("utf-16-le", "utf-16-be"):
        seps = ("\\", "/") if ("\\" in f_low or "/" in f_low) else (None,)
        for sep in seps:
            target = f_low.replace("\\", sep).replace("/", sep) if sep else f_low
            needle16 = target.encode(enc)
            idx = data_lower_raw.find(needle16)
            while idx != -1:
                if not word_bounded:
                    return (enc, target)
                step = 2
                prev_ok = True
                next_ok = True
                if idx >= step:
                    pb = data_lower_raw[idx - step : idx]
                    ch = pb[0] if enc == "utf-16-le" else pb[1]
                    hi = pb[1] if enc == "utf-16-le" else pb[0]
                    if hi == 0 and ((97 <= ch <= 122) or (48 <= ch <= 57)):
                        prev_ok = False
                end = idx + len(needle16)
                if end + step <= len(data_lower_raw):
                    nb = data_lower_raw[end : end + step]
                    ch = nb[0] if enc == "utf-16-le" else nb[1]
                    hi = nb[1] if enc == "utf-16-le" else nb[0]
                    if hi == 0 and ((97 <= ch <= 122) or (48 <= ch <= 57)):
                        next_ok = False
                if prev_ok and next_ok:
                    return (enc, target)
                idx = data_lower_raw.find(needle16, idx + 2)
    return None


def is_text(name: str) -> bool:
    base = name.replace("\\", "/").rsplit("/", 1)[-1]
    ext = os.path.splitext(base)[1].lower()
    return ext in TEXT_EXT or base.lower() in ("license", "readme", "notice")


def scan_bytes(name: str, data: bytes, words, binary: bool = False):
    hits = []
    hay8 = norm(data)
    data_low = data.lower()

    for t, forms in words:
        wb = needs_word_boundary(t)
        found = None
        for f in forms:
            res = _contains_term(hay8, data_low, f, wb)
            if res:
                found = (res[1], res[0])
                break
        if found:
            hits.append((name, f"term:{t}", f"private term {t!r} (matched {found[0]!r} in {found[1]})"))

    norm_name = "/" + name.replace("\\", "/").lower().lstrip("/")
    is_vendor_engine_bin = binary and "/engine/" in norm_name and norm_name.endswith(".dll")
    if not is_vendor_engine_bin:
        for m in EMAIL.finditer(data):
            s = m.group().decode("latin-1")
            if not ALLOW_EMAIL.search(s):
                hits.append((name, "email:" + s.lower(), f"e-mail address {s!r}"))

    decoded_views = [("utf-8", data)]
    if binary:
        try:
            u16_ascii = re.sub(rb"([\x20-\x7e])\x00", rb"\1", data)
            decoded_views.append(("utf-16le", u16_ascii))
        except Exception:
            pass

    seen_keys = set()
    for vname, buf in decoded_views:
        if vname == "utf-16le" and not is_vendor_engine_bin:
            for m in EMAIL.finditer(buf):
                s = m.group().decode("latin-1")
                k = "email:" + s.lower()
                if not ALLOW_EMAIL.search(s) and k not in seen_keys:
                    seen_keys.add(k)
                    hits.append((name, k, f"e-mail address {s!r} ({vname})"))
        for rx, what in ((USERPATH, "user-profile path"), (UNC, "network path")):
            for m in rx.finditer(buf):
                s = m.group().decode("latin-1")
                k = what + ":" + s.lower()
                if k not in seen_keys:
                    seen_keys.add(k)
                    hits.append((name, k, f"{what} {s!r}"))

    if not binary:
        for m in DRIVEPATH.finditer(data):
            s = m.group().decode("latin-1")
            if not GENERIC_DRIVEPATH.match(s):
                hits.append((name, "path:" + s.lower(), f"non-generic drive path {s!r}"))
        for m in IPV4.finditer(data):
            if m.group() not in IGNORE_IP:
                s = m.group().decode("latin-1")
                hits.append((name, "ip:" + s, f"IPv4 address {s!r} (verify not internal)"))

    return hits


def git_tracked(root: str):
    p = subprocess.run(["git", "-C", root, "ls-files", "-z", "--cached"], capture_output=True)
    if p.returncode != 0:
        return []
    return [x for x in p.stdout.decode("utf-8", "replace").split("\0") if x]


def git_blob(root: str, spec: str):
    p = subprocess.run(["git", "-C", root, "cat-file", "blob", spec], capture_output=True)
    return p.stdout if p.returncode == 0 else None


def read_disk_bytes(path: str):
    try:
        with open(path, "rb") as fh:
            return fh.read()
    except OSError:
        return None


def main():
    default_repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", default=default_repo, help="Git repository root to check")
    ap.add_argument("--zip", action="append", default=[], help="Release .zip file(s) to audit")
    ap.add_argument("--dir", action="append", default=[], help="Loose directory/package folder(s) to audit")
    ap.add_argument("--history", action="store_true", help="Audit all git commits, authors, timestamps, and historical blobs")
    args = ap.parse_args()

    root = os.path.abspath(args.repo)
    words = load_terms(root)
    problems = []

    if os.path.isdir(os.path.join(root, ".git")):
        for rel in git_tracked(root):
            r = rel.replace("\\", "/")
            if NEVER.search(r) or MEDIA.search(r):
                problems.append(f"{rel}: forbidden file type tracked by git")
            seen = set()
            for label, data in (("staged", git_blob(root, ":" + rel)), ("working-tree", read_disk_bytes(os.path.join(root, rel)))):
                if data is None or data in seen:
                    continue
                seen.add(data)
                for h in scan_bytes(rel, data, words, binary=not is_text(r)):
                    problems.append(f"{h[0]} ({label}): {h[2]}")
            for h in scan_bytes(f"(filename) {rel}", rel.encode("utf-8"), words, binary=True):
                problems.append(f"{h[0]}: {h[2]}")

        if args.history:
            log_proc = subprocess.run(
                ["git", "-C", root, "log", "--all", "--format=%an%n%ae%n%cn%n%ce%n%ai%n%ci%n%B"],
                capture_output=True,
            )
            if log_proc.returncode == 0 and log_proc.stdout:
                for h in scan_bytes("(git history metadata)", log_proc.stdout, words, binary=False):
                    problems.append(f"{h[0]}: {h[2]}")
                for line in log_proc.stdout.decode("utf-8", "replace").splitlines():
                    if re.match(r"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d [+-]\d{4}$", line) and not line.endswith(" 00:00:00 +0000"):
                        problems.append(
                            f"(git history): commit timestamp '{line}' is not UTC midnight '00:00:00 +0000' (reveals timezone/work hours; commit via tools/commit.py)"
                        )

            rev_proc = subprocess.run(["git", "-C", root, "rev-list", "--all", "--objects"], capture_output=True)
            if rev_proc.returncode == 0:
                for line in rev_proc.stdout.decode("utf-8", "replace").splitlines():
                    sha, _, path = line.partition(" ")
                    if not path:
                        continue
                    t_proc = subprocess.run(["git", "-C", root, "cat-file", "-t", sha], capture_output=True, text=True)
                    if t_proc.stdout.strip() != "blob":
                        continue
                    r = path.replace("\\", "/")
                    if NEVER.search(r) or MEDIA.search(r):
                        problems.append(f"(git history) {path} @{sha[:8]}: forbidden file type in history")
                    blob = git_blob(root, sha) or b""
                    for h in scan_bytes(path, blob, words, binary=not is_text(r)):
                        problems.append(f"(git history) {path} @{sha[:8]}: {h[2]}")

    for d in args.dir:
        d_abs = os.path.abspath(d)
        for cur_root, _, files in os.walk(d_abs):
            for fn in files:
                full = os.path.join(cur_root, fn)
                rel = os.path.relpath(full, d_abs).replace("\\", "/")
                if NEVER.search(rel) or (MEDIA.search(rel) and not rel.lower().endswith(".ico")):
                    problems.append(f"[dir:{os.path.basename(d_abs)}] {rel}: forbidden file in package")
                for h in scan_bytes(rel, rel.encode("utf-8"), words, binary=True):
                    problems.append(f"[dir:{os.path.basename(d_abs)}] (filename) {rel}: {h[2]}")
                data = read_disk_bytes(full) or b""
                for h in scan_bytes(rel, data, words, binary=not is_text(rel)):
                    problems.append(f"[dir:{os.path.basename(d_abs)}] {rel}: {h[2]}")

    for z in args.zip:
        with zipfile.ZipFile(z, "r") as zf:
            if zf.comment:
                for h in scan_bytes("zip-comment", zf.comment, words, binary=False):
                    problems.append(f"{os.path.basename(z)} (comment): {h[2]}")
            for info in zf.infolist():
                fn = info.filename
                norm_fn = fn.replace("\\", "/")
                for h in scan_bytes(fn, fn.encode("utf-8"), words, binary=True):
                    problems.append(f"{os.path.basename(z)}!{fn} (entry name): {h[2]}")
                if NEVER.search(norm_fn) or (MEDIA.search(norm_fn) and not norm_fn.lower().endswith(".ico")):
                    problems.append(f"{os.path.basename(z)}!{fn}: forbidden file type inside release zip")
                if info.is_dir():
                    continue
                data = zf.read(info)
                for h in scan_bytes(fn, data, words, binary=not is_text(norm_fn)):
                    problems.append(f"{os.path.basename(z)}!{fn}: {h[2]}")

    for p in problems:
        print(p)
    print(f"privacy check: {f'{len(problems)} problem(s) FOUND' if problems else 'CLEAN (0 problems)'}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
