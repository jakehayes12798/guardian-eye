# GuardianEye Brand & UI Style Guide

**Version:** 1.0 proposal  
**Status:** Design direction for review

## 1. Brand foundation

GuardianEye is a private, household-first command center that brings important household information into clear view. It connects life domains—bills, finance, health, pets, media, and home—without turning the household into a surveillance target.

**Brand promise:** Everything that matters. In one place. With your household in control.

### Brand attributes
- Protective, not paranoid: reassuring security, never threat theatrics.
- Intelligent, not cold: capable technology with human warmth.
- Clear, not clinical: dense information made calm and understandable.
- Private by design: individual identity, consent, and data boundaries are respected.
- Connected, not monolithic: distinct life domains work together while retaining their own boundaries.

### Voice
Use plain language, explain why access is needed, distinguish current facts from plans, and make privacy boundaries visible. Avoid fear-based copy, claims of perfect security, and phrases that imply monitoring people without their knowledge.

Suggested product line: **Your household. In clear view.**

## 2. Visual concept

The visual system is called **Quiet Guardian**: midnight-blue foundations, confident teal, and a restrained warm amber highlight. The mark combines a protective shield silhouette with a simple eye/aperture. It represents attentive stewardship and clarity—not watching people.

The interface should feel like a premium personal technology product: calm surfaces, crisp typography, meaningful whitespace, restrained color, and highly legible data.

## 3. Logo system

### Primary mark
Use guardian-eye-mark.svg. The shield communicates protection; the aperture communicates awareness and clarity. The small amber glint is an optional recognition detail.

### Approved lockups
- **Primary horizontal:** mark left, GuardianEye wordmark right. Use on app headers, documentation covers, and desktop splash screens.
- **Stacked:** mark above wordmark. Use on centered onboarding and promotional layouts.
- **Symbol only:** use for app icons, favicons, compact navigation, and avatars.
- **Monochrome:** use guardian-eye-mark-mono.svg where color reproduction is limited or on busy backgrounds.

### Clear space and sizing
- Maintain clear space equal to at least one-half the mark height on every side.
- Never stretch, skew, rotate, outline, add shadows, or rearrange the symbol.
- Do not place the full-color mark on a visually busy image.
- Recommended minimum symbol size: **20 px** in UI; **16 px** only for favicons where necessary.
- Recommended wordmark minimum height: **20 px** digital and **6 mm** in print.
- Prefer the full-color mark on Midnight or white. Use monochrome on surfaces with insufficient contrast for the full-color version.

### Export sizes
Keep SVG as the master. Export PNG/WebP at 1x, 2x, and 3x as needed.

| Use | Recommended sizes |
|---|---|
| Browser favicon | 16, 32, 48 px |
| PWA / app icon | 72, 96, 128, 144, 152, 192, 256, 384, 512 px |
| Desktop app icon | 256, 512, 1024 px |
| Compact navigation | 20, 24, 32 px |
| Documentation / social | 256, 512, 1024 px |
| Wordmark lockup | SVG; raster exports at 320, 640, 1280 px wide |

For platform-specific icon packages, generate required masks and safe zones from the symbol master; do not bake rounded-square corners into the source mark unless a platform explicitly requires them.

## 4. Color system

### Core brand palette
| Token | Hex | Role |
|---|---|---|
| Midnight 950 | #101C2C | Primary dark canvas, brand foundation |
| Midnight 900 | #172638 | Dark elevated surfaces |
| Midnight 800 | #22364A | Borders and secondary dark surfaces |
| Slate 700 | #40566A | Muted dark UI elements |
| Slate 500 | #71869A | Secondary text on light surfaces |
| Slate 300 | #B8C6D2 | Dark-theme secondary text |
| Cloud 100 | #F2F6F8 | Light page background |
| White | #FFFFFF | Cards and primary light surfaces |
| Teal 600 | #087F80 | Primary action / brand teal |
| Teal 500 | #12A6A0 | Brand highlight |
| Teal 300 | #63D2C5 | Dark-theme highlight |
| Amber 500 | #E7A947 | Warm accent, attention, selected highlights |
| Amber 200 | #F4D49A | Dark-theme amber highlight |

### Semantic colors
Semantic colors communicate state, not decoration. Pair every semantic color with text or an icon; never rely on color alone.

| Meaning | Light | Dark |
|---|---|---|
| Success | #237A57 | #65C99A |
| Warning | #A96512 | #F0BD69 |
| Danger | #B64242 | #F08B88 |
| Information | #286A9B | #82BCE8 |
| Neutral | #64748B | #A8B6C5 |

