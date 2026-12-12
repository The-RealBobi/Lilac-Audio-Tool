# Lilac Audio Tool

<p>
  <img alt=".NET 9" src="https://img.shields.io/badge/.NET-9-512BD4">
  <img alt="Windows, macOS and Linux" src="https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-blue">
</p>

**Lilac Audio Tool (LilacAT)** is a desktop application for working with ACB and AWB audio banks, built with **INAZUMA ELEVEN: Victory Road** and its newer v3 audio codec in mind.

It lets you browse and preview the audio stored in a bank, add, replace or remove entries, adjust loop points, and export the modified ACB/AWB files. You can also queue multiple replacements before exporting, making it easier to prepare audio mods.

## How to use

### Open an audio bank

Choose **File > Open…** or drop an ACB/AWB pair into the window. Opening either file looks for its companion.

In **INAZUMA ELEVEN: Victory Road**, banks are found in `/data/common/sound_asset/`. Other Level-5 games may use locations such as `/data/nx/sound/`.

## Dependencies
LilacAudioTool uses [FFmpeg](https://ffmpeg.org/ffmpeg.html) and [vgmstream](https://github.com/vgmstream/vgmstream) for audio conversion and playback. The app checks for these tools when it starts and if they're missing, will download them automatically.

## Special thanks
- **DaRk_Proaso** — testing, bug reports, and improvement suggestions.

## License
LilacAudioTool is licensed under the **GNU General Public License v3.0 or later**. See [LICENSE.md](LICENSE.md) for details.
