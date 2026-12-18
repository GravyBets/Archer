#!/usr/bin/env python3
"""Owner-operated Linux release controller. No ambient agent authority.

Install this reviewed program in a root-owned directory outside the application.
Only exact owner-approved artifact IDs/digests/commits and old runtime identities
are accepted. Never execute package setup scripts. Keep state and credentials.
"""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import runpy
import shutil
import stat
import subprocess
import tarfile
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import zipfile

REPOSITORY = "GravyBets/Archer"
API = "https://api.github.com/repos/" + REPOSITORY
ARTIFACT = "Archer-Linux-Staging"
ZIP_MAX = 64 * 1024 * 1024
TREE_MAX = 192 * 1024 * 1024
MEMBER_MAX = 4096
COMMIT = re.compile(r"[0-9a-f]{40}")
DIGEST = re.compile(r"[0-9a-f]{64}")
KINDS = ("core", "gateway")
UNITS = ("archer-core.service", "archer-private-gateway.service")
BASE = Path("/opt/archer")
CONFIG = Path("/etc/archer")
DATA = Path("/var/lib/archer/core")
REPO = Path("/var/backups/archer/restic")
START_BLOCK_NAME = ".release-start-blocked"
GUARD_FILE = "90-archer-release-guard.conf"
GUARD_TEXT = "[Unit]\nConditionPathExists=!/opt/archer/.release-start-blocked\n"
CHECK = runpy.run_path(str(Path(__file__).with_name("geoshift-activation-readiness.py")))
CLEAN_ENV = {"PATH": "/usr/bin:/bin", "LANG": "C.UTF-8", "HOME": "/root"}


class Rejected(Exception):
    pass


def require(condition, reason):
    if not condition:
        raise Rejected(reason)


def valid_commit(value):
    return isinstance(value, str) and COMMIT.fullmatch(value) is not None


def valid_digest(value):
    return isinstance(value, str) and DIGEST.fullmatch(value) is not None


def sha_file(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def protected(path, directory=False, private=False):
    meta = path.lstat()
    require((stat.S_ISDIR(meta.st_mode) if directory else stat.S_ISREG(meta.st_mode)) and
            meta.st_uid == 0 and meta.st_gid == 0 and not meta.st_mode & (0o077 if private else 0o022)
            and (directory or meta.st_nlink == 1), "Unsafe root-owned path: " + str(path))


def source_id(directory):
    protected(directory, directory=True)
    marker = directory / "SOURCE_COMMIT"
    protected(marker)
    value = marker.read_text(encoding="ascii").strip()
    require(valid_commit(value), "Missing valid installed source identity.")
    return value


def run(*args, timeout=120):
    # Logs from a service or provider can contain secrets. Never replay them.
    return subprocess.run(args, env=CLEAN_ENV, cwd="/", stdin=subprocess.DEVNULL,
                          stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=timeout, check=True).stdout


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def opener():
    # Never inherit host proxy config or forward the API bearer to a download.
    return urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())


def api_request(suffix, token):
    require(suffix.startswith("/") and not suffix.startswith("//"), "Invalid fixed API path.")
    return urllib.request.Request(API + suffix, headers={
        "Authorization": "Bearer " + token, "Accept": "application/vnd.github+json",
        "X-GitHub-Api-Version": "2026-03-10", "User-Agent": "Archer-owner-release/1"})


def api_json(suffix, token):
    with opener().open(api_request(suffix, token), timeout=20) as response:
        raw = response.read(1024 * 1024 + 1)
        require(len(raw) <= 1024 * 1024, "GitHub metadata too large.")
    return json.loads(raw)


def validate_metadata(build, package, artifact, commit, digest, build_id, package_id, artifact_id):
    def good(run, expected_id, name, path, event):
        return (run.get("id") == expected_id and run.get("name") == name and run.get("path") == path
                and run.get("event") == event and run.get("status") == "completed" and run.get("conclusion") == "success"
                and run.get("repository", {}).get("full_name") == REPOSITORY
                and run.get("head_repository", {}).get("full_name") == REPOSITORY
                and run.get("head_branch") == "main")
    require(good(build, build_id, "Archer Build", ".github/workflows/build.yml", "push")
            and build.get("head_sha") == commit, "Exact protected-main build evidence did not match.")
    # workflow_run's head SHA describes the default branch, not necessarily its
    # triggering build. Independently pin the package's embedded SOURCE_COMMIT.
    require(good(package, package_id, "Archer Linux — Verified Private Staging Bundle",
                 ".github/workflows/archer-linux-staging.yml", "workflow_run"),
            "Trusted packaging workflow evidence did not match.")
    require(artifact.get("id") == artifact_id and artifact.get("name") == ARTIFACT
            and artifact.get("expired") is False and artifact.get("digest") == "sha256:" + digest
            and artifact.get("workflow_run", {}).get("id") == package_id
            and type(artifact.get("size_in_bytes")) is int and 0 < artifact["size_in_bytes"] <= ZIP_MAX,
            "Artifact identity, digest, expiration or size did not match.")


