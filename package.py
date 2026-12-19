#!/usr/bin/env python3
"""Build the plugin and its Jellyfin repository files in dist/."""

import datetime
import gzip
import hashlib
import json
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET
import zipfile

import yaml


ROOT = Path(__file__).resolve().parent
PROJECT = ROOT / "Jellyfin.Plugin.LrcLib"
DIST = ROOT / "dist"
BASE_URL = "https://lrclib.pages.dev"


def main():
    metadata = yaml.safe_load((ROOT / "build.yaml").read_text())
    version = ET.parse(ROOT / "Directory.Build.props").findtext(".//Version")
    subprocess.run(["dotnet", "build", "-c", "Release"], cwd=ROOT, check=True)

    assets = json.loads((PROJECT / "obj/project.assets.json").read_text())
    target = assets["targets"][metadata["framework"]]
    packages = Path(next(iter(assets["packageFolders"])))
    output = PROJECT / "bin" / "Release" / metadata["framework"]
    DIST.mkdir(exist_ok=True)
    archive_name = f"HLrcLib_{metadata['version']}.zip"
    archive_path = DIST / archive_name

    with zipfile.ZipFile(archive_path, "w", zipfile.ZIP_DEFLATED) as archive:
        for artifact in metadata["artifacts"]:
            archive.write(output / artifact, artifact)
        for package_name in ("Kawazu", "LibNMeCab", "LibNMeCab.IpaDicBin"):
            key = next(key for key in target if key.split("/")[0] == package_name)
            package_dir = packages / assets["libraries"][key]["path"]
            for runtime in target[key]["runtime"]:
                archive.write(package_dir / runtime, Path(runtime).name)
            if package_name == "LibNMeCab.IpaDicBin":
                for entry in sorted((package_dir / "content/IpaDic").iterdir()):
                    if entry.name == "sys.dic":
                        archive.writestr("IpaDic/sys.dic.gz", gzip.compress(entry.read_bytes(), mtime=0), compress_type=zipfile.ZIP_STORED)
                    else:
                        archive.write(entry, f"IpaDic/{entry.name}")

    repository = [{
        "guid": metadata["guid"],
        "name": metadata["name"],
        "description": metadata["description"].strip(),
        "overview": metadata["overview"],
        "owner": metadata["owner"],
        "category": metadata["category"],
        "versions": [{
            "version": version,
            "changelog": metadata["changelog"],
            "targetAbi": metadata["targetAbi"],
            "sourceUrl": f"{BASE_URL}/{archive_name}",
            "checksum": hashlib.md5(archive_path.read_bytes()).hexdigest(),
            "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        }],
    }]
    (DIST / "repo.json").write_text(json.dumps(repository, indent=2, ensure_ascii=False) + "\n")
    print(f"Created {archive_path} and {DIST / 'repo.json'}")


if __name__ == "__main__":
    main()
