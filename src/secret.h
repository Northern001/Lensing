#pragma once
#include <string>

namespace secret {

// Values at rest are prefixed with "dpapi:" and encrypted with the current
// Windows user's DPAPI key. They cannot be moved to another user/machine;
// callers should treat decryption failure as "secret unavailable" and ask the
// user to re-enter it.
bool IsProtected(const std::string& stored);
std::string Protect(const std::string& plain);
bool Unprotect(const std::string& stored, std::string& out);

}  // namespace secret
