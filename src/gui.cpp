#include <windows.h>
#include <commctrl.h>
#include <shellapi.h>
#include <shlobj.h>
#include <windowsx.h>
#include <strsafe.h>

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <cwctype>

#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include "api_server.h"
#include "downloader.h"
#include "grab.h"
#include "http_client.h"
#include "secret.h"
#include "i18n.h"
#include "postprocess.h"
#include "util.h"
#include "d2d_util.h"
#include "native_host.h"
#include "update.h"
#include "version.h"

namespace fs = std::filesystem;

namespace {

using i18n::T;

constexpr int WM_APP_TASK_FINISHED = WM_APP + 1;
constexpr int WM_APP_TRAY = WM_APP + 2;
constexpr int WM_APP_UPDATE_READY = WM_APP + 3;
constexpr int WM_APP_UPDATE_PROGRESS = WM_APP + 4;
constexpr int WM_APP_UPDATE_DONE = WM_APP + 5;
constexpr int WM_APP_EXT_UPDATED = WM_APP + 6;
constexpr UINT_PTR TIMER_UI = 1;
constexpr UINT_PTR TIMER_CLIP = 2;
constexpr UINT_PTR TIMER_UPDATE = 3;

enum ControlId {
    IDC_ADD = 1001,
    IDC_RESUME,
    IDC_PAUSE,
    IDC_REMOVE,
    IDC_OPENFILE,
    IDC_OPENDIR,
    IDC_SETTINGS,
    IDC_LIST = 1100,
    IDC_STATUS = 1101,
    CMD_ABOUT = 1200,
    CMD_CHECK_UPDATE,
    CMD_EXIT,
    CMD_TASK_STARTALL = 1210,
    CMD_TASK_PAUSEALL,
    CMD_TASK_CLEARDONE,
    CMD_CTX_OPEN = 1300,
    CMD_CTX_DIR,
    CMD_CTX_COPY,
    CMD_CTX_DETAILS,
    CMD_CTX_REDL,
    CMD_CTX_DEL,
    CMD_CTX_DELFILE,
    IDC_GRAB = 1102,
};

enum TaskState { TS_QUEUED = 0, TS_RUNNING, TS_PAUSED, TS_DONE, TS_ERROR, TS_CANCELLED };

constexpr COLORREF kWinPaused = RGB(202, 80, 16);       // warm orange, "paused"
constexpr COLORREF kWinPausedFill = RGB(233, 133, 66);  // lighter orange progress fill

struct GuiTask {
    int id = 0;
    std::wstring url;
    std::string urlUtf8;
    std::wstring name;
    std::wstring dir;
    int threads = 8;
    uint64_t chunkSize = 0;
    tg::HeaderList headers;
    std::vector<std::wstring> mirrors;  // extra sources of the same bytes
    // Chosen in the New Download dialog. When postsOverride is true these
    // actions replace the global "post=" default for this task only.
    std::vector<tg::PostAction> posts;
    bool postsOverride = false;
    // Site grab: a crawl job shown like a normal row. done/total hold file
    // counts; grabBytes feeds the speed column.
    bool isGrab = false;
    tg::GrabOptions grab;
    std::atomic<bool> grabCancel{false};
    std::atomic<uint64_t> grabBytes{0};
    std::atomic<int> runGen{0};  // a newer StartTask supersedes older workers
    std::atomic<int> state{TS_QUEUED};
    std::atomic<uint64_t> done{0};
    std::atomic<uint64_t> total{0};
    std::mutex mtx;
    std::wstring output;
    std::wstring message;
    std::wstring sha;
    std::shared_ptr<tg::Downloader> dl;
    double seconds = 0.0;

    // UI thread only
    double speed = 0.0;
    uint64_t lastDone = 0;
    std::chrono::steady_clock::time_point lastTime;
    double displayDone = -1;  // eased progress for a smooth bar
};

// Task created through the built-in API (extension downloads), mirrored into
// the list without taking over its lifecycle.
struct ApiView {
    tg::ApiTaskSnapshot snap;
    double speed = 0.0;
    uint64_t lastDone = 0;
    std::chrono::steady_clock::time_point lastTime{};
    double displayDone = -1;
};

// One row in the list, built from either a GuiTask or an ApiView.
struct RowData {
    int id = 0;
    bool api = false;
    std::wstring url;
    std::wstring name;
    std::wstring output;
    std::wstring message;
    int state = TS_QUEUED;
    uint64_t done = 0;
    uint64_t total = 0;
    double speed = 0.0;
    double displayDone = -1;
    std::wstring sha;
    double seconds = 0.0;
    int threads = 0;
    uint64_t chunk = 0;
    bool grab = false;       // site-grab row (files instead of bytes)
    std::wstring stateText;  // overrides StateText() while grabbing
};

struct Config {
    std::wstring dir;
    std::wstring lang = L"auto";  // "auto" or zh-CN/en/zh-TW/ja/ko/de/fr/es/pt/ru/it/pl
    int uiScale = 0;  // 0 = follow system DPI; otherwise 100/125/150 percent
    std::wstring post;  // comma-separated post actions (extract-audio, archive, ...)
    int threads = 8;
    int maxConcurrent = 3;
    bool apiEnabled = true;
    int port = 8765;
    bool clipboardWatch = false;
    bool closeToTray = true;
    bool notifyDone = true;  // completion toast; on by default, can be disabled
    std::wstring proxy;       // empty = system proxy; "host:port" otherwise
    int limitKiB = 0;         // global speed cap; 0 = unlimited
    std::string apiToken;     // when set, local API calls need token=<value>
    // When the queue drains: "" | "shutdown" | "sleep" | "run:<command>"
    std::wstring onComplete;
    int winX = -1, winY = -1, winW = 0, winH = 0;  // last window position/size
};

int g_dpi = 96;
int S(int v) { return MulDiv(v, g_dpi, 96); }
HINSTANCE g_inst = nullptr;

std::wstring ExeDir();

void GuiLog(const wchar_t* msg) {
    std::ofstream out(fs::path(ExeDir() + L"\\gui.log"), std::ios::app | std::ios::binary);
    if (out) out << util::W2U8(msg) << "\n";
}

std::wstring TrimW(std::wstring s) {
    size_t a = s.find_first_not_of(L" \t\r\n");
    size_t b = s.find_last_not_of(L" \t\r\n");
    if (a == std::wstring::npos) return L"";
    return s.substr(a, b - a + 1);
}

// "extract-audio, remux:mkv, archive" -> parsed actions (invalid tokens are
// ignored; the post-processing engine reports them when they fail to run).
std::vector<tg::PostAction> ParsePostList(const std::wstring& text) {
    std::vector<tg::PostAction> out;
    const std::string s = util::W2U8(text);
    std::string cur;
    auto flush = [&]() {
        size_t a = cur.find_first_not_of(" \t\r\n");
        size_t b = cur.find_last_not_of(" \t\r\n");
        if (a != std::string::npos) {
            tg::PostAction action;
            std::string err;
            if (tg::ParsePostAction(cur.substr(a, b - a + 1), action, err))
                out.push_back(action);
        }
        cur.clear();
    };
    for (char c : s) {
        if (c == ',' || c == ';')
            flush();
        else
            cur += c;
    }
    flush();
    return out;
}

bool IsHttpUrlW(const std::wstring& s) {
    return s.rfind(L"http://", 0) == 0 || s.rfind(L"https://", 0) == 0;
}

bool IsDownloadUrlW(const std::wstring& s) {
    return IsHttpUrlW(s) || s.rfind(L"ftp://", 0) == 0 || s.rfind(L"ftps://", 0) == 0;
}

// "https://a/file, https://b/file" -> mirror URLs (http(s) only, max 8).
std::vector<std::wstring> ParseMirrorList(const std::wstring& text) {
    std::vector<std::wstring> out;
    std::wstring cur;
    auto flush = [&]() {
        std::wstring t = TrimW(cur);
        if (!t.empty() && IsHttpUrlW(t) && out.size() < 8 &&
            std::find(out.begin(), out.end(), t) == out.end())
            out.push_back(t);
        cur.clear();
    };
    for (wchar_t c : text) {
        if (c == L',' || c == L';' || c == L' ' || c == L'\t' || c == L'\r' || c == L'\n')
            flush();
        else
            cur += c;
    }
    flush();
    return out;
}

std::string FormatEta(double seconds) {
    if (!std::isfinite(seconds) || seconds < 0) return "--";
    int s = (int)std::ceil(seconds);
    char buf[24];
    if (s >= 3600)
        snprintf(buf, sizeof(buf), "%d:%02d:%02d", s / 3600, (s % 3600) / 60, s % 60);
    else
        snprintf(buf, sizeof(buf), "%02d:%02d", s / 60, s % 60);
    return buf;
}

std::wstring ErrorHint(const std::wstring& message) {
    std::string m = util::W2U8(message);
    int code = 0;
    size_t p = m.find("HTTP ");
    if (p != std::string::npos) code = atoi(m.c_str() + p + 5);
    if (code == 400) return T(L"请求格式有误，请检查链接。");
    if (code == 401 || code == 403)
        return T(L"服务器拒绝访问：可能需要登录、Referer 或 Cookie；登录后从浏览器扩展重新发送会自动带上 Cookie。");
    if (code == 404)
        return T(L"资源不存在、链接已失效，或该地址需要登录；登录后从浏览器扩展重新发送会自动带上 Cookie。");
    if (code == 408) return T(L"请求超时，可稍后重试。");
    if (code == 416) return T(L"请求的字节范围无效，可尝试重新下载。");
    if (code == 429) return T(L"服务器限流，请稍后重试或降低连接数。");
    if (code >= 500) return T(L"服务器暂时不可用，稍后重试即可。");
    if (m.find("timeout") != std::string::npos || m.find("timed out") != std::string::npos ||
        m.find("12002") != std::string::npos)
        return T(L"网络超时，检查网络或稍后重试。");
    if (m.find("12029") != std::string::npos || m.find("12007") != std::string::npos)
        return T(L"无法连接服务器，请检查网络、地址或端口。");
    if (m.find("12152") != std::string::npos) return T(L"服务器响应异常，可重试或换镜像。");
    return T(L"可点「继续/重试」从断点继续。");
}

std::wstring GetClipboardText(HWND owner) {
    std::wstring out;
    if (!OpenClipboard(owner)) return out;
    HANDLE h = GetClipboardData(CF_UNICODETEXT);
    if (h) {
        auto* p = (const wchar_t*)GlobalLock(h);
        if (p) {
            out = p;
            GlobalUnlock(h);
        }
    }
    CloseClipboard();
    return out;
}

void SetClipboardText(HWND owner, const std::wstring& text) {
    if (!OpenClipboard(owner)) return;
    EmptyClipboard();
    size_t bytes = (text.size() + 1) * sizeof(wchar_t);
    HGLOBAL mem = GlobalAlloc(GMEM_MOVEABLE, bytes);
    if (mem) {
        void* p = GlobalLock(mem);
        memcpy(p, text.c_str(), bytes);
        GlobalUnlock(mem);
        SetClipboardData(CF_UNICODETEXT, mem);
    }
    CloseClipboard();
}

std::wstring ExeDir() {
    wchar_t buf[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, buf, MAX_PATH);
    fs::path p(std::wstring(buf, n));
    return p.parent_path().wstring();
}

std::wstring DefaultDownloadDir() {
    PWSTR p = nullptr;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_Downloads, 0, nullptr, &p)) && p) {
        std::wstring s = p;
        CoTaskMemFree(p);
        return s;
    }
    wchar_t buf[MAX_PATH] = {0};
    GetEnvironmentVariableW(L"USERPROFILE", buf, MAX_PATH);
    return std::wstring(buf) + L"\\Downloads";
}

std::wstring ConfigPath() { return ExeDir() + L"\\Lensing.ini"; }

// 1.0.1: the product was renamed from TurboGet. Move the old files in place
// once so portable/installed users keep their settings and task list.
void MigrateLegacyFiles() {
    const std::wstring dir = ExeDir();
    auto moveIfMissing = [&](const wchar_t* from, const wchar_t* to) {
        std::error_code ec;
        fs::path a = fs::path(dir) / from;
        fs::path b = fs::path(dir) / to;
        if (!fs::exists(b, ec) && fs::exists(a, ec)) {
            fs::rename(a, b, ec);
            if (ec) {
                std::error_code ec2;
                fs::copy_file(a, b, fs::copy_options::overwrite_existing, ec2);
            }
        }
    };
    moveIfMissing(L"TurboGet.ini", L"Lensing.ini");
    moveIfMissing(L"TurboGet.tasks", L"Lensing.tasks");
}

std::string ProtectConfigValue(const std::string& v) {
    if (v.empty()) return "";
    std::string p = secret::Protect(v);
    return p.empty() ? v : p;  // DPAPI failure falls back to plain text
}

std::string UnprotectConfigValue(const std::string& v) {
    if (!secret::IsProtected(v)) return v;
    std::string out;
    return secret::Unprotect(v, out) ? out : "";
}

Config LoadConfig() {
    Config c;
    c.dir = DefaultDownloadDir();
    std::ifstream in(fs::path(ConfigPath()), std::ios::binary);
    std::string line;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.empty() || line[0] == '#') continue;
        size_t eq = line.find('=');
        if (eq == std::string::npos) continue;
        std::string key = line.substr(0, eq);
        std::string val = line.substr(eq + 1);
        if (key == "dir") c.dir = util::U82W(val);
        else if (key == "lang") c.lang = util::U82W(val);
        else if (key == "uiScale") c.uiScale = atoi(val.c_str());
        else if (key == "post") c.post = util::U82W(val);
        else if (key == "threads") c.threads = std::max(1, std::min(32, atoi(val.c_str())));
        else if (key == "maxConcurrent") c.maxConcurrent = std::max(0, std::min(10, atoi(val.c_str())));
        else if (key == "apiEnabled") c.apiEnabled = val == "1";
        else if (key == "port") c.port = std::max(1, std::min(65535, atoi(val.c_str())));
        else if (key == "clipboardWatch") c.clipboardWatch = val == "1";
        else if (key == "closeToTray") c.closeToTray = val == "1";
        else if (key == "notifyDone") c.notifyDone = val == "1";
        else if (key == "proxy") c.proxy = util::U82W(UnprotectConfigValue(val));
        else if (key == "limit") c.limitKiB = std::max(0, std::min(1024 * 1024, atoi(val.c_str())));
        else if (key == "apiToken") {
            if (secret::IsProtected(val)) {
                std::string out;
                // Fail closed: if DPAPI cannot unlock (another Windows user or
                // machine), do not silently turn the local API into no-token mode.
                c.apiToken = secret::Unprotect(val, out) ? out : std::string("\x01dpapi-locked");
            } else {
                c.apiToken = val;
            }
        }
        else if (key == "onComplete") c.onComplete = util::U82W(val);
        else if (key == "winX") c.winX = atoi(val.c_str());
        else if (key == "winY") c.winY = atoi(val.c_str());
        else if (key == "winW") c.winW = atoi(val.c_str());
        else if (key == "winH") c.winH = atoi(val.c_str());
    }
    if (c.dir.empty()) c.dir = DefaultDownloadDir();
    return c;
}

void SaveConfig(const Config& c) {
    std::ostringstream out;
    out << "dir=" << util::W2U8(c.dir) << "\n";
    out << "lang=" << util::W2U8(c.lang) << "\n";
    out << "uiScale=" << c.uiScale << "\n";
    out << "post=" << util::W2U8(c.post) << "\n";
    out << "threads=" << c.threads << "\n";
    out << "maxConcurrent=" << c.maxConcurrent << "\n";
    out << "apiEnabled=" << (c.apiEnabled ? 1 : 0) << "\n";
    out << "port=" << c.port << "\n";
    out << "clipboardWatch=" << (c.clipboardWatch ? 1 : 0) << "\n";
    out << "closeToTray=" << (c.closeToTray ? 1 : 0) << "\n";
    out << "notifyDone=" << (c.notifyDone ? 1 : 0) << "\n";
    std::string proxy8 = util::W2U8(c.proxy);
    // Only hide proxy credentials; a plain host:port stays readable.
    if (proxy8.find('@') != std::string::npos) proxy8 = ProtectConfigValue(proxy8);
    out << "proxy=" << proxy8 << "\n";
    out << "limit=" << c.limitKiB << "\n";
    out << "apiToken=" << ProtectConfigValue(c.apiToken) << "\n";
    out << "onComplete=" << util::W2U8(c.onComplete) << "\n";
    out << "winX=" << c.winX << "\n";
    out << "winY=" << c.winY << "\n";
    out << "winW=" << c.winW << "\n";
    out << "winH=" << c.winH << "\n";
    util::WriteFileAtomic(ConfigPath(), out.str());
}

const wchar_t* StateText(int s) {
    switch (s) {
        case TS_QUEUED: return T(L"排队");
        case TS_RUNNING: return T(L"下载中");
        case TS_PAUSED: return T(L"已暂停");
        case TS_DONE: return T(L"已完成");
        case TS_ERROR: return T(L"失败");
        case TS_CANCELLED: return T(L"已取消");
        default: return L"";
    }
}

COLORREF StateColor(int s) {
    switch (s) {
        case TS_RUNNING: return RGB(0, 102, 204);
        case TS_DONE: return RGB(22, 140, 62);
        case TS_ERROR: return RGB(196, 43, 28);
        case TS_PAUSED: return kWinPaused;
        case TS_CANCELLED: return RGB(120, 120, 120);
        default: return RGB(90, 90, 90);
    }
}


// ---------------------------------------------------------------------------
// Windows 11 style palette + lightweight custom button
// ---------------------------------------------------------------------------
constexpr COLORREF kWinBg = RGB(243, 243, 243);
constexpr COLORREF kWinCard = RGB(255, 255, 255);
constexpr COLORREF kWinBorder = RGB(228, 228, 228);
constexpr COLORREF kWinText = RGB(27, 27, 27);
constexpr COLORREF kWinSub = RGB(97, 97, 97);
constexpr COLORREF kWinAccent = RGB(0, 103, 192);
constexpr COLORREF kWinAccentHover = RGB(0, 90, 170);
constexpr COLORREF kWinAccentPress = RGB(0, 78, 140);
constexpr COLORREF kWinHover = RGB(238, 238, 238);
constexpr COLORREF kWinPress = RGB(224, 224, 224);
constexpr COLORREF kWinSel = RGB(229, 241, 251);
constexpr COLORREF kWinDisabled = RGB(158, 158, 158);

void FillRounded(HDC hdc, RECT rc, int radius, COLORREF fill, COLORREF border, int borderW) {
    HBRUSH br = CreateSolidBrush(fill);
    HPEN pen = CreatePen(PS_SOLID, borderW, borderW > 0 ? border : fill);
    HGDIOBJ ob = SelectObject(hdc, br);
    HGDIOBJ op = SelectObject(hdc, pen);
    RoundRect(hdc, rc.left, rc.top, rc.right, rc.bottom, radius * 2, radius * 2);
    SelectObject(hdc, op);
    SelectObject(hdc, ob);
    DeleteObject(pen);
    DeleteObject(br);
}

void StrokeRounded(HDC hdc, RECT rc, int radius, COLORREF color, int width) {
    HPEN pen = CreatePen(PS_SOLID, width, color);
    HGDIOBJ op = SelectObject(hdc, pen);
    HGDIOBJ ob = SelectObject(hdc, GetStockObject(NULL_BRUSH));
    RoundRect(hdc, rc.left, rc.top, rc.right, rc.bottom, radius * 2, radius * 2);
    SelectObject(hdc, ob);
    SelectObject(hdc, op);
    DeleteObject(pen);
}

struct TGButtonData {
    int id = 0;
    std::wstring label;
    std::wstring glyph;
    bool primary = false;
    bool compact = false;
    bool hover = false;
    bool pressed = false;
    bool tracking = false;
    HFONT font = nullptr;
    HFONT iconFont = nullptr;
    COLORREF backdrop = kWinBg;
};

