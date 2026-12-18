"""Push the current working-tree changes as one commit through the GitHub Git Data API.

Usage:  python scripts/push_api.py "commit message" [--dry-run]

Normal workflow is plain ``git commit && git push``.  This script is the
fallback for environments where ``github.com:443`` is blocked/reset but
``api.github.com`` is reachable: it takes every modified/untracked/deleted file
from ``git status``, uploads blobs, builds a tree on top of the remote main
head, creates the commit and fast-forwards ``refs/heads/main``.

The token comes from ``git credential fill`` (same credential helper git
uses); it is never printed.  Line endings of text files are normalised to
whatever the remote blob uses, so CRLF/LF churn does not show up as changes.
"""
import base64
import datetime
import hashlib
import json
import os
import subprocess
import sys
import urllib.request
from pathlib import Path

REPO = "Northern001/Lensing"
API = "https://api.github.com/repos/" + REPO
ROOT = Path(__file__).resolve().parents[1]


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    dry = "--dry-run" in sys.argv[1:]
    message = args[0] if args else "chore: update"

    p = subprocess.run(["git", "credential", "fill"], input="protocol=https\nhost=github.com\n\n",
                       capture_output=True, text=True, cwd=str(ROOT))
    token = [l.split("=", 1)[1] for l in p.stdout.splitlines() if l.startswith("password=")]
    if not token:
        sys.exit("push_api: no GitHub credential from 'git credential fill'")
    headers = {"Authorization": "token " + token[0], "Accept": "application/vnd.github+json",
               "User-Agent": "Lensing-release"}

    def git(*gargs):
        return subprocess.check_output(["git", *gargs], cwd=ROOT)

    def req(method, path, data=None):
        body = None if data is None else json.dumps(data).encode("utf-8")
        r = urllib.request.Request(API + path, data=body, method=method, headers=headers)
        if body is not None:
            r.add_header("Content-Type", "application/json")
        with urllib.request.urlopen(r, timeout=120) as resp:
            return json.loads(resp.read().decode("utf-8"))

    def git_blob_sha(data):
        h = hashlib.sha1()
        h.update(b"blob %d\0" % len(data))
        h.update(data)
        return h.hexdigest()

    status = git("-c", "core.quotepath=false", "status", "--porcelain", "-uall").decode("utf-8").splitlines()
    changed, deleted = [], []
    for line in status:
        if not line.strip():
            continue
        code, path = line[:2], line[3:].strip()
        if " -> " in path:
            old_path, path = path.split(" -> ", 1)
            if "R" in code:
                deleted.append(old_path)  # 重命名：旧路径也要在远端删除

        if "D" in code:
            deleted.append(path)
        elif path.endswith("/") or (ROOT / path).is_dir():
            for base, _, names in os.walk(ROOT / path):
                for n in names:
                    rel = os.path.relpath(os.path.join(base, n), ROOT).replace("\\", "/")
                    changed.append(rel)
        else:
            changed.append(path)
    print("changed", len(changed), "deleted", len(deleted))
    if not changed and not deleted:
        print("nothing to push")
        return

    base = req("GET", "/git/ref/heads/main")["object"]["sha"]
    print("base", base[:10], "msg", message)
    base_tree = req("GET", "/git/commits/" + base)["tree"]["sha"]
    tree_resp = req("GET", "/git/trees/" + base_tree + "?recursive=1")
    remote_blobs = {e["path"]: e["sha"] for e in tree_resp["tree"] if e["type"] == "blob"}

    def norm_eol(data, remote):
        if remote is None or b"\0" in data or b"\0" in remote[:4096]:
            return data
        r_crlf = remote.count(b"\r\n")
        r_lf = remote.count(b"\n") - r_crlf
        if r_crlf > 0 and r_lf == 0:
            return data.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")
        if r_crlf == 0 and r_lf > 0:
            return data.replace(b"\r\n", b"\n")
        return data

    entries, updated, same = [], [], []
    for path in changed:
        raw = (ROOT / path).read_bytes()
        remote_sha = remote_blobs.get(path)
        if remote_sha:
            remote_data = base64.b64decode(req("GET", "/git/blobs/" + remote_sha)["content"])
            fixed = norm_eol(raw, remote_data)
            if fixed != raw:
                updated.append(path + " (eol->remote)")
                raw = fixed
        if remote_sha == git_blob_sha(raw):
            same.append(path)
            continue
        if dry:
            entries.append({"path": path})
            continue
        blob = req("POST", "/git/blobs", {"content": base64.b64encode(raw).decode("ascii"), "encoding": "base64"})
        entries.append({"path": path, "mode": "100644", "type": "blob", "sha": blob["sha"]})
        print("blob", path, blob["sha"][:10], len(raw))
    for path in deleted:
        if path in remote_blobs:
            if not dry:
                entries.append({"path": path, "mode": "100644", "type": "blob", "sha": None})
            print("delete", path)
        else:
            print("delete-skip (not in remote)", path)
    if updated:
        print("eol adjusted:", updated)
    print("unchanged vs remote:", same)
    if dry:
        print("dry-run: would commit", len(entries), "change(s)")
        return
    if not entries:
        print("nothing to push")
        return
    tree = req("POST", "/git/trees", {"base_tree": base_tree, "tree": entries})["sha"]
    now = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    who = {"name": "Northern001", "email": "Northern001@users.noreply.github.com", "date": now}
    commit = req("POST", "/git/commits", {"message": message.rstrip("\n") + "\n", "tree": tree,
                                          "parents": [base], "author": who, "committer": who})
    print("commit", commit["sha"], commit["html_url"])
    req("PATCH", "/git/refs/heads/main", {"sha": commit["sha"], "force": False})
    print("main updated")


if __name__ == "__main__":
    main()
