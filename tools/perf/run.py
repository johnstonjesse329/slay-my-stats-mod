"""Run the performance profiler in a headless, offline copy of the game. Local testing only.

usage: python tools/perf/run.py [--mod-source DIR] [--pass count|cost] [--scenario main_a|main_b|growth] [--name NAME]

One game at a time (a counting pass may run beside one game someone else started, never touched; counts do
not depend on load; a timing pass needs the machine to itself and waits for it), pinned to one core that is not CPU 0, below normal priority, stopped after 5 minutes.
The main screens take two launches (main_a: menu, Ancient, maps, shop, run panel; main_b: combat, card reward,
rest, event, treasure, run end) because one launch of all of them came too close to the cap.
The game copy and every run folder are under WORK; the installed game and the player's folders are not touched.
Uploads are off and every address in the mod's config points at a listener in this process, which records
each request and rejects forwarding. Unexpected requests fail the run.
"""
import argparse, csv, ctypes, hashlib, json, os, re, shutil, stat, subprocess, sys, tempfile, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SIM = Path("D:/SlayMyStats/sim-game/v0.115.0")
WORK = Path("D:/SlayMyStats/data-audit/modperf")
STATS = Path("D:/SlayMyStats/release-27/prod-after/data/mod/v1")  # the published stats files, so the hover and pick paths have data
MOD_DATA = "SlayTheSpire2/default/1/mod_data/slaymystats-9acc95b6b7835a12/data"
CAP_SECONDS = 290
WAIT_SECONDS = 2400
RESULT_FORMAT = 3
STATS_REQUEST = re.compile(r"/mod/v1/((?:pack(?:\.meta)?|picks)\.json\.gz|(?:advice|synergy)\.[0-9a-f]+\.json)")
# The game's SDK may try to report a crash. CONNECT is rejected before it can send a payload.
GAME_CRASH_REPORT = ("CONNECT", "o102851.ingest.us.sentry.io:443")


def game_pids():
    out = subprocess.run(["tasklist", "/fo", "csv", "/nh"], capture_output=True, text=True).stdout
    return {int(r[1]) for r in csv.reader(out.splitlines()) if r and r[0].lower().startswith("slaythespire2")}


def work_directory(name):
    path = WORK / name
    # Check ancestors before mkdir so a relocated workspace cannot redirect writes.
    for parent in reversed([path, *path.parents]):
        if parent.exists() and parent.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise SystemExit(f"profiler workspace uses a reparse point: {parent}")
    path.mkdir(parents=True, exist_ok=True)
    return path


def workspace():
    return tempfile.TemporaryDirectory(prefix="job-", dir=work_directory("jobs"))


def setup_game(game):
    if not (SIM / "SlayTheSpire2.exe").is_file():
        raise SystemExit(f"no staged game at {SIM}")
    shutil.copytree(SIM, game, ignore=lambda folder, _: {"mods", ".sim_staged.json"} if Path(folder) == SIM else set())


def digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def export(ref, to):
    """A clean copy of one commit of the mod, so a build does not pick up work in progress in the tree."""
    commit = subprocess.check_output(
        ["git", "-C", str(REPO), "rev-parse", "--verify", "--end-of-options", f"{ref}^{{commit}}"],
        text=True,
    ).strip()
    to.mkdir(parents=True)
    tar = to.with_suffix(".tar")
    subprocess.run(["git", "-C", str(REPO), "archive", "-o", str(tar), commit], check=True)
    subprocess.run(["tar", "-xf", tar.name, "-C", to.name], cwd=to.parent, check=True)
    tar.unlink()
    return to


def build(mod_source, out, game):
    for project, to in ((Path(mod_source) / "SlayMyStats.csproj", out / "mod"), (REPO / "tools/perf/SmsPerf.csproj", out / "perf")):
        r = subprocess.run(["dotnet", "build", str(project), "-c", "Release", "-o", str(to), "-nologo", "-v", "q",
                            f"-p:Sts2Path={game}", f"-p:GameDir={game}", "-p:InstallMod=false"],
                           capture_output=True, text=True, timeout=600)
        if r.returncode:
            raise SystemExit(f"build of {project.name} failed:\n{r.stdout[-3000:]}")