void TGButtonPaint(HWND h, TGButtonData* d, HDC hdc) {
    RECT rc;
    GetClientRect(h, &rc);
    if (d2d::Begin(hdc, rc.right, rc.bottom)) {
        bool disabled = !IsWindowEnabled(h);
        int radius = S(d->compact ? 7 : 9);
        d2d::FillRect(rc, d->backdrop);
        COLORREF fill = 0;
        bool needFill = false;
        if (d->primary) {
            fill = disabled ? RGB(205, 205, 205)
                   : d->pressed ? kWinAccentPress
                   : d->hover ? kWinAccentHover : kWinAccent;
            needFill = true;
        } else if (d->pressed) {
            fill = kWinPress;
            needFill = true;
        } else if (d->hover && !disabled) {
            fill = kWinHover;
            needFill = true;
        }
        if (needFill) d2d::FillRound(rc, radius, fill);
        COLORREF fg = disabled ? kWinDisabled : (d->primary ? RGB(255, 255, 255) : kWinText);
        if (d->compact) {
            RECT ir{rc.left + S(10), rc.top, rc.left + S(28), rc.bottom};
            d2d::Glyph(d->glyph, ir, fg, S(16), 1, 1);
            RECT tr{rc.left + S(32), rc.top, rc.right - S(10), rc.bottom};
            d2d::Text(d->label, tr, fg, S(14), false, 0, 1, true);
        } else {
            RECT ir{rc.left, rc.top + S(6), rc.right, rc.top + S(30)};
            d2d::Glyph(d->glyph, ir, fg, S(19), 1, 0);
            RECT tr{rc.left + S(2), rc.top + S(31), rc.right - S(2), rc.bottom - S(4)};
            d2d::Text(d->label, tr, fg, S(15), false, 1, 0, true);
        }
        if (GetFocus() == h) {
            RECT fr = rc;
            InflateRect(&fr, -S(3), -S(3));
            d2d::StrokeRound(fr, radius - 2, d->primary ? RGB(255, 255, 255) : kWinAccent, 1.0f);
        }
        d2d::End();
        return;
    }
    HBRUSH bg = CreateSolidBrush(d->backdrop);
    FillRect(hdc, &rc, bg);
    DeleteObject(bg);

    bool disabled = !IsWindowEnabled(h);
    int radius = S(d->compact ? 7 : 9);
    COLORREF fill = 0;
    bool needFill = false;
    if (d->primary) {
        fill = disabled ? RGB(205, 205, 205)
               : d->pressed ? kWinAccentPress
               : d->hover ? kWinAccentHover : kWinAccent;
        needFill = true;
    } else if (d->pressed) {
        fill = kWinPress;
        needFill = true;
    } else if (d->hover && !disabled) {
        fill = kWinHover;
        needFill = true;
    }
    if (needFill) FillRounded(hdc, rc, radius, fill, fill, 0);

    COLORREF fg = disabled ? kWinDisabled : (d->primary ? RGB(255, 255, 255) : kWinText);
    SetBkMode(hdc, TRANSPARENT);
    SetTextColor(hdc, fg);
    SelectObject(hdc, d->iconFont ? d->iconFont : d->font);
    if (d->compact) {
        RECT ir{rc.left + S(10), rc.top, rc.left + S(28), rc.bottom};
        DrawTextW(hdc, d->glyph.c_str(), -1, &ir,
                  DT_SINGLELINE | DT_CENTER | DT_VCENTER | DT_NOPREFIX);
        RECT tr{rc.left + S(32), rc.top, rc.right - S(10), rc.bottom};
        SelectObject(hdc, d->font);
        DrawTextW(hdc, d->label.c_str(), -1, &tr,
                  DT_SINGLELINE | DT_LEFT | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
    } else {
        RECT ir{rc.left, rc.top + S(6), rc.right, rc.top + S(30)};
        DrawTextW(hdc, d->glyph.c_str(), -1, &ir,
                  DT_SINGLELINE | DT_CENTER | DT_TOP | DT_NOPREFIX);
        RECT tr{rc.left + S(2), rc.top + S(31), rc.right - S(2), rc.bottom - S(4)};
        SelectObject(hdc, d->font);
        DrawTextW(hdc, d->label.c_str(), -1, &tr,
                  DT_SINGLELINE | DT_CENTER | DT_TOP | DT_END_ELLIPSIS | DT_NOPREFIX);
    }
    if (GetFocus() == h) {
        RECT fr = rc;
        InflateRect(&fr, -S(3), -S(3));
        StrokeRounded(hdc, fr, radius - 2, d->primary ? RGB(255, 255, 255) : kWinAccent, 1);
    }
}

// Owner-drawn dialog buttons (OK/Cancel/Paste/Browse). Keeps standard button
// behavior (Enter/Esc, focus, disabled) while matching the flat rounded look
// of the main window instead of the classic 3D Win32 buttons.
void DrawOwnerButton(const DRAWITEMSTRUCT* dis, HFONT font, int px) {
    if (!dis || dis->CtlType != ODT_BUTTON) return;
    const bool primary = dis->CtlID == IDOK;
    const bool disabled = (dis->itemState & ODS_DISABLED) != 0;
    const bool pressed = (dis->itemState & ODS_SELECTED) != 0;
    const bool focus = (dis->itemState & ODS_FOCUS) != 0;
    const bool hover = GetPropW(dis->hwndItem, L"tgHover") != nullptr;
    RECT rc;
    if (!GetClientRect(dis->hwndItem, &rc)) return;
    const int radius = S(7);
    const COLORREF fill =
        primary ? (disabled ? RGB(205, 205, 205)
                             : pressed ? kWinAccentPress
                             : hover ? kWinAccentHover : kWinAccent)
                : (disabled ? RGB(248, 248, 248)
                            : pressed ? kWinPress
                            : hover ? kWinHover : kWinCard);
    const COLORREF border = primary ? fill : (disabled ? RGB(232, 232, 232) : kWinBorder);
    const COLORREF fg = disabled ? kWinDisabled : (primary ? RGB(255, 255, 255) : kWinText);
    wchar_t text[256] = {0};
    GetWindowTextW(dis->hwndItem, text, 256);
    if (d2d::Begin(dis->hDC, rc.right, rc.bottom)) {
        d2d::FillRect(rc, kWinBg);
        d2d::FillRound(rc, radius, fill);
        d2d::StrokeRound(rc, radius, border, 1.0f);
        d2d::Text(text, rc, fg, px, false, 1, 1, true);
        if (focus) {
            RECT fr = rc;
            InflateRect(&fr, -S(3), -S(3));
            d2d::StrokeRound(fr, radius - 2, primary ? RGB(255, 255, 255) : kWinAccent, 1.0f);
        }
        d2d::End();
        return;
    }
    HBRUSH bg = CreateSolidBrush(kWinBg);
    FillRect(dis->hDC, &rc, bg);
    DeleteObject(bg);
    FillRounded(dis->hDC, rc, radius, fill, border, 1);
    SetBkMode(dis->hDC, TRANSPARENT);
    SetTextColor(dis->hDC, fg);
    HGDIOBJ old = SelectObject(dis->hDC, font);
    DrawTextW(dis->hDC, text, -1, &rc,
              DT_SINGLELINE | DT_CENTER | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
    SelectObject(dis->hDC, old);
    if (focus) {
        RECT fr = rc;
        InflateRect(&fr, -S(3), -S(3));
        StrokeRounded(dis->hDC, fr, radius - 2, primary ? RGB(255, 255, 255) : kWinAccent, 1);
    }
}

constexpr int kDialogFontPx = 17;

HBRUSH DialogBgBrush() {
    static HBRUSH brush = CreateSolidBrush(kWinBg);
    return brush;
}

LRESULT CALLBACK DialogBtnSubclass(HWND h, UINT msg, WPARAM wp, LPARAM lp, UINT_PTR,
                                   DWORD_PTR) {
    if (msg == WM_MOUSEMOVE) {
        if (!GetPropW(h, L"tgHover")) {
            SetPropW(h, L"tgHover", (HANDLE)1);
            TRACKMOUSEEVENT tme{};
            tme.cbSize = sizeof(tme);
            tme.dwFlags = TME_LEAVE;
            tme.hwndTrack = h;
            TrackMouseEvent(&tme);
            InvalidateRect(h, nullptr, TRUE);
        }
    } else if (msg == WM_MOUSELEAVE) {
        RemovePropW(h, L"tgHover");
        InvalidateRect(h, nullptr, TRUE);
    }
    return DefSubclassProc(h, msg, wp, lp);
}

void TrackDialogButton(HWND h) {
    if (h) SetWindowSubclass(h, DialogBtnSubclass, 1, 0);
}

// Owner-drawn default buttons are not recognized by IsDialogMessage, so the
// dialog edits route Enter to IDOK explicitly.
LRESULT CALLBACK DialogEditReturnSubclass(HWND h, UINT msg, WPARAM wp, LPARAM lp, UINT_PTR,
                                          DWORD_PTR) {
    if (msg == WM_KEYDOWN && wp == VK_RETURN) {
        SendMessageW(GetParent(h), WM_COMMAND, MAKEWPARAM(IDOK, BN_CLICKED), 0);
        return 0;
    }
    if (msg == WM_CHAR && (wp == L'\r' || wp == L'\n')) return 0;
    return DefSubclassProc(h, msg, wp, lp);
}

// Hand the enabled state and activation back to the owner *before* the modal
// popup disappears. Destroying the popup first made the owner repaint once
// while still disabled (grayed menu/title flash) and again when the modal loop
// re-enabled and activated it afterwards.
void CloseModalPopup(HWND dlg) {
    HWND owner = GetWindow(dlg, GW_OWNER);
    if (owner) {
        EnableWindow(owner, TRUE);
        SetForegroundWindow(owner);
    }
    DestroyWindow(dlg);
}

// Esc should cancel our custom popups like a normal dialog. IsDialogMessage
// only does that for real dialog classes, so the modal loops ask this first.
// An open combo dropdown keeps Esc for itself.
bool ModalEscapePressed(const MSG& msg) {
    if (msg.message != WM_KEYDOWN || msg.wParam != VK_ESCAPE) return false;
    HWND focus = GetFocus();
    wchar_t cls[32] = {};
    if (focus) GetClassNameW(focus, cls, 32);
    if (_wcsicmp(cls, L"ComboBox") == 0 &&
        SendMessageW(focus, CB_GETDROPPEDSTATE, 0, 0))
        return false;
    return true;
}

void TGButtonFire(HWND h, TGButtonData* d) {
    if (d) SendMessageW(GetParent(h), WM_COMMAND, MAKEWPARAM(d->id, BN_CLICKED), (LPARAM)h);
}

LRESULT CALLBACK TGButtonProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    auto* d = (TGButtonData*)GetWindowLongPtrW(h, GWLP_USERDATA);
    switch (msg) {
        case WM_NCCREATE: {
            auto* cs = (CREATESTRUCTW*)lp;
            SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)cs->lpCreateParams);
            return TRUE;
        }
        case WM_ERASEBKGND:
            return 1;
        case WM_PAINT: {
            PAINTSTRUCT ps;
            HDC hdc = BeginPaint(h, &ps);
            if (d) TGButtonPaint(h, d, hdc);
            EndPaint(h, &ps);
            return 0;
        }
        case WM_MOUSEMOVE:
            if (d) {
                if (!d->tracking) {
                    TRACKMOUSEEVENT t{sizeof(t), TME_LEAVE, h, 0};
                    TrackMouseEvent(&t);
                    d->tracking = true;
                }
                if (!d->hover) {
                    d->hover = true;
                    InvalidateRect(h, nullptr, FALSE);
                }
            }
            return 0;
        case WM_MOUSELEAVE:
            if (d) {
                d->hover = false;
                d->pressed = false;
                d->tracking = false;
                InvalidateRect(h, nullptr, FALSE);
            }
            return 0;
        case WM_LBUTTONDOWN:
            if (d && IsWindowEnabled(h)) {
                d->pressed = true;
                SetCapture(h);
                InvalidateRect(h, nullptr, FALSE);
            }
            return 0;
        case WM_LBUTTONUP:
            if (d) {
                bool was = d->pressed;
                d->pressed = false;
                if (GetCapture() == h) ReleaseCapture();
                InvalidateRect(h, nullptr, FALSE);
                if (was && IsWindowEnabled(h)) {
                    POINT pt{GET_X_LPARAM(lp), GET_Y_LPARAM(lp)};
                    RECT rc;
                    GetClientRect(h, &rc);
                    if (PtInRect(&rc, pt)) TGButtonFire(h, d);
                }
            }
            return 0;
        case WM_CAPTURECHANGED:
            if (d) {
                d->pressed = false;
                InvalidateRect(h, nullptr, FALSE);
            }
            return 0;
        case WM_KEYDOWN:
            if (d && (wp == VK_SPACE || wp == VK_RETURN) && IsWindowEnabled(h)) {
                TGButtonFire(h, d);
                return 0;
            }
            break;
        case WM_ENABLE:
        case WM_SETFOCUS:
        case WM_KILLFOCUS:
            InvalidateRect(h, nullptr, FALSE);
            return 0;
        case WM_SETCURSOR:
            SetCursor(LoadCursorW(nullptr, IDC_HAND));
            return TRUE;
        case WM_GETDLGCODE:
            return DLGC_BUTTON;
        case WM_NCDESTROY:
            delete d;
            SetWindowLongPtrW(h, GWLP_USERDATA, 0);
            break;
        default:
            break;
    }
    return DefWindowProcW(h, msg, wp, lp);
}

class App;
bool ShowAddDialog(App&, const std::wstring&);
bool ShowGrabDialog(App&);
bool ShowSettingsDialog(App&);

class App {
public:
    int Run(HINSTANCE hInst, int show);
    HWND Hwnd() const { return hwnd_; }
    HINSTANCE HInst() const { return hInst_; }
    const Config& Cfg() const { return cfg_; }
    HFONT Font() const { return font_; }
    void SetModal(bool m) { modal_ = m; }
    void AddTaskFromDialog(std::wstring url, std::wstring dir, int threads, uint64_t chunk,
                           std::wstring referer,
                           const std::vector<tg::PostAction>* postOverride = nullptr,
                           const std::vector<std::wstring>& mirrors = {});
    void AddGrabTask(const tg::GrabOptions& options);
    int AddTasksFromText(const std::wstring& text, const std::wstring& dir, int threads,
                         uint64_t chunk, const std::wstring& referer,
                         const std::vector<tg::PostAction>* postOverride = nullptr,
                         const std::vector<std::wstring>& mirrors = {});
    void ApplySettings(const Config& c);
private:
    static LRESULT CALLBACK WndProc(HWND, UINT, WPARAM, LPARAM);
    LRESULT Handle(UINT, WPARAM, LPARAM);

    bool OnCreate();
    void CreateControls();
    void CreateMenuBar();
    void RetranslateUi();
    void Layout();
    void StartApiServer();
    void CheckClipboard();
    void PumpQueue();
    void StartTask(std::shared_ptr<GuiTask> t);
    void StartGrabTask(std::shared_ptr<GuiTask> t);
    void PauseSelected();
    void ResumeSelected();
    void RemoveSelected(bool deleteFile);
    void RedownloadSelected();
    void OpenSelected(bool openDir);
    void CopySelectedUrl();
    std::vector<int> SelectedKeys();
    int SelectedKey();
    std::shared_ptr<GuiTask> SelectedTask();
    const ApiView* FindApiView(int id);
    bool GetRow(int key, RowData& r);
    void StartAll();
    void PauseAll();
    void ClearDone();
    void ShowDetails(int key);
    std::wstring DetailsText(int key);
    static LRESULT CALLBACK DetailsDlgProc(HWND, UINT, WPARAM, LPARAM);
    void PollApiTasks();
    void RefreshList();
    void UpdateButtons();
    void UpdateStatus();
    void AddTray();
    void RemoveTray();
    void ShowTrayMenu();
    void ShowDoneToast(const std::wstring& name);
    void ShowFailToast(const std::wstring& name);
    void MaybeRunOnComplete();
    void RunOnCompleteAction();
    void ShowToast(const std::wstring& title, const std::wstring& name, bool error);
    static LRESULT CALLBACK ToastProc(HWND, UINT, WPARAM, LPARAM);
    bool ConfirmExit();
    void RecreateFonts();
    std::shared_ptr<GuiTask> FindTask(int id);
    void LoadTasks();
    void SaveTasks();
    void DrawTaskItem(const DRAWITEMSTRUCT* dis);
    void OnPaint();
    void ShowContextMenu(int x, int y);
    void CheckUpdates(bool manual);
    void StartUpdateDownload(const tg::UpdateInfo& info);
    void ApplyPendingUpdate();
    void ShowExtensionUpdateNotice();

    HINSTANCE hInst_ = nullptr;
    HWND hwnd_ = nullptr;
    HWND list_ = nullptr;
    HWND btnAdd_ = nullptr, btnResume_ = nullptr, btnPause_ = nullptr, btnRemove_ = nullptr;
    HWND btnOpenFile_ = nullptr, btnOpenDir_ = nullptr, btnSettings_ = nullptr;
    HWND btnGrab_ = nullptr;
    int minWindowW_ = 0;  // keeps the compact toolbar from overlapping Settings
    HFONT font_ = nullptr, smallFont_ = nullptr, listFont_ = nullptr, iconFont_ = nullptr;
    std::vector<HFONT> retiredFonts_;  // old font handles kept alive for open dialogs
    std::wstring statusText_;
    RECT listCard_{}, statusRect_{};
    HICON icon_ = nullptr;
    Config cfg_;
    std::vector<std::shared_ptr<GuiTask>> tasks_;
    std::vector<ApiView> apiViews_;
    std::shared_ptr<tg::ApiServerHandle> apiHandle_;
    int nextId_ = 1;
    int uiPeriod_ = 250;
    tg::HttpClient http_;
    tg::HttpClient apiHttp_;
    NOTIFYICONDATAW nid_{};
    bool trayAdded_ = false;
    HWND toast_ = nullptr;
    std::wstring toastTitle_;
    std::wstring toastName_;
    bool toastError_ = false;
    bool exiting_ = false;
    bool modal_ = false;
    std::wstring lastClipboard_;
    std::atomic<bool> updateChecking_{false};
    bool updateBusy_ = false;
    std::wstring updateStatus_;
    tg::UpdateInfo pendingUpdate_;
    std::wstring pendingZip_;
    bool onCompleteFired_ = false;
};

struct UpdateCheckMsg {
    tg::UpdateInfo info;
    bool manual = false;
};

struct UpdateDoneMsg {
    bool ok = false;
    std::string error;
    std::wstring zip;
};

// ---------------------------------------------------------------------------
// Entry / window plumbing
// ---------------------------------------------------------------------------
int App::Run(HINSTANCE hInst, int show) {
    hInst_ = hInst;
    g_inst = hInst;
    MigrateLegacyFiles();
    SetProcessDPIAware();
    HDC dc = GetDC(nullptr);
    const int sysDpi = GetDeviceCaps(dc, LOGPIXELSY);
    ReleaseDC(nullptr, dc);

    cfg_ = LoadConfig();
    g_dpi = (cfg_.uiScale >= 75 && cfg_.uiScale <= 200)
                ? MulDiv(96, cfg_.uiScale, 100)
                : sysDpi;
    if (g_dpi <= 0) g_dpi = 96;
    i18n::SetLanguage(i18n::Resolve(cfg_.lang));
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);

    {
        std::string herr;
        if (!http_.Init(herr, cfg_.proxy)) {
            std::wstring m = T(L"HTTP 初始化失败：") + util::U82W(herr);
            GuiLog(m.c_str());
            MessageBoxW(nullptr, m.c_str(), L"Lensing", MB_OK | MB_ICONERROR);
            return 1;
        }
    }

    INITCOMMONCONTROLSEX icc{sizeof(icc), ICC_LISTVIEW_CLASSES};
    InitCommonControlsEx(&icc);

    icon_ = (HICON)LoadImageW(hInst, MAKEINTRESOURCEW(1), IMAGE_ICON, 0, 0, LR_DEFAULTSIZE | LR_SHARED);
    if (!icon_) icon_ = LoadIconW(nullptr, IDI_APPLICATION);

    font_ = CreateFontW(-S(15), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
                        CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH,
                        L"Microsoft YaHei UI");
    smallFont_ = CreateFontW(-S(13), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                             OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                             DEFAULT_PITCH, L"Microsoft YaHei UI");
    listFont_ = CreateFontW(-S(14), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                            DEFAULT_PITCH, L"Microsoft YaHei UI");
    iconFont_ = CreateFontW(-S(19), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                            DEFAULT_PITCH, L"Segoe Fluent Icons");

    WNDCLASSEXW bc{};
    bc.cbSize = sizeof(bc);
    bc.style = CS_HREDRAW | CS_VREDRAW;
    bc.lpfnWndProc = TGButtonProc;
    bc.hInstance = hInst;
    bc.hCursor = LoadCursorW(nullptr, IDC_HAND);
    bc.lpszClassName = L"TGButton";
    RegisterClassExW(&bc);

    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = WndProc;
    wc.hInstance = hInst;
    wc.hIcon = icon_;
    wc.hIconSm = (HICON)LoadImageW(hInst, MAKEINTRESOURCEW(1), IMAGE_ICON, S(16), S(16), 0);
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hbrBackground = CreateSolidBrush(kWinBg);
    wc.lpszClassName = L"LensingMainWnd";
    if (!RegisterClassExW(&wc)) {
        wchar_t m[128];
        swprintf(m, 128, L"RegisterClassEx failed: %lu", GetLastError());
        GuiLog(m);
        return 1;
    }

    WNDCLASSEXW tc{};
    tc.cbSize = sizeof(tc);
    tc.lpfnWndProc = ToastProc;
    tc.hInstance = hInst;
    tc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    tc.lpszClassName = L"LensingToast";
    RegisterClassExW(&tc);

    GuiLog(L"class registered");

    RECT wa;
    SystemParametersInfoW(SPI_GETWORKAREA, 0, &wa, 0);
    int w = S(1080), h = S(700);
    int x = wa.left + (wa.right - wa.left - w) / 2;
    int y = wa.top + (wa.bottom - wa.top - h) / 2;
    if (cfg_.winW >= S(500) && cfg_.winH >= S(300)) {
        w = cfg_.winW;
        h = cfg_.winH;
        x = cfg_.winX;
        y = cfg_.winY;
        if (w > wa.right - wa.left) w = wa.right - wa.left;
        if (h > wa.bottom - wa.top) h = wa.bottom - wa.top;
        if (x < wa.left) x = wa.left;
        if (y < wa.top) y = wa.top;
        if (x + w > wa.right) x = wa.right - w;
        if (y + h > wa.bottom) y = wa.bottom - h;
    }
    hwnd_ = CreateWindowExW(0, L"LensingMainWnd", T(L"Lensing 下载管理器"),
                            WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN, x,
                            y, w, h, nullptr, nullptr, hInst, this);
    if (!hwnd_) {
        wchar_t m[128];
        swprintf(m, 128, L"CreateWindowEx failed: %lu", GetLastError());
        GuiLog(m);
        return 1;
    }
    GuiLog(L"window created");

    ShowWindow(hwnd_, show);
    UpdateWindow(hwnd_);
    StartApiServer();
    LoadTasks();
    lastClipboard_ = TrimW(GetClipboardText(hwnd_));

    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    CoUninitialize();
    return 0;
}

LRESULT CALLBACK App::WndProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_NCCREATE) {
        auto* cs = (CREATESTRUCTW*)lp;
        SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)cs->lpCreateParams);
        if (cs->lpCreateParams) ((App*)cs->lpCreateParams)->hwnd_ = h;
    }
    auto* app = (App*)GetWindowLongPtrW(h, GWLP_USERDATA);
    if (!app) return DefWindowProcW(h, msg, wp, lp);
    if (msg == WM_CREATE) {
        app->hwnd_ = h;
        if (!app->OnCreate()) return -1;
    }
    return app->Handle(msg, wp, lp);
}

bool App::OnCreate() {
    HMODULE dwm = LoadLibraryW(L"dwmapi.dll");
    if (dwm) {
        typedef HRESULT(WINAPI* SetCornerFn)(HWND, DWORD, LPCVOID, DWORD);
        auto setCorner = (SetCornerFn)(void*)GetProcAddress(dwm, "DwmSetWindowAttribute");
        if (setCorner) {
            int pref = 2;  // DWMWCP_ROUND
            setCorner(hwnd_, 33 /*DWMWA_WINDOW_CORNER_PREFERENCE*/, &pref, sizeof(pref));
        }
    }
    CreateControls();
    CreateMenuBar();
    DragAcceptFiles(hwnd_, TRUE);
    SetTimer(hwnd_, TIMER_UI, 250, nullptr);
    SetTimer(hwnd_, TIMER_CLIP, 1000, nullptr);
    SetTimer(hwnd_, TIMER_UPDATE, 6000, nullptr);
    AddTray();
    PostMessageW(hwnd_, WM_APP_EXT_UPDATED, 0, 0);
    Layout();
    UpdateButtons();
    UpdateStatus();
    return true;
}

void App::CreateControls() {
    auto mkBtn = [&](int id, const wchar_t* label, const wchar_t* glyph, bool primary,
                     bool compact = false) {
        auto* data = new TGButtonData();
        data->id = id;
        data->label = label;
        data->glyph = glyph;
        data->primary = primary;
        data->compact = compact;
        data->font = smallFont_;
        data->iconFont = iconFont_;
        HWND b = CreateWindowExW(0, L"TGButton", L"", WS_CHILD | WS_VISIBLE | WS_TABSTOP, 0, 0,
                                 S(72), S(54), hwnd_, (HMENU)(INT_PTR)id, hInst_, data);
        return b;
    };
    btnAdd_ = mkBtn(IDC_ADD, T(L"新建下载"), L"\xE710", true, true);
    btnGrab_ = mkBtn(IDC_GRAB, T(L"站点抓取"), L"\xE774", false, true);
    btnResume_ = mkBtn(IDC_RESUME, T(L"继续"), L"\xE768", false, true);
    btnPause_ = mkBtn(IDC_PAUSE, T(L"暂停"), L"\xE769", false, true);
    btnRemove_ = mkBtn(IDC_REMOVE, T(L"删除"), L"\xE74D", false, true);
    btnOpenFile_ = mkBtn(IDC_OPENFILE, T(L"打开文件"), L"\xE8E5", false, true);
    btnOpenDir_ = mkBtn(IDC_OPENDIR, T(L"打开目录"), L"\xE8B7", false, true);
    btnSettings_ = mkBtn(IDC_SETTINGS, T(L"设置"), L"\xE713", false, true);

    list_ = CreateWindowExW(0, WC_LISTVIEWW, L"",
                            WS_CHILD | WS_VISIBLE | WS_TABSTOP | LVS_REPORT |
                                LVS_SHOWSELALWAYS | LVS_OWNERDRAWFIXED,
                            0, 0, 10, 10, hwnd_, (HMENU)(INT_PTR)IDC_LIST, hInst_, nullptr);
    ListView_SetExtendedListViewStyle(list_, LVS_EX_FULLROWSELECT | LVS_EX_DOUBLEBUFFER);
    SendMessageW(list_, WM_SETFONT, (WPARAM)listFont_, TRUE);
    SendMessageW(ListView_GetHeader(list_), WM_SETFONT, (WPARAM)listFont_, TRUE);
    ListView_SetBkColor(list_, kWinCard);
    ListView_SetTextBkColor(list_, kWinCard);

    struct Col {
        const wchar_t* name;
        int width;
    } cols[] = {
        {T(L"文件"), 260}, {T(L"大小"), 90}, {T(L"进度"), 170}, {T(L"速度"), 100}, {T(L"剩余"), 80},
        {T(L"状态"), 90}, {T(L"地址"), 260},
    };
    for (int i = 0; i < 7; ++i) {
        LVCOLUMNW col{};
        col.mask = LVCF_TEXT | LVCF_WIDTH;
        col.pszText = (LPWSTR)cols[i].name;
        col.cx = S(cols[i].width);
        ListView_InsertColumn(list_, i, &col);
    }
}

