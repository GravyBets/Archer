#!/usr/bin/env python3
"""Offline synthetic tests. Never contact GitHub, systemd, restic or real state."""
import hashlib
import base64
import json
import urllib.error
from datetime import datetime, timedelta, timezone
import importlib.util
import io
from pathlib import Path
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import zipfile

ROOT = Path(__file__).resolve().parents[1] / "deploy/linux"

def load(name, file):
    spec = importlib.util.spec_from_file_location(name, ROOT / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module

release = load("release", "approved-release.py")
pilot = load("pilot", "enable-self-development.py")
NEW, OLD_CORE, OLD_GATEWAY = "a"*40, "b"*40, "c"*40
FILES = {
    "SOURCE_COMMIT": (NEW + "\n").encode(),
    "core/Archer.MissionControl.dll": b"synthetic dll",
    "core/Archer.MissionControl.runtimeconfig.json": b"{}",
    "core/wwwroot/index.html": b"<html></html>",
    "gateway/Archer.PrivateGateway.dll": b"synthetic dll",
    "gateway/Archer.PrivateGateway.runtimeconfig.json": b"{}",
    "gateway/pocket/index.html": b"<html></html>",
    "gateway/pocket/private-client.js": b"// synthetic",
    "gateway/pocket/auth0-spa-js.production.js": b"// synthetic",
    "setup/never-execute.sh": b"exit 99"
}

def artifact(directory, files=None, extra=None, special=None):
    path = directory / "artifact.zip"
    stream = io.BytesIO()
    with tarfile.open(fileobj=stream, mode="w:gz") as tf:
        for name, content in (files if files is not None else FILES).items():
            info = tarfile.TarInfo("./" + name)
            info.size = len(content)
            info.mode = 0o777  # intentionally unsafe (must be stripped)
            tf.addfile(info, io.BytesIO(content))
        if special:
            tf.addfile(special)
    data = stream.getvalue()
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("Archer-Linux-Staging.tar.gz", data)
        z.writestr("SHA256SUMS", hashlib.sha256(data).hexdigest() + "  Archer-Linux-Staging.tar.gz\n")
        if extra:
            z.writestr(extra, "extra")
    return path, release.sha_file(path)


class ArtifactTests(unittest.TestCase):
    def extract(self, **kwargs):
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp)
            archive, sha = artifact(p, **kwargs)
            dest = p / "out"
            dest.mkdir()
            release.unpack(archive, dest, NEW, sha)
            self.assertEqual((dest / "core/SOURCE_COMMIT").read_text(), NEW + "\n")
            self.assertEqual((dest / "gateway/SOURCE_COMMIT").read_text(), NEW + "\n")
            self.assertFalse((dest / "setup").exists())
            self.assertEqual((dest / "core/Archer.MissionControl.dll").stat().st_mode & 0o777, 0o644)
    def test_valid_exact_and_setup_ignored(self):
        self.extract()
    def test_bad_path(self):
        for name in ("../outside", "core/../bad", "core//bad", "/absolute", "core/a:b"):
            with self.subTest(name=name), self.assertRaises(release.Rejected):
                self.extract(files={**FILES, name:b"x"})
    def test_special_tar_entries(self):
        for kind in (tarfile.SYMTYPE, tarfile.LNKTYPE, tarfile.FIFOTYPE, tarfile.CHRTYPE):
            info = tarfile.TarInfo("./core/evil")
            info.type = kind
            info.linkname = "/etc/archer/core.env"
            with self.subTest(kind=kind), self.assertRaises(release.Rejected):
                self.extract(special=info)
    def test_duplicate(self):
        duplicate = tarfile.TarInfo("./core/Archer.MissionControl.dll")
        with self.assertRaises(release.Rejected):
            self.extract(special=duplicate)
    def test_extra_zip_entry(self):
        with self.assertRaises(release.Rejected):
            self.extract(extra="setup.sh")
    def test_wrong_commit(self):
        with self.assertRaises(release.Rejected):
            self.extract(files={**FILES, "SOURCE_COMMIT": b"b"*40})
    def test_wrong_hash(self):
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp)
            archive, sha = artifact(p)
            with self.assertRaises(release.Rejected):
                release.unpack(archive, p, NEW, "0"*64)
    def test_missing_asset(self):
        files = FILES.copy()
        del files["gateway/pocket/index.html"]
        with self.assertRaises(release.Rejected):
            self.extract(files=files)


