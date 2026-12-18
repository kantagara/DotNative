"""Run against a stationary, already mounted preview with DOTNATIVE_INSPECT set."""
import json
import os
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
    targets = call("tools/call", dict(name="list_previews", arguments={}), 2)
    assert targets["structuredContent"]["previews"], targets
    tree = call("tools/call", dict(name="inspect_tree", arguments={}), 3)
    page = tree["structuredContent"]
    head = page["preview"]
    node = page["nodes"][0]
    assert node["bounds"]["width"] > 0 and len(page["nodes"]) <= 100
    for entry in page["nodes"]:
        assert set(entry) <= {"id", "parent", "order", "kind", "owner", "padding",
                              "spacing", "cornerRadius", "zIndex", "bounds", "source"}
    args = dict(sessionId=head["sessionId"], revision=head["revision"], nodeId=node["id"])
    result = call("tools/call", dict(name="inspect_node", arguments=args), 4)
    assert result["structuredContent"] == node, result
    for i, field in enumerate(("sessionId", "revision"), 5):
        invalid = dict(args, **{field: "expired"})
        assert call("tools/call", dict(name="inspect_node", arguments=invalid), i)["isError"]
    pick = call("tools/call", dict(name="get_selection", arguments={}), 7)["structuredContent"]
    assert pick["preview"] == head
    selection = pick.get("node")
    if selection is None:
        assert head.get("selectedId") is None
    else:
        assert selection["id"] == head["selectedId"]
        args["nodeId"] = selection["id"]
        picked = call("tools/call", dict(name="inspect_node", arguments=args), 8)
        assert picked["structuredContent"] == selection
    expected = os.environ.get("EXPECT_PICK")
    kind = selection["kind"] if selection else "none"
    if expected:
        assert kind == expected, pick
    print("Selection", kind)
    print("PASS", head["platform"], head["count"], "nodes", node["bounds"])


with subprocess.Popen(sys.argv[1:], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                      text=True, encoding="utf-8") as process:
    timer = threading.Timer(60, process.kill)
    timer.start()
    try:
        check(process)
        process.stdin.close()
        assert process.wait(timeout=10) == 0
    finally:
        timer.cancel()
        if process.poll() is None:
            process.kill()
