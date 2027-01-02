"""Package the pinned Dev client and preserve the pre-image hotfixes for rollback."""
import hashlib
import json
import pathlib
import re
import shutil
import subprocess
import sys
import tarfile


# SHA-256 of sorted sha256sum lines. Client paths start with ./, binaries with /app/.
# Update only after reviewing the new YapNext release and its service-worker manifest.
WEBROOT = "94cf2f5657c94a3ae59038821ff4ea6320acd6735c34efea70950b3ccb8c355a"
HOTFIXES = {
    "yap": "f72d4cfe0e3e9be9d6233c83ea7863e710717a9f39ef1108accd726f65470c58",
    "communications": "b6b609e15fc0e6a4260195aa95907fd2b3f0097ee5087846b10d557c9ede64da",
}


def check(lines, expected):
    digest = hashlib.sha256("".join(sorted(lines)).encode()).hexdigest()
    if digest != expected:
        raise SystemExit("Unreconciled Dev files. Review the release before deploying.")


def stage(override, source):
    context = override.parent / "yap"
    if pathlib.Path(json.loads(override.read_text())["services"]["yap"]["build"]["context"]) != context:
        raise SystemExit("YapNext requires an isolated Yap build context.")
    root = context / "yapnext"
    root.mkdir()
    lines = []
    with tarfile.open(fileobj=source, mode="r|") as archive:
        for entry in archive:
            if entry.isdir():
                continue
            path = pathlib.PurePosixPath(entry.name)
            if not entry.isfile() or path.is_absolute() or ".." in path.parts:
                raise SystemExit("Unexpected YapNext archive entry.")
            target = root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            with target.open("xb") as output:
                shutil.copyfileobj(archive.extractfile(entry), output)
            lines.append(f"{hashlib.sha256(target.read_bytes()).hexdigest()}  ./{path}\n")
    # Drain tar padding so the SSH producer can exit normally under pipefail.
    while source.read(65536):
        pass
    check(lines, WEBROOT)
    # Only the isolated Dev context changes. Replace the legacy client as one unit.
    with (context / ".dockerignore").open("a") as ignore:
        ignore.write("\n!yapnext/**\n")
    with (context / "Dockerfile").open("a") as dockerfile:
        dockerfile.write("\nRUN rm -rf /app/wwwroot\nCOPY yapnext/ /app/wwwroot/\n")
        dockerfile.write("RUN cd /app/wwwroot && find . -type f -exec sha256sum {} + "
                         f"| LC_ALL=C sort | sha256sum | grep -q '^{WEBROOT} '\n")


def docker(*args):
    return subprocess.check_output(["docker", *args], text=True, timeout=120)


def verify_webroot():
    lines = docker("exec", "-w", "/app/wwwroot", "xframework-yap",
                   "find", ".", "-type", "f", "-exec", "sha256sum", "{}", "+")
    check(lines.splitlines(True), WEBROOT)


def rollback(snapshot):
    pins = snapshot / "images.override.json"
    manifest = json.loads(pins.read_text())
    for service in ("bolt-hub", "communications", "yap"):
        name = "xframework-" + service
        pin = manifest["services"][service]
        if docker("inspect", "-f", "{{.Image}}", name).strip() != pin["image"]:
            raise SystemExit(f"{name} changed during deployment.")
        paths = [line[2:] for line in docker("diff", name).splitlines()]
        # A retry after rollback may already have read-only hotfix mounts.
        paths += docker("inspect", "-f", "{{range .Mounts}}{{println .Destination}}{{end}}", name).splitlines()
        binaries = sorted({p for p in paths if re.fullmatch(r"/app/[^/]+\.(dll|pdb)", p)})
        if binaries:
            if service not in HOTFIXES:
                raise SystemExit(f"Unreconciled binaries in {name}.")
            check(docker("exec", name, "sha256sum", *binaries).splitlines(True), HOTFIXES[service])
        files = binaries.copy()
        if service == "yap" and any(p == "/app/wwwroot" or p.startswith("/app/wwwroot/") for p in paths):
            files.append("/app/wwwroot")
        if not files:
            continue
        directory = snapshot / service
        directory.mkdir()
        for path in files:
            target = directory / pathlib.Path(path).name
            docker("cp", f"{name}:{path}", str(target))
            pin.setdefault("volumes", []).append(f"{target}:{path}:ro")
        if binaries:
            check([f"{hashlib.sha256((directory / pathlib.Path(p).name).read_bytes()).hexdigest()}  {p}\n"
                   for p in binaries], HOTFIXES[service])
        if "/app/wwwroot" in files:
            root = directory / "wwwroot"
            check([f"{hashlib.sha256(p.read_bytes()).hexdigest()}  ./{p.relative_to(root).as_posix()}\n"
                   for p in root.rglob("*") if p.is_file()], WEBROOT)
    pins.write_text(json.dumps(manifest) + "\n")


if __name__ == "__main__":
    if sys.argv[1] == "stage":
        stage(pathlib.Path(sys.argv[2]), sys.stdin.buffer)
    elif sys.argv[1] == "rollback":
        verify_webroot()
        rollback(pathlib.Path(sys.argv[2]))
    elif sys.argv[1] == "verify":
        verify_webroot()
    else:
        raise SystemExit("Unknown YapNext operation.")
