"""Writes files.nsh: what the installer copies and, file by file, what the uninstaller removes."""
import pathlib
import sys

app, target = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2])
files = sorted(p for p in app.rglob("*") if p.is_file())
folders = sorted({p.relative_to(app).parent for p in files}, key=lambda p: -len(p.parts))
win = lambda p: str(p).replace("/", "\\")

out = ["!macro INSTALL_FILES"]
for folder in reversed(folders):
    out.append(f'  SetOutPath "$INSTDIR{"" if folder == pathlib.Path(".") else chr(92) + win(folder)}"')
    out += [f'  File "{p}"' for p in files if p.relative_to(app).parent == folder]
out += ["!macroend", "!macro REMOVE_FILES"]
out += [f'  Delete "$INSTDIR\\{win(p.relative_to(app))}"' for p in files]
parents = sorted({a for f in folders for a in [f, *f.parents] if a != pathlib.Path(".")}, key=lambda p: -len(p.parts))
out += [f'  RMDir "$INSTDIR\\{win(f)}"' for f in parents]
out.append("!macroend")
target.write_text("\n".join(out) + "\n", encoding="utf-8-sig")
