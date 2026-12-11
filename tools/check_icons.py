"""Sprawdza, czy kazdy klucz ikony (Icon* / DrIcon*) uzyty w kodzie apki i Core istnieje w Theme/Icons.xaml.

Brak zasobu = pusty przycisk bez bledu (e7g-2 zgubil tak 28 ikon rysowania), stad ten skrypt.
Uzycie: python tools/check_icons.py   (kod wyjscia 1, gdy czegos brakuje)
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
ICONS = ROOT / "src/VdReplay.App/Theme/Icons.xaml"
DIRS = [ROOT / "src/VdReplay.App", ROOT / "src/VdReplay.Core"]

defined = set(re.findall(r'x:Key="((?:Dr)?Icon[A-Za-z0-9]+)"', ICONS.read_text(encoding="utf-8")))
# literal w cudzyslowie ("IconGear") albo StaticResource IconGear w XAML
pat = re.compile(r'"((?:Dr)?Icon[A-Z][A-Za-z0-9]*)"|StaticResource\s+((?:Dr)?Icon[A-Z][A-Za-z0-9]*)\}')
used = {}
for d in DIRS:
    for f in list(d.rglob("*.cs")) + list(d.rglob("*.xaml")):
        if any(p in ("obj", "bin") for p in f.parts) or f == ICONS:
            continue
        for m in pat.finditer(f.read_text(encoding="utf-8", errors="replace")):
            key = m.group(1) or m.group(2)
            used.setdefault(key, set()).add(f.relative_to(ROOT).as_posix())

missing = sorted(k for k in used if k not in defined)
print(f"ikony w Icons.xaml: {len(defined)}, uzyte klucze: {len(used)}, brakujace: {len(missing)}")
for k in missing:
    print(f"  BRAK {k}: {', '.join(sorted(used[k]))}")
sys.exit(1 if missing else 0)
