# SafePermit theme toggler — HTML, CSS and JavaScript

The animated theme control uses the existing SafePermit stack only. It has no React, Tailwind, TypeScript, Vite, npm packages or build step.

## Files

- HTML: the existing button in `shared/components/navbar.html`, with `data-sp-theme-toggle`, `data-sp-theme-icon` and `data-sp-theme-label`.
- JavaScript: `shared/js/theme.js` enhances existing controls and loads its stylesheet relative to the script URL, including deployment subpaths.
- CSS: `shared/css/animated-theme-toggler.css` supplies the circular View Transition layering and keyboard focus styles. Existing navbar styling remains in place.
- Icons: the existing local `SafePermitIcons` sun/moon glyphs.

Serve the project through HTTP as described in README.md and click the current navbar theme button. No dependency installation is needed.

The control uses `data-theme="light|dark"`, preserves the `safePermitTheme` preference, dispatches `safepermit:themechange`, and synchronizes other tabs. Arabic and English action labels follow the selected theme and language.

Where supported, the new theme expands in a circle from the clicked button over 1300ms with ease-in-out timing and the icon changes over 240ms. Reduced motion and unsupported or rejected View Transitions use a direct change. Repeated clicks during a transition are ignored; blocked storage does not prevent changing the current display.

All interactive theme controls use the same transition coordinator: navbar buttons call `SafePermitTheme.toggleTheme(button)` and light/dark preferences in every role workspace call `SafePermitTheme.setThemeAnimated(theme, button)`. Selecting the already active preference does nothing. `SafePermitTheme.setTheme` remains the immediate programmatic setter. Nothing in this display control changes identity, permissions or permit state.

## Verification

```powershell
node --test tests/animated-theme-toggler.test.cjs
node --test --test-concurrency=1 tests/*.test.cjs
```

Browser tests cover real transitions, persistence, Arabic labels, language changes, reduced motion, missing APIs, storage failure, rejected transitions, duplicate clicks and storage-event synchronization.
