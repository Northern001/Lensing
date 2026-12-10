#pragma once
#include <windows.h>
#include <string>

// Antialiased drawing through Direct2D + DirectWrite into a plain GDI DC.
//
// Call sites bracket their painting with Begin(dc, w, h) ... End(); when D2D
// is unavailable (or Begin fails) the caller falls back to its GDI path.
namespace d2d {

bool Begin(HDC hdc, int width, int height);
void End();

void FillRect(const RECT& rc, COLORREF color);
void FillRound(const RECT& rc, int radiusPx, COLORREF color);
void StrokeRound(const RECT& rc, int radiusPx, COLORREF color, float widthPx);
void Dot(int cx, int cy, int radiusPx, COLORREF color);
// 1px vertical line.
void VLine(int x, int y0, int y1, COLORREF color);

// align: 0 left, 1 center, 2 right; valign: 0 top, 1 center.
void Text(const std::wstring& s, const RECT& rc, COLORREF color, int px, bool bold,
          int align = 0, int valign = 1, bool ellipsis = true);
// Width of `s` with the same DirectWrite font used by Text() (0 if D2D is
// unavailable, callers can fall back to GDI measuring).
int MeasureText(const std::wstring& s, int px, bool bold);
// Same, but with the Fluent icon font (Segoe Fluent Icons).
void Glyph(const std::wstring& s, const RECT& rc, COLORREF color, int px, int align = 1,
           int valign = 1);

}  // namespace d2d
