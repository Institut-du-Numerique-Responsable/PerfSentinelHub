"""How a test runs one of the repository's bash scripts on every OS."""

import os
import subprocess
from functools import cache
from pathlib import Path


@cache
def _git_bash():
    # Git for Windows ships bash beside git; the first bash on PATH may be WSL's, which reads no Windows path.
    exec_path = subprocess.run(["git", "--exec-path"], capture_output=True, text=True, check=True).stdout.strip()
    return str(Path(exec_path).parents[2] / "bin" / "bash.exe")


def command(script):
    """The command line that runs script: itself where its shebang works, through Git's bash on Windows."""
    return [str(script)] if os.name != "nt" else [_git_bash(), str(script)]
