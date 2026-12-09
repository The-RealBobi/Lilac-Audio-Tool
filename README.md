# Lilac Audio Tool

<p>
  <img alt=".NET 9" src="https://img.shields.io/badge/.NET-9-512BD4">
  <img alt="Windows, macOS and Linux" src="https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-blue">
</p>

**Lilac Audio Tool (LilacAT)** is a desktop application for working with ACB and AWB audio banks, built with **INAZUMA ELEVEN: Victory Road** and its newer v3 audio codec in mind.

It lets you browse and preview the audio stored in a bank, add, replace or remove entries, adjust loop points, and export the modified ACB/AWB files. You can also queue multiple replacements before exporting, making it easier to prepare audio mods.

## How to use

### Open an audio bank

Choose **File > Open…** or drop an ACB/AWB pair into the window. Opening either file looks for its companion. If it is missing, select it in the file picker. In packaged builds, you can also right-click an ACB or AWB file and choose **Open with > Lilac Audio Tool** after launching Lilac once. Lilac can become the default for unassigned types on startup. If another app is already the default, you can change it in **Settings**. Windows opens the system settings for you to finish choosing. On Linux, this requires a desktop environment with XDG MIME tools.

In **INAZUMA ELEVEN: Victory Road**, banks are found in `/data/common/sound_asset/`. Other Level-5 games may use locations such as `/data/nx/sound/`.

### Find and listen to an entry

Search by name, alias, ID, or index. Double-click an entry to listen, or select it and press **Space**. Click the waveform to play from that point. Use **Original** and **Replacement** to compare the bank audio with a queued replacement.

### Edit the bank

Choose **Edit > Replace** with an entry selected, or drop audio onto that row. When dropping several files, choose the destination for each one before adding them. **Pending changes** lists the edits to be exported. Select an item to review it or remove it from the list.

Click a queued replacement’s file to listen and edit its loop. Choose **Manual**, enter the start and end in samples, or drag the handles above the waveform. **Play loop** starts at the beginning of the loop range. In Settings, choose samples or minutes, seconds and milliseconds for the timeline and loop fields. Additional audio metadata, entry columns and the log are also available there. Choose one color with the theme color picker to derive the palette, or use **Reset settings** to restore the defaults. Drag entry rows or column headers in the table to change their saved order. When exporting HCA with a loop, the encoder may trim audio after the loop end.

### Save or export WAV

Choose **File > Save bank…** to export a modified ACB/AWB pair. You can add a new entry and edit existing entries in the same save. The exported bank becomes the working copy for further edits. To overwrite the original pair in its folder, turn off the export suffix in Settings and confirm the replacement. Output options are under **Settings > Export options**. Use **File > Export selection as WAV…** to extract the original audio from selected rows.

| Shortcut | Action |
| --- | --- |
| Cmd/Ctrl + O | Open a bank |
| Cmd/Ctrl + S | Save the bank |
| Cmd/Ctrl + F | Focus search |
| Cmd/Ctrl + , | Open Settings |

## Dependencies
LilacAudioTool uses [FFmpeg](https://ffmpeg.org/ffmpeg.html) and [vgmstream](https://github.com/vgmstream/vgmstream) for audio conversion and playback. The app checks for these tools when it starts. Python is no longer required.

To build a self-contained distribution with the .NET SDK:

```sh
dotnet msbuild tools/Package.proj -p:RuntimeIdentifier=osx-arm64
```

Use `win-x64` for Windows or `linux-x64` for Linux. The output is in `dist/<runtime>`. On macOS, move **Lilac Audio Tool.app** to Applications before setting file associations. On Windows and Linux, extract to a folder you can keep in place.

## Special thanks
- **DaRk_Proaso** — testing, bug reports, and improvement suggestions.

## License
LilacAudioTool is licensed under the **GNU General Public License v3.0 or later**. See [LICENSE.md](LICENSE.md) for details.