def allowed_download(url):
    p = urllib.parse.urlsplit(url)
    host = p.hostname or ""
    return (p.scheme == "https" and not p.username and not p.password and p.port in (None, 443)
            and not p.fragment and any(host.endswith("." + suffix) for suffix in
                ("blob.core.windows.net", "actions.githubusercontent.com", "githubusercontent.com")))


def fetch_artifact(path, args, token):
    build = api_json("/actions/runs/" + str(args.build_run), token)
    package = api_json("/actions/runs/" + str(args.package_run), token)
    artifact = api_json("/actions/artifacts/" + str(args.artifact), token)
    validate_metadata(build, package, artifact, args.commit, args.sha256,
                      args.build_run, args.package_run, args.artifact)
    try:
        response = opener().open(api_request("/actions/artifacts/" + str(args.artifact) + "/zip", token), timeout=20)
        response.close()
        raise Rejected("Expected an expiring GitHub artifact redirect.")
    except urllib.error.HTTPError as e:
        require(e.code == 302, "Artifact download was not authorized.")
        location = e.headers.get("Location", "")
        e.close()
    require(allowed_download(location), "Unexpected artifact download host.")
    # A NEW request, no API token; no following further redirects.
    with opener().open(urllib.request.Request(location, headers={"User-Agent": "Archer-owner-release/1"}), timeout=30) as src, path.open("xb") as dst:
        size = 0
        deadline = time.monotonic() + 180
        while True:
            block = src.read(65536)
            if not block:
                break
            size += len(block)
            require(size <= ZIP_MAX and time.monotonic() < deadline, "Artifact download exceeded limits.")
            dst.write(block)
    require(sha_file(path) == args.sha256, "Downloaded archive hash does not match owner approval.")


