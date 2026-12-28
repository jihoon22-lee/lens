"""Publish a Windows x64 app and its matching extension from a verified checkout."""

import argparse
import base64
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
import zipfile
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "artifacts"


def project_version():
    version = ElementTree.parse(ROOT / "Directory.Build.props").findtext(".//Version")
    if not version:
        raise SystemExit("Missing Version in Directory.Build.props")
    return version.strip()


def run(*args, cwd=ROOT):
    subprocess.run(args, cwd=cwd, check=True)


def read(*args):
    return subprocess.check_output(args, cwd=ROOT, text=True).strip()


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def extension_zip(extension, archive, *, store=False):
    manifest = json.loads((extension / "manifest.json").read_text(encoding="utf-8"))
    if store:
        # The Web Store assigns its own extension ID when the publisher creates a draft.
        manifest.pop("key")
    files = {"worker.js", "extension.js", *(f"icon{size}.png" for size in (16, 32, 48, 128))}
    if {p.name for p in extension.iterdir()} != files | {"manifest.json"}:
        raise SystemExit("Unexpected files in the extension")
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
        bundle.writestr("manifest.json", json.dumps(manifest, ensure_ascii=False, indent=2))
        for name in sorted(files):
            bundle.write(extension / name, name)
    with zipfile.ZipFile(archive) as z:
        if z.testzip() or json.loads(z.read("manifest.json")) != manifest:
            raise SystemExit("Invalid extension")
    return archive


def copy_licenses(target):
    shutil.copytree(ROOT / "licenses", target / "licenses")
    for name in ["LICENSE", "THIRD_PARTY_NOTICES.md"]:
        shutil.copy2(ROOT / name, target)
    package_dir = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    desktop = json.loads((ROOT / "src/Lens.Desktop/obj/project.assets.json").read_text(encoding="utf-8"))
    items = {
        "microsoft.web.webview2": ["LICENSE.txt", "NOTICE.txt"],
        "microsoft.windowsdesktop.app.runtime.win-x64": ["LICENSE"],
        "microsoft.netcore.app.runtime.win-x64": ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"],
    }
    for name, names in items.items():
        if name == "microsoft.web.webview2":
            version = next(
                key.split("/")[1] for key in desktop["libraries"] if key.lower().startswith(name + "/")
            )
        else:
            version = next(
                x["version"]
                for x in json.loads((target / "Lens.runtimeconfig.json").read_text(encoding="utf-8"))[
                    "runtimeOptions"
                ]["includedFrameworks"]
                if x["name"].lower() == name.removesuffix(".runtime.win-x64")
            )
        for f in names:
            shutil.copy2(package_dir / name / version / f, target / "licenses" / f"{name}-{f}")


