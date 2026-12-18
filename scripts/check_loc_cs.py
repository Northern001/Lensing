import re
import pathlib

root = pathlib.Path("app/Lensing.App")
core = pathlib.Path("app/Lensing.Core")
loc = (core / "Loc.cs").read_text(encoding="utf-8")
entry = re.compile(r'\["((?:[^"\\]|\\.)*)"\]\s*=\s*\n?\s*"((?:[^"\\]|\\.)*)"', re.S)
keys = set(m.group(1) for m in entry.finditer(loc))

call = re.compile(r'Loc\.[TF]\(\s*"((?:[^"\\]|\\.)*)"', re.S)
missing = {}
for path in list(root.glob("*.cs")) + list(core.glob("*.cs")):
    for line_no, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        for m in call.finditer(line):
            value = m.group(1)
            if value not in keys:
                missing.setdefault(value, []).append(f"{path.name}:{line_no}")
for value, places in sorted(missing.items()):
    print(repr(value), "->", ", ".join(places[:3]))
print("missing", len(missing))
