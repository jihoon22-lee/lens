"""Offline contract checks for the user guide, local builds and store materials."""

import base64
import hashlib
import json
import re
import struct
import sys
from html.parser import HTMLParser
from pathlib import Path
from urllib.parse import unquote, urlsplit
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[2]
SITE = ROOT / "docs/site"
issues = []


def require(ok, message):
    if not ok:
        issues.append(message)


def read(path):
    return (ROOT / path).read_text(encoding="utf-8")


def check_link(document, url):
    path = urlsplit(url)
    if path.scheme in ("http", "https"):
        return
    target = (document.parent / unquote(path.path)).resolve() if path.path else document
    require(
        not path.scheme and target.is_relative_to(ROOT) and target.exists(),
        f"{document.relative_to(ROOT)} has an invalid relative link to {url}",
    )
    if path.fragment and target.suffix == ".md" and target.is_file():
        headings = re.findall(r"^#+ (.*)$", target.read_text(encoding="utf-8"), re.MULTILINE)
        slugs = {re.sub(r"[^\w\s-]", "", s.lower()).strip().replace(" ", "-") for s in headings}
        require(unquote(path.fragment) in slugs, f"Missing section for {url}")


class Links(HTMLParser):
    def __init__(self, doc):
        super().__init__()
        self.doc = doc

    def handle_starttag(self, tag, attrs):
        fields = dict(attrs)
        if tag == "img":
            require("alt" in fields, f"Image must have an alt attribute in {self.doc.name}")
        for attr in ("href", "src", "srcset"):
            if attr in fields:
                url = fields[attr]
                check_link(self.doc, url)
                if tag != "a":
                    require(not urlsplit(url).netloc, "Load documentation assets locally")


for name in (
    "README.md",
    "docs/INSTALL.md",
    "docs/GUIDE.md",
    "docs/DEVELOPMENT.md",
    "docs/FIELD-TEST.md",
    "docs/RELEASE.md",
    "workthrough/implementation.md",
    "web/store/README.md",
    "THIRD_PARTY_NOTICES.md",
):
    for link in re.findall(r"\]\(([^)]+)\)", read(name)):
        check_link(ROOT / name, link)

for doc in ("index.html", "privacy.html"):
    Links(SITE / doc).feed((SITE / doc).read_text(encoding="utf-8"))
require(
    read("docs/site/assets/mark.svg") == read("assets/mark.svg"), "The site logo differs from the app icon"
)
for asset in SITE.rglob("*"):
    require(
        not asset.is_symlink() and (asset.is_dir() or asset.suffix in {".css", ".html", ".png", ".svg"}),
        "Unrecognized site asset " + str(asset),
    )
for name, size in [("table", (1280, 800)), ("value", (1280, 800)), ("promo", (440, 280))]:
    data = (ROOT / f"web/store/{name}.png").read_bytes()
    require(
        data[:8] == b"\x89PNG\r\n\x1a\n" and struct.unpack(">II", data[16:24]) == size, f"Wrong {name} image"
    )
manifest = json.loads(read("web/public/manifest.json"))
extension_id = "".join(
    chr(ord("a") + int(n, 16)) for n in hashlib.sha256(base64.b64decode(manifest["key"])).hexdigest()[:32]
)
require(
    extension_id in read("src/Lens.Host/Program.cs") and extension_id in read("web/tests/extension.spec.ts"),
    "Chrome and Windows receiver IDs differ",
)
require(
    sorted(manifest["permissions"]) == ["activeTab", "nativeMessaging", "scripting"]
    and not manifest.get("host_permissions")
    and manifest["manifest_version"] == 3,
    "Review the extension privacy guide",
)
version = ElementTree.parse(ROOT / "Directory.Build.props").findtext(".//Version")
require(
    bool(version and re.fullmatch(r"\d+\.\d+\.\d+", version)),
    f"Invalid project version: {version}",
)
app_manifest = read("src/Lens.Desktop/app.manifest")
require(
    version == json.loads(read("web/package.json"))["version"] == manifest["version"] == manifest["version_name"]
    and f'version="{version}.0"' in app_manifest,
    "Inconsistent release version",
)
require(f"v{version}" in read("README.md"), "Check release identity in README.md")
for asset in (f"lens-v{version}-win-x64-setup.exe", f"lens-v{version}-chrome.zip", "SHA256SUMS"):
    url = f"https://github.com/jihoon22-lee/lens/releases/download/v{version}/{asset}"
    for doc in ("README.md", "docs/site/index.html", "docs/INSTALL.md", "docs/RELEASE.md"):
        require(url in read(doc), f"Incorrect release download in {doc}: {asset}")
if issues:
    print("\n".join(issues), file=sys.stderr)
    sys.exit(1)
print("User guide, links, site assets, store images, extension ID and release version OK")