void App::RetranslateUi() {
    SetWindowTextW(hwnd_, T(L"Lensing 下载管理器"));
    struct BtnRef {
        HWND h;
        const wchar_t* text;
    };
    const BtnRef btns[] = {
        {btnAdd_, T(L"新建下载")},       {btnGrab_, T(L"站点抓取")},
        {btnResume_, T(L"继续")},        {btnPause_, T(L"暂停")},
        {btnRemove_, T(L"删除")},        {btnOpenFile_, T(L"打开文件")},
        {btnOpenDir_, T(L"打开目录")},   {btnSettings_, T(L"设置")},
    };
    for (const auto& b : btns) {
        if (!b.h) continue;
        if (auto* data = (TGButtonData*)GetWindowLongPtrW(b.h, GWLP_USERDATA)) {
            data->label = b.text;
            InvalidateRect(b.h, nullptr, TRUE);
        }
    }
    HMENU old = GetMenu(hwnd_);
    SetMenu(hwnd_, nullptr);
    if (old) DestroyMenu(old);
    CreateMenuBar();
    if (list_) {
        const wchar_t* heads[] = {T(L"文件"), T(L"大小"), T(L"进度"), T(L"速度"),
                                  T(L"剩余"), T(L"状态"), T(L"地址")};
        for (int i = 0; i < 7; ++i) {
            LVCOLUMNW col{};
            col.mask = LVCF_TEXT;
            col.pszText = (LPWSTR)heads[i];
            ListView_SetColumn(list_, i, &col);
        }
    }
    if (trayAdded_) {
        StringCchCopyW(nid_.szTip, ARRAYSIZE(nid_.szTip), T(L"Lensing 下载管理器"));
        Shell_NotifyIconW(NIM_MODIFY, &nid_);
    }
    UpdateButtons();
    UpdateStatus();
    Layout();
    InvalidateRect(hwnd_, nullptr, TRUE);
}

void App::CreateMenuBar() {
    HMENU menu = CreateMenu();
    HMENU task = CreatePopupMenu();
    AppendMenuW(task, MF_STRING, IDC_ADD, T(L"新建下载(&N)"));
    AppendMenuW(task, MF_STRING, IDC_GRAB, T(L"站点抓取"));
    AppendMenuW(task, MF_STRING, CMD_TASK_STARTALL, T(L"全部开始(&S)"));
    AppendMenuW(task, MF_STRING, CMD_TASK_PAUSEALL, T(L"全部暂停(&A)"));
    AppendMenuW(task, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(task, MF_STRING, IDC_RESUME, T(L"继续(&R)"));
    AppendMenuW(task, MF_STRING, IDC_PAUSE, T(L"暂停(&P)"));
    AppendMenuW(task, MF_STRING, CMD_CTX_DETAILS, T(L"任务详情(&I)"));
    AppendMenuW(task, MF_STRING, IDC_REMOVE, T(L"删除任务(&D)"));
    AppendMenuW(task, MF_STRING, CMD_TASK_CLEARDONE, T(L"清除已完成任务(&C)"));
    AppendMenuW(task, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(task, MF_STRING, CMD_EXIT, T(L"退出(&X)"));
    AppendMenuW(menu, MF_POPUP, (UINT_PTR)task, T(L"任务(&T)"));

    HMENU help = CreatePopupMenu();
    AppendMenuW(help, MF_STRING, CMD_CHECK_UPDATE, T(L"检查更新(&U)"));
    AppendMenuW(help, MF_STRING, CMD_ABOUT, T(L"关于 Lensing(&A)"));
    AppendMenuW(menu, MF_POPUP, (UINT_PTR)help, T(L"帮助(&H)"));
    SetMenu(hwnd_, menu);
}

void App::RecreateFonts() {
    // Open dialogs may still hold these handles; retire them and free at exit.
    if (font_) retiredFonts_.push_back(font_);
    if (smallFont_) retiredFonts_.push_back(smallFont_);
    if (listFont_) retiredFonts_.push_back(listFont_);
    if (iconFont_) retiredFonts_.push_back(iconFont_);
    font_ = CreateFontW(-S(15), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                        OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                        DEFAULT_PITCH, L"Microsoft YaHei UI");
    smallFont_ = CreateFontW(-S(13), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                             OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                             DEFAULT_PITCH, L"Microsoft YaHei UI");
    listFont_ = CreateFontW(-S(14), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                            DEFAULT_PITCH, L"Microsoft YaHei UI");
    iconFont_ = CreateFontW(-S(19), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                            DEFAULT_PITCH, L"Segoe Fluent Icons");
    HWND btns[] = {btnAdd_, btnGrab_, btnResume_, btnPause_, btnRemove_,
                   btnOpenFile_, btnOpenDir_, btnSettings_};
    for (HWND b : btns) {
        if (!b) continue;
        auto* d = (TGButtonData*)GetWindowLongPtrW(b, GWLP_USERDATA);
        if (d) {
            d->font = font_;
            d->iconFont = iconFont_;
        }
        SendMessageW(b, WM_SETFONT, (WPARAM)font_, FALSE);
        InvalidateRect(b, nullptr, TRUE);
    }
    if (list_) {
        SendMessageW(list_, WM_SETFONT, (WPARAM)listFont_, TRUE);
        SendMessageW(ListView_GetHeader(list_), WM_SETFONT, (WPARAM)listFont_, TRUE);
    }
    InvalidateRect(hwnd_, nullptr, TRUE);
}

void App::Layout() {
    if (!list_) return;
    RECT rc;
    GetClientRect(hwnd_, &rc);
    const int m = S(20);
    const int gap = S(6);
    const int bh = S(36);
    int x = m;
    int y = S(10);
    auto measure = [&](HFONT f, const wchar_t* text) {
        HDC dc = GetDC(hwnd_);
        HGDIOBJ old = SelectObject(dc, f);
        SIZE sz{};
        GetTextExtentPoint32W(dc, text, (int)wcslen(text), &sz);
        SelectObject(dc, old);
        ReleaseDC(hwnd_, dc);
        return (int)sz.cx;
    };
    auto labelOf = [&](HWND h) -> const wchar_t* {
        auto* d = (TGButtonData*)GetWindowLongPtrW(h, GWLP_USERDATA);
        return d ? d->label.c_str() : L"";
    };
    auto buttonTextW = [&](const wchar_t* s) {
        int w = d2d::MeasureText(s, S(14), false);
        return w > 0 ? w : measure(smallFont_, s);
    };
    auto place = [&](HWND h, int minW) {
        int w = std::max(S(minW), buttonTextW(labelOf(h)) + S(44));
        MoveWindow(h, x, y, w, bh, TRUE);
        x += w + gap;
    };
    HWND leftBtns[] = {btnAdd_, btnGrab_, btnResume_, btnPause_, btnRemove_, btnOpenFile_,
                       btnOpenDir_};
    int need = m + S(8) + S(12);
    for (HWND hb : leftBtns) {
        if (!hb) continue;
        need += std::max(S(40), buttonTextW(labelOf(hb)) + S(44)) + gap;
    }
    int setW = std::max(S(60), buttonTextW(labelOf(btnSettings_)) + S(44));
    need += setW + gap + m;
    // Long translations must not push the last button under Settings: derive
    // the minimum window width from the actual toolbar content.
    RECT wr{}, cr{};
    GetWindowRect(hwnd_, &wr);
    GetClientRect(hwnd_, &cr);
    const int frameW = std::max(0, (int)(wr.right - wr.left) - (int)cr.right);
    RECT wa{};
    SystemParametersInfoW(SPI_GETWORKAREA, 0, &wa, 0);
    int maxNeed = wa.right - wa.left;
    if (maxNeed > 0) need = std::min(need, maxNeed);
    minWindowW_ = need + frameW;
    if (!IsZoomed(hwnd_) && cr.right < need) {
        SetWindowPos(hwnd_, nullptr, 0, 0, need + frameW, wr.bottom - wr.top,
                     SWP_NOMOVE | SWP_NOZORDER);
    }

    place(btnAdd_, 64);
    place(btnGrab_, 64);
    x += S(8);
    place(btnResume_, 40);
    place(btnPause_, 40);
    place(btnRemove_, 40);
    x += S(12);
    place(btnOpenFile_, 40);
    place(btnOpenDir_, 40);
    MoveWindow(btnSettings_, rc.right - m - setW, y, setW, bh, TRUE);

    int statusH = S(34);
    statusRect_ = RECT{m, rc.bottom - statusH, rc.right - m, rc.bottom - S(6)};
    int cardTop = y + bh + S(12);
    int cardBottom = rc.bottom - statusH - S(6);
    if (cardBottom <= cardTop) cardBottom = cardTop + S(60);
    listCard_ = RECT{m, cardTop, rc.right - m, cardBottom};
    RECT lr = listCard_;
    InflateRect(&lr, -S(10), -S(10));
    MoveWindow(list_, lr.left, lr.top, lr.right - lr.left, lr.bottom - lr.top, TRUE);

    int cw = lr.right - lr.left;
    int avail = cw - S(4);
    int wFile = std::max(S(180), avail * 30 / 100);
    int rest = avail - wFile;
    auto colMin = [&](const wchar_t* name, int basePx) {
        return std::max(S(basePx), measure(listFont_, name) + S(18));
    };
    int baseSize = colMin(T(L"大小"), 90);
    int baseProg = colMin(T(L"进度"), 170);
    int baseSpeed = colMin(T(L"速度"), 100);
    int baseEta = colMin(T(L"剩余"), 80);
    int baseState = colMin(T(L"状态"), 90);
    int baseSum = baseSize + baseProg + baseSpeed + baseEta + baseState;
    int urlMin = S(110);
    int wSize = baseSize, wProg = baseProg, wSpeed = baseSpeed, wEta = baseEta, wState = baseState;
    int wUrl = rest - baseSum;
    if (wUrl < urlMin) {
        double k = rest > urlMin ? double(rest - urlMin) / baseSum : 0.5;
        if (k > 1.0) k = 1.0;
        wSize = int(baseSize * k);
        wProg = int(baseProg * k);
        wSpeed = int(baseSpeed * k);
        wEta = int(baseEta * k);
        wState = int(baseState * k);
        wUrl = rest - (wSize + wProg + wSpeed + wEta + wState);
        if (wUrl < S(80)) wUrl = S(80);
    }
    ListView_SetColumnWidth(list_, 0, wFile);
    ListView_SetColumnWidth(list_, 1, wSize);
    ListView_SetColumnWidth(list_, 2, wProg);
    ListView_SetColumnWidth(list_, 3, wSpeed);
    ListView_SetColumnWidth(list_, 4, wEta);
    ListView_SetColumnWidth(list_, 5, wState);
    ListView_SetColumnWidth(list_, 6, wUrl);
    InvalidateRect(hwnd_, nullptr, FALSE);
}

void App::StartApiServer() {
    if (!cfg_.apiEnabled) return;
    std::string err;
    if (!apiHttp_.Init(err, cfg_.proxy)) return;
    tg::ServeOptions so;
    so.port = cfg_.port;
    so.downloadDir = cfg_.dir;
    so.threads = cfg_.threads;
    so.chunkSize = 0;
    so.maxConcurrent = cfg_.maxConcurrent;
    so.queueExternally = true;
    so.token = cfg_.apiToken;
    so.limitBytesPerSec = (uint64_t)cfg_.limitKiB * 1024;
    so.proxy = cfg_.proxy;
    so.postActions = ParsePostList(cfg_.post);
    apiHandle_ = tg::StartApiServer(apiHttp_, so);
}

// ---------------------------------------------------------------------------
// Task management
// ---------------------------------------------------------------------------
std::shared_ptr<GuiTask> App::FindTask(int id) {
    for (auto& t : tasks_)
        if (t->id == id) return t;
    return nullptr;
}

void App::AddTaskFromDialog(std::wstring url, std::wstring dir, int threads, uint64_t chunk,
                            std::wstring referer,
                            const std::vector<tg::PostAction>* postOverride,
                            const std::vector<std::wstring>& mirrors) {
    if (!IsDownloadUrlW(url)) {
        MessageBoxW(hwnd_, T(L"请输入以 http(s):// 或 ftp(s):// 开头的地址。"), L"Lensing",
                    MB_OK | MB_ICONWARNING);
        return;
    }
    if (!fs::exists(fs::path(dir))) {
        MessageBoxW(hwnd_, T(L"保存目录不存在。"), L"Lensing", MB_OK | MB_ICONWARNING);
        return;
    }
    auto t = std::make_shared<GuiTask>();
    t->id = nextId_++;
    t->url = url;
    t->urlUtf8 = util::W2U8(url);
    t->name = util::FileNameFromUrl(url);
    t->dir = dir;
    t->threads = std::max(1, std::min(32, threads));
    t->chunkSize = chunk;
    if (!referer.empty()) t->headers.emplace_back("Referer", util::W2U8(referer));
    t->mirrors = mirrors;
    if (postOverride) {
        t->posts = *postOverride;
        t->postsOverride = true;
    }
    tasks_.push_back(t);
    PumpQueue();
    RefreshList();
    UpdateStatus();
    SaveTasks();
}

int App::AddTasksFromText(const std::wstring& text, const std::wstring& dir, int threads,
                          uint64_t chunk, const std::wstring& referer,
                          const std::vector<tg::PostAction>* postOverride,
                          const std::vector<std::wstring>& mirrors) {
    std::wistringstream iss(text);
    std::wstring url;
    int added = 0;
    while (iss >> url) {
        if (!IsDownloadUrlW(url)) continue;
        std::vector<std::wstring> expanded = util::ExpandUrlPattern(url);
        if (!expanded.empty()) {
            for (auto& u : expanded) {
                AddTaskFromDialog(u, dir, threads, chunk, referer, postOverride, mirrors);
                ++added;
            }
            continue;
        }
        AddTaskFromDialog(url, dir, threads, chunk, referer, postOverride, mirrors);
        ++added;
    }
    if (!added)
        MessageBoxW(hwnd_, T(L"请输入以 http:// 或 https:// 开头的地址（多个链接用空格或换行分开）。"),
                    L"Lensing", MB_OK | MB_ICONWARNING);
    return added;
}

void App::AddGrabTask(const tg::GrabOptions& options) {
    auto t = std::make_shared<GuiTask>();
    t->id = nextId_++;
    t->isGrab = true;
    t->grab = options;
    t->url = util::U82W(options.url);
    t->urlUtf8 = options.url;
    t->dir = options.dir;
    t->output = tg::GrabDestinationRoot(options.url, options.dir);
    t->name = fs::path(t->output).filename().wstring();
    if (t->name.empty()) t->name = T(L"站点抓取");
    t->threads = std::max(1, std::min(32, options.threads));
    tasks_.push_back(t);
    PumpQueue();
    RefreshList();
    UpdateStatus();
    SaveTasks();
}
// ---------------------------------------------------------------------------
std::wstring TasksFile() { return ExeDir() + L"\\Lensing.tasks"; }

const char* SaveStateName(int st) {
    switch (st) {
        case TS_DONE: return "done";
        case TS_ERROR: return "error";
        case TS_CANCELLED: return "cancelled";
        case TS_QUEUED: return "queued";
        case TS_RUNNING: return "running";
        default: return "paused";
    }
}

std::string RedactFtpPassword(const std::string& url, std::string& secretUrl) {
    secretUrl.clear();
    if (url.rfind("ftp://", 0) != 0 && url.rfind("ftps://", 0) != 0) return url;
    size_t scheme = url.find("://");
    if (scheme == std::string::npos) return url;
    size_t at = url.find('@', scheme + 3);
    if (at == std::string::npos) return url;
    size_t slash = url.find('/', scheme + 3);
    if (slash != std::string::npos && slash < at) return url;
    std::string auth = url.substr(scheme + 3, at - (scheme + 3));
    size_t colon = auth.find(':');
    if (colon == std::string::npos) return url;  // user only, no password
    secretUrl = url;
    return url.substr(0, scheme + 3) + auth.substr(0, colon) + url.substr(at);
}

void App::SaveTasks() {
    std::ostringstream out;
    out << "# Lensing tasks v1\n";
    auto put = [&](const char* k, const std::string& v) {
        std::string s = v;
        for (auto& c : s)
            if (c == '\r' || c == '\n' || c == '\t') c = ' ';
        out << k << "=" << s << "\n";
    };
    auto emit = [&](const RowData& r, const std::string& url, const std::wstring& dir,
                    int threads, uint64_t chunk, const std::wstring& referer,
                    const std::vector<tg::PostAction>* posts,
                    const std::vector<std::wstring>* mirrors) {
        out << "[task]\n";
        std::string urlSecret;
        put("url", RedactFtpPassword(url, urlSecret));
        if (!urlSecret.empty()) put("urlsecret", secret::Protect(urlSecret));
        put("dir", util::W2U8(dir));
        put("output", util::W2U8(r.output));
        put("threads", std::to_string(threads));
        put("chunk", std::to_string(chunk));
        put("referer", util::W2U8(referer));
        // Only tasks created with an explicit dialog choice carry this key;
        // absent means "follow the global post= setting when started".
        if (posts) put("post", tg::JoinPostActions(*posts));
        if (mirrors && !mirrors->empty()) {
            std::wstring joined;
            for (const auto& m : *mirrors) {
                if (!joined.empty()) joined += L"|";
                joined += m;
            }
            put("mirrors", util::W2U8(joined));
        }
        put("state", SaveStateName(r.state));
        put("done", std::to_string(r.done));
        put("total", std::to_string(r.total));
        char sec[32];
        snprintf(sec, sizeof(sec), "%.2f", r.seconds);
        put("seconds", sec);
        put("sha256", util::W2U8(r.sha));
        put("message", util::W2U8(r.message));
        out << "\n";
    };
    for (auto& t : tasks_) {
        RowData r;
        if (!GetRow(t->id, r)) continue;
        if (t->isGrab) {
            out << "[task]\n";
            put("type", "grab");
            put("url", t->urlUtf8);
            put("dir", util::W2U8(t->grab.dir));
            put("depth", std::to_string(t->grab.depth));
            std::string accept;
            for (const auto& e : t->grab.accept) {
                if (!accept.empty()) accept += ",";
                accept += e;
            }
            put("accept", accept);
            put("maxsize", std::to_string(t->grab.maxSize));
            put("anyhost", t->grab.anyHost ? "1" : "0");
            put("threads", std::to_string(t->threads));
            put("state", SaveStateName(r.state));
            put("done", std::to_string(r.done));
            put("total", std::to_string(r.total));
            put("message", util::W2U8(r.message));
            out << "\n";
            continue;
        }
        std::wstring referer;
        for (auto& h : t->headers)
            if (_stricmp(h.first.c_str(), "Referer") == 0) referer = util::U82W(h.second);
        emit(r, t->urlUtf8, t->dir, t->threads, t->chunkSize, referer,
             t->postsOverride ? &t->posts : nullptr,
             t->mirrors.empty() ? nullptr : &t->mirrors);
    }
    for (auto& v : apiViews_) {
        RowData r;
        if (!GetRow(-v.snap.id, r)) continue;
        emit(r, v.snap.url, cfg_.dir, cfg_.threads, 0, L"", nullptr, nullptr);
    }
    util::WriteFileAtomic(TasksFile(), out.str());
}

void App::LoadTasks() {
    std::ifstream in(fs::path(TasksFile()), std::ios::binary);
    if (!in) return;
    std::vector<std::map<std::string, std::string>> recs;
    std::map<std::string, std::string> cur;
    bool inTask = false;
    std::string line;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line == "[task]") {
            if (inTask && !cur.empty()) recs.push_back(cur);
            cur.clear();
            inTask = true;
            continue;
        }
        if (!inTask || line.empty() || line[0] == '#') continue;
        size_t eq = line.find('=');
        if (eq == std::string::npos) continue;
        cur[line.substr(0, eq)] = line.substr(eq + 1);
    }
    if (inTask && !cur.empty()) recs.push_back(cur);

    for (auto& f : recs) {
        std::string url = f["url"];
        auto secretIt = f.find("urlsecret");
        if (secretIt != f.end() && secret::IsProtected(secretIt->second)) {
            std::string full;
            if (secret::Unprotect(secretIt->second, full)) url = full;
        }
        if (!IsDownloadUrlW(util::U82W(url))) continue;
        auto t = std::make_shared<GuiTask>();
        t->id = nextId_++;
        if (f["type"] == "grab") {
            t->isGrab = true;
            t->url = util::U82W(url);
            t->urlUtf8 = url;
            t->grab.url = url;
            t->grab.dir = f["dir"].empty() ? cfg_.dir : util::U82W(f["dir"]);
            t->grab.depth = std::max(0, std::min(10, atoi(f["depth"].c_str())));
            t->grab.accept = tg::ParseExtList(util::U82W(f["accept"]));
            t->grab.maxSize = strtoull(f["maxsize"].c_str(), nullptr, 10);
            t->grab.anyHost = f["anyhost"] == "1";
            t->grab.threads = std::max(1, std::min(32, atoi(f["threads"].c_str())));
            t->grab.retries = 5;
            t->grab.limitBps = (uint64_t)cfg_.limitKiB * 1024;
            t->grab.proxy = cfg_.proxy;
            t->grab.quiet = true;
            t->threads = t->grab.threads;
            t->dir = t->grab.dir;
            t->output = tg::GrabDestinationRoot(url, t->dir);
            t->name = fs::path(t->output).filename().wstring();
            if (t->name.empty()) t->name = T(L"站点抓取");
            t->done.store(strtoull(f["done"].c_str(), nullptr, 10));
            t->total.store(strtoull(f["total"].c_str(), nullptr, 10));
            t->message = util::U82W(f["message"]);
            const std::string& gst = f["state"];
            if (gst == "done")
                t->state.store(TS_DONE);
            else if (gst == "error")
                t->state.store(TS_ERROR);
            else
                t->state.store(TS_PAUSED);
            tasks_.push_back(t);
            continue;
        }
        t->url = util::U82W(url);
        t->urlUtf8 = url;
        t->name = util::FileNameFromUrl(t->url);
        t->dir = f["dir"].empty() ? cfg_.dir : util::U82W(f["dir"]);
        t->threads = std::max(1, std::min(32, atoi(f["threads"].c_str())));
        t->chunkSize = strtoull(f["chunk"].c_str(), nullptr, 10);
        if (!f["referer"].empty()) t->headers.emplace_back("Referer", f["referer"]);
        auto postIt = f.find("post");
        if (postIt != f.end()) {
            t->posts = ParsePostList(util::U82W(postIt->second));
            t->postsOverride = true;
        }
        auto mirrorIt = f.find("mirrors");
        if (mirrorIt != f.end()) {
            std::wstring joined = util::U82W(mirrorIt->second);
            std::wstring cur;
            auto flush = [&]() {
                std::wstring m = TrimW(cur);
                if (!m.empty() && IsHttpUrlW(m) && t->mirrors.size() < 8) t->mirrors.push_back(m);
                cur.clear();
            };
            for (wchar_t c : joined) {
                if (c == L'|') flush();
                else cur += c;
            }
            flush();
        }
        t->output = util::U82W(f["output"]);
        t->done.store(strtoull(f["done"].c_str(), nullptr, 10));
        t->total.store(strtoull(f["total"].c_str(), nullptr, 10));
        t->seconds = strtod(f["seconds"].c_str(), nullptr);
        t->sha = util::U82W(f["sha256"]);
        t->message = util::U82W(f["message"]);
        const std::string& st = f["state"];
        if (st == "done") {
            t->state.store(TS_DONE);
            if (t->total.load() == 0) t->total.store(t->done.load());
        } else if (st == "error") {
            t->state.store(TS_ERROR);
        } else if (st == "cancelled") {
            t->state.store(TS_CANCELLED);
        } else {
            t->state.store(TS_PAUSED);  // paused/queued/running are resumable
        }
        tasks_.push_back(t);
    }
    if (!tasks_.empty()) {
        RefreshList();
        UpdateButtons();
        UpdateStatus();
    }
}

