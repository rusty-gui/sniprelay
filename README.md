# SnipRelay

A tiny, free, portable screenshot tool for Windows: capture, pin, OCR, translate.
Single-file exe, no installer, no runtime to install (.NET Framework ships with Windows),
low memory (C# WinForms, no Electron).

一个小巧免费的 Windows 便携截图工具：截图、钉图、OCR 识别、翻译。
单文件 exe，免安装，低内存。

## Download

Grab `sniprelay.exe` from the [Releases](../../releases) page and run it. That's it.
Optionally copy `sniprelay.ini.example` to `sniprelay.ini` next to the exe to configure
OCR/translation providers.

## Features

- **Ctrl+Shift+A** — region capture: screen freezes, drag to select, Esc / right-click cancels
- **Ctrl+Shift+F** — full-screen capture (all monitors)
- After capture: **Save** PNG/JPEG, **Copy** to clipboard, **Pin**, **OCR**, **Translate**
- **Pin**: always-on-top floating image — drag to move, mouse wheel to zoom,
  opacity 40–100%, double-click to close, right-click menu (copy/save/OCR/translate)
- **OCR**: Windows built-in OCR (`Windows.Media.Ocr`, Windows 10+, needs the OCR
  language pack for your language) with automatic fallback to an OpenAI-compatible
  AI vision model if you provide a key
- **Translate**: Chinese ↔ English auto-detected.
  - Default: [MyMemory](https://mymemory.translated.net) free API, no key
    (anonymous limit ~5,000 chars/day per IP; set `mymemory_email` in the ini to raise it)
  - Or [LibreTranslate](https://libretranslate.com) (public instance or your own)
  - Or your own OpenAI-compatible AI key (OpenAI / DeepSeek / GLM / SCNet / ...)
- Tray icon, optional start-with-Windows (off by default), single instance

## Configuration (`sniprelay.ini`)

```ini
ocr_mode=auto                ; auto | ai
translate_provider=mymemory  ; mymemory | libre | ai
mymemory_email=               ; optional, raises free limit
libre_base_url=https://libretranslate.com
libre_api_key=
ai_base_url=https://api.openai.com/v1
ai_model=gpt-4o-mini
ai_api_key=                   ; your own key, never hard-coded
```

## Build from source

The exe is built by GitHub Actions (`windows-latest`) with the .NET Framework
`csc.exe` — one `Program.cs`, no project file, no NuGet:

```
csc /target:winexe /optimize+ /out:sniprelay.exe ^
  /reference:System.dll /reference:System.Core.dll ^
  /reference:System.Drawing.dll /reference:System.Windows.Forms.dll ^
  /reference:System.Web.Extensions.dll Program.cs
```

## Known limitations

- Windows 10/11 only (built-in OCR needs Win10+ and its language pack;
  without it, configure an AI key for OCR).
- Hotkeys are fixed (Ctrl+Shift+A / F) in this version.
- No annotation/drawing tools yet; no scrolling capture.
- MyMemory free tier has a daily character limit.

## License

MIT