def unpack(zip_path, destination, commit, digest):
    require(zip_path.stat().st_size <= ZIP_MAX and sha_file(zip_path) == digest, "Outer archive hash mismatch.")
    inner = destination / "bundle.tar.gz"
    with zipfile.ZipFile(zip_path) as archive:
        infos = archive.infolist()
        require(len(infos) == 2 and {i.filename for i in infos} == {"Archer-Linux-Staging.tar.gz", "SHA256SUMS"},
                "Unexpected artifact layout.")
        for info in infos:
            mode = info.external_attr >> 16
            require(stat.S_IFMT(mode) in (0, stat.S_IFREG) and not info.flag_bits & 1,
                    "Unexpected ZIP entry type.")
        require(archive.getinfo("SHA256SUMS").file_size <= 200
                and archive.getinfo("Archer-Linux-Staging.tar.gz").file_size <= ZIP_MAX, "Oversized inner archive.")
        checksum = archive.read("SHA256SUMS").decode("ascii").strip()
        require(re.fullmatch(r"[0-9a-f]{64}  Archer-Linux-Staging\.tar\.gz", checksum) is not None,
                "Invalid inner checksum manifest.")
        with archive.open("Archer-Linux-Staging.tar.gz") as src, inner.open("xb") as dst:
            shutil.copyfileobj(src, dst)
    require(sha_file(inner) == checksum[:64], "Inner archive checksum mismatch.")
    seen = set()
    total = count = 0
    with tarfile.open(inner, mode="r|gz") as archive:
        for entry in archive:
            count += 1
            total += entry.size
            require(count <= MEMBER_MAX and total <= TREE_MAX and entry.size >= 0,
                    "Expanded release exceeded limits.")
            raw = entry.name
            if raw in (".", "./"):
                require(entry.isdir(), "Invalid archive root.")
                continue
            raw = raw.removeprefix("./").rstrip("/")
            parts = raw.split("/")
            require(parts and parts[0] in ("core", "gateway", "setup", "SOURCE_COMMIT")
                    and all(p not in ("", ".", "..") and re.fullmatch(r"[A-Za-z0-9_.+@-]{1,180}", p) for p in parts)
                    and len(parts) <= 20, "Invalid archive path.")
            key = "/".join(parts)
            require(key not in seen and (entry.isdir() or entry.isreg()) and not entry.issparse(),
                    "Duplicate, linked, sparse or special archive entry.")
            seen.add(key)
            if parts[0] == "setup":
                # Never install or run scripts, units or config from a candidate.
                continue
            require(parts[0] != "SOURCE_COMMIT" or (len(parts) == 1 and entry.isreg() and entry.size <= 64),
                    "Invalid commit marker.")
            target = destination.joinpath(*parts)
            if entry.isdir():
                target.mkdir(parents=True, exist_ok=True)
                continue
            require(entry.size <= 32 * 1024 * 1024, "Oversized release file.")
            target.parent.mkdir(parents=True, exist_ok=True)
            with archive.extractfile(entry) as src, target.open("xb") as dst:
                shutil.copyfileobj(src, dst)
            target.chmod(0o644)
    require((destination / "SOURCE_COMMIT").read_text(encoding="ascii").strip() == commit,
            "Packaged source commit differs from owner approval.")
    required = {"core": ["Archer.MissionControl.dll", "Archer.MissionControl.runtimeconfig.json", "wwwroot/index.html"],
                "gateway": ["Archer.PrivateGateway.dll", "Archer.PrivateGateway.runtimeconfig.json",
                            "pocket/index.html", "pocket/private-client.js", "pocket/auth0-spa-js.production.js"]}
    for kind, files in required.items():
        folder = destination / kind
        require(all((folder / name).is_file() and (folder / name).stat().st_size > 0 for name in files),
                "Required release contents missing.")
        # Make only published code readable by the unprivileged service.
        for path in [folder, *folder.rglob("*")]:
            path.chmod(0o755 if path.is_dir() else 0o644)
        with (folder / "SOURCE_COMMIT").open("x", encoding="ascii") as f:
            f.write(commit + "\n")
        (folder / "SOURCE_COMMIT").chmod(0o644)


def check_quiet():
    account = pwd.getpwnam("archer")
    meta = DATA.lstat()
    require(stat.S_ISDIR(meta.st_mode) and meta.st_uid == account.pw_uid and meta.st_gid == account.pw_gid
            and stat.S_IMODE(meta.st_mode) == 0o700, "Private state path not verified.")
    state = CHECK["json_object_at"](DATA / "archer-state.json", account.pw_uid, account.pw_gid)
    usage = CHECK["json_object_at"](DATA / "archer-usage.json", account.pw_uid, account.pw_gid)
    require(state is not None and usage is not None, "State and usage ledger required.")
    require(usage.get("spendsettings", {}).get("paused") is True, "Pause paid AI before release.")
    require(not CHECK["armed_state_issues"](state), "Active saved work must be disarmed before release.")
    require(not CHECK["rows"](usage, "reservations"), "In-flight spending reservations remain.")
    require(not any(r.get("status") == "Pending" for r in CHECK["rows"](state, "companionreceipts")),
            "A phone receipt is pending; resolve it before release.")


def health():
    for unit, port, route in zip(UNITS, (5087, 5094), ("/api/health", "/health/live")):
        ok = False
        for _ in range(30):
            try:
                if run("/usr/bin/systemctl", "is-active", unit, timeout=5).strip() == b"active":
                    with opener().open("http://127.0.0.1:" + str(port) + route, timeout=2) as r:
                        payload = json.loads(r.read(8192))
                        if r.status == 200 and payload.get("status") == "ok":
                            ok = True
                            break
            except (OSError, ValueError, subprocess.SubprocessError):
                pass
            time.sleep(1)
        require(ok, "Service health failed: " + unit)
    addresses = run("/usr/bin/ss", "-lntH").decode().splitlines()
    listeners = [line.split()[3] for line in addresses if len(line.split()) >= 5 and
                 line.split()[3].rsplit(":", 1)[-1] in ("5087", "5094")]
    require(set(listeners) == {"127.0.0.1:5087", "127.0.0.1:5094"}, "Unexpected Archer network listeners.")