### Domain accents
Use these as small identifiers (icons, chips, chart series, navigation markers), not as full-page backgrounds. Keep the shared GuardianEye shell consistent.

| Lens / domain | Accent | Hex |
|---|---|---|
| Bills | Blue | #4D9BD8 |
| Finance | Teal | #12A6A0 |
| Health | Orchid | #A58AD6 |
| Pets | Coral | #E58B70 |
| Media | Sky | #68B8D2 |
| Home | Amber | #E7A947 |
| Household / shared | Slate | #8B9BAD |

### Color usage
- Primary action: Teal 600 on light surfaces; Teal 300 on dark surfaces when the background supports it.
- Amber is a highlight, not a second primary action color. Reserve it for selected states, important reminders, and brand glint.
- Midnight is the anchor for dark mode and brand surfaces. Cloud 100 is the default light app canvas.
- Avoid pure black, neon green, saturated red as a brand color, and large blocks of domain accent colors.
- Validate text and controls against WCAG 2.2 AA: 4.5:1 for normal text, 3:1 for large text and meaningful UI graphics. Verify actual foreground/background pairings before shipping.

## 5. Typography

### Typeface
- **Primary:** Inter (variable), with system sans-serif fallback.
- **Display / marketing option:** Manrope, used sparingly for large headings.
- **Code and technical values:** JetBrains Mono or system monospace.

Do not rely on custom fonts being available in environments where they are not bundled. Use a robust fallback stack.

| Token | Size / line height | Use |
|---|---|---|
| Display | 40 / 48 px | Landing or welcome headline |
| H1 | 32 / 40 px | Page title |
| H2 | 24 / 32 px | Major section |
| H3 | 20 / 28 px | Card or subsection title |
| H4 | 16 / 24 px | Compact heading |
| Body | 14 / 22 px | Default interface copy |
| Body small | 13 / 20 px | Supporting information |
| Caption | 12 / 16 px | Metadata, timestamps |
| Micro | 11 / 14 px | Dense labels; use sparingly |

Use sentence case. Prefer medium/semibold weights for headings and 400 for body copy. Avoid long passages in all caps.

## 6. Layout and shape
- Base spacing unit: **4 px**. Common steps: 4, 8, 12, 16, 20, 24, 32, 40, 48, 64.
- Main content max width: 1440 px; preserve comfortable reading width for text-heavy views.
- Desktop shell: persistent but collapsible navigation, clear page title, content canvas, optional contextual rail.
- Tablet: collapse navigation to compact rail or drawer; prioritize one main content column.
- Mobile: single-column flow, bottom navigation or drawer, full-width primary actions, no hover-only interactions.
- Card radius: 12 px; large panels: 16 px; controls: 8 px; pill chips: fully rounded.
- Borders: 1 px subtle neutral border. Use shadows sparingly; hierarchy should come from spacing and surface contrast.
- Use an 8-column or 12-column responsive grid where appropriate. Avoid rigid fixed-width dashboards.

## 7. Components and interaction

### Buttons
- Primary: Teal fill, high-contrast text, clear verb.
- Secondary: neutral surface with border.
- Tertiary: text-only for low-emphasis actions.
- Destructive: semantic danger treatment and explicit confirmation for irreversible actions.
- Minimum interactive target: 44 × 44 px where practical.

### Cards and data surfaces
- Use consistent card padding (16–24 px).
- Keep title, key value, status, and supporting context visually distinct.
- Use tabular numerals for currency, dates, counts, and measurements.
- Show freshness/provenance for synchronized information: source, last updated, and whether data is live, cached, or historical.
- Empty states should explain what the domain does and how to connect it—never imply data exists when it does not.

### Forms
- Persistent labels; placeholders are examples, not labels.
- Explain why sensitive permissions or credentials are requested.
- Show validation inline and preserve entered data after recoverable errors.
- Distinguish save, sync, revoke, and delete actions.

### Charts
- Use domain accent colors only for series identity; use semantic colors for status.
- Label units, date ranges, and source. Avoid 3D charts and decorative gradients.
- Provide a table or text alternative for important values.
- Never imply precision beyond the source data.

### Motion
- Use restrained 120–200 ms transitions for hover, focus, and surface changes.
- Avoid ambient pulsing, scanning beams, radar sweeps, or surveillance-inspired animation.
- Respect reduced-motion preferences. Motion must never be the only way state is communicated.

## 8. Iconography and imagery

Use a consistent rounded-line icon family (Lucide-style) with 1.75–2 px strokes. Icons should be simple, recognizable, and paired with labels when meaning is not universal. Avoid eye icons everywhere; reserve the eye/shield motif for the product identity.

