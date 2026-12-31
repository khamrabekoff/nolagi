"""Render the actual Dev pages in an isolated build. Never run Main, engine or watchers."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

source = Path(sys.argv[1]).resolve()
dest = Path(sys.argv[2]).resolve()
dimensions = sys.argv[3:6] or ["900", "600", "1"]
here = Path(__file__).resolve().parent
work = source/"app/obj-dev"
work.mkdir(parents=True, exist_ok=True)

def patch(file, old, new, end=None):
    path = folder/"app"/file
    s = path.read_text(encoding="utf-8-sig")
    if end:
        pos = s.index(old)
        s = s[:pos] + new + s[s.index(end, pos+len(old)):]
    else:
        assert old in s, old
        s = s.replace(old, new, 1)
    path.write_text(s, encoding="utf-8-sig")

with tempfile.TemporaryDirectory(dir=work) as d:
    folder = Path(d)
    for name in ["app/src", "engine", "data"]:
        shutil.copytree(source/name, folder/name)
    for name in ["app/app.manifest", "app/build.ps1", "app/bridge.ps1", "app/nolagi.ico", "CHANGELOG.md"]:
        shutil.copy2(source/name, folder/name)
    patch("build.ps1","$secrets =", "$secrets = $null\n", "$key = ''")
    patch("src/App.cs","public static void Main()", "public static void Main() { Pckit.MainWindow.Capture(); }\n", "\n    }")
    patch("src/App.cs","cfg = Settings.Load();","cfg = new Settings();\n", "\n        }")
    patch("src/App.cs",'Dev ? "Nolagi-dev"','Dev ? "Nolagi-Capture-" + Guid.NewGuid().ToString("N")')
    patch("src/Core.cs","public static Task<Dictionary<string, object>> Run(string cmd, IEnumerable<string> ids, Action<Dictionary<string, object>> onMsg)",
          "public static Task<Dictionary<string, object>> Run(string cmd, IEnumerable<string> ids, Action<Dictionary<string, object>> onMsg) { return Task.FromResult(J.Parse(\"{}\")); }", "\n\n        ")
    patch("src/Core.cs","public bool Save()", "public bool Save() { return true; }\n", "\n    }")
    patch("src/GameMode.cs","var _ = FillGmApps(list);","")
    patch("src/MonitorPage.cs","mon = new LiveMonitor();","", "\n        }")
    patch("src/Prefs.cs","return Autostart.On;", "return false;")
    shutil.copy2(here/"Capture.cs",folder/"app/src/Capture.cs")
    actions = json.loads((folder/"data/actions.json").read_text(encoding="utf-8-sig"))
    (folder/"catalog.json").write_text(json.dumps(dict(hw={},actions=[a for a in actions if not a.get("myth")],myths=[a for a in actions if a.get("myth")])), encoding="utf-8")
    subprocess.run(["powershell.exe","-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File","app/build.ps1","-Dev"],cwd=folder,check=True)
    for theme in ("light","dark"):
        subprocess.run([folder/"app/obj-dev/nolagi-dev.exe",dest/theme,theme,*dimensions],cwd=folder,check=True,timeout=55)
