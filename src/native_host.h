#pragma once
#include <string>

// Native messaging bridge used by the browser extension to start Lensing.
// The host is lensing-gui.exe itself: Edge/Chrome start it with
// "--native-host" and talk JSON frames over stdin/stdout, so clicking the
// floating pill can boot the desktop app instead of failing with a network
// error. The GUI registers the host (manifest file + HKCU keys) on start.
namespace native_host {

// Writes com.lensing.host.json next to the exe and registers it for Edge and
// Chrome under HKCU. Idempotent; failures are ignored.
void Register();

// stdio frame loop: {"cmd":"ensure"} starts lensing-gui.exe (if needed) and
// waits until the local API port is reachable. Runs until stdin closes.
int Run();

}  // namespace native_host
