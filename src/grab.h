#pragma once

namespace tg {

// `turboget grab <url> [options]`: crawl a static site (same host by default,
// bounded depth/page/file counts), collect downloadable files matching the
// extension and size filters, and mirror them under <dir>/<host>/<url path>.
// Returns a process exit code (0 ok, 2 usage, 5 partial failures).
int RunGrabCli(int argc, wchar_t** argv);

}  // namespace tg
