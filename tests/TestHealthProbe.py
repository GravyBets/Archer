from pathlib import Path
import importlib.util
import json
import subprocess
import unittest
from unittest.mock import MagicMock, patch
import urllib.error

spec = importlib.util.spec_from_file_location("probe", Path(__file__).parents[1] / "deploy/linux/health-probe.py")
probe = importlib.util.module_from_spec(spec)
spec.loader.exec_module(probe)

class HealthProbeTests(unittest.TestCase):
    def setUp(self):
        self.run = patch.object(probe.subprocess, "run").start()
        self.run.return_value.returncode = 0
        self.disk = patch.object(probe.shutil, "disk_usage").start()
        self.disk.return_value.total = 1024**3 * 10
        self.disk.return_value.free = 1024**3 * 2
        self.opener = patch.object(probe.urllib.request, "build_opener").start()
        self.response = self.opener.return_value.open.return_value.__enter__.return_value
        self.response.status = 200
        self.response.read.return_value = json.dumps({"status":"ok","application":"Archer"}).encode()
        self.addCleanup(patch.stopall)

    def test_both_services_fixed_local_reads(self):
        self.assertTrue(all(probe.probe().values()))
        urls = [call.args[0] for call in self.opener.return_value.open.call_args_list]
        self.assertEqual(urls, ["http://127.0.0.1:5087/api/health", "http://127.0.0.1:5094/health/live"])
        self.assertEqual([call.args[0] for call in self.run.call_args_list],
            [["systemctl","is-active","--quiet","archer-core.service"],
             ["systemctl","is-active","--quiet","archer-private-gateway.service"]])
        self.assertEqual(self.opener.call_args.args[0].proxies, {})

    def test_unhealthy_http_payload_and_disk(self):
        self.response.read.return_value = b'{"status":"not ok"}'
        self.disk.return_value.free = 0
        checks = probe.probe()
        self.assertFalse(checks["archer-core.service:http"])
        self.assertFalse(checks["archer-private-gateway.service:http"])
        self.assertFalse(checks["state-disk:free"])

    def test_large_or_non_json_response_is_not_healthy(self):
        for body in (b'x'*4097, b'<html>ok</html>'):
            self.response.read.return_value = body
            self.assertFalse(probe.probe()["archer-core.service:http"])

    def test_failed_services_or_redirect_never_restarted(self):
        self.run.side_effect = subprocess.TimeoutExpired("systemctl",5)
        self.opener.return_value.open.side_effect = urllib.error.HTTPError("http://127.0.0.1",302,"redirect",{},None)
        checks = probe.probe()
        self.assertFalse(checks["archer-core.service:active"])
        self.assertFalse(checks["archer-core.service:http"])
        self.assertEqual(self.run.call_count,2)

    def test_core_only(self):
        checks = probe.probe(core_only=True)
        self.assertTrue(all(checks.values()))
        self.assertEqual(self.run.call_count,1)
        self.assertFalse(any("gateway" in key for key in checks))

if __name__ == "__main__":
    unittest.main()
