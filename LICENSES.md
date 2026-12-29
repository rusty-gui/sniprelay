# Third-party licenses / 第三方许可

SnipRelay itself is MIT licensed (see `LICENSE`). The portable zip bundles
the following third-party components:

## Tesseract OCR

- Project: https://github.com/tesseract-ocr/tesseract
- Windows build: UB-Mannheim, https://github.com/UB-Mannheim/tesseract
  (tesseract-ocr-w64-setup 5.4.0.20240606, extracted without modification;
  only `tesseract.exe` and its DLLs are redistributed)
- License: Apache License 2.0 — https://www.apache.org/licenses/LICENSE-2.0

## tessdata_fast language data (chi_sim, eng)

- Project: https://github.com/tesseract-ocr/tessdata_fast
- License: Apache License 2.0 — https://www.apache.org/licenses/LICENSE-2.0

## Design references (no code copied)

- ShareX (https://github.com/ShareX/ShareX) — Windows OCR approach, hotkeys
- Flameshot (https://github.com/flameshot-org/flameshot) — toolbar/pin UX
- PinShot (https://github.com/AFK-surf/pinshot) — pin OCR/translate, free
  translation endpoint + bring-your-own-AI-key approach