void App::PumpQueue() {
    int running = 0;
    for (auto& t : tasks_)
        if (t->state.load() == TS_RUNNING) ++running;
    if (apiHandle_) {
        for (auto& v : apiViews_)
            if (v.snap.state == "running") ++running;
    }
    bool started = false;
    for (auto& t : tasks_) {
        if (cfg_.maxConcurrent > 0 && running >= cfg_.maxConcurrent) break;
        if (t->state.load() == TS_QUEUED) {
            StartTask(t);
            ++running;
            started = true;
        }
    }
    if (apiHandle_) {
        for (auto& v : apiViews_) {
            if (cfg_.maxConcurrent > 0 && running >= cfg_.maxConcurrent) break;
            if (v.snap.state == "queued") {
                apiHandle_->Start(v.snap.id);
                ++running;
                started = true;
            }
        }
    }
    if (started) onCompleteFired_ = false;  // new work re-arms the completion action
}

void App::StartTask(std::shared_ptr<GuiTask> t) {
    if (t->state.load() == TS_RUNNING) return;
    if (t->isGrab) {
        StartGrabTask(t);
        return;
    }
    std::wstring output;
    {
        std::lock_guard<std::mutex> lk(t->mtx);
        output = t->output;
    }
    tg::DownloadOptions o;
    o.url = t->url;
    o.urlUtf8 = t->urlUtf8;
    o.outputPath = output;
    o.outputDir = t->dir.empty() ? cfg_.dir : t->dir;
    o.threads = t->threads;
    o.chunkSize = t->chunkSize;
    o.quiet = true;
    o.autoRename = true;  // 避免覆盖同名文件；续传时 outputPath 已固定，不受影响
    o.limitBytesPerSec = (uint64_t)cfg_.limitKiB * 1024;
    o.proxy = cfg_.proxy;
    o.extraHeaders = t->headers;
    o.mirrors = t->mirrors;
    // A paused task may have a partial file without a usable .tgstate: a
    // single-stream server (no Range) or a cancel during the speed probe.
    // Restart that file instead of failing with "already exists". FTP keeps
    // the partial on purpose: curl resumes it with REST.
    const bool isFtp = t->url.rfind(L"ftp://", 0) == 0 || t->url.rfind(L"ftps://", 0) == 0;
    if (!output.empty() && !isFtp) {
        std::error_code ec;
        if (fs::exists(output, ec) && !fs::exists(output + L".tgstate", ec)) o.force = true;
    }
    const int gen = ++t->runGen;
    std::weak_ptr<GuiTask> weak = t;
    o.onProgress = [weak](uint64_t done, uint64_t total) {
        if (auto p = weak.lock()) {
            p->done.store(done);
            p->total.store(total);
        }
    };
    o.onOutput = [weak](const std::wstring& path) {
        if (auto p = weak.lock()) {
            std::lock_guard<std::mutex> lk(p->mtx);
            p->output = path;
        }
    };
    auto dl = std::make_shared<tg::Downloader>(http_, o);
    {
        std::lock_guard<std::mutex> lk(t->mtx);
        t->dl = dl;
        t->state.store(TS_RUNNING);
        t->speed = 0;
        t->lastDone = t->done.load();
        t->lastTime = std::chrono::steady_clock::now();
    }
    HWND hwnd = hwnd_;
    int id = t->id;
    std::vector<tg::PostAction> posts =
        t->postsOverride ? t->posts : ParsePostList(cfg_.post);
    std::thread([t, dl, hwnd, id, posts, gen]() {
        tg::DownloadResult r = dl->Run();
        if (t->runGen.load() != gen) return;  // a redownload took over this task
        std::wstring postMessage;
        if (r.ok && !posts.empty() && !r.outputPath.empty()) {
            tg::PostOutcome po = tg::RunPostActions(posts, r.outputPath, false);
            std::string postText = tg::JoinPostOutcome(po);
            if (!postText.empty()) postMessage = util::U82W(postText);
        }
        {
            std::lock_guard<std::mutex> lk(t->mtx);
            t->dl.reset();
            if (!r.outputPath.empty()) t->output = r.outputPath;
            if (r.ok) {
                t->state.store(TS_DONE);
                uint64_t sz = r.size ? r.size : t->done.load();
                t->done.store(sz);
                t->total.store(sz);
                t->seconds = r.seconds;
                t->message = postMessage;
                t->sha = util::U82W(r.sha256Hex);
            } else if (r.cancelled) {
                t->state.store(TS_PAUSED);
                t->message = T(L"已暂停");
            } else {
                t->state.store(TS_ERROR);
                t->message = util::U82W(r.error);
                GuiLog((L"task " + std::to_wstring(id) + L" failed: " + t->message).c_str());
            }
        }
        PostMessageW(hwnd, WM_APP_TASK_FINISHED, (WPARAM)id, 0);
    }).detach();
    RefreshList();
    UpdateButtons();
}

void App::StartGrabTask(std::shared_ptr<GuiTask> t) {
    if (t->state.load() == TS_RUNNING) return;
    {
        std::lock_guard<std::mutex> lk(t->mtx);
        t->grabCancel.store(false);
        t->state.store(TS_RUNNING);
        t->done.store(0);
        t->total.store(0);
        t->grabBytes.store(0);
        t->speed = 0;
        t->lastDone = 0;
        t->lastTime = std::chrono::steady_clock::now();
        t->displayDone = -1;
        t->message.clear();
        t->seconds = 0;
    }
    HWND hwnd = hwnd_;
    int id = t->id;
    const int gen = ++t->runGen;
    tg::GrabOptions opts = t->grab;
    std::weak_ptr<GuiTask> weak = t;
    std::thread([weak, hwnd, id, opts, gen]() {
        auto self = weak.lock();
        if (!self) return;
        tg::GrabObserver obs;
        obs.onCrawl = [weak](int pages, int files, const std::string&) {
            if (auto p = weak.lock()) {
                std::lock_guard<std::mutex> lk(p->mtx);
                wchar_t buf[128];
                swprintf(buf, 128, T(L"已扫描 %d 页，发现 %d 个文件"), pages, files);
                p->message = buf;
            }
        };
        obs.onCrawlDone = [weak](int, int files) {
            if (auto p = weak.lock()) {
                p->total.store(files);
                p->done.store(0);
            }
        };
        obs.onFileStart = [weak](int index, int total, const std::string&,
                                 const std::wstring&) {
            if (auto p = weak.lock()) {
                p->total.store(total);
                p->done.store(index - 1);
            }
        };
        obs.onBytes = [weak](uint64_t bytes) {
            if (auto p = weak.lock()) p->grabBytes.store(bytes);
        };
        obs.onFileDone = [weak](bool, const std::string&) {
            if (auto p = weak.lock()) p->done.fetch_add(1);
        };
        tg::GrabSummary sum;
        std::string err;
        int rc = tg::RunGrab(opts, self->grabCancel, obs, sum, err);
        if (self->runGen.load() != gen) return;  // superseded
        {
            std::lock_guard<std::mutex> lk(self->mtx);
            if (self->grabCancel.load() || sum.cancelled) {
                self->state.store(TS_PAUSED);
                self->message = T(L"已暂停");
            } else if (rc != 0) {
                self->state.store(TS_ERROR);
                self->message = util::U82W(err);
                GuiLog((L"grab " + std::to_wstring(id) + L" failed: " + self->message).c_str());
            } else if (sum.found == 0) {
                self->state.store(TS_DONE);
                self->done.store(0);
                self->total.store(0);
                self->message = T(L"未找到匹配的文件（检查文件类型或大小上限）");
            } else {
                wchar_t buf[256];
                swprintf(buf, 256, T(L"保存 %d 个，已存在 %d 个，跳过 %d 个，失败 %d 个"),
                         sum.saved, sum.skippedExisting, sum.skipped, sum.failed);
                self->message = buf;
                self->done.store(sum.found);
                self->total.store(sum.found);
                self->state.store(sum.failed > 0 && sum.saved == 0 ? TS_ERROR : TS_DONE);
            }
        }
        PostMessageW(hwnd, WM_APP_TASK_FINISHED, (WPARAM)id, 0);
    }).detach();
    RefreshList();
    UpdateButtons();
}

std::vector<int> App::SelectedKeys() {
    std::vector<int> out;
    int idx = -1;
    while ((idx = ListView_GetNextItem(list_, idx, LVNI_SELECTED)) >= 0) {
        LVITEMW it{};
        it.mask = LVIF_PARAM;
        it.iItem = idx;
        if (ListView_GetItem(list_, &it)) out.push_back((int)it.lParam);
    }
    return out;
}

int App::SelectedKey() {
    auto keys = SelectedKeys();
    return keys.empty() ? 0 : keys.front();
}

std::shared_ptr<GuiTask> App::SelectedTask() {
    int key = SelectedKey();
    return key > 0 ? FindTask(key) : nullptr;
}

const ApiView* App::FindApiView(int id) {
    for (auto& v : apiViews_)
        if (v.snap.id == id) return &v;
    return nullptr;
}

bool App::GetRow(int key, RowData& r) {
    if (key > 0) {
        auto t = FindTask(key);
        if (!t) return false;
        r.id = t->id;
        r.api = false;
        r.url = t->url;
        r.state = t->state.load();
        r.done = t->done.load();
        r.total = t->total.load();
        r.speed = t->speed;
        r.displayDone = t->displayDone;
        std::lock_guard<std::mutex> lk(t->mtx);
        r.output = t->output;
        r.message = t->message;
        r.sha = t->sha;
        r.seconds = t->seconds;
        r.threads = t->threads;
        r.chunk = t->chunkSize;
        r.grab = t->isGrab;
        if (t->isGrab) {
            r.name = t->name;
            if (r.state == TS_RUNNING)
                r.stateText = r.total ? T(L"抓取中") : T(L"扫描中…");
        } else {
            r.name = r.output.empty() ? t->name : fs::path(r.output).filename().wstring();
        }
        return true;
    }
    if (key < 0) {
        const ApiView* v = FindApiView(-key);
        if (!v) return false;
        r.id = v->snap.id;
        r.api = true;
        r.url = util::U82W(v->snap.url);
        r.done = v->snap.done;
        r.total = v->snap.total;
        r.speed = v->speed;
        r.displayDone = v->displayDone;
        r.output = util::U82W(v->snap.output);
        r.message = util::U82W(v->snap.message);
        r.sha = util::U82W(v->snap.sha256);
        r.seconds = v->snap.seconds;
        const std::string& st = v->snap.state;
        if (st == "running") r.state = TS_RUNNING;
        else if (st == "done") r.state = TS_DONE;
        else if (st == "error") r.state = TS_ERROR;
        else if (st == "cancelled") r.state = TS_CANCELLED;
        else r.state = TS_QUEUED;
        r.name = r.output.empty() ? util::FileNameFromUrl(r.url)
                                  : fs::path(r.output).filename().wstring();
        return true;
    }
    return false;
}

void App::PollApiTasks() {
    if (!apiHandle_) return;
    auto snap = apiHandle_->Snapshot();
    auto now = std::chrono::steady_clock::now();
    std::vector<ApiView> next;
    next.reserve(snap.size());
    std::vector<std::wstring> finished, failed;
    bool changed = snap.size() != apiViews_.size();
    for (auto& s : snap) {
        ApiView v;
        v.snap = s;
        auto it = std::find_if(apiViews_.begin(), apiViews_.end(),
                               [&](const ApiView& p) { return p.snap.id == s.id; });
        if (it != apiViews_.end()) {
            v.speed = it->speed;
            v.lastDone = it->lastDone;
            v.lastTime = it->lastTime;
            v.displayDone = it->displayDone;
            if (it->snap.state != s.state || it->snap.output != s.output) changed = true;
            if (s.state == "done" && it->snap.state != "done") {
                std::wstring name =
                    s.output.empty() ? util::FileNameFromUrl(util::U82W(s.url))
                                     : fs::path(util::U82W(s.output)).filename().wstring();
                finished.push_back(name);
            }
            if (s.state == "error" && it->snap.state != "error") {
                std::wstring name =
                    s.output.empty() ? util::FileNameFromUrl(util::U82W(s.url))
                                     : fs::path(util::U82W(s.output)).filename().wstring();
                failed.push_back(name);
            }
        } else {
            changed = true;
        }
        if (s.state == "running") {
            if (v.lastTime.time_since_epoch().count() == 0) {
                v.lastTime = now;
                v.lastDone = s.done;
            }
            double dt = std::chrono::duration<double>(now - v.lastTime).count();
            if (dt > 0.2) {
                double inst = (double)(s.done - v.lastDone) / dt;
                if (inst < 0) inst = 0;
                v.speed = v.speed <= 0.1 ? inst : 0.7 * v.speed + 0.3 * inst;
                v.lastDone = s.done;
                v.lastTime = now;
            }
        } else {
            v.speed = 0;
        }
        double target = (double)s.done;
        if (v.displayDone < 0 || s.state != "running") {
            v.displayDone = target;
        } else {
            double k = 1.0 - std::exp(-(uiPeriod_ / 1000.0) / 0.10);
            v.displayDone += (target - v.displayDone) * k;
            if (std::fabs(target - v.displayDone) < s.total * 0.0004) v.displayDone = target;
        }
        next.push_back(std::move(v));
    }
    apiViews_ = std::move(next);
    if (changed) {
        RefreshList();
        UpdateButtons();
        SaveTasks();
        PumpQueue();
    }
    if (cfg_.notifyDone) {
        for (auto& name : finished) ShowDoneToast(name);
        for (auto& name : failed) ShowFailToast(name);
    }
    MaybeRunOnComplete();
}

void App::PauseSelected() {
    for (int key : SelectedKeys()) {
        if (key > 0) {
            auto t = FindTask(key);
            if (!t || t->state.load() != TS_RUNNING) continue;
            if (t->isGrab) {
                t->grabCancel.store(true);
                continue;
            }
            std::shared_ptr<tg::Downloader> dl;
            {
                std::lock_guard<std::mutex> lk(t->mtx);
                dl = t->dl;
            }
            if (dl) dl->Cancel();
        } else if (key < 0 && apiHandle_) {
            apiHandle_->Cancel(-key);
        }
    }
    UpdateButtons();
    UpdateStatus();
}

void App::ResumeSelected() {
    bool any = false;
    for (int key : SelectedKeys()) {
        if (key > 0) {
            auto t = FindTask(key);
            if (!t) continue;
            int st = t->state.load();
            if (st == TS_PAUSED || st == TS_ERROR) {
                t->state.store(TS_QUEUED);
                any = true;
            }
        } else if (key < 0 && apiHandle_) {
            const ApiView* v = FindApiView(-key);
            if (v && (v->snap.state == "cancelled" || v->snap.state == "error")) {
                apiHandle_->Resume(-key);
                any = true;
            }
        }
    }
    if (any) {
        PumpQueue();
        RefreshList();
        UpdateButtons();
        UpdateStatus();
        SaveTasks();
    }
}

void App::StartAll() {
    for (auto& t : tasks_) {
        int st = t->state.load();
        if (st == TS_PAUSED || st == TS_ERROR || st == TS_QUEUED) t->state.store(TS_QUEUED);
    }
    PumpQueue();
    if (apiHandle_) {
        for (auto& v : apiViews_)
            if (v.snap.state == "cancelled" || v.snap.state == "error")
                apiHandle_->Resume(v.snap.id);
    }
    RefreshList();
    UpdateButtons();
    UpdateStatus();
    SaveTasks();
}

void App::PauseAll() {
    for (auto& t : tasks_) {
        if (t->state.load() != TS_RUNNING) continue;
        if (t->isGrab) {
            t->grabCancel.store(true);
            continue;
        }
        std::shared_ptr<tg::Downloader> dl;
        {
            std::lock_guard<std::mutex> lk(t->mtx);
            dl = t->dl;
        }
        if (dl) dl->Cancel();
    }
    if (apiHandle_) {
        for (auto& v : apiViews_)
            if (v.snap.state == "running") apiHandle_->Cancel(v.snap.id);
    }
    RefreshList();
    UpdateButtons();
    UpdateStatus();
    SaveTasks();
}

void App::ClearDone() {
    tasks_.erase(std::remove_if(tasks_.begin(), tasks_.end(),
                                [](const std::shared_ptr<GuiTask>& t) {
                                    return t->state.load() == TS_DONE;
                                }),
                 tasks_.end());
    if (apiHandle_) {
        for (auto& v : apiViews_)
            if (v.snap.state == "done") apiHandle_->Remove(v.snap.id);
    }
    apiViews_.erase(std::remove_if(apiViews_.begin(), apiViews_.end(),
                                   [](const ApiView& v) { return v.snap.state == "done"; }),
                    apiViews_.end());
    RefreshList();
    UpdateButtons();
    UpdateStatus();
    SaveTasks();
}

void App::RemoveSelected(bool deleteFile) {
    auto keys = SelectedKeys();
    for (int key : keys) {
        if (key < 0) {
            int id = -key;
            RowData r;
            GetRow(key, r);
            if (deleteFile && !r.output.empty()) {
                DeleteFileW(r.output.c_str());
                DeleteFileW((r.output + L".tgstate").c_str());
            }
            if (apiHandle_) apiHandle_->Remove(id);
            apiViews_.erase(std::remove_if(apiViews_.begin(), apiViews_.end(),
                                           [id](const ApiView& v) { return v.snap.id == id; }),
                            apiViews_.end());
            continue;
        }
        auto t = FindTask(key);
        if (!t) continue;
        int st = t->state.load();
        if (st == TS_RUNNING) {
            if (t->isGrab) {
                t->grabCancel.store(true);
            } else {
                std::shared_ptr<tg::Downloader> dl;
                {
                    std::lock_guard<std::mutex> lk(t->mtx);
                    dl = t->dl;
                }
                if (dl) dl->Cancel();
            }
        }
        std::wstring output;
        {
            std::lock_guard<std::mutex> lk(t->mtx);
            output = t->output;
        }
        bool isGrab = t->isGrab;
        std::wstring grabBase = t->grab.dir;
        int id = t->id;
        tasks_.erase(std::remove_if(tasks_.begin(), tasks_.end(),
                                    [id](const std::shared_ptr<GuiTask>& p) { return p->id == id; }),
                     tasks_.end());
        if (deleteFile && !output.empty()) {
            if (isGrab) {
                // Only delete the per-site mirror folder, never its parent.
                std::error_code ec;
                fs::path root(output), base(grabBase);
                if (root.parent_path() == base && fs::exists(root, ec) &&
                    fs::is_directory(root, ec))
                    fs::remove_all(root, ec);
            } else {
                DeleteFileW(output.c_str());
                DeleteFileW((output + L".tgstate").c_str());
            }
        }
    }
    PumpQueue();
    RefreshList();
    UpdateButtons();
    UpdateStatus();
    SaveTasks();
}

void App::RedownloadSelected() {
    auto t = SelectedTask();
    if (!t) return;
    int st = t->state.load();
    if (t->isGrab) {
        if (st == TS_RUNNING) t->grabCancel.store(true);
        t->grab.force = true;  // re-download existing files
        t->done.store(0);
        t->total.store(0);
        t->grabBytes.store(0);
        t->speed = 0;
        t->lastDone = 0;
        t->displayDone = -1;
        {
            std::lock_guard<std::mutex> lk(t->mtx);
            t->message.clear();
        }
        t->state.store(TS_QUEUED);
        PumpQueue();
        RefreshList();
        UpdateButtons();
        UpdateStatus();
        SaveTasks();
        return;
    }
    if (st == TS_RUNNING) {
        std::shared_ptr<tg::Downloader> dl;
        {
            std::lock_guard<std::mutex> lk(t->mtx);
            dl = t->dl;
        }
        if (dl) dl->Cancel();
    }
    std::wstring output;
    {
        std::lock_guard<std::mutex> lk(t->mtx);
        output = t->output;
        t->output.clear();
        t->message.clear();
        t->sha.clear();
        t->dl.reset();
    }
    if (!output.empty()) {
        DeleteFileW(output.c_str());
        DeleteFileW((output + L".tgstate").c_str());
    }
    t->state.store(TS_QUEUED);
    t->done.store(0);
    t->total.store(0);
    t->speed = 0;
    t->lastDone = 0;
    PumpQueue();
    RefreshList();
    UpdateButtons();
    UpdateStatus();
    SaveTasks();
}

