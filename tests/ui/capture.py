"""Render the actual Dev pages in an isolated build. Never run Main, engine or watchers."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

source = Path(sys.argv[1]).resolve()
dest = Path(sys.argv[2]).resolve()
THEMES = ("light", "dark", "contrast")
dimensions = sys.argv[3:6] or ["900", "600", "1"]
here = Path(__file__).resolve().parent
work = source/"app/obj-dev"
work.mkdir(parents=True, exist_ok=True)

def fixture(catalog):
    """Invented PC: every screen has something to show, nothing is read from the real one."""
    on = {"gamemode.on": "applied", "wu.noreboot": "applied", "search.web.off": "partial"}
    want = {"power.plan", "mouse.accel.off", "gpu.hags.on", "gamedvr.off", "widgets.off", "taskbar.end.task", "ads.start.off"}
    rows = []
    for a in catalog:
        if a.get("myth") or a.get("retired"): continue
        st = on.get(a["id"], "notApplied")
        rows.append({**{k: a.get(k, "") for k in ("id","group","title","what","effect","risk","note","impact","benefit","restart","source")},
            "danger": bool(a.get("danger")), "expert": bool(a.get("expert")), "status": st, "undoable": st != "notApplied" and a["id"] != "wu.noreboot",
            "recommended": a["id"] in want, "reason": "подходит этому компьютеру" if a["id"] in want else "", "notFit": "", "checkDetail": ""})
    def f(sev, title, detail="", hint="", link=""): return dict(severity=sev, title=title, detail=detail, hint=hint, link=link, fix="")
    step = lambda st: dict(title="Режим питания", status=st, before="сбалансированный", after="максимальный", current="максимальный" if st == "ok" else "экономия")
    ops = [dict(id="a1", at="2026-12-31T10:40:00", legacy=False, actions=[dict(id="gamemode.on", title="Игровой режим Windows", steps=[step("ok")]), dict(id="search.web.off", title="Поиск без интернета", steps=[step("ok")])]),
           dict(id="a2", at="2026-12-26T20:05:00", legacy=False, actions=[dict(id="power.plan", title="Электропитание для производительности", steps=[step("conflict")])])]
    report = dict(hw=dict(cpu="Ryzen 5 5600", gpu="RTX 3060"), hints=["Мало места на системном диске: 9 ГБ"], system=dict(ramFreeGb=6.1, startupOn=2, startup=["Steam", "Discord"], topMemory=["chrome 900 МБ"]))
    return dict(match=match(), report=report, actions=rows, myths=[a for a in catalog if a.get("myth")],
        hw=dict(cpu="AMD Ryzen 5 5600 6-Core Processor", gpu="NVIDIA GeForce RTX 3060", driver="591.01", ramGb=16, ramType="DDR4", ramMhz=2666, ssd=True, hz=60, wired=True, os="Windows 11 Pro", build="26200", cs2=True, dota=True),
        health=dict(items=[f("bad","Монитор работает на 60 Гц, хотя умеет 165","Картинка обновляется реже, чем может.","Включите 165 Гц в настройках экрана.","ms-settings:display-advanced"),
            f("warn","На диске C: осталось 9 ГБ","Свободно 9 ГБ из 476.","Удалите временные файлы.","pckit:clean"), f("unknown","Состояние диска","Windows не сообщила данные. Это не значит, что диск неисправен."),
            f("ok","Драйвер видеокарты","591.01, свежий."), f("ok","Оперативная память","16 ГБ, 3200 МГц.")]),
        history=dict(operations=ops), interrupted=dict(id="a3", kind="apply"),
        changes=[dict(at="31.12.2026 10:12", command="clean", title="Удалили временные файлы, 2,1 ГБ", rows=[dict(id="Кэш Chrome", ok=True)]), dict(at="26.12.2026 19:30", command="undo", rows=[dict(id="mouse.accel.off", ok=True)])],
        **{"clean-list": dict(items=[dict(id="temp", group="Временные файлы", title="Временные файлы Windows", what="Файлы за последние сутки не трогаем.", where="C:\\Windows\\Temp", sizeMb=2150, count=812, suggested=True, token="t"),
            dict(id="chrome", group="Браузеры", title="Кэш Chrome", what="Сайты один раз откроются чуть медленнее. Пароли и история останутся.", where="C:\\Users\\Игрок\\AppData\\Local\\Google\\Chrome", sizeMb=840, count=4021, suggested=True, token="t")]),
          "startup-list": dict(items=[dict(id="s1", kind="run", name="Steam", description="Steam Client", publisher="Valve", enabled=True, advice="off", adviceNote="Можно открыть вручную перед игрой."),
            dict(id="s2", kind="run", name="Realtek Audio", description="Звук", publisher="Realtek", enabled=True, advice="keep", adviceNote="Отвечает за звук."),
            dict(id="s3", kind="task", name="AdobeUpdater", description="", publisher="Adobe", enabled=False, where="планировщик: каждый день")]),
          "apps-list": dict(items=[dict(id="a", name="Solitaire", level="safe"), dict(id="b", name="Clipchamp", level="ask")]),
          "dns-adapters": dict(items=[dict(id="d", name="Ethernet", servers="192.168.1.1", ready=True, dhcp=True)]),
          "bios-info": dict(bios=dict(maker="MSI", model="B550-A PRO", bios="7C56", xmp="Нажмите F4 или найдите A-XMP на главном экране", rebar="Settings → Advanced → PCIe", uefi=True, key="Del"))})

def match():
    """Invented match: 7 freezes in 40 minutes."""
    import math
    fps = [268 + round(18*math.sin(i/9) + 9*math.sin(i/2.3)) for i in range(120)]
    return dict(game="Counter-Strike 2", at="2026-12-31T00:20:00", sec=2412, avg=268, low1=171, longest=210, freezes=7, unexplained=1, netState="ok",
        netText="Интернет был в порядке: обычный ответ 24 мс, потеряно 0%. Это проверка вашей связи, а не сервера игры.", bin=20.1, fps=fps, marks=[290, 680, 705, 1230, 1590, 1905, 2190],
        causes=[dict(key="cpu", text="Процессор занимала программа: Chrome", advice="Закройте программу перед игрой или поручите это игровому режиму.", fix="gamemode", count=4, constant=False),
                dict(key="hot", text="Видеокарта снижала частоту из-за нагрева", advice="Почистите от пыли видеокарту и корпус, проверьте, крутятся ли вентиляторы.", fix="monitor", count=2, constant=False)])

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
          "public static Task<Dictionary<string, object>> Run(string cmd, IEnumerable<string> ids, Action<Dictionary<string, object>> onMsg) { return Pckit.MainWindow.Fake(cmd); }", "\n\n        ")
    patch("src/Core.cs","public bool Save()", "public bool Save() { return true; }\n", "\n    }")
    patch("src/GameMode.cs","var _ = FillGmApps(list);","")
    patch("src/MonitorPage.cs","mon = new LiveMonitor();","", "\n        }")
    patch("src/Prefs.cs","return Autostart.On;", "return false;")
    for file in ("src/App.cs","src/Optimize.cs"): patch(file,"SystemParameters.HighContrast","(Environment.GetCommandLineArgs()[2] == \"contrast\")")
    patch("src/MatchEngine.cs","Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.DataName, \"matches.json\")","Path.GetFullPath(\"matches-\" + System.Diagnostics.Process.GetCurrentProcess().Id + \".json\")")
    patch("src/Report.cs",'Path.Combine(Log.Folder, "outbox.json")','Path.GetFullPath("outbox-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".json")')
    shutil.copy2(here/"Capture.cs",folder/"app/src/Capture.cs")
    (folder/"fixture.json").write_text(json.dumps(fixture(json.loads((folder/"data/actions.json").read_text(encoding="utf-8-sig")))), encoding="utf-8")
    subprocess.run(["powershell.exe","-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File","app/build.ps1","-Dev"],cwd=folder,check=True)
    runs = [subprocess.Popen([folder/"app/obj-dev/nolagi-dev.exe",dest/theme,theme,*dimensions],cwd=folder) for theme in THEMES]
    try:
        for run in runs: assert run.wait(timeout=90) == 0, "capture failed, see error.txt"
    finally:
        for run in runs:
            if run.poll() is None: run.kill()
