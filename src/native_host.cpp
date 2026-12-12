#include "native_host.h"

#include <winsock2.h>
#include <windows.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#include <fcntl.h>
#include <io.h>

#include "util.h"

namespace fs = std::filesystem;

namespace native_host {
namespace {

std::wstring ExeDir() {
    wchar_t path[MAX_PATH] = {0};
    DWORD n = GetModuleFileNameW(nullptr, path, MAX_PATH);
    fs::path p(std::wstring(path, n));
    return p.parent_path().wstring();
}

int PortFromIni(const std::wstring& dir) {
    std::ifstream in(fs::path(dir + L"\\Lensing.ini"), std::ios::binary);
    if (!in.is_open())
        in.open(fs::path(dir + L"\\TurboGet.ini"), std::ios::binary);  // 1.0.x
    std::string line;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.rfind("port=", 0) == 0) {
            int p = atoi(line.c_str() + 5);
            if (p >= 1 && p <= 65535) return p;
        }
    }
    return 8765;
}

bool PortOpen(int port) {
    SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == INVALID_SOCKET) return false;
    sockaddr_in a{};
    a.sin_family = AF_INET;
    a.sin_port = htons((u_short)port);
    a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    u_long nb = 1;
    ioctlsocket(s, FIONBIO, &nb);
    bool open = false;
    if (connect(s, (sockaddr*)&a, sizeof(a)) == 0) {
        open = true;
    } else if (WSAGetLastError() == WSAEWOULDBLOCK) {
        fd_set wf;
        fd_set ef;
        FD_ZERO(&wf);
        FD_ZERO(&ef);
        FD_SET(s, &wf);
        FD_SET(s, &ef);
        timeval tv{0, 250000};
        if (select(0, nullptr, &wf, &ef, &tv) > 0 && FD_ISSET(s, &wf)) {
            int err = 0;
            int len = sizeof(err);
            getsockopt(s, SOL_SOCKET, SO_ERROR, (char*)&err, &len);
            open = (err == 0);
        }
    }
    closesocket(s);
    return open;
}

bool GuiRunning() {
    HANDLE h = OpenMutexW(SYNCHRONIZE, FALSE, L"LensingGUI");
    if (!h) return false;
    CloseHandle(h);
    return true;
}

bool LaunchGui(const std::wstring& dir, std::string& err) {
    std::wstring exe = dir + L"\\lensing-gui.exe";
    std::error_code ec;
    if (!fs::exists(fs::path(exe), ec)) {
        err = "lensing-gui.exe 不在程序目录中";
        return false;
    }
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    std::wstring cmd = L"\"" + exe + L"\"";
    std::vector<wchar_t> buf(cmd.begin(), cmd.end());
    buf.push_back(L'\0');
    if (!CreateProcessW(nullptr, buf.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
                        dir.c_str(), &si, &pi)) {
        err = "无法启动 lensing-gui.exe";
        return false;
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return true;
}

bool ReadFrame(std::string& out) {
    uint32_t n = 0;
    if (fread(&n, 1, 4, stdin) != 4) return false;
    if (n == 0 || n > 1024 * 1024) return false;
    out.resize(n);
    return fread(out.data(), 1, n, stdin) == n;
}

void WriteFrame(const std::string& json) {
    uint32_t n = (uint32_t)json.size();
    fwrite(&n, 1, 4, stdout);
    fwrite(json.data(), 1, n, stdout);
    fflush(stdout);
}

void SetRegDefault(HKEY root, const wchar_t* sub, const std::wstring& value) {
    HKEY k = nullptr;
    if (RegCreateKeyExW(root, sub, 0, nullptr, 0, KEY_WRITE, nullptr, &k, nullptr) !=
        ERROR_SUCCESS)
        return;
    RegSetValueExW(k, nullptr, 0, REG_SZ, (const BYTE*)value.c_str(),
                   (DWORD)((value.size() + 1) * sizeof(wchar_t)));
    RegCloseKey(k);
}

}  // namespace

