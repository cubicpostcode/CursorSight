"""Writes Packaging/THIRD-PARTY-NOTICES.txt from the licence and notice files of the exact packages that ship.

Run after a publish whenever a package or the .NET version changes:
    python make_notices.py
It reads out/publish/CursorSight.deps.json for the versions, and the NuGet cache (NUGET_PACKAGES or
~/.nuget/packages) for the texts. build-msix.ps1 refuses to package if the notices name other versions.
"""
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
DEPS = os.path.join(HERE, "out", "publish", "CursorSight.deps.json")
OUT = os.path.join(HERE, "THIRD-PARTY-NOTICES.txt")
CACHE = os.environ.get("NUGET_PACKAGES") or os.path.join(os.path.expanduser("~"), ".nuget", "packages")

# (package id as in deps.json, what it is, licence, extra notes). Order = order in the file.
COMPONENTS = [
    ("runtimepack.Microsoft.NETCore.App.Runtime.win-x64", ".NET runtime (bundled, self-contained)", None, ""),
    ("runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64", "WPF and Windows Forms (bundled)", None, ""),
    ("System.Speech", "Speech synthesis and recognition", None, ""),
    ("RapidOcrNet", "Text recognition (OCR)", "Apache-2.0",
     "RapidOcrNet is based on source code from the RapidOCR project (Apache-2.0, https://github.com/RapidAI/RapidOCR) "
     "and uses parts of the PdfPig project (Apache-2.0, https://github.com/UglyToad/PdfPig).\n"
     "The bundled OCR models (models/v5: ch_PP-OCRv5_mobile_det.onnx, ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx, "
     "latin_PP-OCRv5_rec_mobile_infer.onnx, ppocrv5_latin_dict.txt) are from the PaddleOCR project "
     "(Apache-2.0, https://github.com/PaddlePaddle/PaddleOCR)."),
    ("Microsoft.ML.OnnxRuntime", "ONNX Runtime (runs the OCR models)", None, ""),
    ("Microsoft.ML.OnnxRuntime.Managed", "ONNX Runtime .NET bindings", None, ""),
    ("SkiaSharp", "Image processing", None, ""),
    ("SkiaSharp.NativeAssets.Win32", "Skia native library for Windows", None, ""),
    ("Clipper2", "Polygon clipping (used by the OCR)", None, ""),
    ("System.Numerics.Tensors", "Tensor types (used by ONNX Runtime)", None, ""),
]


def versions():
    deps = json.load(open(DEPS, encoding="utf-8"))
    found = {}
    for key in deps.get("libraries", {}):
        name, _, ver = key.partition("/")
        found[name.lower()] = (name, ver)
    return found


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
    found = versions()
    out = ["CursorSight third-party notices", "=" * 31, "",
           "CursorSight includes the following third-party software. Each is used under the licence shown below.",
           "This file is generated from the licence files of the exact versions in this package.", ""]
    index = []
    sections = []
    for pid, what, licence, notes in COMPONENTS:
        if pid.lower() not in found:
            sys.exit(f"{pid} is not in the published dependencies; update COMPONENTS.")
        name, ver = found[pid.lower()]
        shown = name.replace("runtimepack.", "")
        index.append(f"- {shown} {ver}: {what}")
        sec = ["", "-" * 100, f"{shown} {ver}  ({what})", "-" * 100, ""]
        if notes:
            sec += [notes, ""]
        texts = read_texts(cache_dir(pid, ver))
        if licence == "Apache-2.0" and not texts:
            texts = [("Apache License 2.0", apache_text())]
        if not texts:
            sys.exit(f"No licence file found for {shown} {ver}.")
        for fname, text in texts:
            sec += [f"[{fname}]", "", text, ""]
        sections += sec
    out += ["Components:", *index, *sections]
    open(OUT, "w", encoding="utf-8", newline="\r\n").write("\n".join(out) + "\n")
    print(f"Wrote {OUT} ({os.path.getsize(OUT) // 1024} KB, {len(COMPONENTS)} components)")


if __name__ == "__main__":
    main()
