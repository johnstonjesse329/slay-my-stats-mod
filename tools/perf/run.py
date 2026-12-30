"""Run the performance profiler in a headless, offline copy of the game. Local testing only.

usage: python tools/perf/run.py [--mod-source DIR] [--pass count|cost] [--scenario main|growth] [--name NAME]

One game at a time (a counting pass may run beside one game someone else started, never touched; counts do
not depend on load; a timing pass needs the machine to itself and waits for it), pinned to one core that is not CPU 0, below normal priority, stopped after 5 minutes.
The game copy and every run folder are under WORK; the installed game and the player's folders are not touched.
Uploads are off and every address in the mod's config points at a listener in this process, which records
each request: anything but a GET of the stats files fails the run.
"""
import argparse, csv, ctypes, json, os, shutil, subprocess, sys, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SIM = Path("D:/SlayMyStats/sim-game/v0.115.0")
WORK = Path("D:/SlayMyStats/data-audit/modperf")
STATS = Path("D:/SlayMyStats/release-27/prod-after/data/mod/v1")  # the published stats files, so the hover and pick paths have data
GAME = WORK / "game"
MOD_DATA = "SlayTheSpire2/default/1/mod_data/slaymystats-9acc95b6b7835a12/data"
CAP_SECONDS = 290
WAIT_SECONDS = 2400
OWN = []


def game_pids():
    out = subprocess.run(["tasklist", "/fo", "csv", "/nh"], capture_output=True, text=True).stdout
    return {int(r[1]) for r in csv.reader(out.splitlines()) if r and r[0].lower().startswith("slaythespire2")}


def setup_game():
    for f in SIM.rglob("*"):
        rel = f.relative_to(SIM)
        if f.is_file() and rel.parts[0] != "mods" and f.name != ".sim_staged.json" and not (GAME / rel).exists():
            (GAME / rel).parent.mkdir(parents=True, exist_ok=True)
            os.link(f, GAME / rel)


def export(ref, to):
    """A clean copy of one commit of the mod, so a build does not pick up work in progress in the tree."""
    shutil.rmtree(to, ignore_errors=True)
    to.mkdir(parents=True)
    tar = to.parent / f"{to.name}.tar"
    subprocess.run(["git", "-C", str(REPO), "archive", "-o", str(tar), ref], check=True)
    subprocess.run(["tar", "-xf", tar.name, "-C", to.name], cwd=to.parent, check=True)
    tar.unlink()
    return to


def build(mod_source, out):
    setup_game()
    for project, to in ((Path(mod_source) / "SlayMyStats.csproj", out / "mod"), (REPO / "tools/perf/SmsPerf.csproj", out / "perf")):
        r = subprocess.run(["dotnet", "build", str(project), "-c", "Release", "-o", str(to), "-nologo", "-v", "q",
                            f"-p:Sts2Path={GAME}", f"-p:GameDir={GAME}", "-p:InstallMod=false"],
                           capture_output=True, text=True, timeout=600)
        if r.returncode:
            raise SystemExit(f"build of {project.name} failed:\n{r.stdout[-3000:]}")


def install(mod_source, built):
    shutil.rmtree(GAME / "mods", ignore_errors=True)
    for name, dll_from, manifest in (("SlayMyStats", built / "mod/SlayMyStats.dll", Path(mod_source) / "SlayMyStats.json"),
                                     ("SmsPerf", built / "perf/SmsPerf.dll", REPO / "tools/perf/SmsPerf.json")):
        d = GAME / "mods" / name
        d.mkdir(parents=True)
        shutil.copy(dll_from, d)
        shutil.copy(manifest, d)


class Listener(BaseHTTPRequestHandler):
    requests = []

    def do_GET(self):
        Listener.requests.append(("GET", self.path))
        f = STATS / self.path.rsplit("/", 1)[-1]
        body = f.read_bytes() if f.is_file() else b""
        self.send_response(200 if body else 404)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_POST(self):
        Listener.requests.append((self.command, self.path))
        self.send_response(503)
        self.end_headers()

    do_PUT = do_POST

    def log_message(self, *a):
        pass


def environment(run, **extra):
    env = {k: v for k, v in os.environ.items() if k.upper() not in ("STEAMAPPID", "STEAMGAMEID")}
    for d in ("Local", "Temp"):
        (run / d).mkdir(parents=True, exist_ok=True)
    env.update(APPDATA=str(run), LOCALAPPDATA=str(run / "Local"), TEMP=str(run / "Temp"), TMP=str(run / "Temp"), **extra)
    return env


def launch(run, env, others_allowed=0):
    others = game_pids() - {p.pid for p in OWN}
    if len(others) > others_allowed:
        raise SystemExit(f"{len(others)} SlayTheSpire2 process(es) I did not start running ({others}), "
                         f"{others_allowed} allowed; doing nothing")
    p = subprocess.Popen([str(GAME / "SlayTheSpire2.exe"), "--display-driver", "headless", "--force-steam=off",
                          "--audio-driver", "Dummy", "--max-fps", "60"], cwd=GAME, env=env,
                         stdout=open(run / "stdout.log", "wb"), stderr=subprocess.STDOUT,
                         creationflags=subprocess.BELOW_NORMAL_PRIORITY_CLASS)
    OWN.append(p)
    # One core, not CPU 0.
    if not ctypes.windll.kernel32.SetProcessAffinityMask(ctypes.c_void_p(int(p._handle)), ctypes.c_size_t(1 << 4)):
        stop()
        raise SystemExit("could not pin the game to one core")
    return p


def stop():
    for p in OWN:
        if p.poll() is None:
            p.kill()
            p.wait()


def settings_seed():
    """One boot with an empty user folder writes default settings; agree to mods in that copy."""
    seed = WORK / "settings.seed.save"
    if seed.exists():
        return seed
    shutil.rmtree(GAME / "mods", ignore_errors=True)
    d = WORK / "boot"
    shutil.rmtree(d, ignore_errors=True)
    d.mkdir(parents=True)
    f = d / "SlayTheSpire2/default/1/settings.save"
    p = launch(d, environment(d), 1)
    end = time.time() + 120
    while time.time() < end and not f.exists() and p.poll() is None:
        time.sleep(1)
    time.sleep(3)
    stop()
    s = json.loads(f.read_text(encoding="utf-8-sig"))
    s["mod_settings"] = {"mods_enabled": True}
    s["fps_limit"] = 60
    s["volume_master"] = 0.0
    seed.write_text(json.dumps(s, indent=1), encoding="utf-8")
    return seed


def log_errors(run):
    """The mod's error lines that the budgets file does not excuse by name."""
    allowed = json.loads((REPO / "tools/perf_budgets.json").read_text(encoding="utf-8"))["allowed_log_errors"]
    found = []
    for log in [run / "stdout.log"]:
        lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
        for i, line in enumerate(lines):
            if not line.startswith(("[ERROR]", "ERROR:", "SCRIPT ERROR:", "Unhandled", "SMSPERF ABORT")):
                continue
            trace = []
            for x in lines[i + 1:i + 30]:
                if not x.startswith((" ", "\t")):
                    break
                trace.append(x)
            # A game error whose trace runs through the mod is the mod's too.
            text = "\n".join([line, *trace])
            if ("SlayMyStats" in text or "Slay My Stats" in text or "SMSPERF" in line) and not any(a["contains"] in line for a in allowed):
                found.append(line[:300])
    return found


