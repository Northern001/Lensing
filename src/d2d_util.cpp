#include "d2d_util.h"

#include <d2d1.h>
#include <dwrite.h>

#include <map>
#include <string>

namespace d2d {
namespace {

ID2D1Factory* g_factory = nullptr;
IDWriteFactory* g_dw = nullptr;
ID2D1DCRenderTarget* g_rt = nullptr;
ID2D1SolidColorBrush* g_brush = nullptr;

struct FormatKey {
    std::wstring family;
    int px;
    bool bold;
    bool operator<(const FormatKey& o) const {
        if (family != o.family) return family < o.family;
        if (px != o.px) return px < o.px;
        return bold < o.bold;
    }
};
std::map<FormatKey, IDWriteTextFormat*> g_formats;
IDWriteInlineObject* g_ellipsis = nullptr;

D2D1_COLOR_F Col(COLORREF c) {
    return D2D1::ColorF(GetRValue(c) / 255.0f, GetGValue(c) / 255.0f, GetBValue(c) / 255.0f,
                        1.0f);
}

bool Ensure() {
    if (!g_factory && FAILED(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, &g_factory)))
        return false;
    if (!g_dw &&
        FAILED(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
                                   reinterpret_cast<IUnknown**>(&g_dw))))
        return false;
    if (!g_rt) {
        D2D1_RENDER_TARGET_PROPERTIES props = D2D1::RenderTargetProperties(
            D2D1_RENDER_TARGET_TYPE_DEFAULT,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE), 0.0f, 0.0f,
            D2D1_RENDER_TARGET_USAGE_NONE, D2D1_FEATURE_LEVEL_DEFAULT);
        if (FAILED(g_factory->CreateDCRenderTarget(&props, &g_rt))) return false;
    }
    if (!g_brush && FAILED(g_rt->CreateSolidColorBrush(Col(RGB(0, 0, 0)), &g_brush)))
        return false;
    IDWriteTextFormat* signFmt = nullptr;
    if (SUCCEEDED(g_dw->CreateTextFormat(L"Microsoft YaHei UI", nullptr,
                                         DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_STYLE_NORMAL,
                                         DWRITE_FONT_STRETCH_NORMAL, 12.0f, L"zh-CN",
                                         &signFmt))) {
        g_dw->CreateEllipsisTrimmingSign(signFmt, &g_ellipsis);
        signFmt->Release();
    }
    return true;
}

ID2D1SolidColorBrush* Brush(COLORREF c) {
    if (!g_brush) return nullptr;
    g_brush->SetColor(Col(c));
    return g_brush;
}

IDWriteTextFormat* Format(const std::wstring& family, int px, bool bold) {
    FormatKey key{family, px, bold};
    auto it = g_formats.find(key);
    if (it != g_formats.end()) return it->second;
    IDWriteTextFormat* fmt = nullptr;
    if (FAILED(g_dw->CreateTextFormat(
            family.c_str(), nullptr,
            bold ? DWRITE_FONT_WEIGHT_SEMI_BOLD : DWRITE_FONT_WEIGHT_NORMAL,
            DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL, (float)px, L"zh-CN", &fmt)))
        return nullptr;
    fmt->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
    g_formats[key] = fmt;
    return fmt;
}

}  // namespace

int MeasureText(const std::wstring& s, int px, bool bold) {
    if (s.empty() || !Ensure()) return 0;
    IDWriteTextFormat* fmt = Format(L"Microsoft YaHei UI", px, bold);
    if (!fmt) return 0;
    IDWriteTextLayout* layout = nullptr;
    if (FAILED(g_dw->CreateTextLayout(s.c_str(), (UINT32)s.size(), fmt, 100000.0f, 1000.0f,
                                     &layout)) ||
        !layout)
        return 0;
    DWRITE_TEXT_METRICS m{};
    layout->GetMetrics(&m);
    layout->Release();
    return (int)(m.widthIncludingTrailingWhitespace + 0.999f);
}

bool Begin(HDC hdc, int width, int height) {
    if (!Ensure()) return false;
    if (width <= 0 || height <= 0) return false;
    RECT rc{0, 0, width, height};
    if (FAILED(g_rt->BindDC(hdc, &rc))) return false;
    g_rt->BeginDraw();
    g_rt->SetTransform(D2D1::Matrix3x2F::Identity());
    g_rt->SetAntialiasMode(D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
    g_rt->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_CLEARTYPE);
    return true;
}

