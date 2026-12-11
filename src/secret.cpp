#include "secret.h"

#include <windows.h>
#include <dpapi.h>

#include <cstring>
#include <string>
#include <vector>

namespace secret {
namespace {

const char kPrefix[] = "dpapi:";
const char kB64[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

std::string B64Encode(const unsigned char* data, size_t n) {
    std::string out;
    out.reserve((n + 2) / 3 * 4);
    for (size_t i = 0; i < n; i += 3) {
        unsigned v = (unsigned)data[i] << 16;
        if (i + 1 < n) v |= (unsigned)data[i + 1] << 8;
        if (i + 2 < n) v |= data[i + 2];
        out.push_back(kB64[(v >> 18) & 63]);
        out.push_back(kB64[(v >> 12) & 63]);
        out.push_back(i + 1 < n ? kB64[(v >> 6) & 63] : '=');
        out.push_back(i + 2 < n ? kB64[v & 63] : '=');
    }
    return out;
}

bool B64Decode(const std::string& in, std::string& out) {
    out.clear();
    unsigned acc = 0;
    int bits = 0;
    for (char ch : in) {
        if (ch == '=') break;
        const char* p = ch ? strchr(kB64, ch) : nullptr;
        if (!p) return false;
        int v = (int)(p - kB64);
        acc = (acc << 6) | (unsigned)v;
        bits += 6;
        if (bits >= 8) {
            bits -= 8;
            out.push_back((char)((acc >> bits) & 0xFF));
        }
    }
    return true;
}

DATA_BLOB Entropy() {
    static const char kEntropy[] = "TurboGet.v1";
    DATA_BLOB b{};
    b.pbData = (BYTE*)kEntropy;
    b.cbData = (DWORD)(sizeof(kEntropy) - 1);
    return b;
}

}  // namespace

bool IsProtected(const std::string& stored) {
    return stored.rfind(kPrefix, 0) == 0;
}

std::string Protect(const std::string& plain) {
    if (plain.empty()) return "";
    DATA_BLOB in{};
    in.pbData = (BYTE*)plain.data();
    in.cbData = (DWORD)plain.size();
    DATA_BLOB entropy = Entropy();
    DATA_BLOB out{};
    if (!CryptProtectData(&in, L"TurboGet", &entropy, nullptr, nullptr,
                          CRYPTPROTECT_UI_FORBIDDEN, &out)) {
        return "";
    }
    std::string encoded = std::string(kPrefix) + B64Encode(out.pbData, out.cbData);
    LocalFree(out.pbData);
    return encoded;
}

bool Unprotect(const std::string& stored, std::string& out) {
    out.clear();
    if (!IsProtected(stored)) {
        out = stored;
        return true;
    }
    std::string raw;
    if (!B64Decode(stored.substr(sizeof(kPrefix) - 1), raw) || raw.empty()) return false;
    DATA_BLOB in{};
    in.pbData = (BYTE*)raw.data();
    in.cbData = (DWORD)raw.size();
    DATA_BLOB entropy = Entropy();
    DATA_BLOB plain{};
    if (!CryptUnprotectData(&in, nullptr, &entropy, nullptr, nullptr,
                            CRYPTPROTECT_UI_FORBIDDEN, &plain)) {
        return false;
    }
    out.assign((const char*)plain.pbData, plain.cbData);
    LocalFree(plain.pbData);
    return true;
}

}  // namespace secret