void App::OpenSelected(bool openDir) {
    RowData r;
    if (!GetRow(SelectedKey(), r)) return;
    if (r.grab) {
        std::wstring path = r.output;
        std::error_code ec;
        if (path.empty() || !fs::exists(path, ec)) path = cfg_.dir;
        ShellExecuteW(hwnd_, L"open", path.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
        return;
    }
    std::wstring path;
    if (openDir) {
        if (!r.output.empty())
            path = fs::path(r.output).parent_path().wstring();
        else
            path = cfg_.dir;
    } else {
        if (r.output.empty() || !fs::exists(fs::path(r.output))) {
            path = r.output.empty() ? cfg_.dir : fs::path(r.output).parent_path().wstring();
        } else {
            path = r.output;
        }
    }
    if (!path.empty()) ShellExecuteW(hwnd_, L"open", path.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
}

void App::CopySelectedUrl() {
    RowData r;
    if (!GetRow(SelectedKey(), r)) return;
    SetClipboardText(hwnd_, r.url);
    lastClipboard_ = r.url;
}

void App::RefreshList() {
    if (!list_) return;
    auto selectedKeys = SelectedKeys();

    SendMessageW(list_, WM_SETREDRAW, FALSE, 0);
    ListView_DeleteAllItems(list_);
    int row = 0;
    for (auto& t : tasks_) {
        LVITEMW it{};
        it.mask = LVIF_PARAM;
        it.iItem = row++;
        it.lParam = t->id;
        ListView_InsertItem(list_, &it);
    }
    for (auto& v : apiViews_) {
        LVITEMW it{};
        it.mask = LVIF_PARAM;
        it.iItem = row++;
        it.lParam = -(LPARAM)v.snap.id;
        ListView_InsertItem(list_, &it);
    }
    SendMessageW(list_, WM_SETREDRAW, TRUE, 0);

    for (int key : selectedKeys) {
        LVFINDINFOW fi{};
        fi.flags = LVFI_PARAM;
        fi.lParam = key;
        int idx = ListView_FindItem(list_, -1, &fi);
        if (idx >= 0) ListView_SetItemState(list_, idx, LVIS_SELECTED, LVIS_SELECTED);
    }
    InvalidateRect(list_, nullptr, FALSE);
}

void App::UpdateButtons() {
    auto keys = SelectedKeys();
    bool any = !keys.empty();
    bool canResume = false, canPause = false;
    for (int key : keys) {
        RowData r;
        if (!GetRow(key, r)) continue;
        if (r.state == TS_RUNNING) canPause = true;  // API tasks can be cancelled too
        if (!r.api && (r.state == TS_PAUSED || r.state == TS_ERROR)) canResume = true;
        if (r.api && (r.state == TS_CANCELLED || r.state == TS_ERROR)) canResume = true;
    }
    EnableWindow(btnResume_, canResume);
    EnableWindow(btnPause_, canPause);
    EnableWindow(btnRemove_, any);
    EnableWindow(btnOpenFile_, any);
    EnableWindow(btnOpenDir_, any);
}

void App::UpdateStatus() {
    int running = 0, done = 0;
    double totalSpeed = 0;
    for (auto& t : tasks_) {
        int st = t->state.load();
        if (st == TS_RUNNING) {
            ++running;
            totalSpeed += t->speed;
        } else if (st == TS_DONE) {
            ++done;
        }
    }
    for (auto& v : apiViews_) {
        if (v.snap.state == "running") {
            ++running;
            totalSpeed += v.speed;
        } else if (v.snap.state == "done") {
            ++done;
        }
    }
    wchar_t buf[320];
    std::wstring speed = util::U82W(util::FormatSpeed(totalSpeed));
    swprintf(buf, 320, T(L"任务 %d    下载中 %d    已完成 %d    总速度 %ls    本地 API：%ls%d"),
             (int)(tasks_.size() + apiViews_.size()), running, done, speed.c_str(),
             cfg_.apiEnabled ? T(L"端口 ") : T(L"关闭 "), cfg_.port);
    std::wstring line = buf;
    if (!updateStatus_.empty()) line = updateStatus_ + L"    " + line;
    RowData r;
    if (GetRow(SelectedKey(), r) && r.state == TS_ERROR && !r.message.empty()) {
        std::wstring msg = r.message.size() > 90 ? r.message.substr(0, 90) + L"…" : r.message;
        line += T(L"    失败原因：") + msg;
    }
    if (line == statusText_) return;
    statusText_ = line;
    InvalidateRect(hwnd_, &statusRect_, FALSE);
}

void App::CheckUpdates(bool manual) {
    if (updateChecking_.exchange(true)) return;
    if (manual) {
        updateStatus_ = T(L"正在检查更新…");
        UpdateStatus();
    }
    HWND hwnd = hwnd_;
    std::thread([hwnd, manual]() {
        tg::HttpClient http;
        std::string err;
        tg::UpdateInfo info;
        if (!http.Init(err)) {
            info.error = "HTTP 初始化失败: " + err;
        } else {
            info = tg::CheckForUpdate(http, tg::kVersion);
        }
        auto* msg = new UpdateCheckMsg{std::move(info), manual};
        if (!PostMessageW(hwnd, WM_APP_UPDATE_READY, 0, (LPARAM)msg)) delete msg;
    }).detach();
}

void App::StartUpdateDownload(const tg::UpdateInfo& info) {
    updateBusy_ = true;
    pendingUpdate_ = info;
    updateStatus_ = T(L"正在下载更新… 0%");
    UpdateStatus();
    HWND hwnd = hwnd_;
    std::thread([hwnd, info]() {
        tg::HttpClient http;
        std::string err;
        bool ok = false;
        std::wstring zip;
        if (!http.Init(err)) {
            err = "HTTP 初始化失败: " + err;
        } else {
            wchar_t tmp[MAX_PATH];
            DWORD n = GetTempPathW(MAX_PATH, tmp);
            std::wstring dir = (n > 0 && n < MAX_PATH) ? std::wstring(tmp, n) : L".\\";
            zip = dir + L"Lensing-update-" + util::U82W(info.latestVersion) + L".zip";
            ok = tg::DownloadUpdatePackage(
                http, info, zip, err, [hwnd](int pct) {
                    PostMessageW(hwnd, WM_APP_UPDATE_PROGRESS, (WPARAM)pct, 0);
                });
        }
        auto* done = new UpdateDoneMsg{ok, err, zip};
        if (!PostMessageW(hwnd, WM_APP_UPDATE_DONE, 0, (LPARAM)done)) delete done;
    }).detach();
}

void App::ApplyPendingUpdate() {
    std::string err;
    if (!tg::ApplyUpdate(pendingZip_, pendingUpdate_, true, err)) {
        updateBusy_ = false;
        updateStatus_.clear();
        UpdateStatus();
        MessageBoxW(hwnd_, util::U82W(err).c_str(), T(L"更新失败"), MB_OK | MB_ICONERROR);
        return;
    }
    exiting_ = true;
    PostMessageW(hwnd_, WM_CLOSE, 0, 0);
}

void App::ShowExtensionUpdateNotice() {
    std::wstring marker = ExeDir() + L"\\Lensing.extension-updated";
    std::error_code ec;
    if (!fs::exists(marker, ec)) return;
    fs::remove(marker, ec);
    std::wstring extMsg = std::wstring(T(L"扩展文件已随本次更新替换。\n\n")) +
                          T(L"商店版会自动更新；开发者模式请在 edge://extensions 对 Lensing "
                            "点“重新加载”。\n\n") +
                          T(L"现在打开扩展管理页吗？");
    int r = MessageBoxW(hwnd_, extMsg.c_str(), T(L"Lensing 更新完成"),
                        MB_YESNO | MB_ICONINFORMATION);
    if (r == IDYES) {
        ShellExecuteW(nullptr, L"open", L"msedge.exe", L"edge://extensions", nullptr,
                      SW_SHOWNORMAL);
    }
}

void App::CheckClipboard() {
    std::wstring text = TrimW(GetClipboardText(hwnd_));
    if (text.empty() || text == lastClipboard_) return;
    lastClipboard_ = text;
    if (cfg_.clipboardWatch && !modal_ && IsDownloadUrlW(text)) {
        ShowAddDialog(*this, text);
    }
}

// ---------------------------------------------------------------------------
// Tray
// ---------------------------------------------------------------------------
void App::AddTray() {
    if (trayAdded_) return;
    nid_ = {};
    nid_.cbSize = sizeof(nid_);
    nid_.hWnd = hwnd_;
    nid_.uID = 1;
    nid_.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP;
    nid_.uCallbackMessage = WM_APP_TRAY;
    nid_.hIcon = icon_;
    StringCchCopyW(nid_.szTip, ARRAYSIZE(nid_.szTip), T(L"Lensing 下载管理器"));
    trayAdded_ = Shell_NotifyIconW(NIM_ADD, &nid_) != FALSE;
}

void App::RemoveTray() {
    if (!trayAdded_) return;
    Shell_NotifyIconW(NIM_DELETE, &nid_);
    trayAdded_ = false;
}

void App::ShowTrayMenu() {
    if (!trayAdded_) return;
    HMENU m = CreatePopupMenu();
    AppendMenuW(m, MF_STRING, CMD_CTX_OPEN, T(L"显示主窗口"));
    AppendMenuW(m, MF_STRING, CMD_CHECK_UPDATE, T(L"检查更新"));
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(m, MF_STRING, CMD_EXIT, T(L"退出"));
    POINT pt;
    GetCursorPos(&pt);
    SetForegroundWindow(hwnd_);
    int cmd = (int)TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.x, pt.y, 0, hwnd_, nullptr);
    DestroyMenu(m);
    if (cmd == CMD_CTX_OPEN) {
        ShowWindow(hwnd_, SW_SHOW);
        ShowWindow(hwnd_, SW_RESTORE);
        SetForegroundWindow(hwnd_);
    } else if (cmd == CMD_CHECK_UPDATE) {
        CheckUpdates(true);
    } else if (cmd == CMD_EXIT) {
        exiting_ = true;
        PostMessageW(hwnd_, WM_CLOSE, 0, 0);
    }
}

void App::RunOnCompleteAction() {
    std::wstring cmd;
    std::wstring note;
    if (cfg_.onComplete == L"shutdown") {
        cmd = L"shutdown.exe /s /t 60";
        note = T(L"系统将在 60 秒后关机（shutdown /a 取消）");
    } else if (cfg_.onComplete == L"sleep") {
        cmd = L"rundll32.exe powrprof.dll,SetSuspendState 0,1,0";
        note = T(L"系统即将进入睡眠");
    } else if (cfg_.onComplete.rfind(L"run:", 0) == 0 && cfg_.onComplete.size() > 4) {
        cmd = L"cmd.exe /c " + cfg_.onComplete.substr(4);
        note = T(L"已执行完成动作命令");
    } else {
        return;
    }
    std::vector<wchar_t> buf(cmd.begin(), cmd.end());
    buf.push_back(L'\0');
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    if (CreateProcessW(nullptr, buf.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
                       nullptr, &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        ShowToast(T(L"全部任务完成"), note, false);
    } else {
        ShowToast(T(L"全部任务完成"), T(L"完成动作启动失败"), true);
    }
}

void App::MaybeRunOnComplete() {
    if (cfg_.onComplete.empty() || onCompleteFired_) return;
    bool anyActive = false, anyDone = false;
    for (auto& t : tasks_) {
        int s = t->state.load();
        if (s == TS_RUNNING || s == TS_QUEUED || s == TS_PAUSED) anyActive = true;
        if (s == TS_DONE) anyDone = true;
    }
    if (apiHandle_) {
        for (auto& v : apiViews_) {
            if (v.snap.state == "running" || v.snap.state == "queued") anyActive = true;
            if (v.snap.state == "done") anyDone = true;
        }
    }
    if (anyActive || !anyDone) return;
    onCompleteFired_ = true;
    RunOnCompleteAction();
}

void App::ShowDoneToast(const std::wstring& name) { ShowToast(T(L"下载完成"), name, false); }

void App::ShowFailToast(const std::wstring& name) { ShowToast(T(L"下载失败"), name, true); }

void App::ShowToast(const std::wstring& title, const std::wstring& name, bool error) {
    toastTitle_ = title;
    toastName_ = name;
    toastError_ = error;
    if (toast_) {
        InvalidateRect(toast_, nullptr, FALSE);
        SetTimer(toast_, 1, 4200, nullptr);
        return;
    }
    RECT wa;
    SystemParametersInfoW(SPI_GETWORKAREA, 0, &wa, 0);
    int w = S(360), h = S(88);
    int x = wa.right - w - S(18);
    int y = wa.bottom - h - S(18);
    toast_ = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                             L"LensingToast", L"", WS_POPUP, x, y, w, h, nullptr, nullptr,
                             hInst_, this);
    if (!toast_) return;
    HRGN rgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, S(12), S(12));
    SetWindowRgn(toast_, rgn, TRUE);
    ShowWindow(toast_, SW_SHOWNOACTIVATE);
    SetTimer(toast_, 1, 4200, nullptr);
    InvalidateRect(toast_, nullptr, FALSE);
}

LRESULT CALLBACK App::ToastProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    auto* app = (App*)GetWindowLongPtrW(h, GWLP_USERDATA);
    switch (msg) {
        case WM_NCCREATE: {
            auto* cs = (CREATESTRUCTW*)lp;
            SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)cs->lpCreateParams);
            return TRUE;
        }
        case WM_ERASEBKGND:
            return 1;
        case WM_PAINT: {
            if (!app) break;
            PAINTSTRUCT ps;
            HDC dc = BeginPaint(h, &ps);
            RECT rc;
            GetClientRect(h, &rc);
            HDC mem = CreateCompatibleDC(dc);
            HBITMAP bmp = CreateCompatibleBitmap(dc, rc.right, rc.bottom);
            HGDIOBJ old = SelectObject(mem, bmp);
            if (d2d::Begin(mem, rc.right, rc.bottom)) {
                d2d::FillRound(rc, S(12), kWinCard);
                d2d::StrokeRound(rc, S(12), kWinBorder, 1.0f);
                d2d::End();
            } else {
                FillRounded(mem, rc, S(12), kWinCard, kWinBorder, 1);
            }
            int pad = S(16), isz = S(32);
            DrawIconEx(mem, pad, (rc.bottom - isz) / 2, app->icon_, isz, isz, 0, nullptr,
                       DI_NORMAL);
            int tx = pad + isz + S(12);
            RECT tr{tx, S(14), rc.right - pad, S(42)};
            RECT sr{tx, S(42), rc.right - pad, S(68)};
            if (d2d::Begin(mem, rc.right, rc.bottom)) {
                d2d::Text(app->toastTitle_, tr,
                          app->toastError_ ? RGB(196, 43, 28) : kWinText, S(15), false, 0, 1,
                          false);
                d2d::Text(app->toastName_, sr, kWinSub, S(13), false, 0, 1, true);
                d2d::End();
            } else {
                SetBkMode(mem, TRANSPARENT);
                HGDIOBJ of = SelectObject(mem, app->font_);
                SetTextColor(mem, app->toastError_ ? RGB(196, 43, 28) : kWinText);
                DrawTextW(mem, app->toastTitle_.c_str(), -1, &tr,
                          DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
                SelectObject(mem, app->smallFont_);
                SetTextColor(mem, kWinSub);
                DrawTextW(mem, app->toastName_.c_str(), -1, &sr,
                          DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
                SelectObject(mem, of);
            }
            BitBlt(dc, 0, 0, rc.right, rc.bottom, mem, 0, 0, SRCCOPY);
            SelectObject(mem, old);
            DeleteObject(bmp);
            DeleteDC(mem);
            EndPaint(h, &ps);
            return 0;
        }
        case WM_TIMER:
            KillTimer(h, 1);
            DestroyWindow(h);
            return 0;
        case WM_LBUTTONUP:
            DestroyWindow(h);
            return 0;
        case WM_DESTROY:
            if (app && app->toast_ == h) app->toast_ = nullptr;
            return 0;
    }
    return DefWindowProcW(h, msg, wp, lp);
}

bool App::ConfirmExit() {
    int running = 0;
    for (auto& t : tasks_)
        if (t->state.load() == TS_RUNNING) ++running;
    for (auto& v : apiViews_)
        if (v.snap.state == "running") ++running;
    if (running > 0) {
        wchar_t msg[180];
        swprintf(msg, 180, T(L"还有 %d 个任务正在下载。退出会中断下载（已下载分片保留，可续传）。确定退出？"),
                 running);
        if (MessageBoxW(hwnd_, msg, L"Lensing", MB_YESNO | MB_ICONQUESTION) != IDYES) return false;
    }
    for (auto& t : tasks_) {
        if (t->state.load() == TS_RUNNING) {
            if (t->isGrab) {
                t->grabCancel.store(true);
                continue;
            }
            std::shared_ptr<tg::Downloader> dl;
            {
                std::lock_guard<std::mutex> lk(t->mtx);
                dl = t->dl;
            }
            if (dl) dl->Cancel();
        }
    }
    if (apiHandle_) {
        for (auto& v : apiViews_)
            if (v.snap.state == "running") apiHandle_->Cancel(v.snap.id);
    }
    Sleep(250);
    return true;
}

// ---------------------------------------------------------------------------
// Drawing
// ---------------------------------------------------------------------------
void App::DrawTaskItem(const DRAWITEMSTRUCT* dis) {
    if (!dis || dis->itemID == (UINT)-1) return;
    RowData row;
    if (!GetRow((int)dis->itemData, row)) return;
    HDC hdc = dis->hDC;
    RECT rc = dis->rcItem;
    bool selected = (dis->itemState & ODS_SELECTED) != 0;

    int st = row.state;
    uint64_t done = row.done, total = row.total;
    std::wstring name = row.name;
    std::wstring sizeText;
    if (row.grab) {
        if (total)
            sizeText = std::to_wstring(done) + L"/" + std::to_wstring(total) + L" " + T(L"文件");
        else if (st == TS_RUNNING)
            sizeText = T(L"扫描中…");
        else
            sizeText = L"--";
    } else {
        sizeText = total ? util::U82W(util::FormatBytes(total)) : L"--";
    }

    COLORREF rowBg = (dis->itemID % 2) ? RGB(250, 250, 250) : kWinCard;
    RECT lrc;
    GetClientRect(dis->hwndItem, &lrc);
    if (d2d::Begin(hdc, lrc.right, lrc.bottom)) {
        d2d::FillRect(rc, rowBg);
        if (selected) {
            RECT sel = rc;
            InflateRect(&sel, -S(6), -S(2));
            d2d::FillRound(sel, S(7), kWinSel);
        }
        int x = 0;
        auto drawCol2 = [&](int col, const std::wstring& text, COLORREF color, int leftPad = 10) {
            int w = ListView_GetColumnWidth(list_, col);
            RECT r{x + S(leftPad), rc.top, x + w - S(6), rc.bottom};
            d2d::Text(text, r, color, S(14), false, 0, 1, true);
            x += w;
        };
        drawCol2(0, name, kWinText);
        drawCol2(1, sizeText, kWinSub);
        {
            int w = ListView_GetColumnWidth(list_, 2);
            RECT bar{x + S(8), rc.top + S(14), x + w - S(8), rc.bottom - S(14)};
            int rad = S(7);
            d2d::FillRound(bar, rad, RGB(236, 236, 236));
            double shown = row.displayDone >= 0 ? row.displayDone : (double)done;
            double ratio = total ? shown / (double)total : 0;
            if (ratio < 0) ratio = 0;
            if (ratio > 1) ratio = 1;
            int pct = total ? (int)(100.0 * ratio) : 0;
            if (ratio > 0) {
                RECT fill = bar;
                fill.right = bar.left + (int)((bar.right - bar.left) * ratio);
                if (fill.right - fill.left < rad * 2)
                    fill.right = std::min(bar.right, fill.left + rad * 2);
                COLORREF col = st == TS_DONE ? RGB(15, 123, 15)
                               : st == TS_ERROR ? RGB(196, 43, 28)
                               : st == TS_PAUSED ? kWinPausedFill
                               : st == TS_CANCELLED ? RGB(138, 138, 138)
                                                    : kWinAccent;
                int fr = std::min(rad, (int)(fill.right - fill.left) / 2);
                d2d::FillRound(fill, fr, col);
            }
            wchar_t pbuf[32];
            if (total)
                swprintf(pbuf, 32, L"%d%%", pct);
            else
                wcscpy(pbuf, L"--");
            d2d::Text(pbuf, bar,
                      (pct >= 55 && st != TS_PAUSED && st != TS_ERROR && st != TS_CANCELLED)
                          ? RGB(255, 255, 255)
                          : kWinText,
                      S(13), false, 1, 1, false);
            x += w;
        }
        std::wstring speedText2;
        if (st == TS_RUNNING && row.speed > 1)
            speedText2 = util::U82W(util::FormatSpeed(row.speed));
        drawCol2(3, speedText2, kWinSub);
        std::wstring etaText2;
        if (!row.grab && st == TS_RUNNING && row.speed > 1 && row.total > row.done)
            etaText2 = util::U82W(FormatEta((double)(row.total - row.done) / row.speed));
        drawCol2(4, etaText2, kWinSub);
        {
            int w = ListView_GetColumnWidth(list_, 5);
            RECT r{x + S(10), rc.top, x + w - S(4), rc.bottom};
            int cy = (rc.top + rc.bottom) / 2;
            d2d::Dot(r.left + S(3), cy, S(3), StateColor(st));
            RECT tr{r.left + S(12), rc.top, r.right, rc.bottom};
            d2d::Text(row.stateText.empty() ? StateText(st) : row.stateText, tr, StateColor(st),
                      S(14), false, 0, 1, false);
            x += w;
        }
        drawCol2(6, row.url, RGB(138, 138, 138));
        d2d::End();
        return;
    }
    HBRUSH bg = CreateSolidBrush(rowBg);
    FillRect(hdc, &rc, bg);
    DeleteObject(bg);
    if (selected) {
        RECT sel = rc;
        InflateRect(&sel, -S(6), -S(2));
        FillRounded(hdc, sel, S(7), kWinSel, kWinSel, 0);
    }

    SetBkMode(hdc, TRANSPARENT);
    SelectObject(hdc, listFont_);
    int x = 0;
    auto drawCol = [&](int col, const std::wstring& text, COLORREF color, int leftPad = 10) {
        int w = ListView_GetColumnWidth(list_, col);
        RECT r{x + S(leftPad), rc.top, x + w - S(6), rc.bottom};
        SetTextColor(hdc, color);
        DrawTextW(hdc, text.c_str(), -1, &r,
                  DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
        x += w;
    };

    drawCol(0, name, kWinText);
    drawCol(1, sizeText, kWinSub);

    // progress pill
    {
        int w = ListView_GetColumnWidth(list_, 2);
        RECT bar{x + S(8), rc.top + S(14), x + w - S(8), rc.bottom - S(14)};
        int rad = S(7);
        FillRounded(hdc, bar, rad, RGB(236, 236, 236), RGB(236, 236, 236), 0);
        double shown = row.displayDone >= 0 ? row.displayDone : (double)done;
        double ratio = total ? shown / (double)total : 0;
        if (ratio < 0) ratio = 0;
        if (ratio > 1) ratio = 1;
        int pct = total ? (int)(100.0 * ratio) : 0;
        if (ratio > 0) {
            RECT fill = bar;
            fill.right = bar.left + (int)((bar.right - bar.left) * ratio);
            if (fill.right - fill.left < rad * 2)
                fill.right = std::min(bar.right, fill.left + rad * 2);
            COLORREF col = st == TS_DONE ? RGB(15, 123, 15)
                           : st == TS_ERROR ? RGB(196, 43, 28)
                           : st == TS_PAUSED ? RGB(157, 93, 0)
                           : st == TS_CANCELLED ? RGB(138, 138, 138)
                                                : kWinAccent;
            int fr = std::min(rad, (int)(fill.right - fill.left) / 2);
            FillRounded(hdc, fill, fr, col, col, 0);
        }
        wchar_t pbuf[32];
        if (total)
            swprintf(pbuf, 32, L"%d%%", pct);
        else
            wcscpy(pbuf, L"--");
        HGDIOBJ oldFont = SelectObject(hdc, smallFont_);
        SetTextColor(hdc, (pct >= 55 && st != TS_PAUSED && st != TS_ERROR && st != TS_CANCELLED)
                              ? RGB(255, 255, 255)
                              : kWinText);
        DrawTextW(hdc, pbuf, -1, &bar, DT_SINGLELINE | DT_VCENTER | DT_CENTER | DT_NOPREFIX);
        SelectObject(hdc, oldFont);
        x += w;
    }

    std::wstring speedText;
    if (st == TS_RUNNING && row.speed > 1)
        speedText = util::U82W(util::FormatSpeed(row.speed));
    drawCol(3, speedText, kWinSub);

    std::wstring etaText;
    if (!row.grab && st == TS_RUNNING && row.speed > 1 && row.total > row.done)
        etaText = util::U82W(FormatEta((double)(row.total - row.done) / row.speed));
    drawCol(4, etaText, kWinSub);

    // status dot + text
    {
        int w = ListView_GetColumnWidth(list_, 5);
        RECT r{x + S(10), rc.top, x + w - S(4), rc.bottom};
        int cy = (rc.top + rc.bottom) / 2;
        int dot = S(3);
        HBRUSH db = CreateSolidBrush(StateColor(st));
        HGDIOBJ ob = SelectObject(hdc, db);
        HGDIOBJ op = SelectObject(hdc, GetStockObject(NULL_PEN));
        Ellipse(hdc, r.left, cy - dot, r.left + dot * 2, cy + dot);
        SelectObject(hdc, op);
        SelectObject(hdc, ob);
        DeleteObject(db);
        RECT tr{r.left + S(12), rc.top, r.right, rc.bottom};
        SetTextColor(hdc, StateColor(st));
        DrawTextW(hdc, row.stateText.empty() ? StateText(st) : row.stateText.c_str(), -1, &tr,
                  DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
        x += w;
    }
    drawCol(6, row.url, RGB(138, 138, 138));
}

void App::OnPaint() {
    PAINTSTRUCT ps;
    HDC hdc = BeginPaint(hwnd_, &ps);
    RECT rc;
    GetClientRect(hwnd_, &rc);
    HDC mem = CreateCompatibleDC(hdc);
    HBITMAP bmp = CreateCompatibleBitmap(hdc, rc.right, rc.bottom);
    HGDIOBJ oldBmp = SelectObject(mem, bmp);
    if (d2d::Begin(mem, rc.right, rc.bottom)) {
        d2d::FillRect(rc, kWinBg);
        if (listCard_.right > listCard_.left) {
            d2d::FillRound(listCard_, S(12), kWinCard);
            d2d::StrokeRound(listCard_, S(12), kWinBorder, 1.0f);
        }
        auto sep2 = [&](HWND a, HWND b) {
            RECT ra, rb;
            GetWindowRect(a, &ra);
            GetWindowRect(b, &rb);
            MapWindowPoints(HWND_DESKTOP, hwnd_, (POINT*)&ra, 2);
            MapWindowPoints(HWND_DESKTOP, hwnd_, (POINT*)&rb, 2);
            int x = (ra.right + rb.left) / 2;
            d2d::VLine(x, S(9), S(9) + S(18), RGB(216, 216, 216));
        };
        if (btnGrab_ && btnResume_) sep2(btnGrab_, btnResume_);
        if (btnRemove_ && btnOpenFile_) sep2(btnRemove_, btnOpenFile_);
        if (!statusText_.empty())
            d2d::Text(statusText_, statusRect_, kWinSub, S(13), false, 0, 1, true);
        d2d::End();
    } else {
    HBRUSH bg = CreateSolidBrush(kWinBg);
    FillRect(mem, &rc, bg);
    DeleteObject(bg);

    if (listCard_.right > listCard_.left)
        FillRounded(mem, listCard_, S(12), kWinCard, kWinBorder, 1);

    auto sep = [&](HWND a, HWND b) {
        RECT ra, rb;
        GetWindowRect(a, &ra);
        GetWindowRect(b, &rb);
        MapWindowPoints(HWND_DESKTOP, hwnd_, (POINT*)&ra, 2);
        MapWindowPoints(HWND_DESKTOP, hwnd_, (POINT*)&rb, 2);
        int x = (ra.right + rb.left) / 2;
        int top = S(9), h = S(18);
        HPEN pen = CreatePen(PS_SOLID, 1, RGB(216, 216, 216));
        HGDIOBJ op = SelectObject(mem, pen);
        MoveToEx(mem, x, top, nullptr);
        LineTo(mem, x, top + h);
        SelectObject(mem, op);
        DeleteObject(pen);
    };
    if (btnGrab_ && btnResume_) sep(btnGrab_, btnResume_);
    if (btnRemove_ && btnOpenFile_) sep(btnRemove_, btnOpenFile_);

    if (!statusText_.empty()) {
        SetBkMode(mem, TRANSPARENT);
        HGDIOBJ of = SelectObject(mem, smallFont_);
        SetTextColor(mem, kWinSub);
        RECT sr = statusRect_;
        DrawTextW(mem, statusText_.c_str(), -1, &sr,
                  DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
        SelectObject(mem, of);
    }

    }
    BitBlt(hdc, 0, 0, rc.right, rc.bottom, mem, 0, 0, SRCCOPY);
    SelectObject(mem, oldBmp);
    DeleteObject(bmp);
    DeleteDC(mem);
    EndPaint(hwnd_, &ps);
}

struct DetailsDlgData {
    App* app = nullptr;
    int key = 0;
    std::wstring text;
    HWND edit = nullptr;
    HFONT font = nullptr;
};

LRESULT CALLBACK App::DetailsDlgProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    auto* d = (DetailsDlgData*)GetWindowLongPtrW(h, GWLP_USERDATA);
    switch (msg) {
        case WM_NCCREATE: {
            auto* cs = (CREATESTRUCTW*)lp;
            SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)cs->lpCreateParams);
            return TRUE;
        }
        case WM_CREATE: {
            d = (DetailsDlgData*)GetWindowLongPtrW(h, GWLP_USERDATA);
            HINSTANCE inst = (HINSTANCE)GetWindowLongPtrW(h, GWLP_HINSTANCE);
            d->font = CreateFontW(-kDialogFontPx, 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                                  OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                                  DEFAULT_PITCH, L"Microsoft YaHei UI");
            HFONT f = d->font ? d->font : d->app->Font();
            auto mk = [&](const wchar_t* cls, const wchar_t* text, DWORD style, int x, int y,
                          int w, int hh, int id) {
                HWND c = CreateWindowExW(0, cls, text, WS_CHILD | WS_VISIBLE | style, S(x), S(y),
                                         S(w), S(hh), h, (HMENU)(INT_PTR)id, inst, nullptr);
                SendMessageW(c, WM_SETFONT, (WPARAM)f, TRUE);
                return c;
            };
            mk(L"STATIC", T(L"任务详情"), SS_LEFT, 16, 12, 200, 24, 0);
            d->edit = mk(L"EDIT", d->text.c_str(),
                         ES_MULTILINE | ES_READONLY | WS_VSCROLL | WS_BORDER, 16, 48, 500, 280, 0);
            HWND retry = mk(L"BUTTON", T(L"继续 / 重试"),
                            WS_TABSTOP | BS_OWNERDRAW, 16, 344, 110, 32, 2201);
            TrackDialogButton(retry);
            RowData r;
            d->app->GetRow(d->key, r);
            EnableWindow(retry, (d->key > 0 && (r.state == TS_PAUSED || r.state == TS_ERROR)) ||
                                    (d->key < 0 && (r.state == TS_CANCELLED || r.state == TS_ERROR)));
            TrackDialogButton(mk(L"BUTTON", T(L"打开文件"),
                                 WS_TABSTOP | BS_OWNERDRAW, 136, 344, 100, 32, 2202));
            TrackDialogButton(mk(L"BUTTON", T(L"复制地址"),
                                 WS_TABSTOP | BS_OWNERDRAW, 246, 344, 100, 32, 2203));
            TrackDialogButton(mk(L"BUTTON", T(L"关闭"),
                                 WS_TABSTOP | BS_DEFPUSHBUTTON | BS_OWNERDRAW, 420, 344, 96,
                                 32, IDOK));
            SetWindowTextW(h, T(L"任务详情"));
            SetTimer(h, 1, 500, nullptr);
            return 0;
        }
        case WM_CTLCOLORSTATIC:
            SetBkColor((HDC)wp, kWinBg);
            return (LRESULT)DialogBgBrush();
        case WM_DRAWITEM: {
            auto* dis = (DRAWITEMSTRUCT*)lp;
            DrawOwnerButton(dis, d->font, kDialogFontPx);
            return TRUE;
        }
        case WM_COMMAND: {
            int id = LOWORD(wp);
            if (id == IDOK || id == IDCANCEL) {
                CloseModalPopup(h);
                return 0;
            }
            if (!d) return 0;
            if (id == 2201) {
                if (d->key > 0) {
                    auto t = d->app->FindTask(d->key);
                    if (t) {
                        int st = t->state.load();
                        if (st == TS_PAUSED || st == TS_ERROR) {
                            t->state.store(TS_QUEUED);
                            d->app->PumpQueue();
                            d->app->RefreshList();
                            d->app->UpdateButtons();
                            d->app->UpdateStatus();
                            d->app->SaveTasks();
                        }
                    }
                } else if (d->key < 0 && d->app->apiHandle_) {
                    const ApiView* v = d->app->FindApiView(-d->key);
                    if (v && (v->snap.state == "cancelled" || v->snap.state == "error"))
                        d->app->apiHandle_->Resume(-d->key);
                }
                CloseModalPopup(h);
                return 0;
            }
            if (id == 2202) {
                RowData r;
                if (d->app->GetRow(d->key, r)) {
                    std::wstring p = r.output;
                    if (p.empty() || !fs::exists(fs::path(p)))
                        p = p.empty() ? d->app->cfg_.dir : fs::path(p).parent_path().wstring();
                    if (!p.empty()) ShellExecuteW(h, L"open", p.c_str(), nullptr, nullptr,
                                                  SW_SHOWNORMAL);
                }
                return 0;
            }
            if (id == 2203) {
                RowData r;
                if (d->app->GetRow(d->key, r)) SetClipboardText(h, r.url);
                return 0;
            }
            return 0;
        }
        case WM_TIMER:
            if (d) {
                std::wstring t = d->app->DetailsText(d->key);
                if (t.empty()) {
                    CloseModalPopup(h);
                    return 0;
                }
                SetWindowTextW(d->edit, t.c_str());
            }
            return 0;
        case WM_CLOSE:
            CloseModalPopup(h);
            return 0;
        case WM_DESTROY:
            KillTimer(h, 1);
            return 0;
    }
    return DefWindowProcW(h, msg, wp, lp);
}

