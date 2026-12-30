# Normetry Design System

![Approved reference](reference.png)

`reference.png` is the approved mock and the source of truth for look and feel. This file turns it into exact values and rules. When they disagree, the image wins on appearance and this file wins on numbers — then fix this file. One exception: the logo. The mock still shows the old geometric N, and the logo in [`brand/`](brand/README.md) supersedes it.

> **Content in the mock is placeholder.** ISO 27001 controls, "Acme Corporation", "Jane Cooper" and the dates only illustrate layout. Normetry's real domain is food-safety regulation (FDA Food Code, EU Regulation 852/2004, Anvisa RDC 216/2004): keep the layout and style, swap the content.

## 1. Brand

- **Logo:** an "N" drawn as a document: text lines cut into the left stem and a folded top-right corner, filled with a mint-light → mint → teal gradient, followed by the wordmark "Normetry" in Inter semibold (white on dark). The brand files outline Inter Display; the app sets live Inter SemiBold, about 6% wider. Mark alone is used in compact places (chat avatar, panel headers, favicon). Files, construction, colors and usage rules: [`brand/README.md`](brand/README.md). Wherever the symbol's box is 40px or less (the sidebar at 28px, the sign-in screen at 40px, the chat avatar at 18px, the favicon), use the compact mark (three lines). In code: `src/web/src/ui/Logo.tsx`.
- **Tagline:** "Understand Regulations. Stay Ahead."
- **Mood:** dark, calm, precise. Deep navy surfaces, **one** mint accent for action, blues for data, status colors only for status.

## 2. Color tokens

Values sampled from the rendered mock. The mock's palette card labels slightly different hexes (Teal `#103846`, Navy `#172B3A`, Mint `#35B6A1`, Slate `#F4F7FB`); the UI itself is drawn with the values below, so these are canonical.

### Surfaces

| Token | Hex | Use |
|---|---|---|
| `--bg-canvas` | `#010A18` | page background, behind the app frame (subtle radial glow `--canvas-glow` toward the bottom right) |
| `--canvas-glow` | `#001427` | the radial glow on `--bg-canvas` (auth screens) |
| `--bg-sidebar` | `#010D1B` | sidebar |
| `--bg-app` | `#04192E` | main content area |
| `--bg-card` | `#06182E` | cards |
| `--bg-inset` | `#041425` | table body, inner panels, inputs |
| `--bg-elevated` | `#0C203B` | AI Assistant card, assistant chat bubble, dropdowns, popovers, dialogs |
| `--bubble-user` | `#024265` | user chat bubble (white text, 10.6:1), sampled from the mock |
| `--border` | `#0E233C` | 1px borders of cards and dividers (only 1.1:1 against `--bg-card`, so never the only edge of a form field) |
| `--scrim` | `--bg-canvas` at 70% (`rgb(1 10 24 / 0.7)`) | behind a modal drawer or dialog |

### Brand and text

| Token | Hex | Use |
|---|---|---|
| `--mint` | `#0DC6CE` | primary button, send button, radial progress, links ("View source →"), focus ring, active step |
| `--mint-hover` | `#09B9B8` | hover / pressed of mint elements |
| `--on-mint` | `#06283A` | text and icons on mint (dark, never white) |
| `--teal` | `#005E7A` | active sidebar item background |
| `--teal-border` | `#2E7D99` | secondary button and outlined action borders; 1px border of inputs, textareas and selects (3.8:1 against `--bg-card`) |
| `--teal-deep` | `#064C5E` | "NEW" badge background and open citation chip (mint text, 4.5:1); quote highlight (white text) |
| `--logo-mint-light` | `#4FE6DE` | logo gradient start only, never UI |
| `--logo-fold` | `#A6F5EF` | the logo's folded corner only, never UI |
| `--text-primary` | `#FFFFFF` | titles, KPI values, table primary text |
| `--text-secondary` | `#A9B8CC` | subtitles, card labels, legend labels |
| `--text-muted` | `#6B7F99` | table headers on `--bg-inset`, captions and timestamps on the sidebar; only on `--bg-sidebar` and `--bg-inset` |

### Status (compliance state, deltas, and Attention such as a Failed ingestion)

| Token | Hex | Use |
|---|---|---|
| `--success` | `#03DA96` | Compliant, positive delta (↑) |
| `--warning` | `#F2AE13` | Partially Compliant, Attention; a Failed ingestion (it needs attention, see Ingestion status pill); an overdue action or an expired document |
| `--danger` | `#ED3F45` | Non-Compliant, negative delta (↓) |
| `--neutral` | `#5B6B82` | Not Applicable, empty-state icons; graphics only, never text |
| `--alert` | `#F4C33A` | "!" badge on change-monitor documents |
| `--info` / `--info-bg` | `#0DECFF` / `#06315E` | time badges such as "In 14 days" |

**Contrast rule.** `--text-muted` reaches 4.5:1 only on the darkest surfaces, so it is used on `--bg-sidebar` and `--bg-inset` and nowhere else; on `--bg-app`, `--bg-card` and `--bg-elevated` use `--text-secondary`. `--neutral` is for graphics (icons, chart segments, status glyphs), never for text.

### Data visualization

| Token | Hex | Use |
|---|---|---|
| `--chart-1` | `#0084ED` | progress bars, area-chart line |
| `--chart-2` | `#23B6FD` | donut main segment, sparklines |
| `--chart-area` | `#0084ED` → `#012649` | area fill: vertical gradient to transparent |
| `--chart-danger` | `#ED3F45` | non-compliant segment, negative sparkline |
| `--chart-neutral` | `#5B6B82` | N/A segment |
| `--chart-track` | `#0C1E36` | progress bar and radial track |

```css
:root {
  --bg-canvas: #010a18; --bg-sidebar: #010d1b; --bg-app: #04192e; --bg-card: #06182e;
  --bg-inset: #041425; --bg-elevated: #0c203b; --border: #0e233c; --bubble-user: #024265;
  --canvas-glow: #001427; --scrim: rgb(1 10 24 / 0.7);
  --mint: #0dc6ce; --mint-hover: #09b9b8; --on-mint: #06283a;
  --teal: #005e7a; --teal-border: #2e7d99; --teal-deep: #064c5e;
  --logo-mint-light: #4fe6de; --logo-fold: #a6f5ef;
  --text-primary: #ffffff; --text-secondary: #a9b8cc; --text-muted: #6b7f99;
  --success: #03da96; --warning: #f2ae13; --danger: #ed3f45; --neutral: #5b6b82;
  --alert: #f4c33a; --info: #0decff; --info-bg: #06315e;
  --chart-1: #0084ed; --chart-2: #23b6fd; --chart-track: #0c1e36;
  --radius-card: 12px; --radius-control: 10px; --radius-sm: 8px; --radius-pill: 9999px;
}
```

shadcn/ui mapping: `--background` = `--bg-app`, `--card` = `--bg-card`, `--popover` = `--bg-elevated`, `--primary` = `--mint`, `--primary-foreground` = `--on-mint`, `--border` = `--border`, `--input` = `--teal-border`, `--ring` = `--mint`, `--muted-foreground` = `--text-secondary`. No `--destructive`: red is for status only, so there are no red buttons. A destructive action is confirmed in an alert dialog whose primary button names the verb ("Delete"). Dark theme only for now. `--text-muted` has no shadcn alias: components use it explicitly (`text-text-muted`), and only on `--bg-sidebar` and `--bg-inset`.

**Hover.** There is no `--bg-hover` token and no separate hover color: nav items, list rows and buttons on `--bg-sidebar`, `--bg-app` or `--bg-card` hover to `--bg-elevated`; items inside an `--bg-elevated` popover or menu hover to `--bg-inset`.

**Inside `--bg-elevated`.** `--border` and `--bg-elevated` are nearly the same color, so inside an elevated surface (assistant bubble, dialog, popover) dividers and the small ring's track use `--bg-inset` instead.

**Radii.** `--radius-card` 12px for cards, `--radius-control` 10px for buttons, inputs, nav items and popovers, `--radius-sm` 8px for icon tiles, dropdowns and items inside popovers, `--radius-pill` for avatars, pills and rings.