def install(mod_source, built, game):
    # Build and install once in the invocation's own game directory.
    for name, dll_from, manifest in (("SlayMyStats", built / "mod/SlayMyStats.dll", Path(mod_source) / "SlayMyStats.json"),
                                     ("SmsPerf", built / "perf/SmsPerf.dll", REPO / "tools/perf/SmsPerf.json")):
        d = game / "mods" / name
        d.mkdir(parents=True)
        shutil.copy(dll_from, d)
        if name == "SlayMyStats":
            settings = json.loads(manifest.read_text(encoding="utf-8-sig"))
            dependencies = settings.setdefault("dependencies", [])
            # The object form: the game logs an error for a dependency given as a bare name.
            if not any(isinstance(x, dict) and x.get("id") == "SmsPerf" for x in dependencies):
                dependencies.append({"id": "SmsPerf", "min_version": None})
            (d / manifest.name).write_text(json.dumps(settings), encoding="utf-8")
        else:
            shutil.copy(manifest, d)


class Listener(BaseHTTPRequestHandler):
    def do_GET(self):
        self.server.requests.append(("GET", self.path))
        match = STATS_REQUEST.fullmatch(self.path)
        f = STATS / match[1] if match else None
        body = f.read_bytes() if f is not None and f.is_file() else b""
        self.send_response(200 if body else 404)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def send_error(self, code, message=None, explain=None):
        # Includes proxy CONNECT (HTTPS) and every unsupported HTTP verb.
        self.server.requests.append((self.command, self.path))
        super().send_error(code, message, explain)

    def log_message(self, *a):
        pass


def unexpected_requests(requests):
    return [r for r in requests if tuple(r) != GAME_CRASH_REPORT
            and (r[0] != "GET" or not STATS_REQUEST.fullmatch(r[1]))]


def environment(run, **extra):
    overrides = {"STEAMAPPID", "STEAMGAMEID", *extra}
    env = {k: v for k, v in os.environ.items() if k.upper() not in overrides}
    for d in ("Local", "Temp"):
        (run / d).mkdir(parents=True, exist_ok=True)
    env.update(APPDATA=str(run), LOCALAPPDATA=str(run / "Local"), TEMP=str(run / "Temp"), TMP=str(run / "Temp"), **extra)
    return env


def launch(game, run, env, others_allowed=0):
    others = game_pids()
    if len(others) > others_allowed:
        raise SystemExit(f"{len(others)} SlayTheSpire2 process(es) I did not start running ({others}), "
                         f"{others_allowed} allowed; doing nothing")
    with (run / "stdout.log").open("wb") as log:
        p = subprocess.Popen([str(game / "SlayTheSpire2.exe"), "--display-driver", "headless", "--force-steam=off",
                              "--audio-driver", "Dummy", "--max-fps", "60"], cwd=game, env=env,
                             stdout=log, stderr=subprocess.STDOUT, creationflags=subprocess.BELOW_NORMAL_PRIORITY_CLASS)
    # One core, not CPU 0.
    if not ctypes.windll.kernel32.SetProcessAffinityMask(ctypes.c_void_p(int(p._handle)), ctypes.c_size_t(1 << 4)):
        stop(p)
        raise SystemExit("could not pin the game to one core")
    return p


def stop(p):
    if p.poll() is None:
        p.kill()
        p.wait()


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