def stop():
    run("/usr/bin/systemctl", "stop", UNITS[1], UNITS[0], timeout=120)
    for unit in UNITS:
        require(run("/usr/bin/systemctl", "show", "-p", "ActiveState", "--value", unit).strip() == b"inactive",
                "Service did not stop.")


def start():
    for unit in UNITS:
        run("/usr/bin/systemctl", "start", unit, timeout=60)
    health()


def backup(commit):
    for path in (CONFIG / "backup-password", CONFIG / "backup.env"):
        protected(path, private=True)
    protected(REPO, directory=True, private=True)
    config = CHECK["read_plain_env"]((CONFIG / "backup.env").read_text())
    require(config.get("RESTIC_REPOSITORY") == str(REPO) and config.get("RESTIC_PASSWORD_FILE") == str(CONFIG / "backup-password"),
            "Expected the owner-configured local encrypted repository.")
    command = ("/usr/bin/restic", "-r", str(REPO), "--password-file", str(CONFIG / "backup-password"))
    tag = "release-" + commit
    run(*command, "backup", str(DATA), "--tag", tag, timeout=300)
    run(*command, "check", "--read-data", timeout=600)
    with tempfile.TemporaryDirectory(prefix="archer-restore-") as restore:
        run(*command, "restore", "latest", "--tag", tag, "--target", restore, timeout=300)
        run("/usr/bin/diff", "-qr", str(DATA), str(Path(restore) / str(DATA).lstrip("/")), timeout=60)
    print("Offline encrypted snapshot and test restore verified. Preserve a separate off-host copy.", flush=True)


