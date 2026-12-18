"""Interactive smoke test against a fresh Studio session with DOTNATIVE_STUDIO_KEY."""
import json
import subprocess
import sys
import threading


def check(server):
    def call(method, params, ident=None):
        message = dict(jsonrpc="2.0", method=method, params=params)
        if ident is not None:
            message["id"] = ident
        print(json.dumps(message), file=server.stdin, flush=True)
        while ident is not None:
            line = server.stdout.readline()
            assert line, "unexpected EOF"
            response = json.loads(line)
            if response.get("id") == ident:
                return response["result"]

    call("initialize", dict(protocolVersion="2025-11-25", capabilities={},
         clientInfo=dict(name="inspector", version="1")), 1)
    call("notifications/initialized", {})
    tools = call("tools/list", {}, 2)["tools"]
    annotations = {t["name"]: t["annotations"]["readOnlyHint"] for t in tools}
    assert annotations["studio_document"]
    assert not annotations["propose_edit"] and not annotations["apply_edit"]
    def tool(name, args, ident):
        return call("tools/call", dict(name=name, arguments=args), ident)
    doc = tool("studio_document", {}, 3)
    assert "structuredContent" in doc, doc
    state = doc["structuredContent"]
    assert state["property"] == "Padding" and state["value"] == 22
    target = dict(session=state["session"], version=state["version"])
    result = tool("propose_edit", dict(**target, property="Padding", value=12), 4)
    proposal = result["structuredContent"]
    assert proposal["after"].strip() == ".Padding(12)"
    apply = dict(**target, proposalId=proposal["proposalId"])
    assert tool("apply_edit", apply, 5)["isError"]
    if sys.argv[1] == "--packaged":
        assert tool("studio_document", {}, 6)["structuredContent"]["value"] == 22
        print("PASS packaged Studio document, proposal and rejection before approval")
        return
    input("Approve in Studio, then press Return here. ")
    applied = tool("apply_edit", apply, 6)
    assert applied["structuredContent"]["version"] == target["version"] + 1, applied
    assert tool("apply_edit", apply, 7)["isError"]
    assert tool("studio_document", {}, 8)["structuredContent"]["value"] == 12
    print("PASS Studio approval and replay protection")


def run(command):
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                      text=True, encoding="utf-8") as process:
        timer = threading.Timer(120, process.kill)
        timer.start()
        try:
            check(process)
            process.stdin.close()
            assert process.wait(timeout=10) == 0
        finally:
            timer.cancel()
            if process.poll() is None:
                process.kill()


if sys.argv[1] == "--packaged":
    import os
    import secrets
    import tempfile
    from pathlib import Path

    with tempfile.TemporaryDirectory() as tmp:
        os.environ["DOTNATIVE_STUDIO_KEY"] = secrets.token_hex(32)
        os.environ["DOTNATIVE_STUDIO_PROJECT"] = str(Path("tools/DotNative.Studio").resolve())
        profile = dict(os.environ, DOTNATIVE_STUDIO_PROFILE=tmp)
        (Path(tmp) / "theme.txt").write_text("dark", encoding="utf-8")
        with subprocess.Popen([sys.argv[2]], env=profile) as app:
            try:
                try:
                    app.wait(timeout=6)
                    raise RuntimeError(f"Studio exited early ({app.returncode})")
                except subprocess.TimeoutExpired:
                    pass
                run(sys.argv[3:])
            finally:
                if app.poll() is None:
                    app.kill()
else:
    run(sys.argv[1:])