def run(name, game, which, scenario, entries=None):
    """One game run; returns the profiler's result with the run's own problems added."""
    if not re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", name):
        raise SystemExit("run name must be 1 to 64 letters, digits, underscores or hyphens")
    rd = Path(tempfile.mkdtemp(prefix=f"{name}-", dir=work_directory("runs")))
    print(f"Run folder {rd}", flush=True)
    user = rd / "SlayTheSpire2/default/1"
    user.mkdir(parents=True)
    seed = WORK / "settings.seed.save"
    settings = json.loads(seed.read_text(encoding="utf-8-sig")) if seed.is_file() else {"schema_version": 8}
    settings.update(mod_settings={"mods_enabled": True}, fps_limit=60, volume_master=0, seen_ea_disclaimer=True)
    (user / "settings.save").write_text(json.dumps(settings, indent=1), encoding="utf-8")
    data = rd / MOD_DATA
    (data / "cache").mkdir(parents=True)
    for f in ("pack.json.gz", "picks.json.gz"):
        shutil.copy(STATS / f, data / "cache" / f)
    if entries is not None:
        (rd / "entries.txt").write_text("\n".join(entries), encoding="utf-8")
    if which == "cost":
        waited = time.monotonic()
        while game_pids():
            if time.monotonic() - waited > WAIT_SECONDS:
                raise SystemExit("another SlayTheSpire2 is still running; a timing pass needs the machine to itself")
            time.sleep(15)
    server = ThreadingHTTPServer(("127.0.0.1", 0), Listener)
    server.requests = []
    url = f"http://127.0.0.1:{server.server_address[1]}"
    # Exercise checkpoint and queue bookkeeping with a loopback endpoint and uploads switched off.
    config = {"uploadsEnabled": False, "endpoints": {"local": url + "/ingest"},
              "statsUrl": url + "/mod/v1/pack.json.gz",
              "bot_picks": False, "botnet_log": False, "carry_progress": False,
              **{k: True for k in ("showCardStats", "showRunStrength", "showSynergyHints", "showEventStats",
                                   "showCardSuggestions", "showPathHints")}}
    config_text = json.dumps(config)
    (data / "config.json").write_text(config_text, encoding="utf-8")
    mod = game / "mods" / "SlayMyStats"
    (mod / "SlayMyStats.config.json").write_text(config_text, encoding="utf-8")
    # Record and reject accidental non-loopback requests from the game's default .NET HTTP clients.
    env = environment(rd, SMSPERF_ROOT=str(rd), SMSPERF_PASS=which, SMSPERF_SCENARIO=scenario,
                      HTTP_PROXY=url, HTTPS_PROXY=url, ALL_PROXY=url, NO_PROXY="127.0.0.1",
                      DOTNET_JitMinOpts="1", DOTNET_TieredCompilation="0", DOTNET_ReadyToRun="0", DOTNET_TieredPGO="0")
    started = time.monotonic()
    timed_out = False
    threading.Thread(target=server.serve_forever, daemon=True).start()
    p = None
    try:
        p = launch(game, rd, env, 1 if which == "count" else 0)
        while p.poll() is None:
            if time.monotonic() - started > CAP_SECONDS:
                timed_out = True
                break
            time.sleep(1)
    finally:
        if p is not None:
            stop(p)
        server.shutdown()
        server.server_close()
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
    for method, path in unexpected_requests(server.requests):
        # The query is left off: it can carry a key.
        print(f"rejected outbound request: {method} {path.split('?')[0]}", flush=True)
        problems.append(f"unexpected request: {(method, path.split('?')[0])}")
    result["requests"] = [(method, path.split("?")[0]) for method, path in server.requests]
    result["seconds"] = round(time.monotonic() - started)
    release = json.loads((game / "release_info.json").read_text(encoding="utf-8-sig"))
    result["game"] = release["version"]
    result["mod_version"] = json.loads((mod / "SlayMyStats.json").read_text(encoding="utf-8-sig"))["version"]
    result["format"] = RESULT_FORMAT
    result["scenario"] = scenario
    result["pass"] = which
    result["mod_sha256"] = digest(mod / "SlayMyStats.dll")
    result["profiler_sha256"] = digest(game / "mods" / "SmsPerf" / "SmsPerf.dll")
    (rd / "result.json").write_text(json.dumps(result, indent=1), encoding="utf-8")
    return result


if __name__ == "__main__":
    a = argparse.ArgumentParser()
    a.add_argument("--mod-source", default=str(REPO))
    a.add_argument("--mod-ref", help="build a clean export of this commit instead of --mod-source")
    a.add_argument("--pass", dest="which", default="count", choices=("count", "cost"))
    a.add_argument("--scenario", default="main_a", choices=("main_a", "main_b", "growth"))
    a.add_argument("--name")
    o = a.parse_args()
    with workspace() as directory:
        job = Path(directory)
        game = job / "game"
        setup_game(game)
        source = export(o.mod_ref, job / "source") if o.mod_ref else Path(o.mod_source)
        built = job / "build"
        build(source, built, game)
        install(source, built, game)
        r = run(o.name or f"{o.which}-{o.scenario}", game, o.which, o.scenario)
    print(f"{r['seconds']} s, {len(r['windows'])} windows, {len(r['problems'])} problems")
    for line in r["problems"][:40]:
        print(" -", line[:600])
    sys.exit(1 if r["problems"] else 0)
