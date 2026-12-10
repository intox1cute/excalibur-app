"""publish Excalibur (studio/, the player's app) for one or more operating systems.

    python tools/build_studio.py                 # this computer's OS
    python tools/build_studio.py --rid win-x64 --rid linux-x64 --rid osx-arm64
    python tools/build_studio.py --icon build/studio-app/app.ico

each goes to build/studio-app/<rid>/ as a self-contained single file (no .NET install needed to run it):
Excalibur.exe on Windows, Excalibur on Linux and macOS. Needs the .NET 10 SDK.
"""

from __future__ import annotations

import argparse
import os
from pathlib import Path
import platform
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
RIDS = ("win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64")
def host_rid() -> str:
    arm = platform.machine().lower() in ("arm64", "aarch64")
    system = {"win32": "win", "darwin": "osx"}.get(sys.platform, "linux")
    return f"{system}-{'arm64' if arm else 'x64'}"


def publish_command(rid: str, repo: str | None = None, repos: dict[str, str] | None = None,
                    version: str | None = None, icon: Path | None = None, mirror: str | None = None) -> list[str]:
    extra = [f"-p:ReleaseRepo={repo}"] if repo else []
    extra += [f"-p:ReleaseMirror={mirror}"] if mirror else []
    extra += [f"-p:{product.capitalize()}Repo={name}" for product, name in (repos or {}).items() if name]
    extra += [f"-p:AppVersion={version}"] if version else []
    if access_url := os.environ.get("EXCALIBUR_ACCESS_URL"):
        extra.append(f"-p:AccessUrl={access_url}")
    extra += [f"-p:ApplicationIcon={icon}"] if icon and rid.startswith("win") else []
    return ["dotnet", "publish", str(ROOT / "studio" / "Excalibur.csproj"), "-c", "Release", "-r", rid,
            "--self-contained", "true", "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:DebugType=none",
            f"-p:OutputPath={ROOT / 'build' / 'studio-intermediate' / rid}",
            *extra, "-o", str(ROOT / "build" / "studio-app" / rid)]


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--rid", action="append", choices=RIDS, help="runtime identifier (repeatable; default: this OS)")
    parser.add_argument("--repo", default=None, help="OWNER/NAME: the GitHub repository of every release, built into the app")
    parser.add_argument("--app-repo", default=None, help="OWNER/NAME of the app's releases (default --repo)")
    parser.add_argument("--excalibur-repo", default=None, help="OWNER/NAME of Excalibur's releases (default --repo)")
    parser.add_argument("--official-repo", default=None, help="OWNER/NAME of Official's releases (default --repo)")
    parser.add_argument("--version", default=None, help="the app's release name (YYYYMMDD-NN<commit>), built in")
    parser.add_argument("--mirror", default=None, help="URL of a copy of the releases (<mirror>/<repo name>/latest.txt names the newest), built in")
    parser.add_argument("--icon", type=Path, default=None, help="an .ico made earlier, used instead of reading the install")
    args = parser.parse_args(argv)
    rids = args.rid or [host_rid()]
    icon = None
    if args.icon:
        if not args.icon.is_file():
            print(f"no icon at {args.icon}")
            return 1
        icon = args.icon.resolve()
    for rid in rids:
        repos = {"app": args.app_repo, "excalibur": args.excalibur_repo, "official": args.official_repo}
        named = [args.repo] if args.repo else [name for name in repos.values() if name]
        print(f"publishing {rid}" + (f" (releases from {', '.join(named)})" if named else " (no release repository: development)"),
              flush=True)
        if subprocess.run(publish_command(rid, args.repo, repos, args.version, icon, args.mirror)).returncode != 0:
            print(f"failed: {rid}")
            return 1
        print(ROOT / "build" / "studio-app" / rid)
    return 0


if __name__ == "__main__":
    sys.exit(main())
