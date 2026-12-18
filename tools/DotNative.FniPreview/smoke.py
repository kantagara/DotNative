"""Exercise every shipped scene, including backwards seeking, without a display."""
from pathlib import Path
import struct
import subprocess
import sys

for scene in ("home", "editor", "saved", "updated", "login", "orbit", "fade", "register", "route"):
    stream = subprocess.run(
        [sys.argv[1], scene],
        input=struct.pack("<4f", 0, .5, 1, 0),
        stdout=subprocess.PIPE, timeout=30, check=True,
    ).stdout
    frames = []
    for _ in range(4):
        size, = struct.unpack("<I", stream[:4])
        frame = stream[4:4 + size]
        assert len(frame) == size and frame.startswith(b"\x89PNG\r\n\x1a\n"), scene
        assert struct.unpack(">II", frame[16:24]) == (375, 812), scene
        frames.append(frame)
        stream = stream[4 + size:]
    assert not stream and frames[0] == frames[3], scene
    if scene not in ("editor", "home"):
        assert len(set(frames[:3])) == 3, scene
    if "--thumbnails" in sys.argv:
        Path(sys.argv[1]).with_name(scene + ".png").write_bytes(frames[2])
    print("PASS", scene)
