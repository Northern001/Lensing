#!/usr/bin/env python3
"""Generic yt-dlp extractor for Lensing (protocol v1 + optional audio URL).

Lensing calls this script with a JSON request file.  We ask yt-dlp for the
available formats, then print one FILE line:

    FILE  video-url  title.mp4  size  referer  cookie  user-agent  audio-url

The 8th field is an extension of Lensing's FILE line: when present the engine
downloads the video and audio tracks and merges them with ffmpeg, the same way
it handles Bilibili's separate .m4s tracks.

No yt-dlp? Install it (`py -m pip install -U yt-dlp`) or set LENSING_YTDLP to
the executable.  Only fetch media you are allowed to download.
"""
import json
import os
import re
import shutil
import subprocess
import sys
import urllib.parse

DEFAULT_UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
              "(KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36")


def find_ytdlp():
    override = os.environ.get("LENSING_YTDLP", "").strip()
    if override:
        return override.split()
    managed = os.path.join(os.path.dirname(os.path.abspath(__file__)), "yt-dlp.exe")
    if os.path.isfile(managed):
        return [managed]
    for name in ("yt-dlp.exe", "yt-dlp"):
        found = shutil.which(name)
        if found:
            return [found]
    for name in ("py", "python"):
        if shutil.which(name):
            return [name, "-m", "yt_dlp"]
    return None


def proxy_args():
    proxy = (os.environ.get("LENSING_PROXY") or os.environ.get("HTTPS_PROXY")
             or os.environ.get("https_proxy") or "").strip()
    if not proxy:
        return []
    return ["--proxy", proxy]


def clean_name(name):
    text = re.sub(r"[\x00-\x1f\x7f]", "", name or "").strip()
    text = text.replace("\t", " ").replace("/", "_").replace("\\", "_")
    return text[:150] or "video"


def best(items, keys):
    def score(item):
        values = []
        for key, weight in keys:
            value = item.get(key)
            try:
                values.append(float(value) * weight)
            except (TypeError, ValueError):
                values.append(0.0)
        return tuple(values)
    return max(items, key=score) if items else None


def is_direct(fmt):
    protocol = str(fmt.get("protocol") or "").lower()
    return protocol in ("", "https", "http")


def format_rank(fmt, with_audio):
    # Direct http(s) files are best: Lensing can slice them with Range.
    # HLS manifests are the fallback; the engine can still download them.
    return (1 if is_direct(fmt) else 0,
            1 if fmt.get("ext") == "mp4" else 0,
            fmt.get("height") or 0,
            fmt.get("tbr") or 0,
            fmt.get("abr") or 0,
            1 if with_audio else 0)


def choose(formats):
    combined = [f for f in formats if f.get("vcodec") not in (None, "none")
                and f.get("acodec") not in (None, "none") and f.get("url")]
    if combined:
        return max(combined, key=lambda f: format_rank(f, True)), None

    videos = [f for f in formats if f.get("vcodec") not in (None, "none")
              and f.get("acodec") in (None, "none") and f.get("url")]
    audios = [f for f in formats if f.get("acodec") not in (None, "none")
              and f.get("vcodec") in (None, "none") and f.get("url")]
    video = max(videos, key=lambda f: format_rank(f, False)) if videos else None
    audio = max(audios, key=lambda f: (1 if is_direct(f) else 0,
                                       1 if f.get("ext") == "m4a" else 0,
                                       f.get("abr") or 0,
                                       f.get("filesize") or 0)) if audios else None
    if video is None:
        top = formats[0] if formats else {}
        if top.get("url"):
            return top, None
        return None, None
    return video, audio


def size_of(fmt):
    if not fmt:
        return 0
    value = fmt.get("filesize") or fmt.get("filesize_approx") or 0
    try:
        return int(value)
    except (TypeError, ValueError):
        return 0


def main():
    try:
        sys.stdout.reconfigure(encoding="utf-8", newline="\n")
    except Exception:
        pass
    if len(sys.argv) < 2:
        print("ERROR\tmissing input json path")
        return 0
    try:
        with open(sys.argv[1], encoding="utf-8") as f:
            req = json.load(f)
    except Exception as exc:
        print("ERROR\tbad input json: " + str(exc))
        return 0

    url = str(req.get("url") or "").strip()
    if not url:
        print("ERROR\tmissing url")
        return 0
    tool = find_ytdlp()
    if not tool:
        print("ERROR\t未找到 yt-dlp：在 Lensing 设置 → 连接 点「安装 yt-dlp」，"
              "或运行 py -m pip install -U yt-dlp")
        return 0

    cmd = tool + ["-J", "--no-warnings", "--no-playlist"] + proxy_args() + [url]
    try:
        proc = subprocess.run(cmd, capture_output=True, timeout=120)
    except subprocess.TimeoutExpired:
        print("ERROR\tyt-dlp 超时（120 秒）")
        return 0
    except Exception as exc:
        print("ERROR\tyt-dlp 启动失败：" + str(exc))
        return 0

    if proc.returncode != 0:
        err = (proc.stderr or b"").decode("utf-8", "replace").strip().splitlines()
        message = err[-1] if err else "yt-dlp 失败"
        print("ERROR\t" + message.replace("\t", " ").replace("\n", " "))
        return 0

    try:
        data = json.loads(proc.stdout.decode("utf-8", "replace"))
    except Exception as exc:
        print("ERROR\tyt-dlp 输出不是 JSON：" + str(exc))
        return 0
    if not isinstance(data, dict):
        print("ERROR\tyt-dlp 没有返回媒体信息")
        return 0

    formats = [f for f in (data.get("formats") or []) if isinstance(f, dict)]
    video, audio = choose(formats)
    if video is None:
        print("ERROR\tyt-dlp 没有找到可下载的视频格式")
        return 0

    title = clean_name(data.get("title") or data.get("id") or "video")
    ext = str(video.get("ext") or "mp4")
    if ext.lower() in ("mhtml", "none"):
        ext = "mp4"
    name = title + (".mp4" if ext.lower() == "mp4" else "." + ext)
    audio_url = str((audio or {}).get("url") or "")
    total_size = size_of(video) + size_of(audio)

    headers = video.get("http_headers") or {}
    referer = str(headers.get("Referer") or headers.get("referer")
                  or "https://www.youtube.com/")
    ua = str(headers.get("User-Agent") or headers.get("user-agent") or DEFAULT_UA)
    cookie = str(req.get("cookie") or "")
    if not cookie:
        cookie = str(headers.get("Cookie") or headers.get("cookie") or "")

    fields = [str(video.get("url") or ""), name, str(total_size),
              referer, cookie, ua, audio_url]
    clean = [x.replace("\t", " ").replace("\r", "").replace("\n", "") for x in fields]
    print("OK")
    print("FILE\t" + "\t".join(clean))
    note = "yt-dlp：" + str(video.get("format_id") or "?")
    if video.get("height"):
        note += " %sp" % video.get("height")
    if audio:
        note += " + 音频 " + str(audio.get("format_id") or "?")
    print("NOTE\t" + note.replace("\t", " "))
    return 0


if __name__ == "__main__":
    sys.exit(main())
