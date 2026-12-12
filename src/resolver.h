#pragma once

#include <cstdint>
#include <string>
#include <vector>

namespace tg {
namespace resolver {

// One file returned by a resolver (a direct download URL plus the headers it
// needs). URLs are validated to be http(s)/ftp(s).
struct File {
    std::string url;
    std::string filename;
    uint64_t size = 0;
    std::string referer;
    std::string cookie;
    std::string userAgent;
};

struct Result {
    bool handled = false;
    std::string error;
    std::string note;
    std::vector<File> files;
};

struct Options {
    std::string cookie;    // passed to the resolver (user's own session)
    std::string password;  // optional share password
    std::string command;   // resolver command line; empty = auto-detect
};

// Auto-detected resolver command: resolvers\resolve.exe, or
// py/python + resolvers\resolve.py next to the executable.
std::string DefaultCommand();

// Runs the external resolver for `url`. The resolver receives a JSON file with
// url/cookie/password/userAgent and prints the line protocol documented in
// docs/netdisk.md. Never throws; failures come back in Result::error.
Result Run(const std::string& url, const Options& opt);

}  // namespace resolver
}  // namespace tg
