"""Xcode can pass a symlinked project path (/tmp for /private/tmp) to the build script.

MSBuild records absolute output paths and its incremental clean deletes files recorded
under another spelling of the same directory, including the reference assembly that the
app is about to compile against. Every iOS runner must publish through the physical path.
"""
import os
import pathlib
import shutil
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parents[2]
scripts = [root / path for path in subprocess.check_output(
    ["git", "ls-files", "*Platform/iOS/build-managed.sh"], cwd=root, text=True).split()]
assert scripts, "no iOS build scripts found"
with tempfile.TemporaryDirectory(prefix="dotnative-ios-path-") as directory:
    physical = pathlib.Path(directory).resolve() / "physical"
    link = physical.parent / "link"
    physical.mkdir()
    link.symlink_to(physical, target_is_directory=True)
    tools = physical.parent / "bin"
    tools.mkdir()
    dotnet = tools / "dotnet"
    # Record the arguments and stage the one link input the script requires.
    dotnet.write_text(
        '#!/bin/bash\nprintf "%s\\n" "$@" > "$DOTNET_ARGUMENTS"\n'
        'mkdir -p "${@: -1}/link-inputs"\ntouch "${@: -1}/link-inputs/libcore.a"\n')
    dotnet.chmod(0o755)
    for index, script in enumerate(scripts):
        runner = physical / str(index) / "Platform/iOS"
        runner.mkdir(parents=True)
        shutil.copy(script, runner)
        arguments = physical.parent / f"arguments-{index}"
        env = os.environ | {"PATH": f"{tools}:{os.environ['PATH']}",
                            "DOTNET_ARGUMENTS": str(arguments),
                            "PLATFORM_NAME": "iphonesimulator"}
        subprocess.run(["bash", str(link / str(index) / "Platform/iOS/build-managed.sh")],
                       env=env, check=True)
        paths = [line for line in arguments.read_text().splitlines() if line.startswith("/")]
        assert len(paths) == 2, paths
        for path in paths:
            assert path.startswith(f"{physical}/"), f"{script.relative_to(root)} published {path}"
print(f"PASS {len(scripts)} iOS build scripts publish through the physical path")