def installer(root, payload, build, qa):
    flag = "/" if os.name == "nt" else "-"
    command = os.getenv("MAKENSIS", "makensis")
    shutil.copy2(ROOT / "scripts/setup.nsi", root)
    shutil.copy2(ROOT / "web/dist/lens.ico", root)
    paths = sorted(payload.rglob("*"), key=lambda p: len(p.parts), reverse=True)
    with (root / "remove.nsh").open("w", encoding="utf-8") as script:
        for file in paths:
            action = "RMDir" if file.is_dir() else "Delete"
            relative = str(file.relative_to(payload)).replace("/", "\\")
            if '"' in relative or "$" in relative or "\n" in relative:
                raise ValueError(relative)
            script.write(f'{action} "$0\\{relative}"\n')
        script.write('RMDir "$0"\n')
    defines = ["BUILD=" + build]
    if qa:
        defines += ["ID=LensWidgets-QA", "HOSTNAME=io.github.lens.widgets_qa", "SHORTCUT=Lens-QA"]
    run(command, flag + "V2", *[flag + "D" + s for s in defines], "setup.nsi", cwd=root)
    return root / "lens-package.exe"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--qa", action="store_true", help="install into an isolated QA location")
    parser.add_argument("--release", action="store_true", help="require an exact release tag")
    args = parser.parse_args()
    if read("git", "status", "--porcelain"):
        raise SystemExit("Commit the reviewed changes before packaging.")
    version = project_version()
    commit = read("git", "rev-parse", "HEAD")
    build = commit[:10]
    if args.release:
        build = read("git", "describe", "--exact-match", "--tags", "HEAD")
        if build != f"v{version}" or args.qa:
            raise SystemExit("Unexpected release identity")
    OUT.mkdir(exist_ok=True)
    result = OUT / ("qa-installer" if args.qa else build)
    result.mkdir(exist_ok=True)
    run("npm.cmd" if os.name == "nt" else "npm", "run", "build", cwd=ROOT / "web")
    with tempfile.TemporaryDirectory(dir=OUT) as work:
        root = Path(work)
        payload = root / "payload"
        for project, target in [("Lens.Desktop", payload), ("Lens.Host", root / "host")]:
            run("dotnet", "restore", "src/" + project, "--locked-mode")
            run(
                "dotnet",
                "publish",
                "src/" + project,
                "-o",
                str(target),
                "-c",
                "Release",
                "--no-restore",
                "-p:SourceRevisionId=" + commit,
                "-p:DebugType=None",
                "-p:LensQA=" + str(args.qa).lower(),
                f"-p:Version={version}" if args.release else f"-p:Version={version}-dev",
            )
        for path in (root / "host").glob("Lens.Native.*"):
            shutil.copy2(path, payload)
        for xml in payload.glob("Microsoft.Web.WebView2.*.xml"):
            xml.unlink()
        copy_licenses(payload)
        extension = payload / "extension"
        shutil.copytree(ROOT / "web/dist/extension", extension)
        manifest = json.loads((extension / "manifest.json").read_text(encoding="utf-8"))
        digest = hashlib.sha256(base64.b64decode(manifest["key"])).hexdigest()
        extid = "".join(chr(ord("a") + int(n, 16)) for n in digest[:32])
        origin = f"chrome-extension://{extid}/"
        if origin not in (ROOT / "src/Lens.Host/Program.cs").read_text(encoding="utf-8"):
            raise SystemExit("Extension identity mismatch")
        name = "io.github.lens.widgets"
        if args.qa:
            worker = extension / "worker.js"
            source = worker.read_text(encoding="utf-8")
            if source.count(name) != 1:
                raise SystemExit("Unexpected Chrome receiver")
            worker.write_text(source.replace(name, name + "_qa"), encoding="utf-8", newline="\n")
            name += "_qa"
        manifest["version_name"] = version if args.release else f"개발 빌드 {build}"
        (extension / "manifest.json").write_text(
            json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8", newline="\n"
        )
        host = {
            "name": name,
            "description": "lens desktop widget picker",
            "path": "Lens.Native.exe",
            "type": "stdio",
            "allowed_origins": [origin],
        }
        (payload / "host.json").write_text(json.dumps(host, indent=2), encoding="utf-8")
        (payload / ".lens-install").write_text(commit + "\n")
        (payload / "BUILD.json").write_text(
            json.dumps(
                {
                    "source": commit,
                    "platform": "win-x64",
                    "files": {
                        f.relative_to(payload).as_posix(): sha(f)
                        for f in sorted(payload.rglob("*"))
                        if f.is_file()
                    },
                },
                indent=2,
            )
        )
        setup = result / f"lens-{build}-win-x64-setup.exe"
        shutil.copy2(installer(root, payload, build, args.qa), setup)
        archive = extension_zip(extension, result / f"lens-{build}-chrome.zip")
        products = [setup, archive]
        if not args.qa and not args.release:
            products.append(extension_zip(extension, result / f"lens-{build}-webstore.zip", store=True))
        (result / "SHA256SUMS").write_text(
            "".join(f"{sha(f)}  {f.name}\n" for f in products), encoding="ascii", newline="\n"
        )
        print(result)


if __name__ == "__main__":
    main()