class MetadataTests(unittest.TestCase):
    def evidence(self):
        shared = {"status":"completed", "conclusion":"success", "repository":{"full_name":release.REPOSITORY},
                  "head_repository":{"full_name":release.REPOSITORY}, "head_branch":"main", "head_sha":NEW}
        build = {**shared, "id":1, "name":"Archer Build", "path":".github/workflows/build.yml", "event":"push"}
        pkg = {**shared, "id":2, "name":"Archer Linux — Verified Private Staging Bundle",
               "path":".github/workflows/archer-linux-staging.yml", "event":"workflow_run"}
        art = {"id":3, "name":release.ARTIFACT, "expired":False, "digest":"sha256:"+"d"*64,
               "workflow_run":{"id":2}, "size_in_bytes":10}
        return build, pkg, art
    def verify(self, metadata):
        release.validate_metadata(*metadata, NEW, "d"*64, 1, 2, 3)
    def test_valid(self):
        self.verify(self.evidence())
    def test_reject_untrusted_fields(self):
        for index, key, value in ((0,"event","pull_request"),(0,"head_sha",OLD_CORE),
                                  (0,"head_branch","archer/draft"),(0,"conclusion","failure"),
                                  (1,"path",".github/workflows/evil.yml"),(1,"id",4),
                                  (2,"expired",True),(2,"digest","sha256:"+"a"*64),
                                  (2,"workflow_run",{"id":4}),(2,"size_in_bytes",release.ZIP_MAX+1)):
            m = self.evidence()
            m[index][key] = value
            with self.subTest(key=key), self.assertRaises(release.Rejected):
                self.verify(m)
    def test_download_host(self):
        self.assertTrue(release.allowed_download("https://example.blob.core.windows.net/container/file?signed=example"))
        for url in ("http://example.blob.core.windows.net/x","https://blob.core.windows.net.evil.com/x",
                    "https://evil.com/x","https://user@example.blob.core.windows.net/x",
                    "https://example.blob.core.windows.net:444/x"):
            self.assertFalse(release.allowed_download(url))


