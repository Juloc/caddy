# Third-party code

What runs in an app besides our own code and Microsoft's .NET and ASP.NET Core (MIT):

| What | Used for | Licence |
|---|---|---|
| Npgsql | the PostgreSQL driver | PostgreSQL License |
| Konscious.Security.Cryptography.Argon2 | the password hash (Argon2id) | MIT |
| Microsoft.IdentityModel.JsonWebTokens (with Microsoft.IdentityModel.Tokens, Logging, Abstractions) | checks the signed tokens of the hub (sign-in through the hub) | MIT |
| NetVips (the .NET binding) and NetVips.Native (libvips with its codecs) | the thumbnails of pictures (FILE-06), only png, jpeg, gif and webp | NetVips MIT, libvips LGPL-2.1 (shared library, used unchanged) |
| RapidOcrNet (with its PP-OCRv5 models: text detection, text direction and Latin text recognition, about 14 MB, inside the package) and Clipper2 | reading text from pictures and scanned PDFs (OCR-01), only in an app that references `Base.Ocr` | RapidOcrNet Apache-2.0 (models Apache-2.0, from PaddleOCR through RapidOCR), Clipper2 BSL-1.0 |
| Microsoft.ML.OnnxRuntime | runs the models of RapidOcrNet (OCR-01), only with `Base.Ocr` | MIT |
| SkiaSharp and SkiaSharp.NativeAssets.Linux.NoDependencies | decodes, turns and scales the pictures to read (OCR-01), only with `Base.Ocr` | MIT |
| PdfPig | reads the text and the pictures of PDF files (OCR-01), only with `Base.Ocr` | Apache-2.0 |

In the browser there is no third-party code at all: no framework, no library, nothing from another server. The third-party files are the font and the flags below; the app serves it itself.

## Font

A variable font in the woff2 format, licensed under the SIL Open Font License 1.1 (the licence text lies beside the file in `src/Base.Ui/Kit/fonts/`). It is used under the OFL as part of the program; it is not sold by itself.

| Font | Used for | File | Source | Copyright |
|---|---|---|---|---|
| Inter Tight (variable, upright, weights 100 to 900) | text and headings | `Kit/fonts/InterTightVariable.woff2` (229 KB) | `ofl/intertight/InterTight[wght].ttf` of github.com/google/fonts (built from github.com/rsms/inter-gf-tight), packed to woff2 without any change to the glyphs or the axis (fontTools, brotli) | Copyright 2022 The Inter Project Authors (https://github.com/rsms/inter-tight); licence `Kit/fonts/InterTight-OFL.txt` |
| Manrope (variable, upright, Latin, weights 200 to 800) | text and headings, when an app chooses it (`Look.Font`) | `Kit/fonts/ManropeVariable.woff2` (24 KB) | the npm package `@fontsource-variable/manrope` 5.3.2 (github.com/fontsource/font-files), built from `ofl/manrope` of github.com/google/fonts (github.com/googlefonts/manrope); used as downloaded | Copyright 2019 The Manrope Project Authors (https://github.com/googlefonts/manrope); SIL OFL 1.1, `Kit/fonts/Manrope-OFL.txt` |
| IBM Plex Sans (variable, upright, Latin, weights 100 to 700) | text and headings, when an app chooses it (`Look.Font`) | `Kit/fonts/IBMPlexSansVariable.woff2` (46 KB) | the npm package `@fontsource-variable/ibm-plex-sans` (github.com/fontsource/font-files), built from `ofl/ibmplexsans` of github.com/google/fonts (github.com/IBM/plex); used as downloaded | Copyright 2019 IBM Corp.; SIL OFL 1.1, `Kit/fonts/IBMPlexSans-OFL.txt` |

## Flags

The flags of the countries (`Flag`, decision 858) are the 4x3 SVG files of flag-icons 7.9.0 (github.com/lipis/flag-icons, tag `v7.9.0`, 17 Dec 2026), used as downloaded, without a change: the 256 files with a two-letter name (the ISO 3166-1 alpha-2 codes and a few more such as `eu`, `un` and `xk`; the placeholder `xx`, the 1x1 set, the sub-national and the organisation flags with longer names are left out). They lie in `src/Base.Ui/Kit/flags/` (1.64 MB, 1,716,245 bytes of SVG), are embedded as `assets/flags/xx.svg` and served by the app itself. Licence: MIT, Copyright (c) 2013 Panayiotis Lipiridis; the text is `Kit/flags/LICENSE-flag-icons.txt` and below. A flag is a national symbol of its country, shown only to say which country is meant; a test (`FlagTests`) checks that every file is a plain SVG without script, handler or external link.

```
The MIT License (MIT)

Copyright (c) 2013 Panayiotis Lipiridis

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do
so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

Before 1.1 the base carried Inter and Space Grotesk; both are gone.

The icons (`src/Base.Ui/Kit/icons.svg`, drawn once from the `ui/icons.js` of 0.x) are own drawings, taken from JulOS and extended in the same style. The older everyday ones (folder, cloud, globe, shield ...)
follow the style of the Feather set by Cole Bemis (MIT License); where they match it, its MIT licence applies. `shield-user` (the administration, decision 859) is an own drawing in the same grid and stroke: the `shield` outline with a head and shoulders inside.
The brand logos (the `brand-*` symbols of the icon file: WhatsApp, Instagram, GitHub, since 0.5.1) are the paths of Simple Icons 16.39.0 (CC0 1.0); the marks
are trademarks of their owners (Meta Platforms; GitHub Inc.) and are shown only to link to their service.

The QR code generator (`src/Base.Ui/Qr.cs`, a port of the `qr.js` of 0.x) and the sign-in code under `src/Base.Accounts` were taken from JulOS (same owner, MIT).

Tests only: xunit.v3 (Apache-2.0), Microsoft.AspNetCore.Mvc.Testing (MIT).