std::wstring App::DetailsText(int key) {
    RowData r;
    if (!GetRow(key, r)) return L"";
    auto bytes = [](uint64_t n) { return util::U82W(util::FormatBytes(n)); };
    std::wostringstream w;
    if (r.grab) {
        auto t = FindTask(key);
        const tg::GrabOptions* g = t ? &t->grab : nullptr;
        w << T(L"类型： ") << T(L"站点抓取") << L"\r\n";
        w << T(L"地址： ") << r.url << L"\r\n";
        w << T(L"保存到： ") << r.output << L"\r\n";
        w << T(L"状态： ")
          << (r.stateText.empty() ? StateText(r.state) : r.stateText) << L"\r\n";
        w << T(L"文件： ") << r.done << L"/" << r.total << L"\r\n";
        if (r.speed > 1) w << T(L"速度： ") << util::U82W(util::FormatSpeed(r.speed)) << L"\r\n";
        if (g) {
            w << T(L"深度： ") << g->depth << L"\r\n";
            std::wstring types;
            for (const auto& e : g->accept) {
                if (!types.empty()) types += L",";
                types += util::U82W(e);
            }
            w << T(L"文件类型： ") << (types.empty() ? T(L"默认类型") : types) << L"\r\n";
            w << T(L"大小上限： ")
              << (g->maxSize ? bytes(g->maxSize) : std::wstring(T(L"不限制"))) << L"\r\n";
        }
        if (!r.message.empty()) w << T(L"错误/备注： ") << r.message << L"\r\n";
        return w.str();
    }
    w << T(L"地址： ") << r.url << L"\r\n";
    w << T(L"输出： ") << (r.output.empty() ? T(L"（运行中解析）") : r.output) << L"\r\n";
    w << T(L"状态： ") << StateText(r.state) << L"\r\n";
    w << T(L"大小： ") << bytes(r.total) << T(L"    已下载： ") << bytes(r.done);
    if (r.total) w << L"（" << (int)(100.0 * (double)r.done / (double)r.total) << L"%）";
    w << L"\r\n";
    if (r.speed > 1) {
        w << T(L"速度： ") << util::U82W(util::FormatSpeed(r.speed));
        if (r.state == TS_RUNNING && r.total > r.done)
            w << T(L"    剩余： ") << util::U82W(FormatEta((double)(r.total - r.done) / r.speed));
        w << L"\r\n";
    }
    w << T(L"连接数： ") << (r.threads ? std::to_wstring(r.threads) : T(L"（API 任务）")) << L"\r\n";
    w << T(L"分片： ") << (r.chunk ? util::U82W(util::FormatBytes(r.chunk)) : T(L"自动")) << L"\r\n";
    w << T(L"耗时： ") << util::U82W(util::FormatDuration(r.seconds)) << L"\r\n";
    w << L"SHA-256： " << (r.sha.empty() ? T(L"（完成后计算）") : r.sha) << L"\r\n";
    if (!r.message.empty()) w << T(L"错误/备注： ") << r.message << L"\r\n";
    if (r.state == TS_ERROR && !r.message.empty())
        w << T(L"建议： ") << ErrorHint(r.message) << L"\r\n";
    return w.str();
}