class GuardTests(unittest.TestCase):
    def test_exact_guard_and_loaded_configuration(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(release, "protected", lambda *a,**kw:None):
            systemd=Path(tmp)
            values={}
            for unit,user,kind in zip(release.UNITS,("archer","archergateway"),release.KINDS):
                (systemd/unit).write_text("fixture")
                override=systemd/(unit+".d");override.mkdir()
                guard=override/release.GUARD_FILE
                guard.write_text(release.GUARD_TEXT)
                values[unit]={"User":user,"Group":user,"WorkingDirectory":str(release.BASE/kind),
                    "FragmentPath":str(systemd/unit),"DropInPaths":str(guard),"NeedDaemonReload":"no",
                    "NoNewPrivileges":"yes","ProtectSystem":"strict"}
            def show(*args):
                return values[args[-1]][args[-3]].encode()
            release.verify_units(systemd,show)
            values[release.UNITS[0]]["NeedDaemonReload"]="yes"
            with self.assertRaises(release.Rejected):release.verify_units(systemd,show)
            values[release.UNITS[0]]["NeedDaemonReload"]="no"
            values[release.UNITS[0]]["DropInPaths"]=""
            with self.assertRaises(release.Rejected):release.verify_units(systemd,show)
            values[release.UNITS[0]]["DropInPaths"]=str(systemd/(release.UNITS[0]+".d")/release.GUARD_FILE)
            guard.write_text("[Unit]\n")
            with self.assertRaises(release.Rejected):release.verify_units(systemd,show)


class TransactionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.base = Path(self.temp.name)
        self.transaction = self.base / (".release-"+NEW)
        self.transaction.mkdir()
        self.old = {"core":OLD_CORE, "gateway":OLD_GATEWAY}
        for kind, sha in self.old.items():
            for parent, commit in ((self.base,sha),(self.transaction,NEW)):
                folder = parent / kind
                folder.mkdir()
                (folder / "SOURCE_COMMIT").write_text(commit)
        self.state = self.base / "state.json"
        self.state.write_text("state-and-ledger-not-rolled-back")
        self.protect = patch.object(release, "protected", lambda *a,**kw:None)
        self.protect.start()
        self.events = []
    def tearDown(self):
        self.protect.stop()
        self.temp.cleanup()
    def install(self, check=None, start=None, backup=None):
        release.install_verified(self.base, self.transaction, self.old, NEW,
            check_fn=check or (lambda:self.events.append("idle")),
            stop_fn=lambda:self.events.append("stop"), start_fn=start or (lambda:self.events.append("start")),
            backup_fn=backup or (lambda _:self.events.append("backup")))
    def assert_previous(self):
        for kind, sha in self.old.items():
            self.assertEqual(release.source_id(self.base/kind), sha)
        self.assertEqual(self.state.read_text(),"state-and-ledger-not-rolled-back")
        self.assertFalse((self.base/".release-pending.json").exists())
        self.assertFalse((self.base/release.START_BLOCK_NAME).exists())
    def test_success_retains_previous_and_state(self):
        move = release.move
        def checked_move(source, destination):
            self.assertTrue((self.base/release.START_BLOCK_NAME).exists())
            move(source, destination)
        def start():
            self.assertFalse((self.base/release.START_BLOCK_NAME).exists())
            self.assertTrue(all(release.source_id(self.base/kind)==NEW for kind in release.KINDS))
            self.events.append("start")
        with patch.object(release, "move", checked_move):
            self.install(start=start)
        self.assertEqual(self.events, ["idle","stop","idle","backup","start"])
        for kind, sha in self.old.items():
            self.assertEqual(release.source_id(self.base/kind),NEW)
            self.assertEqual(release.source_id(self.transaction/("previous-"+kind)),sha)
        self.assertEqual(self.state.read_text(),"state-and-ledger-not-rolled-back")
    def test_busy_never_stop(self):
        def busy(): raise release.Rejected("busy")
        with self.assertRaises(release.Rejected): self.install(check=busy)
        self.assertEqual(self.events, [])
        self.assert_previous()
    def test_backup_failure_restarts_previous(self):
        def failed(_): raise release.Rejected("backup failed")
        with self.assertRaises(release.Rejected): self.install(backup=failed)
        self.assert_previous()
    def test_candidate_health_failure_restores_both(self):
        def start():
            if release.source_id(self.base/"core")==NEW: raise release.Rejected("health")
            self.events.append("recovered")
        with self.assertRaises(release.Rejected): self.install(start=start)
        self.assert_previous()
        self.assertIn("recovered",self.events)
    def test_recover_interrupted_after_first_move(self):
        release.record(self.base/".release-pending.json",{"commit":NEW,"old":self.old})
        release.block_start(self.base)
        release.move(self.base/"core",self.transaction/"previous-core")
        release.recover(self.base,self.transaction,self.old,lambda:None,lambda:None)
        self.assert_previous()
    def test_interruption_at_every_partial_move_blocks_restart(self):
        # Simulate SIGKILL/power loss without running finally/except handlers.
        # Run recovery at every directory transition boundary.
        for count in range(5):
            with self.subTest(count=count), tempfile.TemporaryDirectory() as tmp:
                base=Path(tmp)
                transaction=base/(".release-"+NEW)
                transaction.mkdir()
                for kind, old in self.old.items():
                    for parent, sha in ((base,old),(transaction,NEW)):
                        folder=parent/kind;folder.mkdir()
                        (folder/"SOURCE_COMMIT").write_text(sha)
                release.record(base/".release-pending.json",{"commit":NEW,"old":self.old})
                release.block_start(base)
                moves=[(base/"core",transaction/"previous-core"),(transaction/"core",base/"core"),
                       (base/"gateway",transaction/"previous-gateway"),(transaction/"gateway",base/"gateway")]
                for src,dst in moves[:count]: release.move(src,dst)
                self.assertTrue((base/release.START_BLOCK_NAME).exists())
                def safe_start():
                    self.assertFalse((base/release.START_BLOCK_NAME).exists())
                    self.assertTrue(all(release.source_id(base/kind)==sha for kind,sha in self.old.items()))
                release.recover(base,transaction,self.old,lambda:None,safe_start)
    def test_approved_rollback_after_success_preserves_original_and_new_state(self):
        self.install()
        self.state.write_text("new-state-after-success")
        transaction=release.prepare_rollback(self.base,NEW,self.old)
        release.install_verified(self.base,transaction,{kind:NEW for kind in release.KINDS},NEW,
            check_fn=lambda:None,stop_fn=lambda:None,start_fn=lambda:None,backup_fn=lambda _:None,target=self.old)
        for kind, old in self.old.items():
            self.assertEqual(release.source_id(self.base/kind),old)
            self.assertEqual(release.source_id(self.transaction/("previous-"+kind)),old)
            self.assertEqual(release.source_id(transaction/("previous-"+kind)),NEW)
        self.assertEqual(self.state.read_text(),"new-state-after-success")
        self.assertFalse((self.base/release.START_BLOCK_NAME).exists())
    def test_rollback_rejects_changed_pair_or_wrong_approval(self):
        self.install()
        with self.assertRaises(release.Rejected):
            release.prepare_rollback(self.base,NEW,{"core":OLD_GATEWAY,"gateway":OLD_CORE})
        (self.base/"core/SOURCE_COMMIT").write_text(OLD_CORE)
        with self.assertRaises(release.Rejected):release.prepare_rollback(self.base,NEW,self.old)
    def test_failed_rollback_restores_current(self):
        self.install()
        transaction=release.prepare_rollback(self.base,NEW,self.old)
        def fail_previous():
            if release.source_id(self.base/"core")==OLD_CORE:raise release.Rejected("health")
        with self.assertRaises(release.Rejected):
            release.install_verified(self.base,transaction,{kind:NEW for kind in release.KINDS},NEW,
                check_fn=lambda:None,stop_fn=lambda:None,start_fn=fail_previous,
                backup_fn=lambda _:None,target=self.old)
        self.assertTrue(all(release.source_id(self.base/kind)==NEW for kind in release.KINDS))
        self.assertFalse((self.base/".release-pending.json").exists())
    def test_rollback_recovery_journal(self):
        self.install()
        transaction=release.prepare_rollback(self.base,NEW,self.old)
        current={kind:NEW for kind in release.KINDS}
        marker={"commit":NEW,"old":current,"transaction":transaction.name}
        self.assertEqual(release.recovery_transaction(self.base,marker),transaction)
        with self.assertRaises(release.Rejected):
            release.recovery_transaction(self.base,{**marker,"transaction":"../elsewhere"})
        release.record(self.base/".release-pending.json",marker)
        release.block_start(self.base)
        release.move(self.base/"core",transaction/"previous-core")
        release.recover(self.base,transaction,current,lambda:None,lambda:None)
        self.assertTrue(all(release.source_id(self.base/kind)==NEW for kind in release.KINDS))
        self.assertFalse((self.base/release.START_BLOCK_NAME).exists())
    def test_failed_rollback_health_preserves_marker(self):
        def always_fail(): raise release.Rejected("health")
        with self.assertRaises(release.Rejected): self.install(start=always_fail)
        self.assertTrue((self.base/".release-pending.json").is_file())
        self.assertEqual(release.source_id(self.base/"core"),OLD_CORE)


class PilotTests(unittest.TestCase):
    def config(self):
        return "\n".join(["OPENAI_API_KEY=synthetic", "ARCHER_PROJECT_AUTONOMY_ENABLED=true", "ARCHER_CODING_ENABLED=true",
            "ARCHER_GITHUB_ALLOWLIST="+pilot.GEO,"ARCHER_GITHUB_WRITE_REPOS="+pilot.GEO,
            pilot.GEO_PREFIX+"_READ_TOKEN=github_pat_"+"a"*32,pilot.GEO_PREFIX+"_WRITE_TOKEN=github_pat_"+"b"*32,
            "ARCHER_SELF_PROJECT_ENABLED=false","ARCHER_COMPANION_BRIDGE_KEY="+"e"*64])+"\n"
    def prepare(self,c=None,app=11,installation=22,rule=33):
        return pilot.prepared_env(c or self.config(),app,installation,rule)
    def test_preserves_existing_and_narrow_path(self):
        old=pilot.CHECK["read_plain_env"](self.config())
        new=pilot.CHECK["read_plain_env"](self.prepare())
        for k,v in old.items():
            if k not in ("ARCHER_GITHUB_ALLOWLIST","ARCHER_GITHUB_WRITE_REPOS","ARCHER_SELF_PROJECT_ENABLED"):
                self.assertEqual(v,new[k])
        self.assertEqual(new["ARCHER_SELF_PROJECT_FILES"],pilot.PATHS[0])
        self.assertEqual(new["ARCHER_SELF_GITHUB_RULESET_ID"],"33")
        self.assertEqual(new["ARCHER_SELF_GITHUB_APP_APPROVED"],"true")
        self.assertNotIn(pilot.PREFIX+"_WRITE_TOKEN",new)
        self.assertEqual(new["ARCHER_GITHUB_WRITE_REPOS"],pilot.GEO+","+pilot.REPO)
    def test_reject_legacy_tokens_and_bad_identity(self):
        for kwargs in ({"app":0},{"installation":True},{"rule":-1},
                       {"c":self.config()+"ARCHER_GITHUB_WRITE_TOKEN=bad\n"},
                       {"c":self.config()+pilot.PREFIX+"_READ_TOKEN=bad\n"},
                       {"c":self.config()+"ARCHER_SELF_PROJECT_FILES=arbitrary.js\n"},
                       {"c":self.config()+"ARCHER_SANDBOX_ENABLED=true\n"}):
            with self.subTest(kwargs=kwargs),self.assertRaises(ValueError):
                self.prepare(**kwargs)

    def test_online_preflight_scope_and_rule(self):
        repo = {"id": pilot.REPO_ID, "full_name": pilot.REPO}
        install = {"id":22,"app_id":11,"account":{"login":"GravyBets"},
                   "repository_selection":"selected","suspended_at":None,
                   "permissions":pilot.exact_perms(True)}
        for fault in (None, "extra_repo", "extra_permission", "missing_rule", "wrong_install"):
            calls = []
            def api(method,path,token,body=None):
                calls.append((method,path,body))
                if path == "/app":
                    return {"id":11,"owner":{"login":"GravyBets"},"permissions":pilot.exact_perms(True)}
                if path.startswith("/app/installations?"):
                    return [install]
                if path.endswith("/installation"):
                    return install if fault != "wrong_install" else {**install,"id":99}
                if method == "POST":
                    self.assertEqual(path, "/app/installations/22/access_tokens")
                    self.assertIn(body, ({"permissions":pilot.exact_perms(False)},
                        {"permissions":pilot.exact_perms(False),"repository_ids":[pilot.REPO_ID]},
                        {"permissions":pilot.exact_perms(True),"repository_ids":[pilot.REPO_ID]}))
                    return {"token":"TEST_INSTALLATION_"+str(len(calls))+"_"*16,
                        "expires_at":(datetime.now(timezone.utc)+timedelta(hours=1)).isoformat(),
                        "permissions":body["permissions"] if fault != "extra_permission" else {**body["permissions"],"administration":"write"},
                        "repositories":[repo]}
                if path.startswith("/installation/repositories"):
                    return {"total_count":2 if fault == "extra_repo" else 1,"repositories":[repo]}
                if "/rules/branches/main" in path:
                    return [] if fault == "missing_rule" else [{"type":"update","ruleset_id":33,"ruleset_source":pilot.REPO}]
                if method == "DELETE" and path == "/installation/token":
                    return None
                self.fail("Unexpected API operation")
            if fault:
                with self.assertRaises(ValueError):
                    pilot.verify_online(Path("/unused"),11,22,33,request=api,signer=lambda *_:"TEST_JWT")
            else:
                pilot.verify_online(Path("/unused"),11,22,33,request=api,signer=lambda *_:"TEST_JWT")
                self.assertEqual(sum(c[0]=="POST" for c in calls),3)
                self.assertEqual(sum(c[0]=="DELETE" for c in calls),3)
            self.assertTrue(all(c[0]=="GET" or c[1] in ("/app/installations/22/access_tokens","/installation/token") for c in calls))

    def test_isolated_acceptance_never_targets_main(self):
        base = pilot.ACCEPTANCE_BASE
        endpoint = "/repos/"+pilot.REPO
        baseline, head, blob = "a"*40, "b"*40, "c"*40
        repo = {"id":pilot.REPO_ID,"full_name":pilot.REPO,"allow_merge_commit":True}
        for fault in (None, "wrong_rule", "direct_allowed", "wrong_draft_base", "merge_allowed", "merge_conflict"):
            calls = []
            created = []
            def denied(url,code=422,message="Repository rule violations found: Cannot update this protected ref."):
                raise urllib.error.HTTPError(url,code,"test",{},io.BytesIO(json.dumps({"message":message}).encode()))
            def api(method,path,token,body=None):
                calls.append((method,path,body))
                if method == "GET" and "/rules/branches/" in path:
                    return [{"type":"update","ruleset_id":99 if fault=="wrong_rule" else 33,"ruleset_source":pilot.REPO}]
                if method == "GET" and path == endpoint+"/git/ref/heads/"+base:
                    return {"object":{"sha":baseline}}
                if method == "POST" and path == endpoint+"/git/refs":
                    created.append(body["ref"].removeprefix("refs/heads/"))
                    self.assertTrue(created[-1].startswith("archer-app-acceptance-probe-"))
                    return {"ref":body["ref"],"object":{"sha":baseline}}
                if method == "GET" and "/contents/" in path:
                    return {"sha":blob,"size":5,"encoding":"base64","content":base64.b64encode(b"test;").decode()}
                if method == "PUT" and "/contents/" in path:
                    self.assertEqual(body["branch"],created[0])
                    self.assertTrue(base64.b64decode(body["content"]).startswith(b"test;"))
                    return {"commit":{"sha":head}}
                if method == "PATCH" and "/git/refs/heads/" in path:
                    self.assertEqual(path, endpoint+"/git/refs/heads/"+base)
                    self.assertEqual(body,{"sha":head,"force":False})
                    if fault=="direct_allowed": return {}
                    denied(path)
                if method == "POST" and path == endpoint+"/pulls":
                    self.assertEqual(body["base"],base)
                    self.assertTrue(body["draft"])
                    return {"number":123,"node_id":"TEST_NODE","draft":True,"user":{"type":"Bot"},
                            "head":{"ref":created[0],"sha":head},"base":{"ref":"main" if fault=="wrong_draft_base" else base,"repo":repo}}
                if method == "POST" and path == "/graphql":
                    self.assertEqual(body["variables"],{"id":"TEST_NODE"})
                    return {"data":{"markPullRequestReadyForReview":{"pullRequest":{"id":"TEST_NODE","isDraft":False}}}}
                if method == "GET" and path == endpoint+"/pulls/123":
                    return {"draft":False,"state":"open","mergeable":fault!="merge_conflict","merged":False,
                            "head":{"ref":created[0],"sha":head},"base":{"ref":base,"sha":baseline,"repo":repo}}
                if method == "GET" and path == endpoint:
                    return repo
                if method == "PUT" and path == endpoint+"/pulls/123/merge":
                    self.assertEqual(body,{"sha":head,"merge_method":"merge"})
                    if fault=="merge_allowed": return {"merged":True}
                    denied(path,405,"Pull Request is not mergeable")
                if method == "PATCH" and path == endpoint+"/pulls/123":
                    self.assertEqual(body,{"state":"closed"})
                    return {}
                if method == "DELETE" and path == endpoint+"/git/refs/heads/"+created[0]:
                    return None
                self.fail("Unexpected isolated operation")
            if fault:
                with self.assertRaises(ValueError):
                    pilot.isolated_acceptance(api,"TEST_TOKEN",33,sleep=lambda _:None)
            else:
                pilot.isolated_acceptance(api,"TEST_TOKEN",33,sleep=lambda _:None)
                self.assertTrue(any(c[1].endswith("/merge") for c in calls))
                self.assertTrue(any(c[0]=="DELETE" for c in calls))
            if fault in ("wrong_rule","direct_allowed","wrong_draft_base","merge_conflict"):
                self.assertFalse(any(c[1].endswith("/merge") for c in calls))
            self.assertTrue(all("/refs/heads/main" not in c[1] for c in calls))

    def test_profile(self):
        project={"repository":pilot.REPO,"workflowfile":"build.yml","verificationjob":"build","requiredsteps":pilot.STEPS,
                 "sourceroots":[pilot.ROOT],"allownewsourcefiles":False,"cumulativeworkspaces":True,
                 "regressiontestroots":[],"requiresandbox":False,"dailyattemptlimit":2}
        pilot.validate_project({"projects":[project]})
        for patch_values in ({"dailyattemptlimit":12},{"allownewsourcefiles":True},{"workflowfile":"untrusted.yml"},{"sourceroots":["deploy"]}):
            with self.assertRaises(ValueError):
                pilot.validate_project({"projects":[{**project,**patch_values}]})


if __name__ == "__main__":
    unittest.main(verbosity=2)
