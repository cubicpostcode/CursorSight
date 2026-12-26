# Third-party components in 2.0

Checked on 2026-12-26 from the licence data inside each package. All are compatible with GPL-3.0-or-later.
The full licence texts must go into each package. `Packaging/THIRD-PARTY-NOTICES.txt` covers the Windows x64 package of 2.0.

| Component | Version | Licence |
|---|---|---|
| .NET runtime (in self-contained builds) | 11.0 | MIT |
| Avalonia and its platform packages | 12.2.2 | MIT |
| Avalonia.Angle.Windows.Natives (ANGLE) | 2.1.27548 | BSD-3-Clause |
| MicroCom.Runtime | 0.11.7 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| SkiaSharp / HarfBuzzSharp | 3.119.4 / 8.3.1.3 | MIT |
| RapidOcrNet | 4.2.0 | Apache-2.0 |
| PaddleOCR v5 models, shipped in RapidOcrNet | v5 | Apache-2.0 |
| ONNX Runtime | 1.29.0 | MIT |
| Clipper2 | 2.0.0 | BSL-1.0 |
| System.Numerics.Tensors | 9.0.0 | MIT |
| System.Speech (Windows only) | 11.0.1 | MIT |
| Tmds.DBus.Protocol | 0.94.1 | MIT |
| Vosk (GNU/Linux only), with Kaldi, OpenFst, OpenBLAS and CLAPACK built in | 0.3.45 | Apache-2.0; OpenBLAS and CLAPACK BSD-3-Clause |
| Vosk small English model (GNU/Linux only) | 0.15 | Apache-2.0 |

Vosk and its model are not NuGet packages. `src/CursorSight.Platform.Linux/Speech.proj` fetches them while building and checks their SHA-256 sums.
Avalonia.BuildServices (MIT) is downloaded as a dependency of Avalonia, but never runs and is not shipped.
Tests use xunit.v3 (Apache-2.0) and Microsoft's test packages (MIT); none of them ship.
The logo is drawn by `Packaging/make_assets.py`. The sounds are made by the app itself.
