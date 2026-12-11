#pragma once
#include <string>
#include <vector>

namespace tg {

enum class PostKind { ExtractAudio, Remux, Transcode, Archive, Scan };

// One "after the download" action, e.g. extract-audio, remux:mkv, archive.
struct PostAction {
    PostKind kind = PostKind::ExtractAudio;
    std::string arg;  // target extension for remux/transcode
};

struct PostOutcome {
    std::vector<std::string> notes;     // successful side outputs / scan result
    std::vector<std::string> warnings;  // skipped or failed actions
};

// Parses "extract-audio", "remux:mp4|mkv", "transcode:mp4|mkv", "archive",
// "scan" (case-insensitive, surrounding spaces ignored).
bool ParsePostAction(const std::string& spec, PostAction& out, std::string& err);

// Canonical spec of one action ("remux:mkv", "archive", ...) and a
// comma-separated list for config files / per-task persistence.
std::string FormatPostAction(const PostAction& action);
std::string JoinPostActions(const std::vector<PostAction>& actions);

// Runs the actions against a finished download. Never throws; a failing post
// action does not invalidate the download. Existing side outputs are kept
// unless `force` is set.
PostOutcome RunPostActions(const std::vector<PostAction>& actions,
                           const std::wstring& inputPath, bool force);

// "note; note; warning; ..." for task messages and CLI output.
std::string JoinPostOutcome(const PostOutcome& outcome);

}  // namespace tg
