# Tokens of the look

Generated from `src/Base.Ui/Kit/tokens.css`: do not edit. Write it again with `PARTS_INDEX_WRITE=1 dotnet test tests/Base.Tests --filter PartsIndex` (the test fails when this file is stale).
One line per custom property with its light value, and `dark:` when dark sets it differently; values are cut at 100 characters. Colours derive from `--accent-base`. The parts are in [PARTS-INDEX.md](PARTS-INDEX.md).

## Accent source

- `--accent-hue`: 286
- `--accent-from-hue`: oklch(0.55 0.25 var(--accent-hue))
- `--accent-base`: var(--accent-person, var(--accent-color, var(--accent-from-hue)))

## Surfaces

- `--bg`: light-dark(oklch(from var(--accent-base) 0.997 min(c, 0.003) h), oklch(from var(--accent-base) 0.11…
- `--surface`: light-dark(oklch(1 0 0), oklch(from var(--accent-base) 0.185 min(c, 0.016) h))
- `--surface-1`: light-dark(oklch(from var(--accent-base) 0.972 min(c, 0.02) h), oklch(from var(--accent-base) 0.22…
- `--surface-2`: light-dark(oklch(from var(--accent-base) 0.955 min(c, 0.026) h), oklch(from var(--accent-base) 0.25…
- `--surface-3`: light-dark(oklch(from var(--accent-base) 0.93 min(c, 0.032) h), oklch(from var(--accent-base) 0.295…
- `--surface-4`: light-dark(oklch(from var(--accent-base) 0.9 min(c, 0.038) h), oklch(from var(--accent-base) 0.34 m…
- `--text`: light-dark(oklch(from var(--accent-base) 0.18 min(c, 0.03) h), oklch(from var(--accent-base) 0.97 m…
- `--text-2`: light-dark(oklch(from var(--accent-base) 0.4 min(c, 0.04) h), oklch(from var(--accent-base) 0.84 mi…
- `--text-3`: light-dark(oklch(from var(--accent-base) 0.52 min(c, 0.04) h), oklch(from var(--accent-base) 0.72 m…
- `--line`: transparent
- `--line-2`: transparent
- `--line-strong`: var(--text-3)
- `--hair`: transparent
- `--edge`: transparent
- `--glass-edge`: transparent
- `--track`: light-dark(oklch(from var(--accent-base) 0.55 min(c, 0.15) h / 0.13), oklch(from var(--accent-base)…
- `--glow`: light-dark(oklch(from var(--accent-base) 0.55 min(c, 0.18) h / 0.34), oklch(from var(--accent-base)…
- `--seg-track`: var(--accent-soft)
- `--field`: var(--set-in-fill)

## Accent of the app

- `--accent`: light-dark(oklch(from var(--accent-base) calc(min(l, 0.8) * min(c, 0.02) * 50 + min(l, 1.17 - l) *…
- `--accent-2`: oklch(from var(--accent) calc(l + 0.05) c calc(h - 6))
- `--on-accent`: color(from var(--accent) xyz-d65 calc(clamp(0.0003, (0.1795 - y) * 1000, 1) * 0.95047) clamp(0.0003…
- `--on-accent-mark`: color(from var(--accent) xyz-d65 calc(clamp(0.0003, (0.3 - y) * 1000, 1) * 0.95047) clamp(0.0003, (…
- `--accent-ink`: light-dark(oklch(from var(--accent-base) calc(0.49 * min(c, 0.02) * 50 + min(l, 1.17 - l) * (1 - mi…
- `--accent-fill`: var(--accent)
- `--ico-bg`: light-dark(oklch(from var(--accent-base) 0.92 min(c, 0.05) h), oklch(from var(--accent-base) 0.32 m…
- `--ico-fg`: light-dark(oklch(from var(--accent-base) 0.4 min(c, 0.13) h), oklch(from var(--accent-base) 0.88 mi…
- `--accent-soft`: light-dark(oklch(from var(--accent-base) 0.55 min(c, 0.15) h / calc(0.11 * min(c, 0.02) * 50 + 0.06…
- `--on-accent-soft`: var(--accent-ink)
- `--secondary-soft`: var(--surface-2)
- `--on-secondary-soft`: var(--text)
- `--tertiary`: oklch(from var(--accent-base) 0.62 min(c, 0.09) calc(h - 55))
- `--tertiary-soft`: light-dark(oklch(from var(--accent-base) 0.93 min(c, 0.055) calc(h - 55)), oklch(from var(--accent-…
- `--on-tertiary-soft`: light-dark(oklch(from var(--accent-base) 0.28 min(c, 0.07) calc(h - 55)), oklch(from var(--accent-b…
- `--sh-1`: light-dark(oklch(from var(--accent-base) 0.42 min(c, 0.14) h / 0.38), oklch(0 0 0 / 0.22))
- `--sh-3`: light-dark(oklch(from var(--accent-base) 0.42 min(c, 0.14) h / 0.14), transparent)

## States

- `--danger-hue`: 27
- `--danger`: light-dark(oklch(0.57 0.24 var(--danger-hue)), oklch(0.72 0.2 var(--danger-hue)))
- `--on-danger`: light-dark(oklch(0.99 0.01 var(--danger-hue)), oklch(0.2 0.05 var(--danger-hue)))
- `--danger-soft`: color-mix(in oklab, var(--danger) 13%, var(--surface))
- `--on-danger-soft`: light-dark(oklch(0.5 0.2 var(--danger-hue)), oklch(0.8 0.13 var(--danger-hue)))
- `--danger-tint`: light-dark(oklch(0.62 0.2 var(--danger-hue) / 0.11), oklch(0.74 0.15 var(--danger-hue) / 0.13))
- `--amber`: light-dark(oklch(0.62 0.17 68), oklch(0.84 0.17 82))
- `--ok`: light-dark(oklch(0.52 0.18 152), oklch(0.82 0.23 152))
- `--ok-soft`: light-dark(oklch(0.68 0.2 152 / 0.15), oklch(0.82 0.23 152 / 0.15))
- `--on-ok-soft`: light-dark(oklch(0.4 0.14 152), oklch(0.9 0.15 152))
- `--income`: light-dark(oklch(0.51 0.19 152), oklch(0.85 0.25 152))
- `--warn`: light-dark(oklch(0.74 0.18 68), oklch(0.85 0.18 82))
- `--warn-soft`: color-mix(in oklab, var(--warn) 18%, var(--surface))
- `--on-warn-soft`: light-dark(oklch(0.42 0.13 65), oklch(0.92 0.12 85))
- `--info`: light-dark(oklch(0.55 0.21 255), oklch(0.78 0.16 250))
- `--info-soft`: color-mix(in oklab, var(--info) 14%, var(--surface))
- `--on-info-soft`: light-dark(oklch(0.42 0.17 255), oklch(0.88 0.1 250))

## Categories

- `--cat-0`: light-dark(oklch(0.66 0.17 255), oklch(0.76 0.15 255))
- `--cat-1`: light-dark(oklch(0.81 0.16 78), oklch(0.87 0.15 85))
- `--cat-2`: light-dark(oklch(0.72 0.18 150), oklch(0.80 0.17 150))
- `--cat-3`: light-dark(oklch(0.70 0.19 350), oklch(0.79 0.16 350))
- `--cat-4`: light-dark(oklch(0.76 0.13 200), oklch(0.84 0.12 200))
- `--cat-5`: light-dark(oklch(0.75 0.18 52), oklch(0.81 0.16 55))
- `--cat-6`: light-dark(oklch(0.64 0.19 300), oklch(0.75 0.16 300))
- `--cat-7`: light-dark(oklch(0.84 0.19 128), oklch(0.89 0.18 128))
- `--cat-8`: light-dark(oklch(0.68 0.19 25), oklch(0.76 0.17 25))
- `--cat-9`: light-dark(oklch(0.70 0.11 62), oklch(0.78 0.10 65))

## Chart colours

- `--chart-0`: light-dark(oklch(0.60 0.19 255), oklch(0.74 0.15 255))
- `--chart-1`: light-dark(oklch(0.62 0.20 300), oklch(0.76 0.15 300))
- `--chart-2`: light-dark(oklch(0.62 0.21 350), oklch(0.76 0.17 350))
- `--chart-3`: light-dark(oklch(0.62 0.20 27), oklch(0.76 0.16 27))
- `--chart-4`: light-dark(oklch(0.65 0.17 52), oklch(0.80 0.15 55))
- `--chart-5`: light-dark(oklch(0.65 0.14 85), oklch(0.86 0.15 90))
- `--chart-6`: light-dark(oklch(0.62 0.17 150), oklch(0.80 0.17 150))
- `--chart-7`: light-dark(oklch(0.62 0.11 205), oklch(0.82 0.11 205))
- `--chart-white`: oklch(1 0 0)
- `--chart-glint`: oklch(1 0 0 / 0.5)
- `--chart-shade`: oklch(0 0 0 / 0.14)
- `--log-bg`: light-dark(oklch(0.2 0.02 270), oklch(0.27 0.025 270))
- `--screen-bg`: light-dark(oklch(0.18 0.02 270), oklch(0.25 0.025 270))
- `--screen-bar`: light-dark(oklch(0.24 0.025 270), oklch(0.31 0.03 270))
- `--screen-key`: light-dark(oklch(0.32 0.03 270), oklch(0.4 0.035 270))
- `--screen-desk`: light-dark(oklch(0.14 0.015 270), oklch(0.2 0.02 270))
- `--log-ink`: oklch(0.9 0.01 270)
- `--log-dim`: oklch(0.65 0.02 270)
- `--log-info`: oklch(0.8 0.12 230)
- `--log-warn`: oklch(0.85 0.15 85)
- `--log-warn-text`: oklch(0.9 0.08 85)
- `--log-error`: oklch(0.75 0.17 25)
- `--log-error-text`: oklch(0.85 0.1 25)
- `--screen-ink`: oklch(0.92 0.01 270)
- `--screen-wait`: oklch(0.82 0.15 85)
- `--screen-ok`: oklch(0.8 0.17 150)
- `--screen-fail`: oklch(0.72 0.19 25)
- `--screen-key-hover`: oklch(0.38 0.035 270)
- `--screen-key-ink`: oklch(0.94 0.01 270)
- `--screen-dim`: oklch(0.75 0.02 270)

## Card of the look

- `--glass`: light-dark(oklch(1 0 0), oklch(from var(--accent-base) 0.185 min(c, 0.016) h))
- `--lifted`: light-dark(var(--surface), oklch(from var(--accent-base) 0.2 min(c, 0.018) h))
- `--glass-strong`: light-dark(oklch(1 0 0 / 0.94), oklch(from var(--accent-base) 0.23 min(c, 0.022) h))
- `--blur`: blur(20px) saturate(140%)
- `--blur-bar`: blur(22px) saturate(150%)
- `--scrim`: light-dark(oklch(0 0 0 / 0.12), oklch(0 0 0 / 0.3))
- `--scrim-blur`: blur(2.5px)
- `--scrim-block`: light-dark(oklch(0 0 0 / 0.2), oklch(0 0 0 / 0.4))
- `--page-bg`: var(--bg)

## Type

- `--font`: "Inter Tight", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif
- `--font-head`: var(--font)
- `--font-mono`: ui-monospace, "SF Mono", "Cascadia Mono", "Roboto Mono", Menlo, Consolas, monospace
- `--text-xs`: 0.75rem
- `--text-s`: 0.8125rem
- `--text-m`: 0.9375rem
- `--text-l`: 1.125rem
- `--text-xl`: 2.125rem
- `--text-xxl`: 2rem
- `--text-label`: 0.6875rem

## Spacing

- `--s1`: 4px
- `--s2`: 10px
- `--s3`: 15px
- `--s4`: 20px
- `--s5`: 29px
- `--s6`: 38px
- `--s7`: 56px

## Radii

- `--r-k`: 1
- `--r-xs`: calc(6px * var(--r-k))
- `--r-s`: calc(10px * var(--r-k))
- `--r-m`: calc(14px * var(--r-k))
- `--r-l`: calc(16px * var(--r-k))
- `--r-xl`: calc(24px * var(--r-k))
- `--r-full`: 999px
- `--r-card`: calc(24px * var(--r-k))
- `--r-btn`: 999px
- `--r-field`: calc(16px * var(--r-k))
- `--r-row`: calc(14px * var(--r-k))
- `--hl-r`: var(--r-btn)
- `--hl-inset`: 6px
- `--hl-gap`: 4px

## Sizes

- `--touch`: 44px
- `--control-h`: var(--touch)
- `--side-w`: 280px
- `--head-h`: 56px
- `--bar-h`: 72px
- `--pill-h`: 64px
- `--input-h`: 44px
- `--row-h`: 64px
- `--pad-card`: 12px 22px 14px

## Elevation

- `--shadow-1`: none
- `--shadow-field`: var(--set-in)
- `--shadow-float`: var(--plate-float)
- `--shadow-card`: var(--plate)
- `--ring`: 0 0 0 2px var(--surface), 0 0 0 4px var(--accent-ink)
- `--shadow-3`: 0 24px 70px -26px var(--glow)
- `--knob-shadow`: oklch(0 0 0 / 0.26)
- `--hi`: oklch(1 0 0 / 0.18)
- `--hi-2`: oklch(1 0 0 / 0.3)
- `--fill-glow`: oklch(from var(--accent) l c h / 0.7)
- `--fill-glow-2`: oklch(from var(--accent) l c h / 0.8)
- `--dur`: 150ms
- `--dur-m`: 250ms
- `--dur-l`: 400ms
- `--ease`: cubic-bezier(0.2, 0, 0, 1)
- `--ease-out`: cubic-bezier(0.05, 0.7, 0.1, 1)
- `--ease-in`: cubic-bezier(0.3, 0, 0.8, 0.15)
- `--ease-soft`: cubic-bezier(0.22, 0.8, 0.24, 1)
- `--spring`: cubic-bezier(0.22, 0.8, 0.24, 1)

## THE MATERIALS

- `--shc`: light-dark(oklch(from var(--accent-base) 0.42 min(c, 0.14) h), oklch(from var(--accent-base) 0.55 m…
- `--hair-2`: light-dark(oklch(from var(--accent-base) 0.55 min(c, 0.12) h / 0.13), oklch(from var(--accent-base)…
- `--m-edge`: 0.4px
- `--m-plate-top`: light-dark(oklch(1 0 0), oklch(1 0 0 / 0.12))
- `--m-plate-bot`: light-dark(oklch(from var(--accent-base) 0.82 min(c, 0.03) h / 0.5), transparent)
- `--m-plate-ring`: light-dark(transparent, oklch(1 0 0 / 0.07))
- `--m-plate-step`: light-dark(transparent, oklch(0 0 0 / 0.55))
- `--m-plate-fall`: light-dark(oklch(from var(--accent-base) 0.45 min(c, 0.14) h / 0.42), oklch(0 0 0 / 0.6))
- `--m-plate-near`: light-dark(oklch(from var(--accent-base) 0.45 min(c, 0.14) h / 0.18), transparent)
- `--m-sink-dark`: light-dark(oklch(from var(--accent-base) 0.45 min(c, 0.1) h / 0.16), oklch(0 0 0 / 0.5))
- `--m-sink-lip`: light-dark(oklch(1 0 0), oklch(1 0 0 / 0.08))
- `--plate`: inset 0 1.5px var(--m-edge) var(--m-plate-top), inset 0 -1.5px var(--m-edge) var(--m-plate-bot), 0…
- `--plate-float`: inset 0 1.5px var(--m-edge) var(--m-plate-top), inset 0 -1.5px var(--m-edge) var(--m-plate-bot), 0…
- `--set-in`: inset 0 2px 3px var(--m-sink-dark), inset 0 -1.5px var(--m-edge) var(--m-sink-lip)
- `--set-in-fill`: light-dark(oklch(from var(--accent-base) 0.972 min(c, 0.008) h), oklch(0 0 0 / 0.25))
- `--set-in-fill-deep`: light-dark(oklch(from var(--accent-base) 0.955 min(c, 0.01) h), oklch(0 0 0 / 0.3))
- `--tray-fill`: light-dark(oklch(from var(--accent-base) 0.925 min(c, 0.014) h), oklch(from var(--accent-base) 0.17…
- `--key-fill`: light-dark(var(--surface), oklch(0.36 0 0))
- `--switch-off`: light-dark(oklch(from var(--accent-base) 0.9 min(c, 0.02) h), oklch(0 0 0 / 0.4))
- `--switch-on`: light-dark(color-mix(in oklab, var(--accent) 38%, oklch(from var(--accent-base) 0.93 min(c, 0.02) h…
- `--knob`: light-dark(oklch(1 0 0), oklch(0.62 0 0))
- `--field-focus`: var(--set-in), 0 0 0 1.5px var(--accent)
- `--field-error`: var(--set-in), 0 0 0 1px oklch(from var(--danger) l c h / 0.6)
- `--field-error-focus`: var(--set-in), 0 0 0 1.5px var(--danger)
- `--field-error-fill`: light-dark(oklch(0.975 0.02 27), oklch(0.3 0.07 27 / 0.45))
- `--plate-fill`: light-dark(var(--surface-2), oklch(0.27 0 0))
- `--side-fill`: light-dark(var(--surface-2), oklch(0.19 0 0))
- `--side-edge`: light-dark(oklch(from var(--accent-base) 0.9 min(c, 0.02) h), transparent)
- `--tile-fill`: light-dark(oklch(from var(--accent) 0.94 min(c, 0.05) h), oklch(from var(--accent) 0.34 min(c, 0.06…
- `--on-tile`: oklch(1 0 0)
- `--btn-fill`: light-dark(var(--surface), oklch(0.33 0 0))
- `--dot-glow`: 0 0 8px currentColor
- `--m-lift`: 1
- `--tile-ok`: oklch(0.62 0.16 150)
- `--tile-warn`: oklch(0.62 0.16 75)
- `--tile-bad`: oklch(0.6 0.2 27)
- `--tile-info`: oklch(0.62 0.16 250)
- `--sh`: var(--plate)

## Named pieces that are no material

- `--focus-soft`: 0 0 0 3px var(--accent-soft), 0 0 0 1.5px var(--accent-ink)
- `--focus-in`: inset 0 0 0 2px var(--accent-ink)
- `--ring-in-ink`: inset 0 0 0 1.5px var(--accent-ink)
- `--ring-in-danger`: inset 0 0 0 2px var(--danger)
- `--marked-edge`: 0 0 0 2px var(--accent-soft), inset 0 -2px 0 color-mix(in oklab, var(--accent-ink) 45%, transparent)
- `--focus-mark`: 0 0 0 2px var(--accent-ink)
- `--halo-soft`: 0 0 0 3px var(--accent-soft)
- `--cut-2`: 0 0 0 2px var(--surface)
- `--ring-accent`: 0 0 0 1px var(--accent)
- `--ring-in-accent`: inset 0 0 0 1.5px var(--accent)
- `--ring-cell`: inset 0 0 0 2px color-mix(in oklab, var(--accent) 60%, transparent)
- `--ring-current`: inset 0 0 0 1.5px currentColor
- `--ring-wait`: inset 0 0 0 2px var(--surface-4)
- `--ring-now`: 0 0 0 2px var(--surface), 0 0 0 4px var(--accent-ink)
- `--hairline-2`: inset 0 0 0 1px var(--hair-2)
- `--glass-line`: 0 0 0 1px var(--glass-edge)
- `--glass-under`: 0 1px 0 var(--glass-edge)
- `--bar-flat`: 0 0 0 transparent
- `--bar-stuck`: 0 1px 0 var(--glass-edge), 0 8px 18px -12px color-mix(in oklab, var(--text) 40%, transparent)
- `--bar-fall`: 0 14px 30px -24px var(--sh-1)
- `--bar-now`: 0 8px 18px -10px oklch(from var(--shc) l c h / 0.6)
- `--fall-ok`: 0 14px 34px -14px var(--ok)
- `--fall-glow`: 0 14px 34px -16px var(--glow)
- `--glow-soft`: 0 0 12px -2px var(--glow)
- `--side-line`: inset -1px 0 0 var(--side-edge)
- `--split-seam`: inset 1px 0 color-mix(in oklab, currentColor 28%, transparent)
- `--tick-ring`: inset 0 0 0 1.75px var(--line-strong)
- `--tick-ring-on`: inset 0 0 0 1.75px var(--accent)
- `--tick-focus`: inset 0 0 0 1.75px var(--accent), var(--ring)
- `--tick-done`: inset 0 0 0 1.75px var(--accent), 0 0 12px -2px var(--glow)
- `--field-focus-in`: var(--set-in), inset 0 0 0 1.5px var(--accent)
- `--field-error-in`: var(--set-in), inset 0 0 0 1.5px var(--danger)
- `--set-in-band`: inset 0 4px 3px -2px var(--m-sink-dark), inset 0 -4px 3px -2px var(--m-sink-lip)
- `--drop-start`: -4px 0 0 var(--accent)
- `--drop-end`: 4px 0 0 var(--accent)
- `--glass-key`: var(--g-edge), 0 1px 2px var(--sh-3)
- `--drop-target`: 0 0 0 3px var(--accent), var(--g-edge), var(--lift-2)
- `--dock-up`: var(--g-edge), 0 -8px 24px -14px var(--sh-1)

## RAISED

- `--own`: var(--btn-fill)
- `--cut-own`: 0 0 0 2px var(--cut, var(--surface))
- `--m-top`: oklch(from var(--own) calc(l + 0.12) c h)
- `--m-bot`: oklch(from var(--own) calc(l - 0.13 + 0.03 * min(c / 0.08, 1)) c h)
- `--m-drop`: oklch(from var(--own) calc(l - 0.6 + 0.5 * min(c / 0.08, 1)) c h / calc((0.4 + 0.3 * min(c / 0.08,…
- `--raised`: inset 0 1px var(--m-edge) var(--m-top), inset 0 -1.5px var(--m-edge) var(--m-bot), 0 6px 12px -7px…
- `--raised-small`: inset 0 1px var(--m-edge) var(--m-top), inset 0 -1px var(--m-edge) var(--m-bot), 0 3px 6px -4px var…
- `--raised-down`: inset 0 1px var(--m-edge) var(--m-top), inset 0 -1px var(--m-edge) var(--m-bot)
- `--raised-line`: var(--raised), 0 0 0 1px light-dark(oklch(0.5 0 0 / 0.2), oklch(1 0 0 / 0.16))
- `--tag-fill`: light-dark(color-mix(in oklab, var(--tone, var(--accent)) 20%, var(--surface)), color-mix(in oklab,…
- `--tag-ink`: light-dark(oklch(from var(--tone, var(--accent)) 0.38 min(c, 0.17) h), oklch(from var(--tone, var(-…
- `--ring-tone`: inset 0 0 0 1px color-mix(in oklab, var(--tone, var(--accent)) 60%, transparent)
- `--raised-halo`: var(--raised), 0 0 0 6px var(--accent-soft)
- `--raised-chosen`: 0 0 0 2px var(--accent), var(--raised)
- `--raised-swatch`: var(--raised-small), 0 0 0 2px var(--surface), 0 0 0 3px var(--line-strong)
- `--raised-swatch-on`: var(--raised-small), 0 0 0 2px var(--surface), 0 0 0 4px var(--text)
- `--raised-small-filled`: var(--raised-small), inset 0 0 0 100vmax var(--own)
- `--ring-own`: inset 0 0 0 1.5px var(--own)
- `--cat-bar`: inset 3px 0 0 var(--cat, var(--accent))
- `--cat-bar-focus`: var(--cat-bar), 0 0 0 3px var(--accent-soft)
- `--ring-pick`: 0 0 0 calc(3px / var(--k)) var(--accent-ink), var(--lift-3)
- `--raised-tag`: var(--ring-tone), var(--raised-small)
- `--spring`: linear(0, 0.2 7%, 0.55 15%, 0.84 25%, 1.03 38%, 1.045 47%, 1.02 60%, 0.997 76%, 1)
- `--t-seam-end1`: inset 0 calc(var(--t-gap) * -1) var(--surface)
- `--t-seam-top`: inset 0 var(--t-gap) var(--t-behind)
- `--t-seam-bot`: inset 0 calc(var(--t-gap) * -1) var(--t-behind)
- `--t-seam-top-bot`: var(--t-seam-top), var(--t-seam-bot)
- `--t-seam-bot-end1`: var(--t-seam-end1), inset 0 calc(var(--t-gap) * -2) var(--t-block)
- `--t-seam-all`: inset 0 var(--t-gap) var(--t-block), var(--t-seam-bot-end1)

## Look steps

Set only when the page has the `data-*` attribute (or the media condition) named in front.

- `@media (min-width: 900px) and (not (pointer: coarse))` `--control-h`: 36px
- `[data-radius="square"]` `--r-k`: 0.33
- `[data-radius="square"]` `--r-btn`: 8px
- `[data-radius="soft"]` `--r-k`: 0.6
- `[data-radius="soft"]` `--r-btn`: 10px
- `[data-radius="round"]` `--r-k`: 1
- `[data-radius="round"]` `--r-btn`: 999px
- `[data-density="compact"]` `--row-h`: 34px
- `[data-density="compact"]` `--pad-card`: 6px 14px 8px
- `[data-density="normal"]` `--row-h`: 48px
- `[data-density="normal"]` `--pad-card`: 9px 18px 11px
- `[data-density="airy"]` `--row-h`: 64px
- `[data-density="airy"]` `--pad-card`: 12px 22px 14px
- `[data-density="compact"] @media (min-width: 900px) and (not (pointer: coarse))` `--control-h`: 32px
- `[data-density="compact"] @media (min-width: 900px) and (not (pointer: coarse))` `--input-h`: 36px
- `[data-density="normal"] @media (min-width: 900px) and (not (pointer: coarse))` `--control-h`: 36px
- `[data-density="normal"] @media (min-width: 900px) and (not (pointer: coarse))` `--input-h`: 40px
- `[data-density="compact"] @media (pointer: coarse), (max-width: 600px)` `--row-h`: 48px
- `[data-density="compact"] @media (pointer: coarse), (max-width: 600px)` `--control-h`: max(var(--touch), 32px)
- `[data-density="compact"] @media (pointer: coarse), (max-width: 600px)` `--input-h`: max(var(--touch), 36px)
- `[data-density="normal"] @media (pointer: coarse), (max-width: 600px)` `--row-h`: 48px
- `[data-density="normal"] @media (pointer: coarse), (max-width: 600px)` `--control-h`: max(var(--touch), 36px)
- `[data-density="normal"] @media (pointer: coarse), (max-width: 600px)` `--input-h`: max(var(--touch), 40px)
- `[data-elevation="none"]` `--sh`: none
- `[data-elevation="none"]` `--shadow-1`: none
- `[data-elevation="none"]` `--shadow-field`: none
- `[data-elevation="none"]` `--shadow-float`: none
- `[data-elevation="none"]` `--shadow-card`: none
- `[data-elevation="none"]` `--shadow-3`: none
- `[data-elevation="none"]` `--plate`: none
- `[data-elevation="none"]` `--plate-float`: none
- `[data-elevation="none"]` `--set-in`: none
- `[data-elevation="none"]` `--raised`: none
- `[data-elevation="none"]` `--raised-small`: none
- `[data-elevation="none"]` `--raised-down`: none
- `[data-elevation="none"]` `--raised-line`: none
- `[data-elevation="none"]` `--raised-tag`: var(--ring-tone)
- `[data-elevation="none"]` `--raised-halo`: 0 0 0 6px var(--accent-soft)
- `[data-elevation="none"]` `--raised-chosen`: 0 0 0 2px var(--accent)
- `[data-elevation="none"]` `--raised-swatch`: 0 0 0 2px var(--surface), 0 0 0 3px var(--line-strong)
- `[data-elevation="none"]` `--raised-swatch-on`: 0 0 0 2px var(--surface), 0 0 0 4px var(--text)
- `[data-elevation="none"]` `--raised-small-filled`: inset 0 0 0 100vmax var(--own)
- `[data-elevation="soft"]` `--shadow-1`: none
- `[data-elevation="strong"]` `--m-lift`: 1.4
- `[data-elevation="strong"]` `--m-plate-fall`: light-dark(oklch(from var(--accent-base) 0.45 min(c, 0.14) h / 0.7), oklch(0 0 0 / 0.85))
- `[data-elevation="strong"]` `--shadow-3`: 0 30px 80px -24px var(--glow)
- `[data-font="inter-tight"]` `--font`: "Inter Tight", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif
- `[data-font="manrope"]` `--font`: "Manrope", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif
- `[data-font="plex"]` `--font`: "IBM Plex Sans", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif
