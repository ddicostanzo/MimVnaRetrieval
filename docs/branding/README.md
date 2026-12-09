# Branding assets

Vendored subset of the Ohio State University brand assets, used by the documentation site generator.

- Source: `U:\CodeRepository\OSU Branding` (OSU BUX, version v1.6.6)
- Use is limited to OSU internal documentation. Do not reuse these assets outside OSU internal documentation.

Files copied byte-for-byte from the source (do not edit them; `.gitattributes` marks this folder `-text`):

| File | Source path under the BUX folder |
|---|---|
| `osu-navbar.svg` | `images/osu-logos/navbar/osu-navbar.svg` |
| `osu-horiz-gray.svg` | `images/osu-logos/horiz/osu-horiz-gray.svg` |
| `favicon.ico` | `images/favicons/favicon.ico` |
| `fonts/BuckeyeSans2-Regular.woff2` | `bux-webfonts2/BuckeyeSans/` |
| `fonts/BuckeyeSans2-SemiBold.woff2` | `bux-webfonts2/BuckeyeSans/` |
| `fonts/BuckeyeSans2-Bold.woff2` | `bux-webfonts2/BuckeyeSans/` |
| `fonts/BuckeyeSerif2-Bold.woff2` | `bux-webfonts2/BuckeyeSerif/` |

`docs.css` is written for this project (not copied from BUX). It uses BUX colour values (scarlet `#BA0C2F`, gray
`#A7B1B7`, shades `#3F4443` and `#212325`) and the BUX font families (`BuckeyeSans`, `BuckeyeSerif`) with system
fallback. It expects the `fonts/` folder to sit next to it in the generated site's `assets/` folder.