## 3. Typography

- **Font:** Inter, everywhere. Tabular numbers (`font-variant-numeric: tabular-nums`) for KPIs, tables and percentages.
- **Scale:**

| Role | Size / weight | Example |
|---|---|---|
| Page greeting | 22px / 600 | "Welcome back, Jane" |
| Top bar page title | 15px / 600 | "Overview" |
| KPI value | 28px / 700, 36px line height (`--text-kpi`) | "87%", "114 / 133" (the "/ 133" part is 20px / 500) |
| Progress value | 20px / 700, 28px line height (`--text-value`) | the radial progress percentage; the "/ 133" part of a KPI value |
| Card title | 14–15px / 600 | "Compliance Progress" |
| Body / nav / table | 12–13px / 400–500 | nav items, table rows |
| Caption / delta / axis | 11px / 400–500 | "12% vs last month" |
| Form field below 640px | 16px (`--text-field`) | text typed into an input or textarea on a phone; iOS zooms into smaller fields on focus. From 640px fields use the body size. |
| Auth introduction | 40px / 600, 48px line height, no letter-spacing (`--text-auth-hero`) | the brand tagline beside the Keycloak sign-in card, from 1024px. Below 1024px the introduction is hidden, and the wordmark and tagline (13px, `--text-secondary`) sit above the card |

## 4. Layout

- **App frame:** sidebar 220px fixed + content, filling the viewport. Content padding 20px (16px below 640px); gap between cards 16px. Below 1024px the sidebar becomes a modal drawer from the left over `--scrim`, opened from a menu button in the top bar.
- **Sidebar (top → bottom):** logo · tenant label (building icon + name, static, no border) · establishment switcher (type icon, name, chevron; transparent, 1px `--teal-border`, `--radius-control`; always shows the selected establishment, the remembered one else the first in the list, with no placeholder and no pick-first screen) · navigation · flexible space · user card (avatar, name, email, chevron).
- **Navigation:** icon (outline, 18px) + label. Active item = `--teal` filled, rounded 10px, white (`--text-primary`) label and icon. Items: Overview (Lucide `House`), Establishments, Compliance, **Documents** (Lucide `FileText`), **Simulated Inspection** (Lucide `ClipboardCheck`), Audit Management, Regulatory Library, Change Monitor, Reports, Settings, plus **Ask the Regulation** (Lucide `MessagesSquare`), which replaces the AI Assistant card: the card is not built. Items whose screen does not exist yet, or that the user's permissions do not allow, are hidden, not disabled. Today the nav reads Overview · Ask the Regulation · Documents · Simulated Inspection · Settings.
- **Top bar:** 56px tall, no border. Page title left; search field ("Search anything…", ⌘K hint) · notification bell · avatar right.
- **Page header:** greeting + one-line subtitle on the left; secondary action ("Export Report", icon + text) then primary action ("+ Add Evidence") on the right.
- **Overview grid:** 1. KPI row: four equal cards (Compliance, Open actions, Findings to review, Documents to renew), three per row when a permission hides some; two per row below 1280px, one below 640px. 2. Verdicts donut (1/3) + results by theme table (2/3); stacked below 1280px. 3. Compliance over time (5/12) + expiring documents (3/12) + top risk themes (4/12); below 1280px the chart takes the full width and the other two share a row, one column below 768px.
- **Feature panels** (Ask the Regulation, Simulated Inspection, Change Monitor) use the same card language. The mock's icon rail beside Ask the Regulation is not built: the app sidebar replaces it, as it replaces the AI Assistant card.
- **Ask the Regulation:** three cards in a row with a 16px gap, filling the height of main; main does not scroll, each card scrolls on its own. Conversation list 240px | conversation (flex; message column max 720px, centered) | source panel 360px, inline only while open.
  - from 1280px: all three inline;
  - 768–1279px: the source panel becomes a modal sheet from the right, 400px;
  - below 768px: the conversation list becomes a modal sheet from the left (280px, max 85vw), opened from the conversation header; the source sheet is full screen below 640px.
- **Simulated Inspection:** history and inspection pages scroll in main like Documents. A finding opens in a modal sheet from the right at every width, 480px (full screen below 640px), so the findings table keeps the full width.