def fsync_dir(path):
    fd = os.open(path, os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def flush_tree(directory):
    # Flush extracted bytes and directory entries before the first live rename.
    # The archive is safe-extracted and root-owned; no candidate code executes.
    for folder, dirs, files in os.walk(directory, topdown=False):
        for name in files:
            with (Path(folder) / name).open("rb") as f:
                os.fsync(f.fileno())
        fsync_dir(Path(folder))


def record(path, data):
    with path.open("x", encoding="utf-8") as f:
        json.dump(data, f)
        f.flush()
        os.fsync(f.fileno())
    fsync_dir(path.parent)


def move(source, destination):
    require(not destination.exists() and not destination.is_symlink(), "Release destination already exists.")
    source.rename(destination)
    fsync_dir(source.parent)
    fsync_dir(destination.parent)


def block_start(base):
    marker = base / START_BLOCK_NAME
    if marker.exists() or marker.is_symlink():
        protected(marker, private=True)
    else:
        record(marker, {"reason": "incomplete code directory transition"})


def allow_start(base):
    marker = base / START_BLOCK_NAME
    protected(marker, private=True)
    marker.unlink()
    fsync_dir(base)


def rollback_files(base, transaction, old):
    for kind in KINDS:
        saved, live = transaction / ("previous-" + kind), base / kind
        if saved.exists():
            require(source_id(saved) == old[kind], "Known-good source marker changed.")
            if live.exists():
                move(live, transaction / ("failed-" + kind))
            move(saved, live)
        require(source_id(live) == old[kind], "Cannot establish known-good installed code.")


def recover(base, transaction, old, stop_fn=stop, start_fn=start):
    # A persistent start condition is installed on BOTH units. Keep it in
    # place for every partial rename, including recovery after power loss.
    block_start(base)
    stop_fn()
    rollback_files(base, transaction, old)
    allow_start(base)
    start_fn()
    (base / ".release-pending.json").unlink()
    fsync_dir(base)


def install_verified(base, transaction, old, commit, check_fn=check_quiet, stop_fn=stop,
                     start_fn=start, backup_fn=backup, target=None):
    target = target or {kind: commit for kind in KINDS}
    require(set(target) == set(KINDS) and all(valid_commit(v) for v in target.values()),
            "Invalid approved target pair.")
    require(all(source_id(transaction / kind) == target[kind] for kind in KINDS),
            "Candidate source markers differ from the approved pair.")
    # A failed pre-stop check must not interrupt currently active work.
    check_fn()
    # File and directory durability precedes the first live mutation.
    for kind in KINDS:
        flush_tree(transaction / kind)
    fsync_dir(transaction)
    fsync_dir(base)
    pending = base / ".release-pending.json"
    record(pending, {"commit": commit, "old": old, "transaction": transaction.name})
    try:
        block_start(base)
        stop_fn()
        check_fn()
        backup_fn(commit)
        for kind in KINDS:
            require(source_id(base / kind) == old[kind], "Installed code changed during preparation.")
            move(base / kind, transaction / ("previous-" + kind))
            move(transaction / kind, base / kind)
        require(all(source_id(base / kind) == target[kind] for kind in KINDS),
                "Candidate pair is incomplete.")
        allow_start(base)
        start_fn()
    except BaseException:
        # Attempt recovery for ordinary errors and Ctrl-C. Power loss/SIGKILL
        # leave a root-owned marker; mid-transition starts are blocked until
        # the owner recovers. Once both trees are durable, a complete (but not
        # necessarily health-checked) pair may start; never a partial pair.
        recover(base, transaction, old, stop_fn, start_fn)
        print("Candidate not installed; previous code restored. State and ledger were not rolled back.", flush=True)
        raise
    pending.unlink()
    fsync_dir(base)
    print("Approved release installed. Previous core/gateway retained; AI remains paused.", flush=True)


def retained_pair(base, current, expected):
    require(valid_commit(current) and set(expected) == set(KINDS) and
            all(valid_commit(v) for v in expected.values()),
            "Exact retained source identities required.")
    require(all(source_id(base / kind) == current for kind in KINDS),
            "Both installed services must match the committed release.")
    source = base / (".release-" + current)
    protected(source, directory=True, private=True)
    for kind in KINDS:
        folder = source / ("previous-" + kind)
        require(source_id(folder) == expected[kind], "Retained source marker differs from approval.")
        # Only independently staged root-owned, regular published files.
        # Refuse symlinks, hardlinks, sockets and writable trees.
        for path in folder.rglob("*"):
            protected(path, directory=stat.S_ISDIR(path.lstat().st_mode))
    return source


def prepare_rollback(base, current, expected):
    source = retained_pair(base, current, expected)
    transaction = base / (".release-rollback-" + current)
    require(not transaction.exists() and not transaction.is_symlink(),
            "This release already has a rollback transaction; review locally.")
    with tempfile.TemporaryDirectory(prefix=".rollback-", dir=base) as candidate:
        candidate = Path(candidate)
        for kind in KINDS:
            shutil.copytree(source / ("previous-" + kind), candidate / kind)
        move(candidate, transaction)
    return transaction


def recovery_transaction(base, marker):
    commit, old = marker.get("commit"), marker.get("old")
    require(valid_commit(commit) and isinstance(old, dict) and set(old) == set(KINDS)
            and all(valid_commit(v) for v in old.values()), "Invalid recovery record.")
    # Older controller journals had no transaction field.
    name = marker.get("transaction", ".release-" + commit)
    require(name in (".release-" + commit, ".release-rollback-" + commit),
            "Invalid recovery transaction path.")
    transaction = base / name
    protected(transaction, directory=True, private=True)
    return transaction


def verify_units(systemd=Path("/etc/systemd/system"), run_fn=run):
    for unit, user, kind in zip(UNITS, ("archer", "archergateway"), KINDS):
        protected(systemd / unit)
        guard = systemd / (unit + ".d") / GUARD_FILE
        protected(guard.parent, directory=True)
        protected(guard)
        require(guard.read_text(encoding="ascii") == GUARD_TEXT,
                "Install the reviewed persistent start guard: " + unit)
        for prop, expected in (("User", user), ("Group", user), ("WorkingDirectory", str(BASE / kind)),
                               ("FragmentPath", str(systemd / unit)), ("DropInPaths", str(guard)),
                               ("NeedDaemonReload", "no"), ("NoNewPrivileges", "yes"), ("ProtectSystem", "strict")):
            require(run_fn("/usr/bin/systemctl", "show", "-p", prop, "--value", unit).decode().strip() == expected,
                    "Unexpected service configuration: " + unit + " " + prop)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    apply = sub.add_parser("apply")
    for flag in ("commit", "sha256", "previous-core", "previous-gateway"):
        apply.add_argument("--" + flag, required=True)
    for flag in ("build-run", "package-run", "artifact"):
        apply.add_argument("--" + flag, required=True, type=int)
    sub.add_parser("recover")
    rollback = sub.add_parser("rollback")
    for flag in ("current", "previous-core", "previous-gateway"):
        rollback.add_argument("--" + flag, required=True)
    args = parser.parse_args()
    require(os.geteuid() == 0, "Owner root access required.")
    os.umask(0o077)
    require(Path(__file__).resolve().parent == Path("/usr/local/lib/archer-release"), "Use the separate root-installed controller, never a script in a candidate bundle.")
    protected(Path(__file__).resolve())
    protected(Path(__file__).resolve().parent, directory=True)
    protected(Path(__file__).resolve().with_name("geoshift-activation-readiness.py"))
    for p in (BASE, CONFIG):
        protected(p, directory=True)
    verify_units()
    with (BASE / ".release.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        pending = BASE / ".release-pending.json"
        if args.command == "recover":
            protected(pending, private=True)
            marker = json.loads(pending.read_text())
            transaction = recovery_transaction(BASE, marker)
            require(input("Type RESTORE_PREVIOUS to recover previous code (not state): ") == "RESTORE_PREVIOUS",
                    "Recovery not approved.")
            recover(BASE, transaction, marker["old"])
            print("Known-good code restored; state and spend ledger retained.")
            return
        require(not pending.exists() and not (BASE / START_BLOCK_NAME).exists(),
                "Unfinished release transaction; run owner-approved recover first.")
        if args.command == "rollback":
            expected = {"core": args.previous_core, "gateway": args.previous_gateway}
            retained_pair(BASE, args.current, expected)
            check_quiet()
            print("Review backward compatibility with the CURRENT state before proceeding.")
            require(input("Type ROLLBACK " + args.current[:12] + ": ") == "ROLLBACK " + args.current[:12],
                    "Rollback not approved.")
            check_quiet()
            transaction = prepare_rollback(BASE, args.current, expected)
            install_verified(BASE, transaction, {kind: args.current for kind in KINDS},
                             args.current, target=expected)
            print("Approved previous code installed. State and spending ledger retained.")
            return
        require(valid_commit(args.commit) and valid_digest(args.sha256) and valid_commit(args.previous_core)
                and valid_commit(args.previous_gateway) and min(args.build_run, args.package_run, args.artifact) > 0,
                "Exact release and installed identities required.")
        old = {"core": args.previous_core, "gateway": args.previous_gateway}
        require(all(source_id(BASE / k) == old[k] for k in KINDS), "Installed baseline differs from approval.")
        require(any(args.commit != value for value in old.values()), "Both services already at approved commit.")
        check_quiet()
        health()
        token_file = CONFIG / "release-read-token"
        protected(token_file, private=True)
        token = token_file.read_text(encoding="ascii").strip()
        protected(CONFIG / "core.env", private=True)
        values = CHECK["read_plain_env"]((CONFIG / "core.env").read_text())
        require(token not in values.values(), "The updater token must not be shared with the Archer service.")
        del values
        require(re.fullmatch(r"github_pat_[A-Za-z0-9_]{20,250}", token), "Separate fine-grained Actions-read token required.")
        transaction = BASE / (".release-" + args.commit)
        require(not transaction.exists() and not transaction.is_symlink(), "This release already has a retained transaction; review it locally.")
        with tempfile.TemporaryDirectory(prefix=".candidate-", dir=BASE) as candidate:
            candidate = Path(candidate)
            archive = candidate / "artifact.zip"
            fetch_artifact(archive, args, token)
            del token
            unpack(archive, candidate, args.commit, args.sha256)
            print("Verified approved source/artifact and existing service identities.")
            print("Candidate setup scripts were not installed or executed.")
            print("Owner must review the complete diff and state compatibility; keep an independent recovery copy.")
            require(input("Type INSTALL " + args.commit[:12] + ": ") == "INSTALL " + args.commit[:12], "Installation not approved.")
            # Verify quiet state again before retaining a transaction or stopping services.
            check_quiet()
            move(candidate, transaction)
        install_verified(BASE, transaction, old, args.commit)


if __name__ == "__main__":
    try:
        main()
    except Rejected as error:
        raise SystemExit("Release stopped: " + str(error))
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError, EOFError, KeyboardInterrupt, zipfile.BadZipFile, tarfile.TarError):
        # Do not print API errors, signed redirect URLs, state or credentials.
        raise SystemExit("Release stopped. Review the protected transaction marker and local service health. No automatic state restore.")
