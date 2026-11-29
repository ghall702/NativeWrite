#!/usr/bin/env bash
# Regenerates docs/images from NativeWrite's real engine (ink geometry, templates, PDF export).
# Needs: .NET 10 SDK, python3 + Pillow, poppler-utils (pdftoppm), network access to PyPI.
# Handwriting uses the public-domain Hershey "cursive" single-stroke font as pen paths.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

pip download Hershey-Fonts==2.1.0 --no-deps -d "$work/whl" -q
mkdir -p "$work/fonts"
python3 -I - "$work/whl"/*.whl "$work/fonts" <<'PY'
import zipfile, re, base64, io, tarfile, sys
src = zipfile.ZipFile(sys.argv[1]).read('HersheyFonts/HersheyFonts.py').decode()
data = base64.b64decode(re.search(r"__compressed_fonts_base64 = B'''(.*?)'''", src, re.S).group(1).replace('\n', ''))
with tarfile.open(fileobj=io.BytesIO(data)) as tf:   # data only; the package code is never executed
    for m in tf.getmembers():
        if m.isfile() and '..' not in m.name and not m.name.startswith('/'):
            open(f"{sys.argv[2]}/{m.name.split('/')[-1]}", 'wb').write(tf.extractfile(m).read())
PY

dotnet run -c Release --project "$root/tools/NativeWrite.Showcase" -- "$work/fonts/cursive" "$work/out"
cd "$work/out"
for f in hero pens smartboard paper-white paper-cream paper-blue paper-black; do pdftoppm -png -r 144 -singlefile "$f.pdf" "$f"; done
pdftoppm -png -r 40 templates.pdf tpl
python3 -I "$root/tools/compose-showcase.py" "$work/out" "$root/docs/images" "$root/assets"
