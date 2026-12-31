# Bundled fonts

This directory owns the bundled fonts. The Avalonia Editor embeds JetBrains Maple Mono Regular, Bold, Italic and Bold Italic for interface and source text, Pictogrammers Material Design Icons for controls and InnoEngine Icons for the U+E000 logo. The Browser Player uses JetBrains Maple Mono Regular for loading and error messages.

## Licenses

| Files | Version and license | Authoritative source |
| --- | --- | --- |
| `JetBrainsMapleMono-*.ttf` | JetBrains Maple Mono 1.2304.79 by Space Time, combining JetBrains Mono and Maple Mono under SIL OFL 1.1. [Complete license and copyright](LICENSE-JetBrainsMapleMono.txt) | [Release archive including LICENSE.txt](https://github.com/SpaceTimee/Fusion-JetBrainsMapleMono/releases/download/1.2304.79/JetBrainsMapleMono-XX-XX-XX-XX.zip) with programming ligatures and 2:1 CJK cells |
| `icons/materialdesignicons-webfont.ttf` | Pictogrammers Material Design Icons 7.4.47, Apache 2.0. [Upstream notice and complete license](icons/LICENSE-MaterialDesignIcons.txt) | [Official @mdi/font distribution](https://registry.npmjs.org/@mdi/font/-/font-7.4.47.tgz) |
| `icons/InnoEngine-Icons.ttf` | Derived from xdzzyq's logo; [separate InnoEngine-only license](../branding/LICENSE.txt) | [Branding provenance](../branding/README.md) |

The Editor uses the regular weight of the icon font. Solid glyphs use supplementary private-use code points from the matching package CSS. Keep each Unicode scalar intact when changing icons.

Redistributing fonts requires retaining their respective copyright and license notices. Editor builds and publications include `Theme/LICENSE-JetBrainsMapleMono.txt`, `Theme/LICENSE-MaterialDesignIcons.txt` and `Theme/LICENSE-InnoEngine-Branding.txt`. The Browser Support Pack stages `JetBrainsMapleMono-Regular.ttf` and `LICENSE-JetBrainsMapleMono.txt` together under `PlayerLink/wwwroot` for publication beside `index.html`.
