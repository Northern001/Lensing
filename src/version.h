#pragma once
// Single source of truth: the VERSION file at the repo root is passed in by
// the Makefile as -DTG_VERSION. The fallback keeps IDE builds working.
#ifndef TG_VERSION
#define TG_VERSION "0.1-demo"
#endif

namespace tg {
inline constexpr const char* kVersion = TG_VERSION;
}
