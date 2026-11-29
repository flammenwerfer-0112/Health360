# ADR 0004: Camera barcode scanning with BarcodeScanning.Native.Maui

- **Status:** Accepted
- **Date:** 2026-11-29

## Context

Barcode lookup ([FEATURES.md](../FEATURES.md), Nutrition) already works from a typed code: household foods, then Open Food Facts, then USDA branded foods. It needs a camera scanner on Android and Windows. The app's screens are Razor components in a BlazorWebView, so the camera has to come from the MAUI host behind an adapter, as `IPhotoCapture` does for photos. MediaPicker, which photos use, hands off to the system camera and returns a still image, so it can't read a code while the member aims.

[ADR 0001](0001-language-and-stack.md) named two MAUI libraries for this: ZXing.Net.Maui and BarcodeScanning.Native.Maui. Both are MIT licensed and target .NET 10 on Android and Windows.

## Decision

Scan with **BarcodeScanning.Native.Maui** (3.1.0), shown as a native camera page over the app.

- **Detection is native and on the device.** Android uses Google ML Kit with its bundled model, so it doesn't depend on Play Services downloading a model. Windows uses zxing-cpp. ZXing.Net.Maui runs managed ZXing on every platform, which reads damaged or angled retail barcodes less reliably than ML Kit.
- **Only retail symbologies are read:** EAN-13, EAN-8, UPC-A and UPC-E, and only within the visible preview. The page closes on the first code that passes its check digit. A UPC-E is expanded to its UPC-A (`Gtin.ExpandUpcE`). It is expanded only when the scanner reports UPC-E, because the same 8 digits read as an EAN-8 are another product.
- **Shared screens see only `IBarcodeScanner`** (`Health360.UI`). It returns a code, or a status for cancelled, no camera permission, or no camera. A host without a scanner gets `NoBarcodeScanner`, and the Food tab then offers only typing. A scanned code goes through the same lookup as a typed one.
- **Privacy:** no camera frame is saved, uploaded or logged. The page doesn't capture images.

## Consequences

- One package (and, on Android, its CameraX and ML Kit dependencies) joins the MAUI app's dependency and update surface. The bundled ML Kit model makes the Android app a few megabytes larger.
- The CameraX and ML Kit packages import the same `.aar` twice, so the Android build warns XA4301 for each duplicated native library. The MAUI project suppresses only that warning, only on Android.
- On Windows the library catches a camera that fails to start and only writes a debug message, so the page can't tell. The scanner checks Windows' camera privacy setting before opening the page, on Windows 10 2004 and later where that check exists. The page also says that a dark preview may mean another app has the camera. Android opens the rear camera, or the front one on a device that has only that. The library selects a camera only by facing, so on a device whose only camera is external the scanner reports no camera, and the member types the code.
- Real scanning, camera permission prompts and Windows webcams are checked on devices. The core test suite covers the shared parts: the code mapping, UPC-E expansion and the Food tab's handling of each scan outcome.

**Revisit this decision** if the package stops tracking new .NET MAUI releases, if Windows scanning proves unreliable on common webcams, or if label OCR's in-app camera ([FEATURES.md](../FEATURES.md)) needs a camera page that should be shared with the scanner.
