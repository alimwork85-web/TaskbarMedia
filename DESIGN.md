# TaskbarMedia — Design Direction (`DESIGN.md`)

## 1. Declared Archetype
- **Archetype:** `instrument` + `atelier` (Windows 11 floating media island).
- **Language & Script:** Bilingual Arabic (RTL) + English (LTR) with automatic directionality per track title/artist.

## 2. Palette Roles
- **Surface (`Background`):** Extracted dominant album hue tuned for WCAG contrast, Windows Accent, `#0B0B0B` ("Black"), or pre-blurred 48px album cover at 70% tint ("Glass").
- **Ink (`Foreground`):** High-contrast adaptive white/black computed by `ColorExtractor.TextOn`.
- **Muted / Track (`Inactive`):** 60% alpha foreground for secondary metadata and inactive toggles; 25% alpha foreground for seek/volume tracks.
- **Accent (`Active` / `Progress`):** Full foreground on colored surfaces, or Windows/album accent on neutral/black surfaces.
- **Hairline Border (`Edge`):** 12% alpha foreground (`0x1F`) 1px border.

## 3. Type System
- **UI Composite (`UiFont`):** `IBM Plex Sans Arabic` (Arabic) + `Segoe UI Variable` (Latin).
- **Editorial Display (`Amiri`):** Used exclusively for the primary track title in `Ribbon` mode (`30pt`).
- **Icons (`IconFont`):** `Segoe Fluent Icons` / `Segoe MDL2 Assets`.
- **Tabular Numerals:** Enforced (`Typography.NumeralAlignment="Tabular"`) on all elapsed/duration timers and volume percentages.

## 4. Spacing, Elevation & Radius Scale
- **Spacing:** 4px / 8px rhythm (`6px`, `8px`, `12px`, `14px`, `16px`, `20px`).
- **Elevation:** Single floating `Topmost` surface with a GPU-cached `ShadowLayer` (`BlurRadius=24`, `ShadowDepth=4`, `Opacity=0.28`).
- **Panel Shapes (`PanelShape`):**
  - `Normal`: `18px` outer radius.
  - `Capsule`: `ActualHeight / 2` outer radius (capped at `28px` for vertical `Card` mode).
  - `Sharp`: `8px` outer radius.

## 5. Motion Language
- **Curves:** `EaseOut (0.23, 1, 0.32, 1)` for entries/exits/hover; `EaseMorph (0.32, 0.72, 0, 1)` for capsule-to-panel expansion.
- **Performance Budget:** `BitmapCache` on spinning covers, marquee text, and `ShadowLayer`; `30fps` on disc spin & marquee; `15fps` on progress glide; `Motion.Reduced` respected globally.

## 6. Large Panel Designs (`Style`)
1. **`Disc` (أسطوانة):** Spinning vinyl record (`150×150`) with circular seek ring and centered play/pause in the spindle hole.
2. **`Ribbon` (شريط):** Editorial tall cover strip (`120×160`), artist above large `Amiri 30pt` title, linear seek bar, filled `48×48` play button.
3. **`Dock` (شريط نحيف):** Ultra-slim horizontal strip (`52×52` cover, inline controls and compact volume slider) engineered for permanent `PanelPinned` docking without covering browser tabs.
4. **`Card` (بطاقة ألبوم):** Portrait editorial album showcase (`248×248` cover centered above title, seek bar, full 5-button controls, and volume).
5. **`Minimal` (زجاج هادئ):** Quiet studio focus layout (`84×84` cover, 3-button transport, single-line tabular time, clean volume row).
