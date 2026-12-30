# Bundled fonts

This directory owns the bundled fonts. The Avalonia Editor embeds JetBrains Maple Mono Regular, Bold, Italic and Bold Italic for interface and source text, Font Awesome Solid for controls and InnoEngine Icons for the U+E000 logo. The Browser Player uses JetBrains Maple Mono Regular for loading and error messages.

## Licenses

| Files | Version and license | Authoritative source |
| --- | --- | --- |
| `JetBrainsMapleMono-*.ttf` | JetBrains Maple Mono 1.2304.79 by Space Time, combining JetBrains Mono and Maple Mono under SIL OFL 1.1. [Complete license and copyright](LICENSE-JetBrainsMapleMono.txt) | [Release archive including LICENSE.txt](https://github.com/SpaceTimee/Fusion-JetBrainsMapleMono/releases/download/1.2304.79/JetBrainsMapleMono-XX-XX-XX-XX.zip) with programming ligatures and 2:1 CJK cells |
| `icons/FA-Regular-400.ttf`, `icons/FA-Solid-900.ttf` | Font Awesome Free 6.7.2, SIL OFL 1.1 for the fonts; [complete official license](icons/LICENSE-FontAwesome.txt) | [Font Awesome 6.7.2](https://github.com/FortAwesome/Font-Awesome/blob/6.7.2/LICENSE.txt) |
| `icons/InnoEngine-Icons.ttf` | Derived from xdzzyq's logo; [separate InnoEngine-only license](../branding/LICENSE.txt) | [Branding provenance](../branding/README.md) |

The two third-party license texts are preserved verbatim from their official versions. The engine's Apache-2.0 license does not replace them. Font Awesome's official file also describes SVG/JS and code licenses; the two bundled TTF files use its font terms.

Redistributing fonts requires retaining their respective copyright and license notices. Editor builds and publications include `Theme/LICENSE-JetBrainsMapleMono.txt`, `Theme/LICENSE-FontAwesome.txt` and `Theme/LICENSE-InnoEngine-Branding.txt`. The Browser Support Pack stages `JetBrainsMapleMono-Regular.ttf` and `LICENSE-JetBrainsMapleMono.txt` together under `PlayerLink/wwwroot` for publication beside `index.html`.
