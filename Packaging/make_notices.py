# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.

"""Writes Packaging/THIRD-PARTY-NOTICES.txt from the licence and notice files of the exact packages that ship.

Run after a publish whenever a package or the .NET version changes:
    python make_notices.py
It reads out/publish/CursorSight.deps.json for the versions, and the NuGet cache (NUGET_PACKAGES or
~/.nuget/packages) for the texts. build-msix.ps1 refuses to package if the notices name other versions.
"""
import html
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
# Without arguments, for the Windows package. Otherwise: <deps.json> <output file> [file with more licences]
DEPS = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, "out", "publish", "CursorSight.deps.json")
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(HERE, "THIRD-PARTY-NOTICES.txt")
MORE = sys.argv[3] if len(sys.argv) > 3 else None
CACHE = os.environ.get("NUGET_PACKAGES") or os.path.join(os.path.expanduser("~"), ".nuget", "packages")

# Everything in deps.json is listed. This adds what a package is, and what its files do not say themselves.
ABOUT = {
    "Microsoft.NETCore.App.Runtime.win-x64": ".NET runtime (bundled, self-contained)",
    "Microsoft.NETCore.App.Runtime.linux-x64": ".NET runtime (bundled, self-contained)",
    "Microsoft.NETCore.App.Runtime.linux-arm64": ".NET runtime (bundled, self-contained)",
    "Microsoft.WindowsDesktop.App.Runtime.win-x64": "Windows desktop parts of .NET (bundled)",
    "Avalonia": "User interface",
    "Avalonia.Angle.Windows.Natives": "ANGLE, graphics for the user interface",
    "CommunityToolkit.Mvvm": "Helpers for the user interface",
    "Clipper2": "Polygon clipping (used by the OCR)",
    "HarfBuzzSharp": "Text layout",
    "Microsoft.ML.OnnxRuntime": "ONNX Runtime (runs the OCR models)",
    "RapidOcrNet": "Text recognition (OCR)",
    "SkiaSharp": "Image processing",
    "System.Speech": "Speech synthesis and recognition",
}
NOTES = {
    "RapidOcrNet":
        "RapidOcrNet is based on source code from the RapidOCR project (Apache-2.0, https://github.com/RapidAI/RapidOCR) "
        "and uses parts of the PdfPig project (Apache-2.0, https://github.com/UglyToad/PdfPig).\n"
        "The bundled OCR models (models/v5: ch_PP-OCRv5_mobile_det.onnx, ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx, "
        "latin_PP-OCRv5_rec_mobile_infer.onnx, ppocrv5_latin_dict.txt) are from the PaddleOCR project "
        "(Apache-2.0, https://github.com/PaddlePaddle/PaddleOCR).",
}
MIT = """Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE."""


def components():
    deps = json.load(open(DEPS, encoding="utf-8"))
    pairs = [key.partition("/")[::2] for key in deps.get("libraries", {})]
    return [(name.replace("runtimepack.", ""), ver) for name, ver in pairs if not name.startswith("CursorSight")]


def nuspec(folder, tag):
    for name in os.listdir(folder):
        if name.endswith(".nuspec"):
            m = re.search(f"<{tag}[^>]*>(.*?)</{tag}>", open(os.path.join(folder, name), encoding="utf-8-sig").read(), re.S)
            return html.unescape(m.group(1).strip()) if m else ""
    return ""


def cache_dir(package_id, version):
    pid = package_id.replace("runtimepack.", "").lower()
    path = os.path.join(CACHE, pid, version)
    if not os.path.isdir(path):
        sys.exit(f"Not in the NuGet cache: {pid} {version} (looked in {path})")
    return path


def read_texts(folder):
    texts = []
    for name in sorted(os.listdir(folder)):
        if re.match(r"(?i)^(licen[cs]e|third.?party.?notices)", name) and os.path.isfile(os.path.join(folder, name)):
            texts.append((name, open(os.path.join(folder, name), encoding="utf-8", errors="replace").read().strip()))
    return texts


def apache_text():
    p = os.path.join(CACHE, "microsoft.ml.onnxruntime")
    for ver in sorted(os.listdir(p)):
        t = open(os.path.join(p, ver, "ThirdPartyNotices.txt"), encoding="utf-8", errors="replace").read()
        m = re.search(r"Apache License\s*\n\s*Version 2\.0, January 2004.*?END OF TERMS AND CONDITIONS", t, re.S)
        if m:
            return m.group(0).strip()
    sys.exit("Could not find the Apache-2.0 licence text.")


def main():
    out = ["CursorSight third-party notices", "=" * 31, "",
           "CursorSight includes the following third-party software. Each is used under the licence shown below.",
           "This file is generated from the licence files of the exact versions in this package.", ""]
    index = []
    sections = []
    shown_texts = {}
    for name, ver in components():
        folder = cache_dir(name, ver)
        licence = nuspec(folder, "license")
        texts = read_texts(folder)
        # Some packages only name their licence. MIT asks for the full text with the copyright line.
        if not any(re.match(r"(?i)licen", f) for f, _ in texts):
            if licence == "MIT":
                texts.insert(0, ("MIT License", f"{nuspec(folder, 'copyright') or nuspec(folder, 'authors')}\n\n{MIT}"))
            elif licence == "Apache-2.0":
                texts.insert(0, ("Apache License 2.0", apache_text()))
            else:
                sys.exit(f"No licence text for {name} {ver} ({licence}).")
        title = f"{name} {ver}" + (f": {ABOUT[name]}" if name in ABOUT else "")
        index.append(f"- {title}")
        sec = ["", "-" * 100, title, "-" * 100, ""]
        if name in NOTES:
            sec += [NOTES[name], ""]
        for fname, text in texts:
            if text in shown_texts:
                sec += [f"[{fname}] The same text as for {shown_texts[text]}, above.", ""]
            else:
                shown_texts[text] = f"{name} {ver}"
                sec += [f"[{fname}]", "", text, ""]
        sections += sec
    if MORE:
        index.append("- Vosk 0.3.45 and its small English model 0.15: speech recognition for voice commands")
        sections += ["", "-" * 100, index[-1][2:], "-" * 100, "", open(MORE, encoding="utf-8").read().strip(), ""]
    out += ["Components:", *index, *sections]
    open(OUT, "w", encoding="utf-8", newline="\n" if MORE else "\r\n").write("\n".join(out) + "\n")
    print(f"Wrote {OUT} ({os.path.getsize(OUT) // 1024} KB, {len(index)} components)")


if __name__ == "__main__":
    main()