void App::ShowDetails(int key) {
    if (!key) return;
    std::wstring text = DetailsText(key);
    if (text.empty()) return;

    static bool registered = false;
    if (!registered) {
        WNDCLASSEXW wc{};
        wc.cbSize = sizeof(wc);
        wc.lpfnWndProc = DetailsDlgProc;
        wc.hInstance = hInst_;
        wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        wc.hbrBackground = CreateSolidBrush(kWinBg);
        wc.lpszClassName = L"LensingDetailsDlg";
        RegisterClassExW(&wc);
        registered = true;
    }
    DetailsDlgData d;
    d.app = this;
    d.key = key;
    d.text = text;
    RECT pr;
    GetWindowRect(hwnd_, &pr);
    int dw = S(548), dh = S(420);
    int x = pr.left + (pr.right - pr.left - dw) / 2;
    int y = pr.top + (pr.bottom - pr.top - dh) / 2;
    HWND dlg = CreateWindowExW(WS_EX_DLGMODALFRAME | WS_EX_CONTROLPARENT, L"LensingDetailsDlg",
                               T(L"任务详情"), WS_POPUP | WS_CAPTION | WS_SYSMENU, x, y, dw, dh,
                               hwnd_, nullptr, hInst_, &d);
    if (!dlg) return;
    ShowWindow(dlg, SW_SHOW);
    EnableWindow(hwnd_, FALSE);
    SetModal(true);
    MSG msg;
    while (IsWindow(dlg) && GetMessageW(&msg, nullptr, 0, 0) > 0) {
        if (ModalEscapePressed(msg)) {
            PostMessageW(dlg, WM_CLOSE, 0, 0);
            continue;
        }
        if (!IsDialogMessageW(dlg, &msg)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
    if (!IsWindowEnabled(hwnd_)) EnableWindow(hwnd_, TRUE);
    if (GetForegroundWindow() != hwnd_) SetForegroundWindow(hwnd_);
    SetModal(false);
}

void App::ShowContextMenu(int x, int y) {
    RowData r;
    if (!GetRow(SelectedKey(), r)) return;
    HMENU m = CreatePopupMenu();
    AppendMenuW(m, MF_STRING, CMD_CTX_OPEN, T(L"打开文件"));
    AppendMenuW(m, MF_STRING, CMD_CTX_DIR, T(L"打开所在目录"));
    AppendMenuW(m, MF_STRING, CMD_CTX_COPY, T(L"复制下载地址"));
    AppendMenuW(m, MF_STRING, CMD_CTX_DETAILS, T(L"任务详情"));
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
    const bool canRedl =
        !r.api && (r.state == TS_DONE || r.state == TS_ERROR || r.state == TS_PAUSED);
    AppendMenuW(m, MF_STRING | (canRedl ? 0 : MF_GRAYED), CMD_CTX_REDL, T(L"重新下载"));
    AppendMenuW(m, MF_STRING, CMD_CTX_DEL, T(L"删除任务"));
    AppendMenuW(m, MF_STRING, CMD_CTX_DELFILE, T(L"删除任务和文件"));
    int cmd = (int)TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, 0, hwnd_, nullptr);
    DestroyMenu(m);
    switch (cmd) {
        case CMD_CTX_OPEN: OpenSelected(false); break;
        case CMD_CTX_DIR: OpenSelected(true); break;
        case CMD_CTX_COPY: CopySelectedUrl(); break;
        case CMD_CTX_DETAILS: ShowDetails(SelectedKey()); break;
        case CMD_CTX_REDL: RedownloadSelected(); break;
        case CMD_CTX_DEL: RemoveSelected(false); break;
        case CMD_CTX_DELFILE: {
            if (MessageBoxW(hwnd_, T(L"同时删除已下载的文件和续传状态？"), L"Lensing",
                            MB_YESNO | MB_ICONWARNING) == IDYES)
                RemoveSelected(true);
            break;
        }
    }
}

// ---------------------------------------------------------------------------
// Message handler
// ---------------------------------------------------------------------------
LRESULT App::Handle(UINT msg, WPARAM wp, LPARAM lp) {
    switch (msg) {
        case WM_ERASEBKGND:
            return 1;
        case WM_PAINT:
            OnPaint();
            return 0;
        case WM_CTLCOLOREDIT: {
            HDC dc = (HDC)wp;
            SetTextColor(dc, kWinText);
            SetBkColor(dc, kWinCard);
            static HBRUSH editBg = CreateSolidBrush(kWinCard);
            return (LRESULT)editBg;
        }
        case WM_SIZE:
            Layout();
            return 0;
        case WM_DPICHANGED: {
            const int newDpi = HIWORD(wp);
            g_dpi = (cfg_.uiScale >= 75 && cfg_.uiScale <= 200)
                        ? MulDiv(96, cfg_.uiScale, 100)
                        : newDpi;
            if (g_dpi <= 0) g_dpi = newDpi > 0 ? newDpi : 96;
            RecreateFonts();
            if (!IsZoomed(hwnd_)) {
                RECT* pr = (RECT*)lp;
                SetWindowPos(hwnd_, nullptr, pr->left, pr->top, pr->right - pr->left,
                             pr->bottom - pr->top, SWP_NOZORDER | SWP_NOACTIVATE);
            }
            Layout();
            InvalidateRect(hwnd_, nullptr, TRUE);
            return 0;
        }
        case WM_GETMINMAXINFO: {
            auto* mm = (MINMAXINFO*)lp;
            mm->ptMinTrackSize.x = std::max(S(820), minWindowW_);
            mm->ptMinTrackSize.y = S(480);
            return 0;
        }
        case WM_COMMAND: {
            // While one of our modal popups is open the main window is
            // disabled; a queued second click must not open a nested dialog.
            if (modal_) return 0;
            int id = LOWORD(wp);
            switch (id) {
                case IDC_ADD: {
                    // Only prefill when the clipboard actually holds a link;
                    // copying code or prose should not fill the URL box.
                    std::wstring clip = TrimW(GetClipboardText(hwnd_));
                    ShowAddDialog(*this, IsDownloadUrlW(clip) ? clip : L"");
                    break;
                }
                case IDC_GRAB: {
                    ShowGrabDialog(*this);
                    break;
                }
                case IDC_RESUME: ResumeSelected(); break;
                case IDC_PAUSE: PauseSelected(); break;
                case IDC_REMOVE: RemoveSelected(false); break;
                case IDC_OPENFILE: OpenSelected(false); break;
                case IDC_OPENDIR: OpenSelected(true); break;
                case CMD_TASK_STARTALL: StartAll(); break;
                case CMD_TASK_PAUSEALL: PauseAll(); break;
                case CMD_TASK_CLEARDONE: ClearDone(); break;
                case CMD_CTX_DETAILS: ShowDetails(SelectedKey()); break;
                case IDC_SETTINGS: {
                    ShowSettingsDialog(*this);
                    break;
                }
                case CMD_EXIT:
                    exiting_ = true;
                    PostMessageW(hwnd_, WM_CLOSE, 0, 0);
                    break;
                case CMD_CHECK_UPDATE:
                    CheckUpdates(true);
                    break;
                case CMD_ABOUT: {
                    std::wstring text = T(L"Lensing 下载管理器\n版本 ") +
                                        util::U82W(tg::kVersion) +
                                        T(L"\n\n多连接分段下载 · 断点续传 · 浏览器接管") +
                                        T(L"\n平台：Windows 10/11 x64（win64）");
                    MessageBoxW(hwnd_, text.c_str(), T(L"关于 Lensing"), MB_OK | MB_ICONINFORMATION);
                    break;
                }
                default: break;
            }
            return 0;
        }
        case WM_NOTIFY: {
            auto* nm = (NMHDR*)lp;
            if (nm->hwndFrom == list_) {
                if (nm->code == LVN_ITEMCHANGED) UpdateButtons();
                else if (nm->code == NM_DBLCLK) OpenSelected(false);
            }
            return 0;
        }
        case WM_MEASUREITEM: {
            auto* mi = (MEASUREITEMSTRUCT*)lp;
            if (mi->CtlID == IDC_LIST) mi->itemHeight = S(52);
            return TRUE;
        }
        case WM_DRAWITEM: {
            auto* dis = (DRAWITEMSTRUCT*)lp;
            if (dis->CtlID == IDC_LIST) DrawTaskItem(dis);
            return TRUE;
        }
        case WM_CONTEXTMENU: {
            if ((HWND)wp == list_) {
                int x = GET_X_LPARAM(lp), y = GET_Y_LPARAM(lp);
                ShowContextMenu(x, y);
            }
            return 0;
        }
        case WM_TIMER: {
            if (wp == TIMER_UPDATE) {
                KillTimer(hwnd_, TIMER_UPDATE);
                CheckUpdates(false);
                return 0;
            }
            if (wp == TIMER_UI) {
                auto now = std::chrono::steady_clock::now();
                const double frameDt = uiPeriod_ / 1000.0;
                for (auto& t : tasks_) {
                    if (t->state.load() == TS_RUNNING) {
                        uint64_t d = t->isGrab ? t->grabBytes.load() : t->done.load();
                        if (t->lastTime.time_since_epoch().count() == 0) {
                            t->lastTime = now;
                            t->lastDone = d;
                        }
                        double dt = std::chrono::duration<double>(now - t->lastTime).count();
                        if (dt > 0.2) {
                            double inst = (double)(d - t->lastDone) / dt;
                            t->speed = t->speed <= 0.1 ? inst : 0.7 * t->speed + 0.3 * inst;
                            t->lastDone = d;
                            t->lastTime = now;
                        }
                    } else {
                        t->speed = 0;
                    }
                    // Ease the displayed progress toward the real value so the
                    // bar moves continuously instead of jumping per timer tick.
                    double target = (double)t->done.load();
                    if (t->displayDone < 0 || t->state.load() != TS_RUNNING) {
                        t->displayDone = target;
                    } else {
                        double k = 1.0 - std::exp(-frameDt / 0.10);
                        t->displayDone += (target - t->displayDone) * k;
                        if (std::fabs(target - t->displayDone) < t->total.load() * 0.0004)
                            t->displayDone = target;
                    }
                }
                PollApiTasks();
                bool anyRunning = false;
                for (auto& t : tasks_)
                    if (t->state.load() == TS_RUNNING) { anyRunning = true; break; }
                if (!anyRunning) {
                    for (auto& v : apiViews_)
                        if (v.snap.state == "running") { anyRunning = true; break; }
                }
                if (anyRunning) InvalidateRect(list_, nullptr, FALSE);
                int want = anyRunning ? 33 : 250;
                if (want != uiPeriod_) {
                    uiPeriod_ = want;
                    SetTimer(hwnd_, TIMER_UI, uiPeriod_, nullptr);
                }
                UpdateStatus();
            } else if (wp == TIMER_CLIP) {
                CheckClipboard();
            }
            return 0;
        }
        case WM_APP_TASK_FINISHED: {
            auto t = FindTask((int)wp);
            // The smoothing lag would otherwise leave the final paint at a
            // stale percentage (no timer repaint once nothing is running).
            if (t) t->displayDone = (double)t->done.load();
            PumpQueue();
            RefreshList();
            UpdateButtons();
            UpdateStatus();
            MaybeRunOnComplete();
            if (cfg_.notifyDone && t) {
                int st = t->state.load();
                if (st == TS_DONE || st == TS_ERROR) {
                    std::wstring name;
                    {
                        std::lock_guard<std::mutex> lk(t->mtx);
                        name = t->output.empty() ? t->name
                                                 : fs::path(t->output).filename().wstring();
                    }
                    if (st == TS_DONE) {
                        if (t->isGrab)
                            ShowToast(T(L"抓取完成"), name, false);
                        else
                            ShowDoneToast(name);
                    } else {
                        if (t->isGrab)
                            ShowToast(T(L"抓取失败"), name, true);
                        else
                            ShowFailToast(name);
                    }
                }
            }
            SaveTasks();
            return 0;
        }
        case WM_APP_UPDATE_READY: {
            std::unique_ptr<UpdateCheckMsg> m((UpdateCheckMsg*)lp);
            updateChecking_.store(false);
            updateStatus_.clear();
            UpdateStatus();
            if (!m) return 0;
            if (!m->info.ok) {
                if (m->manual)
                    MessageBoxW(hwnd_, util::U82W(m->info.error).c_str(), T(L"检查更新"),
                                MB_OK | MB_ICONERROR);
                else
                    GuiLog(util::U82W(m->info.error).c_str());
                return 0;
            }
            if (!m->info.available) {
                if (m->manual) {
                    std::wstring text = T(L"当前已是最新版本 v") + util::U82W(m->info.latestVersion);
                    MessageBoxW(hwnd_, text.c_str(), T(L"检查更新"), MB_OK | MB_ICONINFORMATION);
                }
                return 0;
            }
            std::wstring text =
                T(L"发现新版本 v") + util::U82W(m->info.latestVersion) + T(L"（当前 v") +
                util::U82W(tg::kVersion) + L"）\n\n" + util::U82W(m->info.releaseUrl) +
                T(L"\n\n是否现在下载并更新？更新会重启程序，扩展文件也会一起替换。");
            if (MessageBoxW(hwnd_, text.c_str(), T(L"发现 Lensing 更新"),
                            MB_YESNO | MB_ICONQUESTION) == IDYES) {
                StartUpdateDownload(m->info);
            }
            return 0;
        }
        case WM_APP_UPDATE_PROGRESS: {
            updateStatus_ = T(L"正在下载更新… ") + std::to_wstring((int)wp) + L"%";
            UpdateStatus();
            return 0;
        }
        case WM_APP_UPDATE_DONE: {
            std::unique_ptr<UpdateDoneMsg> m((UpdateDoneMsg*)lp);
            updateBusy_ = false;
            updateStatus_.clear();
            UpdateStatus();
            if (!m) return 0;
            if (!m->ok) {
                MessageBoxW(hwnd_, util::U82W(m->error).c_str(), T(L"更新失败"),
                            MB_OK | MB_ICONERROR);
                return 0;
            }
            pendingZip_ = m->zip;
            std::wstring readyMsg =
                std::wstring(T(L"更新已下载并通过 SHA256 校验。\n\n")) +
                T(L"程序将重启完成安装；扩展文件也会一起替换（商店版自动更新，") +
                T(L"开发者模式请在 edge://extensions 重新加载 Lensing）。");
            MessageBoxW(hwnd_, readyMsg.c_str(), T(L"更新就绪"),
                        MB_OK | MB_ICONINFORMATION);
            ApplyPendingUpdate();
            return 0;
        }
        case WM_APP_EXT_UPDATED:
            ShowExtensionUpdateNotice();
            return 0;
        case WM_APP_TRAY:
            if (lp == WM_LBUTTONDBLCLK) {
                ShowWindow(hwnd_, SW_SHOW);
                ShowWindow(hwnd_, SW_RESTORE);
                SetForegroundWindow(hwnd_);
            } else if (lp == WM_RBUTTONUP) {
                ShowTrayMenu();
            }
            return 0;
        case WM_SYSCOMMAND:
            if ((wp & 0xFFF0) == SC_MINIMIZE && cfg_.closeToTray) {
                ShowWindow(hwnd_, SW_HIDE);
                return 0;
            }
            break;
        case WM_CLOSE:
            if (cfg_.closeToTray && !exiting_) {
                ShowWindow(hwnd_, SW_HIDE);
                return 0;
            }
            if (!ConfirmExit()) return 0;
            DestroyWindow(hwnd_);
            return 0;
        case WM_DESTROY:
            KillTimer(hwnd_, TIMER_UI);
            KillTimer(hwnd_, TIMER_CLIP);
            RemoveTray();
            SaveTasks();
            RECT wr;
            GetWindowRect(hwnd_, &wr);
            cfg_.winX = wr.left;
            cfg_.winY = wr.top;
            cfg_.winW = wr.right - wr.left;
            cfg_.winH = wr.bottom - wr.top;
            SaveConfig(cfg_);
            if (font_) DeleteObject(font_);
            if (smallFont_) DeleteObject(smallFont_);
            if (listFont_) DeleteObject(listFont_);
            if (iconFont_) DeleteObject(iconFont_);
            for (HFONT f : retiredFonts_) DeleteObject(f);
            retiredFonts_.clear();
            PostQuitMessage(0);
            return 0;
        default: break;
    }
    return DefWindowProcW(hwnd_, msg, wp, lp);
}

// ---------------------------------------------------------------------------
// Add dialog
// ---------------------------------------------------------------------------
struct AddDlgData {
    App* app = nullptr;
    bool ok = false;
    std::wstring url, dir, referer;
    std::wstring mirrors;
    std::vector<std::wstring> mirrorList;
    int threads = 8;
    uint64_t chunk = 0;
    std::vector<tg::PostAction> defaults;  // global post= at dialog open
    std::vector<tg::PostAction> posts;     // selection for this task
    std::wstring remuxExt = L"mp4", transcodeExt = L"mp4";
    HWND hwnd = nullptr, eUrl = nullptr, eDir = nullptr, eRef = nullptr, eMirrors = nullptr;
    HWND cThreads = nullptr, cChunk = nullptr;
    HWND chkPost[5] = {};
    HFONT font = nullptr;
};

LRESULT CALLBACK AddDlgProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    auto* d = (AddDlgData*)GetWindowLongPtrW(h, GWLP_USERDATA);
    switch (msg) {
        case WM_NCCREATE: {
            auto* cs = (CREATESTRUCTW*)lp;
            SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)cs->lpCreateParams);
            return TRUE;
        }
        case WM_CREATE: {
            d->hwnd = h;
            SetWindowTextW(h, T(L"新建下载"));
            HINSTANCE inst = (HINSTANCE)GetWindowLongPtrW(h, GWLP_HINSTANCE);
            d->font = CreateFontW(-kDialogFontPx, 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                                  OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                                  DEFAULT_PITCH, L"Microsoft YaHei UI");
            auto label = [&](const wchar_t* text, int x, int y, int w, int hgt = 22) {
                HWND c = CreateWindowExW(0, L"STATIC", text, WS_CHILD | WS_VISIBLE, S(x), S(y),
                                         S(w), S(hgt), h, nullptr, inst, nullptr);
                SendMessageW(c, WM_SETFONT, (WPARAM)d->font, TRUE);
            };
            auto edit = [&](int id, int x, int y, int w, const std::wstring& val) {
                HWND c = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", val.c_str(),
                                         WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL,
                                         S(x), S(y), S(w), S(30), h, (HMENU)(INT_PTR)id, inst,
                                         nullptr);
                SendMessageW(c, WM_SETFONT, (WPARAM)d->font, TRUE);
                SetWindowSubclass(c, DialogEditReturnSubclass, 2, 0);
                return c;
            };
            label(T(L"下载地址"), 16, 16, 300);
            d->eUrl = edit(2001, 16, 40, 486, d->url);
            HWND paste = CreateWindowExW(0, L"BUTTON", T(L"粘贴"),
                                         WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                                         S(512), S(40), S(108), S(30), h, (HMENU)2002, inst, nullptr);
            SendMessageW(paste, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(paste);

            label(T(L"保存到"), 16, 82, 300);
            d->eDir = edit(2003, 16, 106, 486, d->dir);
            HWND browse = CreateWindowExW(0, L"BUTTON", T(L"浏览..."),
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                                          S(512), S(106), S(108), S(30), h, (HMENU)2004, inst,
                                          nullptr);
            SendMessageW(browse, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(browse);

            label(T(L"连接数"), 16, 148, 110);
            d->cThreads = CreateWindowExW(0, L"COMBOBOX", L"",
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
                                          S(16), S(172), S(120), S(200), h, (HMENU)2005, inst,
                                          nullptr);
            SendMessageW(d->cThreads, WM_SETFONT, (WPARAM)d->font, TRUE);
            const wchar_t* threads[] = {L"1", L"2", L"4", L"8", L"16", L"32"};
            for (auto* s : threads) SendMessageW(d->cThreads, CB_ADDSTRING, 0, (LPARAM)s);
            int sel = 3;
            for (int i = 0; i < 6; ++i)
                if (_wtoi(threads[i]) == d->app->Cfg().threads) sel = i;
            SendMessageW(d->cThreads, CB_SETCURSEL, sel, 0);

            label(T(L"分片"), 156, 148, 110);
            d->cChunk = CreateWindowExW(0, L"COMBOBOX", L"",
                                        WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
                                        S(156), S(172), S(150), S(200), h, (HMENU)2006, inst,
                                        nullptr);
            SendMessageW(d->cChunk, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->cChunk, CB_ADDSTRING, 0, (LPARAM)T(T(L"自动")));
            const wchar_t* chunks[] = {L"256 KiB", L"512 KiB", L"1 MiB", L"2 MiB",
                                       L"4 MiB"};
            for (auto* s : chunks) SendMessageW(d->cChunk, CB_ADDSTRING, 0, (LPARAM)s);
            SendMessageW(d->cChunk, CB_SETCURSEL, 0, 0);

            label(T(L"Referer（可选）"), 322, 148, 160);
            d->eRef = edit(2007, 322, 172, 278, d->referer);

            label(T(L"镜像（可选，逗号分隔）"), 16, 210, 300);
            d->eMirrors = edit(2008, 16, 234, 604, d->mirrors);
            SendMessageW(d->eMirrors, EM_SETCUEBANNER, TRUE,
                         (LPARAM)L"https://mirror.example.com/file.zip");

            // Per-task post-processing: prefilled from the global setting, but
            // exactly the boxes ticked here apply to this task.
            label(T(L"下载后处理"), 16, 272, 220);
            auto defaultOn = [&](tg::PostKind k) {
                for (auto& a : d->defaults)
                    if (a.kind == k) return true;
                return false;
            };
            struct PostChk {
                int id;
                tg::PostKind kind;
                const wchar_t* text;
            };
            const PostChk pcs[] = {
                {2010, tg::PostKind::ExtractAudio, T(L"提取音频")},
                {2011, tg::PostKind::Remux, T(L"无损封装")},
                {2012, tg::PostKind::Transcode, T(L"转码")},
                {2013, tg::PostKind::Archive, T(L"归档")},
                {2014, tg::PostKind::Scan, T(L"扫描")},
            };
            // Two rows: media actions on the first, file actions on the second.
            // Long German/Russian labels still fit at 100% scaling.
            int chkX = S(16), chkY = S(296);
            for (const auto& pc : pcs) {
                int textW = d2d::MeasureText(pc.text, kDialogFontPx, false);
                if (textW <= 0) textW = (int)wcslen(pc.text) * kDialogFontPx;
                int chkW = textW + S(30);
                HWND chk = CreateWindowExW(0, L"BUTTON", pc.text,
                                           WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
                                           chkX, chkY, chkW, S(26), h, (HMENU)(INT_PTR)pc.id,
                                           inst, nullptr);
                SendMessageW(chk, WM_SETFONT, (WPARAM)d->font, TRUE);
                if (defaultOn(pc.kind)) SendMessageW(chk, BM_SETCHECK, BST_CHECKED, 0);
                d->chkPost[(int)pc.kind] = chk;
                chkX += chkW + S(14);
                if (pc.kind == tg::PostKind::Transcode) {
                    chkX = S(16);
                    chkY += S(30);
                }
            }

            HWND ok = CreateWindowExW(0, L"BUTTON", T(L"确定"),
                                      WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON |
                                          BS_OWNERDRAW,
                                      S(430), S(380), S(90), S(32), h, (HMENU)IDOK, inst, nullptr);
            SendMessageW(ok, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(ok);
            HWND cancel = CreateWindowExW(0, L"BUTTON", T(L"取消"),
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                                          S(530), S(380), S(90), S(32), h, (HMENU)IDCANCEL, inst,
                                          nullptr);
            SendMessageW(cancel, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(cancel);

            SetFocus(d->eUrl);
            SendMessageW(d->eUrl, EM_SETSEL, 0, -1);
            return 0;
        }
        case WM_CTLCOLORSTATIC:
        case WM_CTLCOLORBTN:
            SetBkColor((HDC)wp, kWinBg);
            return (LRESULT)DialogBgBrush();
        case WM_DRAWITEM: {
            auto* dis = (DRAWITEMSTRUCT*)lp;
            DrawOwnerButton(dis, d->font, kDialogFontPx);
            return TRUE;
        }
        case WM_COMMAND: {
            int id = LOWORD(wp);
            if (id == IDOK) {
                wchar_t buf[2048] = {0};
                HWND eUrl = GetDlgItem(h, 2001);
                HWND eDir = GetDlgItem(h, 2003);
                HWND eRef = GetDlgItem(h, 2007);
                GetWindowTextW(eUrl, buf, 2048);
                std::wstring url = TrimW(buf);
                if (!IsDownloadUrlW(url)) {
                    MessageBoxW(h, T(L"请输入以 http(s):// 或 ftp(s):// 开头的地址。"), T(L"新建下载"),
                                MB_OK | MB_ICONWARNING);
                    SetFocus(eUrl);
                    return 0;
                }
                GetWindowTextW(eDir, buf, 2048);
                std::wstring dir = TrimW(buf);
                if (!fs::exists(fs::path(dir))) {
                    MessageBoxW(h, T(L"保存目录不存在。"), T(L"新建下载"), MB_OK | MB_ICONWARNING);
                    return 0;
                }
                GetWindowTextW(eRef, buf, 2048);
                d->url = url;
                d->dir = dir;
                d->referer = TrimW(buf);
                GetWindowTextW(d->eMirrors, buf, 2048);
                d->mirrors = TrimW(buf);
                d->mirrorList = ParseMirrorList(d->mirrors);
                int ti = (int)SendMessageW(d->cThreads, CB_GETCURSEL, 0, 0);
                const int tvals[] = {1, 2, 4, 8, 16, 32};
                d->threads = (ti >= 0 && ti < 6) ? tvals[ti] : d->app->Cfg().threads;
                int ci = (int)SendMessageW(d->cChunk, CB_GETCURSEL, 0, 0);
                const uint64_t cvals[] = {0, 256 * 1024, 512 * 1024, 1024 * 1024,
                                          2 * 1024 * 1024, 4 * 1024 * 1024};
                d->chunk = (ci >= 0 && ci < 6) ? cvals[ci] : 0;
                d->posts.clear();
                auto ticked = [&](tg::PostKind k) {
                    return SendMessageW(d->chkPost[(int)k], BM_GETCHECK, 0, 0) == BST_CHECKED;
                };
                auto addPost = [&](tg::PostKind k, const std::wstring& arg = L"") {
                    tg::PostAction a;
                    a.kind = k;
                    a.arg = util::W2U8(arg);
                    d->posts.push_back(a);
                };
                if (ticked(tg::PostKind::ExtractAudio)) addPost(tg::PostKind::ExtractAudio);
                if (ticked(tg::PostKind::Remux)) addPost(tg::PostKind::Remux, d->remuxExt);
                if (ticked(tg::PostKind::Transcode))
                    addPost(tg::PostKind::Transcode, d->transcodeExt);
                if (ticked(tg::PostKind::Archive)) addPost(tg::PostKind::Archive);
                if (ticked(tg::PostKind::Scan)) addPost(tg::PostKind::Scan);
                d->ok = true;
                CloseModalPopup(h);
                return 0;
            }
            if (id == IDCANCEL) {
                CloseModalPopup(h);
                return 0;
            }
            if (id == 2002) {
                SetWindowTextW(d->eUrl, TrimW(GetClipboardText(h)).c_str());
                return 0;
            }
            if (id == 2004) {
                BROWSEINFOW bi{};
                bi.hwndOwner = h;
                bi.lpszTitle = T(L"选择保存目录");
                bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE;
                LPITEMIDLIST pidl = SHBrowseForFolderW(&bi);
                if (pidl) {
                    wchar_t path[MAX_PATH];
                    if (SHGetPathFromIDListW(pidl, path)) SetWindowTextW(d->eDir, path);
                    CoTaskMemFree(pidl);
                }
                return 0;
            }
            break;
        }
        case WM_CLOSE:
            CloseModalPopup(h);
            return 0;
        case WM_DESTROY:
            if (d->font) DeleteObject(d->font);
            return 0;
        default: break;
    }
    return DefWindowProcW(h, msg, wp, lp);
}

bool ShowAddDialog(App& app, const std::wstring& prefill) {
    static bool registered = false;
    if (!registered) {
        WNDCLASSEXW wc{};
        wc.cbSize = sizeof(wc);
        wc.lpfnWndProc = AddDlgProc;
        wc.hInstance = app.HInst();
        wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        wc.hbrBackground = CreateSolidBrush(kWinBg);
        wc.lpszClassName = L"LensingAddDlg";
        RegisterClassExW(&wc);
        registered = true;
    }
    AddDlgData d;
    d.app = &app;
    d.url = prefill;
    d.dir = app.Cfg().dir;
    d.threads = app.Cfg().threads;
    d.defaults = ParsePostList(app.Cfg().post);
    for (auto& a : d.defaults) {
        if (a.kind == tg::PostKind::Remux && !a.arg.empty()) d.remuxExt = util::U82W(a.arg);
        if (a.kind == tg::PostKind::Transcode && !a.arg.empty())
            d.transcodeExt = util::U82W(a.arg);
    }
    RECT pr;
    GetWindowRect(app.Hwnd(), &pr);
    int w = S(640), h = S(452);
    int x = pr.left + (pr.right - pr.left - w) / 2;
    int y = pr.top + (pr.bottom - pr.top - h) / 2;
    HWND dlg = CreateWindowExW(WS_EX_DLGMODALFRAME | WS_EX_CONTROLPARENT, L"LensingAddDlg",
                               T(L"新建下载"), WS_POPUP | WS_CAPTION | WS_SYSMENU, x, y, w, h,
                               app.Hwnd(), nullptr, app.HInst(), &d);
    if (!dlg) return false;
    ShowWindow(dlg, SW_SHOW);
    EnableWindow(app.Hwnd(), FALSE);
    app.SetModal(true);
    MSG msg;
    while (IsWindow(dlg) && GetMessageW(&msg, nullptr, 0, 0) > 0) {
        if (ModalEscapePressed(msg)) {
            PostMessageW(dlg, WM_CLOSE, 0, 0);
            continue;
        }
        if (!IsDialogMessageW(dlg, &msg)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
    if (!IsWindowEnabled(app.Hwnd())) EnableWindow(app.Hwnd(), TRUE);
    if (GetForegroundWindow() != app.Hwnd()) SetForegroundWindow(app.Hwnd());
    app.SetModal(false);
    if (d.ok)
        app.AddTasksFromText(d.url, d.dir, d.threads, d.chunk, d.referer, &d.posts,
                             d.mirrorList);
    return d.ok;
}

// ---------------------------------------------------------------------------
// Site grab dialog
// ---------------------------------------------------------------------------
struct GrabDlgData {
    App* app = nullptr;
    bool ok = false;
    tg::GrabOptions options;
    std::wstring url, dir, accept, maxSize;
    int depth = 1;
    bool sameHost = true;
    HWND hwnd = nullptr, eUrl = nullptr, eDir = nullptr, eAccept = nullptr, eMax = nullptr;
    HWND cDepth = nullptr, chkSame = nullptr;
    HFONT font = nullptr;
};

LRESULT CALLBACK GrabDlgProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    auto* d = (GrabDlgData*)GetWindowLongPtrW(h, GWLP_USERDATA);
    switch (msg) {
        case WM_NCCREATE: {
            auto* cs = (CREATESTRUCTW*)lp;
            SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)cs->lpCreateParams);
            return TRUE;
        }
        case WM_CREATE: {
            d->hwnd = h;
            SetWindowTextW(h, T(L"站点抓取"));
            HINSTANCE inst = (HINSTANCE)GetWindowLongPtrW(h, GWLP_HINSTANCE);
            d->font = CreateFontW(-kDialogFontPx, 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                                  OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                                  DEFAULT_PITCH, L"Microsoft YaHei UI");
            auto label = [&](const wchar_t* text, int x, int y, int w, int hgt = 22) {
                HWND c = CreateWindowExW(0, L"STATIC", text, WS_CHILD | WS_VISIBLE, S(x), S(y),
                                         S(w), S(hgt), h, nullptr, inst, nullptr);
                SendMessageW(c, WM_SETFONT, (WPARAM)d->font, TRUE);
            };
            auto edit = [&](int id, int x, int y, int w, const std::wstring& val) {
                HWND c = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", val.c_str(),
                                         WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL,
                                         S(x), S(y), S(w), S(30), h, (HMENU)(INT_PTR)id, inst,
                                         nullptr);
                SendMessageW(c, WM_SETFONT, (WPARAM)d->font, TRUE);
                SetWindowSubclass(c, DialogEditReturnSubclass, 2, 0);
                return c;
            };
            label(T(L"起始网址"), 16, 16, 300);
            d->eUrl = edit(2401, 16, 40, 486, d->url);
            SendMessageW(d->eUrl, EM_SETCUEBANNER, TRUE, (LPARAM)L"https://example.com/");
            HWND paste = CreateWindowExW(0, L"BUTTON", T(L"粘贴"),
                                         WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                                         S(512), S(40), S(108), S(30), h, (HMENU)2402, inst, nullptr);
            SendMessageW(paste, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(paste);

            label(T(L"保存到"), 16, 82, 300);
            d->eDir = edit(2403, 16, 106, 486, d->dir);
            HWND browse = CreateWindowExW(0, L"BUTTON", T(L"浏览..."),
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                                          S(512), S(106), S(108), S(30), h, (HMENU)2404, inst,
                                          nullptr);
            SendMessageW(browse, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(browse);

            label(T(L"深度"), 16, 148, 110);
            d->cDepth = CreateWindowExW(0, L"COMBOBOX", L"",
                                        WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
                                        S(16), S(172), S(120), S(200), h, (HMENU)2405, inst,
                                        nullptr);
            SendMessageW(d->cDepth, WM_SETFONT, (WPARAM)d->font, TRUE);
            const wchar_t* depths[] = {L"0", L"1", L"2", L"3", L"5"};
            for (auto* s : depths) SendMessageW(d->cDepth, CB_ADDSTRING, 0, (LPARAM)s);
            SendMessageW(d->cDepth, CB_SETCURSEL, 1, 0);

            label(T(L"大小上限"), 156, 148, 130);
            d->eMax = edit(2406, 156, 172, 120, d->maxSize);
            SendMessageW(d->eMax, EM_SETCUEBANNER, TRUE, (LPARAM)L"50M");

            int sameW = d2d::MeasureText(T(L"仅限同站"), kDialogFontPx, false);
            if (sameW <= 0) sameW = 68;
            d->chkSame = CreateWindowExW(0, L"BUTTON", T(L"仅限同站"),
                                         WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
                                         S(300), S(174), sameW + S(30), S(26), h,
                                         (HMENU)2407, inst, nullptr);
            SendMessageW(d->chkSame, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->chkSame, BM_SETCHECK, BST_CHECKED, 0);

            label(T(L"文件类型"), 16, 210, 200);
            d->eAccept = edit(2408, 16, 234, 604, d->accept);
            SendMessageW(d->eAccept, EM_SETCUEBANNER, TRUE,
                         (LPARAM)T(L"pdf,docx,zip 或 *（留空=默认）"));

            HWND ok = CreateWindowExW(0, L"BUTTON", T(L"开始抓取"),
                                      WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON |
                                          BS_OWNERDRAW,
                                      S(430), S(318), S(90), S(32), h, (HMENU)IDOK, inst, nullptr);
            SendMessageW(ok, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(ok);
            HWND cancel = CreateWindowExW(0, L"BUTTON", T(L"取消"),
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                                          S(530), S(318), S(90), S(32), h, (HMENU)IDCANCEL, inst,
                                          nullptr);
            SendMessageW(cancel, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(cancel);

            SetFocus(d->eUrl);
            SendMessageW(d->eUrl, EM_SETSEL, 0, -1);
            return 0;
        }
        case WM_CTLCOLORSTATIC:
        case WM_CTLCOLORBTN:
            SetBkColor((HDC)wp, kWinBg);
            return (LRESULT)DialogBgBrush();
        case WM_DRAWITEM: {
            auto* dis = (DRAWITEMSTRUCT*)lp;
            DrawOwnerButton(dis, d->font, kDialogFontPx);
            return TRUE;
        }
        case WM_COMMAND: {
            int id = LOWORD(wp);
            if (id == IDOK) {
                wchar_t buf[2048] = {0};
                GetWindowTextW(d->eUrl, buf, 2048);
                std::wstring url = TrimW(buf);
                if (!IsHttpUrlW(url)) {
                    MessageBoxW(h, T(L"请输入以 http:// 或 https:// 开头的地址。"), T(L"站点抓取"),
                                MB_OK | MB_ICONWARNING);
                    SetFocus(d->eUrl);
                    return 0;
                }
                GetWindowTextW(d->eDir, buf, 2048);
                std::wstring dir = TrimW(buf);
                if (!fs::exists(fs::path(dir))) {
                    MessageBoxW(h, T(L"保存目录不存在。"), T(L"站点抓取"), MB_OK | MB_ICONWARNING);
                    return 0;
                }
                GetWindowTextW(d->eMax, buf, 2048);
                std::wstring maxText = TrimW(buf);
                if (!maxText.empty()) {
                    wchar_t* end = nullptr;
                    wcstoull(maxText.c_str(), &end, 10);
                    std::wstring unit = end ? std::wstring(end) : L"";
                    for (auto& c : unit) c = (wchar_t)towlower(c);
                    const bool unitOk = unit.empty() || unit == L"k" || unit == L"kb" ||
                                        unit == L"kib" || unit == L"m" || unit == L"mb" ||
                                        unit == L"mib" || unit == L"g" || unit == L"gb" ||
                                        unit == L"gib";
                    if (end == maxText.c_str() || !unitOk) {
                        MessageBoxW(h, T(L"大小上限格式：例如 50M、2G（留空 = 不限）。"),
                                    T(L"站点抓取"), MB_OK | MB_ICONWARNING);
                        SetFocus(d->eMax);
                        return 0;
                    }
                }
                GetWindowTextW(d->eAccept, buf, 2048);
                d->accept = TrimW(buf);
                int di = (int)SendMessageW(d->cDepth, CB_GETCURSEL, 0, 0);
                const int dvals[] = {0, 1, 2, 3, 5};
                d->depth = (di >= 0 && di < 5) ? dvals[di] : 1;
                d->sameHost = SendMessageW(d->chkSame, BM_GETCHECK, 0, 0) == BST_CHECKED;
                d->url = url;
                d->dir = dir;
                d->maxSize = maxText;
                d->options.url = util::W2U8(url);
                d->options.dir = dir;
                d->options.depth = d->depth;
                d->options.maxPages = 100;
                d->options.maxFiles = 200;
                d->options.threads = d->app->Cfg().threads;
                d->options.retries = 5;
                d->options.limitBps = (uint64_t)d->app->Cfg().limitKiB * 1024;
                d->options.maxSize = tg::ParseSizeText(maxText);
                d->options.anyHost = !d->sameHost;
                d->options.quiet = true;
                d->options.proxy = d->app->Cfg().proxy;
                d->options.accept = tg::ParseExtList(d->accept);
                d->ok = true;
                CloseModalPopup(h);
                return 0;
            }
            if (id == IDCANCEL) {
                CloseModalPopup(h);
                return 0;
            }
            if (id == 2402) {
                SetWindowTextW(d->eUrl, TrimW(GetClipboardText(h)).c_str());
                return 0;
            }
            if (id == 2404) {
                BROWSEINFOW bi{};
                bi.hwndOwner = h;
                bi.lpszTitle = T(L"选择保存目录");
                bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE;
                LPITEMIDLIST pidl = SHBrowseForFolderW(&bi);
                if (pidl) {
                    wchar_t path[MAX_PATH];
                    if (SHGetPathFromIDListW(pidl, path)) SetWindowTextW(d->eDir, path);
                    CoTaskMemFree(pidl);
                }
                return 0;
            }
            break;
        }
        case WM_CLOSE:
            CloseModalPopup(h);
            return 0;
        case WM_DESTROY:
            if (d->font) DeleteObject(d->font);
            return 0;
        default: break;
    }
    return DefWindowProcW(h, msg, wp, lp);
}

bool ShowGrabDialog(App& app) {
    static bool registered = false;
    if (!registered) {
        WNDCLASSEXW wc{};
        wc.cbSize = sizeof(wc);
        wc.lpfnWndProc = GrabDlgProc;
        wc.hInstance = app.HInst();
        wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        wc.hbrBackground = CreateSolidBrush(kWinBg);
        wc.lpszClassName = L"LensingGrabDlg";
        RegisterClassExW(&wc);
        registered = true;
    }
    GrabDlgData d;
    d.app = &app;
    d.dir = app.Cfg().dir;
    std::wstring clip = TrimW(GetClipboardText(app.Hwnd()));
    if (IsHttpUrlW(clip) && clip.size() < 2048) d.url = clip;
    RECT pr;
    GetWindowRect(app.Hwnd(), &pr);
    int w = S(640), h = S(396);
    int x = pr.left + (pr.right - pr.left - w) / 2;
    int y = pr.top + (pr.bottom - pr.top - h) / 2;
    HWND dlg = CreateWindowExW(WS_EX_DLGMODALFRAME | WS_EX_CONTROLPARENT, L"LensingGrabDlg",
                               T(L"站点抓取"), WS_POPUP | WS_CAPTION | WS_SYSMENU, x, y, w, h,
                               app.Hwnd(), nullptr, app.HInst(), &d);
    if (!dlg) return false;
    ShowWindow(dlg, SW_SHOW);
    EnableWindow(app.Hwnd(), FALSE);
    app.SetModal(true);
    MSG msg;
    while (IsWindow(dlg) && GetMessageW(&msg, nullptr, 0, 0) > 0) {
        if (ModalEscapePressed(msg)) {
            PostMessageW(dlg, WM_CLOSE, 0, 0);
            continue;
        }
        if (!IsDialogMessageW(dlg, &msg)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
    if (!IsWindowEnabled(app.Hwnd())) EnableWindow(app.Hwnd(), TRUE);
    if (GetForegroundWindow() != app.Hwnd()) SetForegroundWindow(app.Hwnd());
    app.SetModal(false);
    if (d.ok) app.AddGrabTask(d.options);
    return d.ok;
}

// ---------------------------------------------------------------------------
// Settings dialog
// ---------------------------------------------------------------------------
struct SettingsDlgData {
    App* app = nullptr;
    bool ok = false;
    Config cfg;
    HWND hwnd = nullptr, eDir = nullptr, ePort = nullptr;
    HWND cThreads = nullptr, cMax = nullptr, chkApi = nullptr, chkClip = nullptr, chkTray = nullptr;
    HWND chkNotify = nullptr;
    HWND eProxy = nullptr, eLimit = nullptr, eToken = nullptr;
    HWND cOnComplete = nullptr, eOnComplete = nullptr;
    HWND cLang = nullptr, cScale = nullptr, ePost = nullptr;
    HFONT font = nullptr;
};

LRESULT CALLBACK SettingsDlgProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    auto* d = (SettingsDlgData*)GetWindowLongPtrW(h, GWLP_USERDATA);
    switch (msg) {
        case WM_NCCREATE: {
            auto* cs = (CREATESTRUCTW*)lp;
            SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)cs->lpCreateParams);
            return TRUE;
        }
        case WM_CREATE: {
            d->hwnd = h;
            SetWindowTextW(h, T(L"设置"));
            HINSTANCE inst = (HINSTANCE)GetWindowLongPtrW(h, GWLP_HINSTANCE);
            d->font = CreateFontW(-kDialogFontPx, 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                                  OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                                  DEFAULT_PITCH, L"Microsoft YaHei UI");
            auto label = [&](const wchar_t* text, int x, int y, int w, int hgt = 22) {
                HWND c = CreateWindowExW(0, L"STATIC", text, WS_CHILD | WS_VISIBLE, S(x), S(y),
                                         S(w), S(hgt), h, nullptr, inst, nullptr);
                SendMessageW(c, WM_SETFONT, (WPARAM)d->font, TRUE);
            };
            auto edit = [&](int id, int x, int y, int w, const std::wstring& val) {
                HWND c = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", val.c_str(),
                                         WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL,
                                         S(x), S(y), S(w), S(30), h, (HMENU)(INT_PTR)id, inst,
                                         nullptr);
                SendMessageW(c, WM_SETFONT, (WPARAM)d->font, TRUE);
                SetWindowSubclass(c, DialogEditReturnSubclass, 2, 0);
                return c;
            };
            label(T(L"默认下载目录"), 16, 16, 600);
            d->eDir = edit(2101, 16, 40, 470, d->cfg.dir);
            HWND browse = CreateWindowExW(0, L"BUTTON", T(L"浏览..."),
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                                          S(496), S(40), S(125), S(30), h, (HMENU)2102, inst,
                                          nullptr);
            SendMessageW(browse, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(browse);

            label(T(L"默认连接数"), 16, 86, 230);
            d->cThreads = CreateWindowExW(0, L"COMBOBOX", L"",
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
                                          S(16), S(110), S(150), S(200), h, (HMENU)2103, inst,
                                          nullptr);
            SendMessageW(d->cThreads, WM_SETFONT, (WPARAM)d->font, TRUE);
            const wchar_t* threads[] = {L"1", L"2", L"4", L"8", L"16", L"32"};
            for (auto* s : threads) SendMessageW(d->cThreads, CB_ADDSTRING, 0, (LPARAM)s);
            int ti = 3;
            for (int i = 0; i < 6; ++i)
                if (_wtoi(threads[i]) == d->cfg.threads) ti = i;
            SendMessageW(d->cThreads, CB_SETCURSEL, ti, 0);

            label(T(L"同时下载任务数"), 260, 86, 220);
            d->cMax = CreateWindowExW(0, L"COMBOBOX", L"",
                                      WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
                                      S(260), S(110), S(160), S(260), h, (HMENU)2104, inst,
                                      nullptr);
            SendMessageW(d->cMax, WM_SETFONT, (WPARAM)d->font, TRUE);
            for (int i = 1; i <= 10; ++i) {
                wchar_t s[8];
                swprintf(s, 8, L"%d", i);
                SendMessageW(d->cMax, CB_ADDSTRING, 0, (LPARAM)s);
            }
            SendMessageW(d->cMax, CB_ADDSTRING, 0, (LPARAM)T(L"不限制"));
            int maxSel = d->cfg.maxConcurrent <= 0 ? 10 : std::min(9, d->cfg.maxConcurrent - 1);
            SendMessageW(d->cMax, CB_SETCURSEL, maxSel, 0);

            d->chkApi = CreateWindowExW(0, L"BUTTON", T(L"启用本地 API（浏览器扩展）"),
                                        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
                                        S(16), S(156), S(430), S(24), h, (HMENU)2105, inst,
                                        nullptr);
            SendMessageW(d->chkApi, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->chkApi, BM_SETCHECK, d->cfg.apiEnabled ? BST_CHECKED : BST_UNCHECKED, 0);
            label(T(L"端口"), 455, 156, 55);
            d->ePort = edit(2106, 510, 152, 100,
                            std::to_wstring(d->cfg.port));

            d->chkClip = CreateWindowExW(0, L"BUTTON", T(L"监视剪贴板中的下载链接"),
                                         WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
                                         S(16), S(194), S(560), S(24), h, (HMENU)2107, inst,
                                         nullptr);
            SendMessageW(d->chkClip, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->chkClip, BM_SETCHECK, d->cfg.clipboardWatch ? BST_CHECKED : BST_UNCHECKED,
                         0);

            d->chkTray = CreateWindowExW(0, L"BUTTON", T(L"关闭窗口时最小化到托盘"),
                                         WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
                                         S(16), S(232), S(560), S(24), h, (HMENU)2108, inst,
                                         nullptr);
            SendMessageW(d->chkTray, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->chkTray, BM_SETCHECK, d->cfg.closeToTray ? BST_CHECKED : BST_UNCHECKED,
                         0);

            d->chkNotify = CreateWindowExW(0, L"BUTTON", T(L"任务完成后弹出通知"),
                                           WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
                                           S(16), S(270), S(560), S(24), h, (HMENU)2109, inst,
                                           nullptr);
            SendMessageW(d->chkNotify, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->chkNotify, BM_SETCHECK, d->cfg.notifyDone ? BST_CHECKED : BST_UNCHECKED,
                         0);

            label(T(L"代理"), 16, 312, 60);
            d->eProxy = edit(2110, 80, 308, 530, d->cfg.proxy);
            SendMessageW(d->eProxy, EM_SETCUEBANNER, TRUE,
                         (LPARAM)L"host:port 或 socks5://host:port");

            label(T(L"限速"), 16, 350, 70);
            d->eLimit = edit(2111, 90, 346, 80, std::to_wstring(d->cfg.limitKiB));
            label(T(L"KiB/s（0=不限，所有连接共用）"), 180, 350, 440);

            label(T(L"API 令牌"), 16, 388, 90);
            d->eToken = edit(2112, 110, 384, 260, util::U82W(d->cfg.apiToken));
            label(T(L"扩展/脚本填相同值；留空=不校验"), 380, 388, 240);

            label(T(L"全部完成后"), 16, 428, 110);
            d->cOnComplete = CreateWindowExW(0, L"COMBOBOX", L"",
                                             WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
                                             S(130), S(424), S(180), S(200), h, (HMENU)2113, inst,
                                             nullptr);
            SendMessageW(d->cOnComplete, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->cOnComplete, CB_ADDSTRING, 0, (LPARAM)T(T(L"不执行")));
            SendMessageW(d->cOnComplete, CB_ADDSTRING, 0, (LPARAM)T(T(L"关机")));
            SendMessageW(d->cOnComplete, CB_ADDSTRING, 0, (LPARAM)T(T(L"睡眠")));
            SendMessageW(d->cOnComplete, CB_ADDSTRING, 0, (LPARAM)T(T(L"运行命令")));
            {
                int sel = 0;
                std::wstring runCmd;
                if (d->cfg.onComplete == L"shutdown") {
                    sel = 1;
                } else if (d->cfg.onComplete == L"sleep") {
                    sel = 2;
                } else if (d->cfg.onComplete.rfind(L"run:", 0) == 0) {
                    sel = 3;
                    runCmd = d->cfg.onComplete.substr(4);
                }
                SendMessageW(d->cOnComplete, CB_SETCURSEL, sel, 0);
                d->eOnComplete = edit(2114, 280, 424, 340, runCmd);
            }

            label(T(L"留空用系统代理；端口/代理改动需重启"), 16, 462,
                  600);

            label(T(L"下载后处理"), 16, 500, 110);
            d->ePost = edit(2117, 130, 496, 490, d->cfg.post);
            SendMessageW(d->ePost, 0x1501 /*EM_SETCUEBANNER*/, TRUE,
                         (LPARAM)L"extract-audio, remux:mkv, archive, scan");

            label(T(L"界面语言"), 16, 540, 160);
            d->cLang = CreateWindowExW(0, L"COMBOBOX", L"",
                                       WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
                                       S(180), S(536), S(220), S(400), h, (HMENU)2115, inst,
                                       nullptr);
            SendMessageW(d->cLang, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->cLang, CB_ADDSTRING, 0, (LPARAM)T(L"跟随系统"));
            for (int l = (int)i18n::Lang::ZhCN; l < (int)i18n::Lang::Count; ++l)
                SendMessageW(d->cLang, CB_ADDSTRING, 0,
                             (LPARAM)i18n::NativeName((i18n::Lang)l));
            {
                int sel = 0;
                if (d->cfg.lang != L"auto")
                    sel = (int)i18n::Resolve(d->cfg.lang);
                SendMessageW(d->cLang, CB_SETCURSEL, sel, 0);
            }

            label(T(L"界面缩放"), 420, 540, 100);
            d->cScale = CreateWindowExW(0, L"COMBOBOX", L"",
                                        WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
                                        S(520), S(536), S(100), S(300), h, (HMENU)2116, inst,
                                        nullptr);
            SendMessageW(d->cScale, WM_SETFONT, (WPARAM)d->font, TRUE);
            SendMessageW(d->cScale, CB_ADDSTRING, 0, (LPARAM)T(L"跟随系统"));
            SendMessageW(d->cScale, CB_ADDSTRING, 0, (LPARAM)L"100%");
            SendMessageW(d->cScale, CB_ADDSTRING, 0, (LPARAM)L"125%");
            SendMessageW(d->cScale, CB_ADDSTRING, 0, (LPARAM)L"150%");
            {
                int ss = 0;
                if (d->cfg.uiScale == 100) ss = 1;
                else if (d->cfg.uiScale == 125) ss = 2;
                else if (d->cfg.uiScale == 150) ss = 3;
                SendMessageW(d->cScale, CB_SETCURSEL, ss, 0);
            }

            HWND ok = CreateWindowExW(0, L"BUTTON", T(L"确定"),
                                      WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON |
                                          BS_OWNERDRAW,
                                      S(430), S(572), S(90), S(32), h, (HMENU)IDOK, inst, nullptr);
            SendMessageW(ok, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(ok);
            HWND cancel = CreateWindowExW(0, L"BUTTON", T(L"取消"),
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                                          S(530), S(572), S(90), S(32), h, (HMENU)IDCANCEL, inst,
                                          nullptr);
            SendMessageW(cancel, WM_SETFONT, (WPARAM)d->font, TRUE);
            TrackDialogButton(cancel);
            return 0;
        }
        case WM_CTLCOLORSTATIC:
        case WM_CTLCOLORBTN:
            SetBkColor((HDC)wp, kWinBg);
            return (LRESULT)DialogBgBrush();
        case WM_DRAWITEM: {
            auto* dis = (DRAWITEMSTRUCT*)lp;
            DrawOwnerButton(dis, d->font, kDialogFontPx);
            return TRUE;
        }
        case WM_COMMAND: {
            int id = LOWORD(wp);
            if (id == IDOK) {
                wchar_t buf[2048];
                GetWindowTextW(d->eDir, buf, 2048);
                std::wstring dir = TrimW(buf);
                if (!fs::exists(fs::path(dir))) {
                    MessageBoxW(h, T(L"下载目录不存在。"), T(L"设置"), MB_OK | MB_ICONWARNING);
                    return 0;
                }
                d->cfg.dir = dir;
                int ti = (int)SendMessageW(d->cThreads, CB_GETCURSEL, 0, 0);
                const int tvals[] = {1, 2, 4, 8, 16, 32};
                d->cfg.threads = (ti >= 0 && ti < 6) ? tvals[ti] : 8;
                int mi = (int)SendMessageW(d->cMax, CB_GETCURSEL, 0, 0);
                d->cfg.maxConcurrent = (mi == 10) ? 0 : (mi >= 0 && mi < 10 ? mi + 1 : 3);
                d->cfg.apiEnabled =
                    SendMessageW(d->chkApi, BM_GETCHECK, 0, 0) == BST_CHECKED;
                GetWindowTextW(d->ePort, buf, 2048);
                int port = _wtoi(buf);
                if (port < 1 || port > 65535) port = 8765;
                d->cfg.port = port;
                d->cfg.clipboardWatch =
                    SendMessageW(d->chkClip, BM_GETCHECK, 0, 0) == BST_CHECKED;
                d->cfg.closeToTray =
                    SendMessageW(d->chkTray, BM_GETCHECK, 0, 0) == BST_CHECKED;
                d->cfg.notifyDone =
                    SendMessageW(d->chkNotify, BM_GETCHECK, 0, 0) == BST_CHECKED;
                GetWindowTextW(d->eProxy, buf, 2048);
                d->cfg.proxy = TrimW(buf);
                GetWindowTextW(d->eLimit, buf, 2048);
                d->cfg.limitKiB = std::max(0, std::min(1024 * 1024, _wtoi(buf)));
                GetWindowTextW(d->eToken, buf, 2048);
                d->cfg.apiToken = util::W2U8(TrimW(buf));
                {
                    int ai = (int)SendMessageW(d->cOnComplete, CB_GETCURSEL, 0, 0);
                    std::wstring act;
                    if (ai == 1) act = L"shutdown";
                    else if (ai == 2) act = L"sleep";
                    else if (ai == 3) {
                        GetWindowTextW(d->eOnComplete, buf, 2048);
                        std::wstring cmd = TrimW(buf);
                        if (!cmd.empty()) act = L"run:" + cmd;
                    }
                    d->cfg.onComplete = act;
                }
                {
                    int li = (int)SendMessageW(d->cLang, CB_GETCURSEL, 0, 0);
                    d->cfg.lang = li <= 0 ? L"auto" : i18n::Code((i18n::Lang)li);
                }
                {
                    static const int scales[] = {0, 100, 125, 150};
                    int si = (int)SendMessageW(d->cScale, CB_GETCURSEL, 0, 0);
                    d->cfg.uiScale = (si >= 0 && si < 4) ? scales[si] : 0;
                }
                GetWindowTextW(d->ePost, buf, 2048);
                d->cfg.post = TrimW(buf);
                d->ok = true;
                CloseModalPopup(h);
                return 0;
            }
            if (id == IDCANCEL) {
                CloseModalPopup(h);
                return 0;
            }
            if (id == 2102) {
                BROWSEINFOW bi{};
                bi.hwndOwner = h;
                bi.lpszTitle = T(L"选择默认下载目录");
                bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE;
                LPITEMIDLIST pidl = SHBrowseForFolderW(&bi);
                if (pidl) {
                    wchar_t path[MAX_PATH];
                    if (SHGetPathFromIDListW(pidl, path)) SetWindowTextW(d->eDir, path);
                    CoTaskMemFree(pidl);
                }
                return 0;
            }
            break;
        }
        case WM_CLOSE:
            CloseModalPopup(h);
            return 0;
        case WM_DESTROY:
            if (d->font) DeleteObject(d->font);
            return 0;
        default: break;
    }
    return DefWindowProcW(h, msg, wp, lp);
}

bool ShowSettingsDialog(App& app) {
    static bool registered = false;
    if (!registered) {
        WNDCLASSEXW wc{};
        wc.cbSize = sizeof(wc);
        wc.lpfnWndProc = SettingsDlgProc;
        wc.hInstance = app.HInst();
        wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        wc.hbrBackground = CreateSolidBrush(kWinBg);
        wc.lpszClassName = L"LensingSettingsDlg";
        RegisterClassExW(&wc);
        registered = true;
    }
    SettingsDlgData d;
    d.app = &app;
    d.cfg = app.Cfg();
    RECT pr;
    GetWindowRect(app.Hwnd(), &pr);
    int w = S(640), h = S(656);
    int x = pr.left + (pr.right - pr.left - w) / 2;
    int y = pr.top + (pr.bottom - pr.top - h) / 2;
    HWND dlg = CreateWindowExW(WS_EX_DLGMODALFRAME | WS_EX_CONTROLPARENT, L"LensingSettingsDlg",
                               T(L"设置"), WS_POPUP | WS_CAPTION | WS_SYSMENU, x, y, w, h, app.Hwnd(),
                               nullptr, app.HInst(), &d);
    if (!dlg) return false;
    ShowWindow(dlg, SW_SHOW);
    EnableWindow(app.Hwnd(), FALSE);
    app.SetModal(true);
    MSG msg;
    while (IsWindow(dlg) && GetMessageW(&msg, nullptr, 0, 0) > 0) {
        if (ModalEscapePressed(msg)) {
            PostMessageW(dlg, WM_CLOSE, 0, 0);
            continue;
        }
        if (!IsDialogMessageW(dlg, &msg)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
    if (!IsWindowEnabled(app.Hwnd())) EnableWindow(app.Hwnd(), TRUE);
    if (GetForegroundWindow() != app.Hwnd()) SetForegroundWindow(app.Hwnd());
    app.SetModal(false);
    if (d.ok) app.ApplySettings(d.cfg);
    return d.ok;
}

void App::ApplySettings(const Config& c) {
    const bool langChanged = c.lang != cfg_.lang;
    const bool scaleChanged = c.uiScale != cfg_.uiScale;
    bool apiChanged = c.apiEnabled != cfg_.apiEnabled || c.port != cfg_.port;
    cfg_ = c;
    SaveConfig(cfg_);
    if (langChanged) {
        i18n::SetLanguage(i18n::Resolve(cfg_.lang));
        RetranslateUi();
    }
    if (!cfg_.notifyDone && toast_) DestroyWindow(toast_);
    UpdateStatus();
    PumpQueue();  // a raised concurrency limit should start queued work now
    if (scaleChanged)
        MessageBoxW(hwnd_, T(L"界面缩放将在重启程序后生效。"), L"Lensing",
                    MB_OK | MB_ICONINFORMATION);
    if (apiChanged && cfg_.apiEnabled)
        MessageBoxW(hwnd_, T(L"本地 API 的开关或端口已修改，重启程序后生效。"), L"Lensing",
                    MB_OK | MB_ICONINFORMATION);
}

}  // namespace

// Edge/Chrome start native messaging hosts themselves and only pass the
// calling origin (plus --parent-window); the manifest cannot add custom
// arguments. A "chrome-extension://..." first argument identifies that case.
bool LooksLikeNativeLaunch() {
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    bool native = false;
    if (argv) {
        for (int i = 1; i < argc; ++i) {
            std::wstring a = argv[i];
            if (a.rfind(L"chrome-extension://", 0) == 0 ||
                a.rfind(L"extension://", 0) == 0) {
                native = true;
                break;
            }
        }
        LocalFree(argv);
    }
    return native;
}

int WINAPI WinMain(HINSTANCE hInst, HINSTANCE, LPSTR, int show) {
    // Native messaging mode: started by the browser extension to boot the
    // GUI on demand (floating pill / takeover when the app is closed).
    if (wcsstr(GetCommandLineW(), L"--native-host") || LooksLikeNativeLaunch()) {
        return native_host::Run();
    }
    native_host::Register();  // keep the Edge/Chrome launcher manifest current

    HANDLE single = CreateMutexW(nullptr, FALSE, L"LensingGUI");
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        HWND existing = FindWindowW(nullptr, T(L"Lensing 下载管理器"));
        if (existing) {
            ShowWindow(existing, SW_SHOW);
            ShowWindow(existing, SW_RESTORE);
            SetForegroundWindow(existing);
        }
        if (single) CloseHandle(single);
        return 0;
    }
    App app;
    return app.Run(hInst, show);
}