void Register() {
    std::wstring dir = ExeDir();
    std::wstring exe = dir + L"\\lensing-gui.exe";

    std::string exeU8 = util::W2U8(exe);
    std::string escaped;
    escaped.reserve(exeU8.size() * 2);
    for (char c : exeU8) {
        if (c == '\\' || c == '"') escaped.push_back('\\');
        escaped.push_back(c);
    }

    auto writeHost = [&](const wchar_t* fileName, const char* hostName, const char* desc) {
        std::wstring manifest = dir + L"\\" + fileName;
        std::string json =
            "{\n"
            "  \"name\": \"" + std::string(hostName) + "\",\n"
            "  \"description\": \"" + std::string(desc) + "\",\n"
            "  \"path\": \"" + escaped + "\",\n"
            "  \"type\": \"stdio\",\n"
            "  \"allowed_origins\": [\n"
            "    \"chrome-extension://gjkcpjgebdbihimlaegegcbpekcihkic/\",\n"
            "    \"chrome-extension://nccabneokjklhpbchcnmfofhhngipjhp/\",\n"
            "    \"chrome-extension://lagknohbkbcgegjngbnlaffckppciab/\"\n"
            "  ]\n"
            "}\n";
        {
            std::ofstream out(fs::path(manifest), std::ios::binary | std::ios::trunc);
            if (!out) return;
            out << json;
        }
        std::wstring edge = std::wstring(L"Software\\Microsoft\\Edge\\NativeMessagingHosts\\") +
                            util::U82W(hostName);
        std::wstring chrome = std::wstring(L"Software\\Google\\Chrome\\NativeMessagingHosts\\") +
                              util::U82W(hostName);
        SetRegDefault(HKEY_CURRENT_USER, edge.c_str(), manifest);
        SetRegDefault(HKEY_CURRENT_USER, chrome.c_str(), manifest);
    };

    writeHost(L"com.lensing.host.json", "com.lensing.host", "Lensing launcher");
    // Keep the 1.0.x host name registered so an already-installed extension keeps working.
    writeHost(L"com.turboget.host.json", "com.turboget.host", "Lensing launcher (legacy host name)");
}

int Run() {
    _setmode(_fileno(stdin), _O_BINARY);
    _setmode(_fileno(stdout), _O_BINARY);
    WSADATA wsa{};
    WSAStartup(MAKEWORD(2, 2), &wsa);

    std::wstring dir = ExeDir();
    int port = PortFromIni(dir);
    std::string frame;
    while (ReadFrame(frame)) {
        std::string reply = "{\"ok\":false,\"error\":\"unknown command\"}";
        if (frame.find("ensure") != std::string::npos) {
            if (PortOpen(port)) {
                reply = "{\"ok\":true,\"port\":" + std::to_string(port) + "}";
            } else if (GuiRunning()) {
                reply = "{\"ok\":false,\"error\":\"桌面程序在运行，但本地 API 未启用（检查设置里的开关与端口）\",\"port\":" +
                        std::to_string(port) + "}";
            } else {
                std::string lerr;
                bool launched = LaunchGui(dir, lerr);
                bool up = false;
                if (launched) {
                    for (int i = 0; i < 50; ++i) {  // wait up to 10 seconds
                        if (PortOpen(port)) {
                            up = true;
                            break;
                        }
                        Sleep(200);
                    }
                }
                if (up)
                    reply = "{\"ok\":true,\"port\":" + std::to_string(port) + "}";
                else if (!launched)
                    reply = "{\"ok\":false,\"error\":\"" + lerr + "\"}";
                else
                    reply = "{\"ok\":false,\"error\":\"已尝试启动 Lensing，但本地 API 没有就绪（端口 " +
                            std::to_string(port) + "）\"}";
            }
        }
        WriteFrame(reply);
    }
    return 0;
}

}  // namespace native_host