def run(name, mod_source, built, which, scenario, entries=None):
    """One game run; returns the profiler's result with the run's own problems added."""
    seed = settings_seed()
    install(mod_source, built)
    rd = WORK / "runs" / name
    shutil.rmtree(rd, ignore_errors=True)
    user = rd / "SlayTheSpire2/default/1"
    user.mkdir(parents=True)
    settings = json.loads(seed.read_text(encoding="utf-8-sig"))
    settings["seen_ea_disclaimer"] = True  # the popup would cover every control the run clicks
    (user / "settings.save").write_text(json.dumps(settings, indent=1), encoding="utf-8")
    data = rd / MOD_DATA
    (data / "cache").mkdir(parents=True)
    for f in ("pack.json.gz", "picks.json.gz"):
        shutil.copy(STATS / f, data / "cache" / f)
    if entries is not None:
        (rd / "entries.txt").write_text("\n".join(entries), encoding="utf-8")
    Listener.requests = []
    server = ThreadingHTTPServer(("127.0.0.1", 0), Listener)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    url = f"http://127.0.0.1:{server.server_address[1]}"
    config = {"uploadsEnabled": False, "endpoints": {"local": url + "/ingest"}, "statsUrl": url + "/mod/v1/pack.json.gz",
              "bot_picks": False, "botnet_log": False, "carry_progress": False,
              **{k: True for k in ("showCardStats", "showRunStrength", "showSynergyHints", "showEventStats",
                                   "showCardSuggestions", "showPathHints")}}
    (data / "config.json").write_text(json.dumps(config), encoding="utf-8")
    env = environment(rd, SMSPERF_ROOT=str(rd), SMSPERF_PASS=which, SMSPERF_SCENARIO=scenario,
                      DOTNET_JitMinOpts="1", DOTNET_TieredCompilation="0", DOTNET_ReadyToRun="0", DOTNET_TieredPGO="0")
    started = time.time()
    timed_out = False
    if which == "cost":
        waited = time.time()
        while game_pids():
            if time.time() - waited > WAIT_SECONDS:
                raise SystemExit("another SlayTheSpire2 is still running; a timing pass needs the machine to itself")
            time.sleep(15)
        started = time.time()
    try:
        p = launch(rd, env, 1 if which == "count" else 0)
        while p.poll() is None:
            if time.time() - started > CAP_SECONDS:
                timed_out = True
                break
            time.sleep(1)
    finally:
        stop()
        server.shutdown()
    result_file = rd / "result.json"
    result = json.loads(result_file.read_text(encoding="utf-8-sig")) if result_file.exists() else {"windows": [], "problems": []}
    problems = result["problems"]
    if not result_file.exists():
        problems.append("the profiler wrote no result")
    if timed_out:
        problems.append(f"stopped at the {CAP_SECONDS} s cap")
    elif p.returncode:
        problems.append(f"the game exited with {p.returncode}")
    problems += [f"log: {e}" for e in log_errors(rd)]
    sent = [r for r in Listener.requests if r[0] != "GET" or not r[1].startswith("/mod/v1/")]
    problems += [f"unexpected request: {r}" for r in sent]
    result["requests"] = Listener.requests
    result["seconds"] = round(time.time() - started)
    release = json.loads((GAME / "release_info.json").read_text(encoding="utf-8-sig"))
    result["game"] = release["version"]
    result["mod_version"] = json.loads((Path(mod_source) / "SlayMyStats.json").read_text(encoding="utf-8-sig"))["version"]
    (rd / "result.json").write_text(json.dumps(result, indent=1), encoding="utf-8")
    return result


if __name__ == "__main__":
    a = argparse.ArgumentParser()
    a.add_argument("--mod-source", default=str(REPO))
    a.add_argument("--mod-ref", help="build a clean export of this commit instead of --mod-source")
    a.add_argument("--pass", dest="which", default="count", choices=("count", "cost"))
    a.add_argument("--scenario", default="main", choices=("main", "growth"))
    a.add_argument("--name")
    a.add_argument("--no-build", action="store_true")
    o = a.parse_args()
    built = WORK / "build"
    if o.mod_ref:
        o.mod_source = str(export(o.mod_ref, WORK / "scratch" / o.mod_ref))
    if not o.no_build:
        build(o.mod_source, built)
    r = run(o.name or f"{o.which}-{o.scenario}", o.mod_source, built, o.which, o.scenario)
    print(f"{r['seconds']} s, {len(r['windows'])} windows, {len(r['problems'])} problems")
    for line in r["problems"][:40]:
        print(" -", line[:600])
    sys.exit(1 if r["problems"] else 0)
