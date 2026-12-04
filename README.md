# Drop Wheel

Drag a file, hold still for a moment, and drop it on a format.

## Build it

Needs Windows 11, plus Microsoft Word for document conversions. The compiler is already part of Windows.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

## Use it

1. Double-click `DropWheel.exe`. A coloured ring appears in the system tray (it may be behind the `^` arrow).
2. In File Explorer or on the desktop, start dragging a file.
3. Pause for about half a second, or press **Alt**. The wheel opens around the cursor.
4. Drop the file on a format. The new file is saved next to the original.

To cancel, drop in the middle of the wheel, drag outside it, or press **Esc**.

Right-click the tray icon to pause it, turn notifications on or off, start it with Windows, open the log, or exit.

Notifications are off by default. A message still appears if a conversion fails.

## Formats

| You drag | You can make |
|---|---|
| PDF | Word, JPG, PNG, WEBP, TIFF, Text |
| JPG, PNG, WEBP, BMP, GIF, TIFF, HEIC, AVIF | JPG, PNG, WEBP, PDF, TIFF, BMP, GIF |
| DOCX, DOC, RTF, ODT, TXT | PDF, Word, Text, JPG, PNG, WEBP |

A file's own format is left off its wheel. With several files selected, the wheel shows the formats they share.

## Good to know

- Originals are never changed, and existing files are never overwritten (you get `name (2)`).
- A multi-page document turned into JPG, PNG or WEBP becomes a folder with one image per page. TIFF keeps all pages in one file.
- Word, Text and Word-to-PDF conversions use Microsoft Word.
- Turning a Word document into PDF or images has been slow on this PC (30 to 90 seconds).
- PDF to Word works best on simple layouts. Scanned pages stay as pictures.
- WEBP is saved lossless. Photos will be larger than with normal "lossy" WEBP.
- Animated GIFs convert their first frame only.
- It does not work when dragging from a program that is running as administrator.
- Everything runs on this PC. Nothing is uploaded.

## Rebuild after editing

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Exit the app from the tray first.