Photography should feel candid, warm, and domestic—not stock-photo-perfect. Use real household contexts and consent-aware imagery. Avoid CCTV cameras, facial-recognition overlays, tactical shields, locks covering every screen, and hacker-green code.

## 9. Accessibility and trust
- Meet WCAG 2.2 AA for text, controls, focus indicators, and status communication.
- Provide a visible keyboard focus ring using a high-contrast teal/blue outline with offset.
- Never use color as the only indicator of status or domain.
- Use plain-language explanations for data collection, sharing, retention, and AI access.
- Make account ownership and data-subject scope explicit.
- Distinguish local storage from information sent to a cloud AI or external provider.
- Never claim that home hosting means information sent to an AI service stays exclusively local.
- Do not market the product as unhackable or guarantee safety.

## 10. Product writing examples
| Prefer | Avoid |
|---|---|
| “Last synced 12 minutes ago” | “Everything is up to date” when not verified |
| “Connect your health provider” | “Give us access to all your data” |
| “Shared with two household members” | “Everyone can see this” |
| “This request sends selected details to your AI assistant” | “Your data never leaves home” |
| “No bills have been connected yet” | “You have no bills” |

## 11. Design tokens

Starter CSS custom properties (adapt names to the app's eventual design system):

    :root {
      color-scheme: light;
      --ge-brand-950: #101C2C;
      --ge-brand-900: #172638;
      --ge-brand-800: #22364A;
      --ge-teal-600: #087F80;
      --ge-teal-500: #12A6A0;
      --ge-teal-300: #63D2C5;
      --ge-amber-500: #E7A947;
      --ge-cloud-100: #F2F6F8;
      --ge-white: #FFFFFF;
      --ge-text: #172638;
      --ge-text-muted: #647789;
      --ge-border: #DCE5EA;
      --ge-success: #237A57;
      --ge-warning: #A96512;
      --ge-danger: #B64242;
      --ge-info: #286A9B;
      --ge-radius-control: 8px;
      --ge-radius-card: 12px;
      --ge-radius-panel: 16px;
      --ge-space-unit: 4px;
      --ge-font-sans: Inter, ui-sans-serif, system-ui, sans-serif;
      --ge-font-mono: 'JetBrains Mono', ui-monospace, monospace;
    }

    [data-theme='dark'] {
      color-scheme: dark;
      --ge-text: #F2F6F8;
      --ge-text-muted: #B8C6D2;
      --ge-border: #304457;
      --ge-surface: #172638;
      --ge-canvas: #101C2C;
      --ge-success: #65C99A;
      --ge-warning: #F0BD69;
      --ge-danger: #F08B88;
      --ge-info: #82BCE8;
    }

The tokens are design guidance, not an assertion that a frontend framework or theme implementation already exists.

## 12. Deliverables and future extensions

This proposal includes SVG source artwork for the primary symbol, monochrome symbol, and horizontal wordmark. Next implementation steps, once the direction is approved:
1. Build a responsive brand specimen page in the actual frontend.
2. Generate platform-specific favicon, PWA, desktop, and mobile icon packages from the SVG master.
3. Add light/dark theme tokens to the frontend's native styling system.
4. Test contrast and component states in the implemented UI.
5. Revisit domain accents when the Lens navigation and charting needs are implemented.

---

**Design principle:** GuardianEye should feel like a steady hand on the household's shoulder—not an eye watching over its shoulder.

## 11. Refined mark exploration — inward lock

The refined concept is captured in **guardian-eye-mark-refined.svg**. It retains the shield but makes the eye the central signature.

### Design rationale
- The upper eye contour resolves into a subtle downward point.
- The lower contour answers with an upward point.
- These opposing gestures suggest focus gathering inward around the pupil: a visual expression of “locking in” on what matters.
- The eye contour uses muted bronze rather than bright white or saturated teal. Bronze is a fine-line garnish, not a dominant metallic effect.
- The pupil remains quiet and restrained, with a small patina-teal center.
- The shield uses layered midnight tones and a fine bronze perimeter.

### Refinement rules
- Keep the inward arrow geometry integrated into the eye contour; do not add detached arrow icons.
- Avoid gradients, glow, bevels, metallic 3D effects, or tiny decorative lines in production variants.
- At 16 px, simplify or omit the glint before sacrificing the eye silhouette.
- The mark should read as attentive stewardship and focused protection, never as a camera lens or surveillance target.
- Treat this as the preferred exploration pending visual review; the original mark remains available for comparison.