## 5. Components

| Component | Spec |
|---|---|
| **Card** | `--bg-card`, 1px `--border`, radius 12px, padding 16–20px. Title top-left (14–15px/600); optional control top-right (dropdown or outlined "View all →" button). No heavy shadows. |
| **KPI card** | label (secondary) + icon in a 28px rounded-square tile top-right (mint/blue outline icon) · value · delta row (↑ `--success` / ↓ `--danger` + "vs last month" in `--text-secondary`) · sparkline bottom-right **or** a progress bar. The row is a `<dl>`: the label (with the tile) is the `<dt>`, the value and the footer are `<dd>`s. The footer holds a delta, a status pill with a caption ("3 overdue", "2 expired"), or a caption. The icon tile is the 28px `--bg-inset` tile with a 1px `--border` and a `--chart-2` icon. |
| **Primary button** | `--mint` fill, `--on-mint` text 13px/600, radius 10px, height 36px, optional leading icon (+). One per view; a pending confirmation card in an answer has its own primary ([`chat-confirmation-card.md`](chat-confirmation-card.md)). |
| **Secondary button** | transparent, 1px `--teal-border`, white text, radius 10px, optional leading icon. |
| **Text action** | a secondary inline action shown as a link, never the view's primary: mint 12px/500 (13px/500 when it stands alone, as "Open the official page"), no fill or border, underline on hover, --radius-sm focus ring, at least 24px tall when it is a button beside text (WCAG 2.5.8). Examples: "Edit expiry date", "Open document", "Choose another file". |
| **Disabled control** | a control that is unavailable stays focusable (`aria-disabled`, not `disabled`), shows at 50% opacity and does not change on hover. Contrast rules exempt it. |
| **Status pill** | fully rounded, 1px border in the status color, background = status color at ~10% opacity, text in the status color 11–12px/500, leading glyph: ◆ diamond for Compliant and Attention/Partially Compliant, ● dot for Non-Compliant, ⊘ for Not Applicable. Non-Compliant text is `--text-primary`: `--danger` on its 10% fill is 4.3:1, and 4.2:1 on the `--bg-elevated` row hover. Its border, dot and fill stay `--danger`. Inspection verdicts read Compliant (◆ `--success`), Non-compliant (● `--danger`) and Insufficient evidence (the Attention style). |
| **Ingestion status pill** | a document version's processing state, never a compliance state, so no green or red: the Status pill shape (20px, `--radius-pill`, 1px border, 11px/500, a 12px leading glyph and the label). **Waiting** (Uploaded): `--neutral` border, `--neutral` at 10% fill, `--text-secondary` text, `Clock` glyph. **Processing**: mint border, text and arc, mint at 10% fill, 12px Small ring (static under reduced motion). **Indexed**: `--teal-border` border, white text, transparent fill, mint `CircleCheck`, as the Checklist's done. **Failed**: the Attention style (`--warning` border and text, `--warning` at 10% fill, ◆ drawn at 10px, filled, which balances the 12px outline glyphs). A caption under it (11px `--text-secondary`) gives the failure reason or the version in flight. An inspection's status reuses the four variants: Waiting (Requested), Running (the Processing style), Completed (the Indexed style), Failed. |
| **Review status pill** | A finding's review state, not compliance, so no green or red; the Ingestion pill's shape. **Pending**: the Waiting style. **Accepted**: the Indexed style. **Edited**: the Indexed style with a mint `Pencil`. **Rejected**: `--teal-border` border, `--text-secondary` text, transparent fill, `CircleX` in `--text-secondary`. |
| **Time badge** | `--info-bg` fill, `--info` text, radius 6px, 11px ("In 14 days"). Its 6px radius is `--radius-sm` in the build (no 6px token). An open action past its due date shows the Attention status pill "Overdue" instead, and an expired document the Attention status pill "Expired". |
| **"NEW" badge** | `--teal-deep` fill, mint text, uppercase 10px/700, radius 4px. |
| **Dropdown / select** | `--bg-inset`, 1px `--teal-border`, radius 8px, chevron right ("ISO 27001:2022 ⌄", "6 Months ⌄"): the compact filter in a card header. 36px tall, padding 0/10, 12px/500 white text. A native `<select>`; without a visible label it gets an `aria-label` ("Filter by verdict"). |
| **Form select** | a select used as a form field follows the Text field: native `<select>`, 44px, `--bg-inset`, 1px `--teal-border`, `--radius-control`, no native arrow (`appearance: none`) and a 16px `ChevronDown` in `--text-secondary` at the right; a placeholder option ("Choose a type") in `--text-secondary`. Label, hint and error as the Text field. |
| **Table** | header row in `--text-muted` 11px; rows 12px with 1px `--border` separators, no zebra; columns: ID · name · status pill · progress bar + % · count · date. |
| **Progress bar** | 6px high, `--chart-track` track, `--chart-1` fill, rounded; percentage to the right in white. |
| **Donut** | thick ring (~18% of radius), big centered value + caption; legend to the right: color dot · label · % · (count). Segments start at 12 o'clock with 2px gaps between them. Inspection verdicts: Compliant `--chart-2`, Insufficient evidence `--chart-1`, Non-compliant `--chart-danger`. The ring and its center are decorative; the legend list is the text equivalent. Below a 384px-wide card the legend goes under the ring. |
| **Area chart** | single series, `--chart-1` line 2px with dot markers, gradient fill, 0–100% axis and month labels in `--text-secondary`. Inline SVG. X is the order of the points, evenly spaced, labelled with dates: the first and the last always, all of them when the chart is at least 512px wide and there are six or fewer. 8px dots. The chart is a `role="img"` with a summary sentence, followed by a "Show the data" disclosure holding the values as a table. |
| **Ranked list** | An `<ol>` of rows at least 56px tall, divided by 1px `--border`: a 24px `--bg-inset` disc with the rank (12px/600, tabular, hidden from screen readers; the list numbers it), the name 13px/500 white and a 12px `--text-secondary` line. No bar when the score has no unit. |
| **Skeleton** | loading placeholder bars and tiles in `--bg-elevated`, `--radius-sm`, with a gentle opacity pulse (none under reduced motion); the container has `aria-busy="true"` and a visually hidden loading label. |
| **Small ring** | indeterminate progress, 16px: 2px `--bg-elevated` track with a mint arc, spinning; static under reduced motion. Next to a status text, for example "Signing you in…". Inside `--bg-elevated` the track is `--bg-inset`; on a mint button the track is `--mint-hover` and the arc `--on-mint`. A 12px ring (same 2px track) is the glyph of the Processing ingestion pill. |
| **Radial progress** | A 120px ring with a 10px stroke and round caps: `--chart-track` track, mint arc from 12 o'clock. Centered %: white, `--text-value`, tabular, rounded down. Below it, a 13px/600 white status line and 12px `--text-secondary` lines. `role="progressbar"` with the count as `aria-valuetext`. The arc animates between values (300ms; none under reduced motion). |
| **Stepper** | An `<ol>` of 20px numbered circles joined by 1px lines on an `--bg-inset` strip (`--radius-sm`, padding 8/12). **Done:** mint disc with an `--on-mint` `Check`, then a mint line. **Current:** 1px mint ring, white number, 12px/600 white label, `aria-current="step"`. **Upcoming:** `--bg-elevated` disc, `--text-secondary` number and label, `--neutral` line. Hidden "Done:" before done labels. Below 640px only the current label shows; the others stay for screen readers. |
| **Inline notice** | a note inside a card about its content, such as the chat's quota or a version that is processing: `--bg-inset`, `--radius-sm`, padding 12, a 16px icon in `--text-secondary` (or the Small ring), a 13px/600 white title and 12px `--text-secondary` lines, each its own paragraph; optionally a secondary button. No status colors. |
| **Drop zone** | a native button that opens the file picker, so the keyboard path is Enter or Space; dropping a file on it is a pointer shortcut. At least 128px tall, `--bg-inset`, 1px dashed `--teal-border`, `--radius-control`, padding 16, centered: 20px `Upload` in `--text-secondary`, a 13px/500 white line ("Choose a file or drop it here") and a 12px `--text-secondary` hint (formats and limits). Hover: solid `--teal-border`. While a file is dragged over it: solid mint border and `--teal-deep` fill, with no transition. Once a file is chosen it shows one row: 20px `FileText`, the name (13px/500, truncated), the size (12px `--text-secondary`, tabular) and "Choose another file" (12px/500 mint). Its error and hint are linked with `aria-describedby`. |
| **Checklist** | A 16px glyph, a 13px `--text-secondary` label, and an optional 12px `--text-secondary` tabular count on the right ("4 of 7"). **Done:** mint disc with an `--on-mint` `Check`. **In progress:** the 16px Small ring. **Not started:** `Circle` in `--neutral`. A hidden "Done:", "In progress:" or "Not started:" before the label. |
| **Chat** | user bubble right-aligned, `--bubble-user` fill, white 13/20 text, `--radius-control`, padding 10/14, max 85% of the column, with a 32px initials avatar on `--teal` to its right. Assistant bubble left after a 32px N-mark avatar (`--bg-elevated` circle): `--bg-elevated`, 1px `--border`, `--radius-card`, padding 16; each claim a paragraph followed by its citation chips. The bubble holds an answer's parts in one column, in arrival order: claims, record blocks and their notices ([`chat-organization-records.md`](chat-organization-records.md)), confirmation cards ([`chat-confirmation-card.md`](chat-confirmation-card.md)) and a `needs_target` notice with its titles ([`chat-more-actions.md`](chat-more-actions.md)), 12px between claims and 16px around a record block, a notice or a confirmation card. Input: auto-growing textarea (1–6 lines, min 44px) on `--bg-inset`, 1px `--teal-border`, `--radius-control`, with a 32px round `--mint` send button and an `--on-mint` icon inside it at the bottom right (the mock draws it blue with a white arrow; one accent wins). |
| **Record block** | the organization's own records inside the assistant bubble, never a rule: an `--bg-inset` panel, `--radius-sm`, no border. Header (padding 12/12/8): a 16px `Database` in `--text-secondary`, the label "Your organization's records" 11px/500 `--text-secondary`, the title 13px/600 white and, on its right, a 12px `--text-secondary` tabular count. Body: a table, list or definition list in a scroller at most 320px tall, the table header sticky, at most 100 rows; the scroller takes a tab stop (focus ring inset) only when it overflows. Footer (padding 8/12/12): 11px `--text-secondary`, tabular, "Read {date and time}. These records may have changed since." A `role="group"` named by the label and the title and described by the footer. Its notices (not allowed, not available) are the Inline notice with `Lock` or `CircleAlert` ([`chat-organization-records.md`](chat-organization-records.md)). Two optional props serve the confirmation card: `icon` (a Lucide icon, `Database` by default) and `bounded` (`true` by default; `false` drops the 320px maximum height, the scroller and its tab stop). A third, `busy`, sets `aria-busy` on the group. |
| **Confirmation card** | an action the assistant proposes and the user confirms, inside the assistant bubble: the Record block frame with a 16px `UserCheck`, the label "Proposed action" and the core's title, unbounded (no scroller around its buttons). Body: the core's details as a `<dl>` (label 12px `--text-secondary`, value 13px white; a 1:2 grid from 640px, stacked below), a 13px `--text-secondary` responsibility sentence, then Cancel (secondary) and the confirming primary that names the action ("Start inspection"), 36px, right-aligned and 8px apart, stacked at full width below 640px with Cancel first. Footer: "You can confirm until {date and time}.", with no countdown. A refusal shows as an Inline notice above the buttons; when the profile no longer allows the action (a 403), or the action can no longer succeed (its record is gone, or the change no longer validates), Confirm, the sentence and the footer go and Cancel stays; a loading or decided card replaces the sentence, buttons and footer with one Inline notice as its status row (Small ring, mint `CircleCheck`, `CircleX`, `TimerOff`, `CircleAlert`). No status colors and no border. The content is always the core's, never the stream's ([`chat-confirmation-card.md`](chat-confirmation-card.md)). |
| **Citation chip** | button, 28px tall, padding 0/10, `--radius-sm`, 1px `--teal-border`, transparent; mint 12px/500 label "View source · {section}" and a 14px arrow. Hover `--bg-inset` (inside an elevated bubble). Open (`aria-expanded`): `--teal-deep` fill, 1px `--mint` border (the fill alone is only 1.7:1 against the bubble), mint text. A long label truncates at the chip width. A citation of the establishment's own document leads with a 14px mint `FileText` and reads "{title} · {section}" (the title alone without a section). Its accessible name starts with that label and adds "(this establishment's document)" ([`chat-document-citations.md`](chat-document-citations.md)). |
| **System message** | refusal, unavailable and connection messages inside the assistant bubble: 16px Lucide icon in `--text-secondary`, a 13px/500 white line, a 12px `--text-secondary` hint, optionally a secondary button ("Try again"). No status colors: these are not compliance states. |
| **Conversation list row** | min 48px, `--radius-control`; title 13px/500 white, one line; date 11px `--text-secondary`, tabular. Hover `--bg-elevated`. Selected = the nav-active style (`--teal` fill) with every line in `--text-primary` (`--text-secondary` on `--teal` is only 3.6:1). |
| **Source panel** | card (or sheet) with a sticky header ("Source" 15px/600 + close button), a scrolling body (source title 12px secondary · section 15px/600 · "Version · language" 11px secondary · the stored passage in an inset block, 13/20, in its original language) and a footer (mint "Open the official page" link with an external-link icon, 11px stored-copy caption). For a document: "Establishment document · {type}" 12px secondary · the title 15px/600 · "{section} · Version {n} · {language}" 11px. The footer is "Open document" (an in-app link with a 16px `FileText`, only with `documents.read`) and its stored-copy caption. |
| **Quote highlight** | `<mark>` in the source passage: `--teal-deep` fill, `--text-primary` text, no radius, decoration repeated across line breaks; hidden "Quoted passage:" / "End of quoted passage." around it for screen readers. |
| **Sheet** | Radix Dialog over `--scrim`, full height, `--bg-card`, 1px `--border` on the inner edge. From the left (`drawer-in`) or from the right (`sheet-in`: from `translateX(100%)`, 180ms ease-out). |
| **Tab strip** | `<nav>` of links under the top bar, 36px tall, padding 0/8, 13px/500, focus ring inset (the strip opens a scrolling main, which clips an outer ring). Active: white text, 2px `--mint` bottom border, `aria-current="page"`. Inactive: `--text-secondary`, white on hover. The strip has a 1px `--border` bottom edge and 16px below it. |
| **Tag** | a plain label such as "System" or a profile name: 20px tall, padding 0/8, `--radius-sm`, `--bg-inset` fill, `--text-secondary` 11px/500. Not a status, so no status colors. Reads on `--bg-card` and on `--teal`. |
| **Checkbox** | native `<input type="checkbox">`, 16px, `accent-color: --mint`, inside a `<label>` row at least 44px tall (padding 8, `--radius-control`, hover `--bg-elevated`). Label 13px/500 white; optional description 12px `--text-secondary`, linked with `aria-describedby`. A read-only row drops the input for a 16px `Check` (white) or `Minus` (`--text-secondary`) and a visually hidden "Granted:" or "Not granted:". An unchecked read-only row dims its label to `--text-secondary`, except in an action plan, where an open action matters as much as a done one and keeps white text. An action row's due badge sits outside the label row and joins the checkbox's `aria-describedby` after its description. An optional note under the description (16px `CircleAlert` in `--text-secondary` and a 12px white line, the Text field's error line) says what a granted row still needs; it joins `aria-describedby` after the description. |
| **Text field** | label 12px white above the input. Input 44px tall, `--bg-inset`, 1px `--teal-border`, `--radius-control`, padding 0/12; text 16px below 640px, 13px above. Optional hint 12px `--text-secondary`. Error: 16px `CircleAlert` in `--text-secondary` and a 12px white line, linked with `aria-describedby`, plus `aria-invalid`. No red. A multi-line field (`<textarea>`) has the same border and fill, a minimum height of 88px, padding 10/12, and resizes vertically. |
| **Form dialog** | Radix Dialog on the Alert dialog surface (below), max width 400 (480, scrolling inside itself on a short screen, when it holds an upload or more than three fields). Title 15px/600, the fields, an inline error above the buttons, then right-aligned Cancel (secondary) and the primary that names the action ("Create profile"). A dialog that edits existing values ("Edit finding") keeps its primary `aria-disabled` (the Disabled control style) until a value differs. |
| **Alert dialog** | Radix AlertDialog over `--scrim`: `--bg-elevated`, 1px `--border`, `--radius-card`, padding 20, max width 400; title 15px/600, body 13px `--text-secondary`; right-aligned Cancel (secondary, focused first) then the confirming primary button. Buttons inside it hover to `--bg-inset`. |
| **Change alert card** | "NEW" badge, title (white 16px/600), description (secondary), outlined "View Details →", document illustration with an `--alert` "!" badge; footer row with icon + "Impact: N establishments" + chevron. |
| **Icons** | Lucide, outline, 1.5px stroke, 16–20px, `--text-secondary` by default. Mint marks the active item only on plain (unfilled) icons; on the filled active nav item the icon is white (`--text-primary`) on `--teal`. |

## 6. Motion

Subtle and functional (Framer Motion): cards fade/slide in 150–200ms on load, chart lines draw once, streaming chat text appears word by word (each claim at about 25 words per second, claims queued in arrival order, its citation chips once it has finished; the whole claim at once under reduced motion; answers loaded from history show whole; a record block appears whole, with a fade, once every part before it has finished), radial progress animates between values. No bouncing, no parallax. Under `prefers-reduced-motion` nothing moves: no fades, slides, skeleton pulse or spinning.

## 7. Implementation stack (recommended by the reference)

React + TypeScript · Tailwind CSS · shadcn/ui · TanStack Query · Recharts · Framer Motion · Lucide React. The reference names Next.js; the web app is a Vite SPA in front of the .NET API instead ([ADR 011](../adr/011-web-app-is-a-vite-spa.md)). What is installed today: `src/web/CLAUDE.md`. Charts are inline SVG until one needs interaction that a few lines can't give; then Recharts.

## 8. Normetry screen inventory

Keycloak sign-in uses the same auth canvas, card, logo and form tokens. Its
44px-minimum controls accommodate touch input. Layout, states and accessibility:
[`keycloak-login.md`](keycloak-login.md).

| Screen | Built from |
|---|---|
| Overview | KPI row, verdicts donut, results by theme table, compliance over time, expiring documents, top risk themes ([`overview-screen.md`](overview-screen.md)) |
| Ask the Regulation | conversation list, chat with citation chips, source panel with the quoted passage in its original language (§4 layout); citations of the establishment's own documents have their own chip and panel ([`chat-document-citations.md`](chat-document-citations.md)); the organization's own records show as record blocks and notices in the answer ([`chat-organization-records.md`](chat-organization-records.md)); an action the assistant proposes shows as a confirmation card the user confirms or cancels ([`chat-confirmation-card.md`](chat-confirmation-card.md)); the actions on a document, a finding and an action item, and the notice that asks which record the user means, are in [`chat-more-actions.md`](chat-more-actions.md) |
| Documents | upload (drop zone, title, type, optional expiry date) + table with type, ingestion status pill, current version and expiry (Attention pill "Expired"; Time badge "Expires in N days" up to 30 days ahead; else the date), with an expiry filter (All documents · Expired · Expiring in 30 days); detail with the expiry line ("Edit expiry date") and the version history ([documents-screen.md](documents-screen.md)) |
| Simulated Inspection | History with Run inspection; stepper, radial progress and checklist by theme while running; findings table with verdict and review pills, a finding sheet with both quotes and Accept / Reject / Edit, and the action plan ([`inspection-screen.md`](inspection-screen.md)) |
| Change Monitor | change alert cards with impact footer |
| Settings | Profiles tab: profile list, permission editor, users and their profiles ([`profiles-settings.md`](profiles-settings.md)) |
| Establishments, Reports | same card + table language |
