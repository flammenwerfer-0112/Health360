# ADR 0005: In-app label camera on the barcode scanner's camera view

- **Status:** Accepted
- **Date:** 2026-12-06
- **Update:** 2026-12-28. Rechecked on .NET 11: CommunityToolkit.Maui.Camera 9.0.0 supports it but is built against CameraX 1.5, still behind the scanner's 1.6, so the decision stands. The camera was tried on an Android phone and on Windows (a phone serving as the webcam) and worked on both.

## Context

Nutrition-label OCR ([FEATURES.md](../FEATURES.md)) asks for a framing guide in the camera. The label photo came from MediaPicker (`IPhotoCapture`), which hands off to the system camera, so the guide could only be shown as an illustration and tips before the camera opened. A guide inside the viewfinder needs a camera page drawn by the app, on Android and Windows. [ADR 0004](0004-barcode-scanner.md) asked for this decision to be revisited when label OCR needed such a page.

Two ways were considered:

- **CommunityToolkit.Maui.Camera** takes real stills, but its last .NET 10 release (7.0.0) is built against CameraX 1.4 while BarcodeScanning.Native.Maui 3.1.0 brings CameraX 1.6, so the app would ship one library against a CameraX version it wasn't built for, and two camera stacks.
- **BarcodeScanning.Native.Maui's `CameraView`**, already in the app, can hand back the next preview frame (`ForceFrameCapture`, `OnImageCaptured`) on both platforms.

## Decision

Take label photos with the **barcode scanner's `CameraView`**, on a separate page (`LabelCameraPage`), with no new package.

- **Shared screens see only `ILabelCamera`** (`Health360.UI`). It returns a JPEG, or a status for cancelled, no camera permission, or no camera. Hosts without it get `NoLabelCamera`, and "Take photo" uses the system camera as before. The MAUI app supplies `MauiLabelCamera`, which finds a camera and asks for its permission as the scanner does (`DeviceCamera`).
- **The guide** is drawn over the preview in a `GraphicsView` that doesn't take taps (tap to focus still works): the preview inset by 8% of its shorter side, dimmed outside, with marked corners (`LabelFraming.Guide`). The tips stay on the page.
- **The photo** is the frame after Take photo, at the view's High quality (1920 × 1080). It is turned upright (Android frames come in the sensor's orientation; the turn follows the sensor's mounting and the display's rotation, `LabelFraming.UprightTurn`), cropped to what the preview showed (both previews fill and crop centred, `LabelFraming.Visible`), kept within 2048 px and encoded as JPEG in memory, without metadata. The scan then treats it like any other photo: `LabelPhoto.Prepare` strips and checks it, the member checks it, and it is sent only with the `photo_ai` consent.
- **Privacy:** nothing from this page is written to disk, uploaded or logged; the photo goes back to the scan in memory.

## Consequences

- A preview frame isn't a full-resolution still: at most 1920 × 1080, from the analysis stream, without the still pipeline's processing. That is enough for a label that fills the guide; a blurred frame is caught by the member's check before sending, and Retake reopens the camera.
- The view runs barcode detection on every frame whatever it is asked for, so the page asks for only EAN-13 to keep that cheap. Nothing is done with what it finds.
- The upright turn assumes CameraX's default camera for a facing is the first camera with that facing that Android lists, and Windows webcams deliver upright frames. A Windows tablet's rear camera in portrait may come out sideways; the member sees that before sending.
- The camera page, the frame's orientation and crop, the permission prompt and Windows webcams are checked on devices. The core suite covers the guide and crop geometry, the turn, and the Food tab's handling of each outcome.

## Device checks

Checked by hand on 2026-12-28, on the pull request's code before it was merged, on a Samsung SM-A356U1 (Android 17, API 37) and a Windows PC with a webcam. All passed:

- Android: the photo is upright and matches what the preview showed, in portrait and landscape.
- Android: allowing and refusing camera permission, Cancel and Back.
- Android: small label print is sharp enough to read by eye. Reading accuracy is for the label OCR eval to measure, which hasn't been run live yet.
- Windows: the preview shows, and the photo is taken and upright.
- Both: the barcode scanner still opens after its camera lookup and permission check moved to `DeviceCamera`.

Not checked: other phones, and a Windows tablet's rear camera in portrait.

**Revisit this decision** if frames prove too soft for reliable OCR on common devices, or if a camera library for the app's .NET version with stills and a CameraX version compatible with the scanner's becomes available.
