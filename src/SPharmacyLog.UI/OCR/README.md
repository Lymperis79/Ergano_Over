# Bundled OCR runtime (Windows)

PharmaPoint automatically uses the Tesseract runtime in this folder when present. The published application will contain an OCR directory beside the executable.

Required layout:

```text
OCR/
  tesseract.exe
  (all DLL files supplied with the same Tesseract Windows build)
  tessdata/
    ell.traineddata
    eng.traineddata
    osd.traineddata   (optional; used only for automatic orientation detection)
  LICENSES/          (third-party licence and notice files for the exact distribution)
```

Use a 64-bit Windows Tesseract 5 distribution and keep its executable, DLLs and traineddata from compatible releases. Use the same known-good Greek and English traineddata files validated on the reference workstation. Include all dependency DLLs from that distribution; do not copy only tesseract.exe.

The project file copies files placed here to build and publish output. Do not commit proprietary or unverified runtime files. Before producing a customer installer, populate this folder and verify that the complete output runs on a clean Windows PC without Tesseract installed.

Tesseract, Leptonica, traineddata and bundled dependency licences can differ. Keep the applicable copyright and licence notices with the exact binaries you distribute; do not assume one licence covers every DLL.

For developer troubleshooting, PHARMAPOINT_TESSERACT_PATH and an installed Tesseract on PATH remain supported when no bundled executable is present.