void End() {
    if (!g_rt) return;
    HRESULT hr = g_rt->EndDraw();
    if (hr == D2DERR_RECREATE_TARGET) {
        // Display reset / RDP reconnect: drop the device resources so the next
        // Begin() rebuilds them instead of silently drawing nothing.
        if (g_brush) {
            g_brush->Release();
            g_brush = nullptr;
        }
        g_rt->Release();
        g_rt = nullptr;
    }
}

void FillRect(const RECT& rc, COLORREF color) {
    g_rt->FillRectangle(D2D1::RectF((float)rc.left, (float)rc.top, (float)rc.right,
                                    (float)rc.bottom),
                        Brush(color));
}

void FillRound(const RECT& rc, int radiusPx, COLORREF color) {
    float r = (float)radiusPx;
    g_rt->FillRoundedRectangle(
        D2D1::RoundedRect(D2D1::RectF((float)rc.left, (float)rc.top, (float)rc.right,
                                      (float)rc.bottom),
                          r, r),
        Brush(color));
}

void StrokeRound(const RECT& rc, int radiusPx, COLORREF color, float widthPx) {
    float r = (float)radiusPx;
    D2D1_RECT_F rf = D2D1::RectF((float)rc.left + widthPx / 2, (float)rc.top + widthPx / 2,
                                 (float)rc.right - widthPx / 2, (float)rc.bottom - widthPx / 2);
    g_rt->DrawRoundedRectangle(D2D1::RoundedRect(rf, r, r), Brush(color), widthPx);
}

void Dot(int cx, int cy, int radiusPx, COLORREF color) {
    g_rt->FillEllipse(D2D1::Ellipse(D2D1::Point2F((float)cx, (float)cy), (float)radiusPx,
                                    (float)radiusPx),
                      Brush(color));
}

void VLine(int x, int y0, int y1, COLORREF color) {
    g_rt->DrawLine(D2D1::Point2F((float)x + 0.5f, (float)y0),
                   D2D1::Point2F((float)x + 0.5f, (float)y1), Brush(color), 1.0f);
}

void Text(const std::wstring& s, const RECT& rc, COLORREF color, int px, bool bold, int align,
          int valign, bool ellipsis) {
    IDWriteTextFormat* fmt = Format(L"Microsoft YaHei UI", px, bold);
    if (!fmt) return;
    fmt->SetTextAlignment(align == 1 ? DWRITE_TEXT_ALIGNMENT_CENTER
                          : align == 2 ? DWRITE_TEXT_ALIGNMENT_TRAILING
                                       : DWRITE_TEXT_ALIGNMENT_LEADING);
    fmt->SetParagraphAlignment(valign == 1 ? DWRITE_PARAGRAPH_ALIGNMENT_CENTER
                                           : DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
    if (ellipsis && g_ellipsis) {
        DWRITE_TRIMMING trim{DWRITE_TRIMMING_GRANULARITY_CHARACTER, 0, 0};
        fmt->SetTrimming(&trim, g_ellipsis);
    } else {
        DWRITE_TRIMMING trim{DWRITE_TRIMMING_GRANULARITY_NONE, 0, 0};
        fmt->SetTrimming(&trim, nullptr);
    }
    D2D1_RECT_F rf =
        D2D1::RectF((float)rc.left, (float)rc.top, (float)rc.right, (float)rc.bottom);
    g_rt->DrawTextW(s.c_str(), (UINT32)s.size(), fmt, rf, Brush(color),
                    D2D1_DRAW_TEXT_OPTIONS_CLIP);
}

void Glyph(const std::wstring& s, const RECT& rc, COLORREF color, int px, int align,
           int valign) {
    IDWriteTextFormat* fmt = Format(L"Segoe Fluent Icons", px, false);
    if (!fmt) return;
    fmt->SetTextAlignment(align == 1 ? DWRITE_TEXT_ALIGNMENT_CENTER
                          : align == 2 ? DWRITE_TEXT_ALIGNMENT_TRAILING
                                       : DWRITE_TEXT_ALIGNMENT_LEADING);
    fmt->SetParagraphAlignment(valign == 1 ? DWRITE_PARAGRAPH_ALIGNMENT_CENTER
                                           : DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
    DWRITE_TRIMMING trim{DWRITE_TRIMMING_GRANULARITY_NONE, 0, 0};
    fmt->SetTrimming(&trim, nullptr);
    D2D1_RECT_F rf =
        D2D1::RectF((float)rc.left, (float)rc.top, (float)rc.right, (float)rc.bottom);
    g_rt->DrawTextW(s.c_str(), (UINT32)s.size(), fmt, rf, Brush(color),
                    D2D1_DRAW_TEXT_OPTIONS_CLIP);
}

}  // namespace d2d
