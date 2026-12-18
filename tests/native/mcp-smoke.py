"""Exercise the built or installed CLI from a separate MCP stdio client."""
import json
import pathlib
import subprocess
import sys
import tempfile
import threading


def check(command, root):
    app = root / "Sample.csproj"
    app.write_text("""<Project InitialTargets="Unexpected">
      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
      <Target Name="Unexpected"><Touch Files="should-not-exist" AlwaysCreate="true"/></Target>
    </Project>""")
    with subprocess.Popen([*command, "mcp", "--project", str(root)],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          text=True, encoding="utf-8") as server:
        timer = threading.Timer(120, server.kill)
        timer.start()
        try:
            def send(method, params, ident=None):
                message = dict(jsonrpc="2.0", method=method, params=params)
                if ident is not None:
                    message["id"] = ident
                print(json.dumps(message), file=server.stdin, flush=True)
                if ident is not None:
                    while True:
                        line = server.stdout.readline()
                        assert line, "unexpected MCP EOF"
                        response = json.loads(line)
                        if response.get("id") == ident:
                            assert "result" in response, response
                            return response["result"]

            info = send("initialize", dict(protocolVersion="2025-11-25", capabilities={},
                        clientInfo=dict(name="smoke", version="1")), 1)
            assert info["serverInfo"]["name"] == "dotnative"
            send("notifications/initialized", {})
            tools = send("tools/list", {}, 2)["tools"]
            assert {t["name"] for t in tools} == {"project_info", "doctor", "list_devices"}
            assert all(t["annotations"]["readOnlyHint"] for t in tools)
            project = send("tools/call", dict(name="project_info", arguments={}), 3)
            assert project["structuredContent"]["name"] == "Sample", project
            assert not (root / "should-not-exist").exists()
            invalid = send("tools/call", dict(name="doctor", arguments=dict(platform="--fix")), 4)
            assert invalid["isError"], invalid
            devices = send("tools/call", dict(name="list_devices", arguments={}), 5)
            assert isinstance(devices["structuredContent"]["devices"], list)
            report = send("tools/call", dict(name="doctor", arguments=dict(platform="linux")), 6)
            assert report["structuredContent"]["checks"]
            server.stdin.close()
            assert server.wait(timeout=10) == 0
        finally:
            timer.cancel()
            if server.poll() is None:
                server.kill()


with tempfile.TemporaryDirectory(prefix="dotnative mcp ") as directory:
    check(sys.argv[1:], pathlib.Path(directory))
print("PASS MCP initialization, typed tools, validation and clean EOF")
