#pragma once
#include <string>

namespace i18n {

// UI languages shipped with the app. Auto follows the Windows display language.
enum class Lang {
    Auto = 0,
    ZhCN,
    ZhTW,
    En,
    Ja,
    Ko,
    De,
    Fr,
    Es,
    Pt,
    Ru,
    It,
    Pl,
    Count
};

// "auto" or one of the codes below (case-insensitive).
Lang Resolve(const std::wstring& code);
const wchar_t* Code(Lang lang);        // "zh-CN", "en", ...
const wchar_t* NativeName(Lang lang);  // native label for the settings combo

Lang FromSystem();
void SetLanguage(Lang lang);
Lang Current();

// Looks up the translation of a Chinese source string. Missing entries fall
// back to English and then to the source text, so a partial table never shows
// blank UI.
const wchar_t* T(const wchar_t* zh);

}  // namespace i18n
