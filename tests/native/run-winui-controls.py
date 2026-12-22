"""Wait for the GUI-subsystem smoke process and require all success markers."""
import subprocess
import sys

result = subprocess.run([sys.argv[1], "--smoke"], stdout=subprocess.PIPE,
                        stderr=subprocess.STDOUT, timeout=90)
print(result.stdout.decode(errors="replace"), flush=True)
result.check_returncode()
for marker in (b"PASS WinUI UTF-16 selection", b"PASS WinUI undo and redo",
               b"PASS WinUI 3 native create, measure, layout, invoke, update and delete"):
    if marker not in result.stdout:
        sys.exit(f"Missing completion marker {marker!r}")
