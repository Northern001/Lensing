"""Create the annotated release tag (vX.Y.Z) on GitHub through the REST API.

Usage:  python scripts/release_tag.py [--commit SHA] [--wait]

Normal workflow is ``git tag -a vX.Y.Z -m "Lensing X.Y.Z" && git push origin vX.Y.Z``.
This script is the fallback for environments where git push is blocked: it
creates the annotated tag object + ref via the API on top of the remote main
head (or --commit), after checking that VERSION at that commit equals the
local VERSION.

Pushing the tag triggers .github/workflows/build.yml (``on: push: tags``),
which rebuilds everything, runs the tests and publishes the GitHub Release
with the CI-built assets.  With --wait the script follows that workflow run
and exits non-zero if it fails.

Release runbook: docs/releasing.md
"""
import base64
import datetime
import json
import re
import ssl
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

REPO = "Northern001/Lensing"
API = "https://api.github.com/repos/" + REPO
ROOT = Path(__file__).resolve().parents[1]
CTX = ssl._create_unverified_context()


def token():
    p = subprocess.run(["git", "credential", "fill"], input="protocol=https\nhost=github.com\n\n",
                       capture_output=True, text=True, cwd=str(ROOT))
    val = [l.split("=", 1)[1] for l in p.stdout.splitlines() if l.startswith("password=")]
    if not val:
        sys.exit("release_tag: no GitHub credential from 'git credential fill'")
    return val[0]


def main():
    ver = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    tag = "v" + ver
    args = sys.argv[1:]
    wait = "--wait" in args
    commit = None
    if "--commit" in args:
        commit = args[args.index("--commit") + 1]

    H = {"Authorization": "token " + token(), "Accept": "application/vnd.github+json",
         "User-Agent": "Lensing-release"}

    def api(method, path, payload=None, raw=False):
        data = None if payload is None else json.dumps(payload).encode("utf-8")
        req = urllib.request.Request(API + path, data=data, method=method, headers=H)
        if data is not None:
            req.add_header("Content-Type", "application/json")
        try:
            with urllib.request.urlopen(req, context=CTX, timeout=60) as resp:
                body = resp.read().decode("utf-8")
                return body if raw else json.loads(body or "{}")
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return None
            raise

    if not commit:
        commit = api("GET", "/git/ref/heads/main")["object"]["sha"]
    remote_ver = base64.b64decode(api("GET", "/contents/VERSION?ref=" + commit)["content"]).decode("utf-8").strip()
    if remote_ver != ver:
        sys.exit("release_tag: commit %s has VERSION %s, local VERSION is %s" % (commit[:8], remote_ver, ver))
    print("commit", commit[:10], "VERSION", remote_ver, "-> tag", tag)

    existing = api("GET", "/git/ref/tags/" + tag)
    if existing:
        print("tag %s already exists (%s)" % (tag, existing["object"]["sha"][:10]))
    else:
        now = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        tag_obj = api("POST", "/git/tags", {
            "tag": tag, "message": "Lensing " + ver, "object": commit, "type": "commit",
            "tagger": {"name": "Northern001", "email": "Northern001@users.noreply.github.com", "date": now},
        })
        api("POST", "/git/refs", {"ref": "refs/tags/" + tag, "sha": tag_obj["sha"]})
        print("tag created", tag_obj["sha"])

    if not wait:
        print("the tag workflow will build and publish the Release (watch: Actions -> build)")
        return

    run = None
    for _ in range(30):
        runs = api("GET", "/actions/runs?event=push&per_page=30")["workflow_runs"]
        for r in runs:
            if r.get("head_branch") == tag:
                run = r
                break
        if run:
            break
        time.sleep(4)
    if not run:
        sys.exit("release_tag: no workflow run found for tag " + tag)
    print("run", run["id"], run["html_url"], flush=True)
    for _ in range(72):
        r = api("GET", "/actions/runs/%d" % run["id"])
        if r["status"] == "completed":
            print("DONE", r["conclusion"])
            if r["conclusion"] != "success":
                sys.exit(1)
            return
        time.sleep(10)
    sys.exit("release_tag: workflow run still not finished")


if __name__ == "__main__":
    main()
