# 36 — A5 defects found in the real-browser walkthrough

- **Source:** the A5 walkthrough (report 35), 2026-11-20, build `0ddaac6`, database `SafePermit_Demo_A4Run1`, Google Chrome 157.
- **Scope of this file:** confirmed defects only. Observations that are not defects (skip link, draft prompt, one-click activation, throttled loader) are in report 35, section 7. Nothing was fixed in A5; no application code was changed.
- **Evidence:** screenshots are in `docs/qa/a5/screens` (git-ignored); the contrast scan output is `docs/qa/a5/contrast-scan.json`.
- **Method:** text contrast is measured from computed styles (text colour composited over the nearest opaque background) at the time of the scan. WCAG 2.x thresholds: 4.5:1 for normal text, 3:1 for large text. This is an automated measurement, not a conformance audit.

| ID | Summary | Severity | Blocks A6 |
|---|---|---|---|
| D1 | Risk-level text on the Supervisor, Safety and Admin review pages is unreadable in the light theme | High | Was **yes**; **fixed** (section D1, "Fix") |
| D2 | The orange "AI · Advisory" badge and panel eyebrow have very low contrast on light backgrounds | Medium | No |
| D3 | Muted counters and small badges fall below the contrast minimum | Low | No |

## D1 — Risk-level pill is unreadable in the light theme (FIXED; blocked A6)

- **Where:** the "RISK LEVEL" pill on the permit review pages: `/supervisor/review-permit/`, `/safety/review-permit/`, `/admin/review-permit/`.
- **Observed:** white text on a pale tinted background.

  | Page | Element | Text | Colour on background | Contrast |
  |---|---|---|---|---|
  | Supervisor review of PTW-1208 | `.review-risk--high` | High | `rgb(255,255,255)` on `rgb(251,232,232)` | **1.18:1** |
  | Safety review of PTW-1208 | `.safety-risk--low` | Low | `rgb(255,255,255)` on `rgb(232,243,237)` | **1.14:1** |
  | Admin review of PTW-1208 | `.admin-risk--low` | Low | `rgb(255,255,255)` on `rgb(232,243,237)` | **1.14:1** |

  In the dark theme the same pill measures 13.68:1 and is readable.
- **Steps to reproduce:** sign in as the demo Supervisor (or Safety Officer, or Admin), keep the light theme, open the review page of any permit that shows a risk level (for example PTW-1208), and read the "Risk level" pill in the dark header panel.
- **Evidence:** `D01-supervisor-risk-level-pill.png`, `D01-safety-risk-pill-low.png`, `D01-admin-risk-pill-low.png`.
- **Why it blocks A6:** the risk level is a decision datum on the pages where reviewers approve, return or reject, and it is effectively invisible in the default light theme. A presenter or an evaluator will see an empty-looking pill. The scan observed only the "High" and "Low" variants (those are the levels the demo data produces); the Medium and Critical variants were not observed and should be checked together with the fix.
- **Root cause:** in each review page's hero panel, a rule for the status boxes (`.review-hero__status > div > strong`, `.safety-review-hero__status strong`, `.admin-review-hero__status strong`) sets `color: white`. It has higher specificity than the pill's own colour (`.review-risk--*`, `.safety-risk--*`, `.admin-risk--*`), so the pill kept its pale tinted background and received white text.
- **Fix (2026-11-20, after the A5 report):** three CSS files only, no HTML, JavaScript or token change: `supervisor/review-permit/review-permit.css`, `safety/review-permit/review-permit.css`, `admin/review-permit/review-permit.css`. A scoped rule per risk level restores the pill's own text colour inside the hero. Light theme uses slightly deeper shades of the status hues (`#276B4B` low, `#8F5017` medium, `#A63F3F` high and critical); the dark theme uses the shared status tokens, as before. The shared tokens were not changed because they give only 3.6:1 to 4.5:1 on these tints and are used across the site (see D3).
- **Verification after the fix (Chrome 157, demo host on `SafePermit_Demo_A4Run1`):** 60 measurements (three pages x low, medium, high, critical x English and Arabic x light and dark; the real pill on PTW-1208 plus injected variants for the levels the demo data does not show) are all **5.23:1 or better** (minimum by level: low 5.61, medium 5.66, high 5.23, critical 5.23). The real pills now read 5.23:1 (High, Supervisor) and 5.61:1 (Low, Safety and Admin) in the light theme, 5.66:1 and 6.33:1 in the dark theme. Screenshots: `D1-fixed-supervisor-review-light.png`, `D1-fixed-safety-review-light.png`, `D1-fixed-admin-review-light.png` and the `-ar-dark` variants; numbers in `docs/qa/a5/d1-after-fix.json`.
- **Tests after the fix:** the complete front-end group, 558 of 558 (0 failed, cancelled or skipped), and the server/browser tests that exercise these pages (`p7-journey`, `p7b-journeys`, `ui-supervisor`, `ui-admin-safety`, `permit-evidence`), 32 of 32. The complete two-round acceptance run was **not** repeated for this three-file CSS change.

## D2 — Orange advisory labels have very low contrast on light backgrounds

- **Where:** the advisory panel on the Admin review page (`/admin/review-permit/`), light theme.
- **Observed:**
  - `.sp-ai-role__badge` "AI · Advisory": `rgb(255,155,81)` on `rgb(255,240,229)`, **1.87:1**.
  - `.sp-ai-role__eyebrow` "Automated final-review checks": `rgb(255,155,81)` on white, **2.09:1**.
- **Evidence:** `D02-admin-ai-advisory-badge.png`.
- **Impact:** these are the labels that tell a reader the panel is advisory and automated. They are hard to read but the panel itself and the page text around it say the same in normal-contrast text. Does not block A6; fix together with D1. The same classes may appear on the other roles' panels; only the Admin page was flagged by the scan.

## D3 — Muted counters and small badges below the minimum

- **Where and observed:**
  - Supervisor dashboard, lane counters (`.spc-num` in `.spf-lane__count`) showing "0": 2.00:1 in the light theme and 2.51:1 in the dark theme (large text: 3:1 required).
  - A numeric badge ("2") on the review pages of all three review roles, light theme: 3.58:1 (4.5:1 required).
  - Worker pages, dark theme: "1 hazard" (`.details-count`) and an information icon, `rgb(255,155,81)` on `rgb(59,77,86)`: 4.22:1 (4.5:1 required).
- **Impact:** low; the values are secondary and the information is repeated elsewhere. Does not block A6.

## Not confirmed (needs a human or another method)

The scan also flagged text whose computed colour is transparent or that sits on images and gradients, so its contrast could not be judged from styles: the public navigation links (letter-swap animation), the home hero text, and 114 further items on image or gradient backgrounds. These are **not** reported as defects. They need a visual check in both themes by a person.
