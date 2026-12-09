#pragma once
#include <cstddef>
#include <cstdint>
#include <string>

namespace tg {

// Minimal self-contained SHA-256 (FIPS 180-4). Used to verify that the
// merged file is byte-identical to the source.
class Sha256 {
public:
    Sha256();
    void Update(const void* data, size_t len);
    std::string FinalHex();  // consumes the object

private:
    void Transform(const uint8_t block[64]);

    uint32_t h_[8];
    uint64_t totalBytes_;
    uint8_t buf_[64];
    size_t bufLen_;
};

// Hash a file on disk. Returns lowercase hex or empty string on error.
std::string Sha256OfFile(const std::wstring& path, std::string& err);

}  // namespace tg
