import re
import pathlib

root = pathlib.Path("app/Lensing.App")
loc = (pathlib.Path("app/Lensing.Core") / "Loc.cs").read_text(encoding="utf-8")
entry = re.compile(r'\["((?:[^"\\]|\\.)*)"\]\s*=\s*\n?\s*"((?:[^"\\]|\\.)*)"', re.S)
keys = set(m.group(1) for m in entry.finditer(loc))

attr = re.compile(r'\b(?:Text|Content|Header|ToolTip|PlaceholderText)="([^"]+)"')
missing = {}
for path in root.glob("*.xaml"):
    for line_no, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        if line.lstrip().startswith("<!--"):
            continue
        for m in attr.finditer(line):
            value = m.group(1)
            if value.startswith("{"):
                continue
            if value.strip() == "":
                continue
            if value not in keys:
                missing.setdefault(value, []).append(f"{path.name}:{line_no}")
for value, places in sorted(missing.items()):
    print(repr(value), "->", ", ".join(places[:3]))
print("missing", len(missing))
