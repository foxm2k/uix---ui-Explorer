"""Third-party license inventory of everything Uix ships (S31).

Reads the license of every package that ends up in a release artifact and checks it against the permissive allowlist of
CLAUDE.md (MIT/Apache-2.0/BSD/ISC); build- and test-only dependencies are listed separately and only checked for
"no copyleft/non-free". Writes THIRD-PARTY-NOTICES.md (--write) or verifies that it is current (--check).

Sources (no network):
  NuGet   artifacts/obj/<Uix.Cli|Uix.Inspector|Uix.NativeHost>/project.assets.json (run `dotnet restore` first) and the
          .nuspec/LICENSE files in the NuGet package cache
  npm     src/inspector-web and src/browser-extension: package-lock.json + node_modules (run `npm ci` first)
  Python  python/pyproject.toml: must declare no runtime dependencies

Usage: python tools/third_party.py --check | --write
"""

from __future__ import annotations

import json
import os
import re
import sys
import tomllib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
NOTICES = ROOT / "THIRD-PARTY-NOTICES.md"
SHIPPED_PROJECTS = ["Uix.Cli", "Uix.Inspector", "Uix.NativeHost"]
ALLOWED = {"MIT", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "ISC", "0BSD"}
# Build/dev-only exceptions documented in CLAUDE.md (never shipped).
DEV_ALLOWED = ALLOWED | {"MPL-2.0", "CC-BY-4.0", "CC0-1.0", "BlueOak-1.0.0", "Python-2.0", "PSF-2.0", "Unlicense", "MIT-0", "CC-BY-3.0"}


def nuget_root() -> Path:
    return Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget" / "packages")


def sniff_license(text: str) -> str | None:
    t = " ".join(text.split()).lower()
    if "permission is hereby granted, free of charge" in t:
        return "MIT"
    if "apache license" in t and "version 2.0" in t:
        return "Apache-2.0"
    if "redistribution and use in source and binary forms" in t:
        return "BSD-3-Clause" if "neither the name" in t or "names of its contributors" in t else "BSD-2-Clause"
    if "permission to use, copy, modify, and/or distribute this software for any purpose" in t:
        return "ISC"
    return None


def first_copyright(text: str) -> str:
    for line in text.splitlines():
        s = line.strip()
        if re.match(r"(?i)^(copyright|\(c\)|©)", s) and len(s) < 200:
            return s
    return ""


def nuget_packages() -> tuple[list[dict], list[str]]:
    errors: list[str] = []
    found: dict[str, dict] = {}
    for project in SHIPPED_PROJECTS:
        assets = ROOT / "artifacts" / "obj" / project / "project.assets.json"
        if not assets.exists():
            errors.append(f"{assets.relative_to(ROOT)} missing (run `dotnet restore Uix.slnx`)")
            continue
        data = json.loads(assets.read_text(encoding="utf-8"))
        for key, lib in data["libraries"].items():
            if lib["type"] != "package":
                continue
            name, version = key.split("/")
            entry = found.setdefault(key, {"name": name, "version": version, "projects": set()})
            entry["projects"].add(project)
    result = []
    for key in sorted(found, key=str.lower):
        entry = found[key]
        folder = nuget_root() / entry["name"].lower() / entry["version"].lower()
        nuspec = folder / f"{entry['name'].lower()}.nuspec"
        if not nuspec.exists():
            errors.append(f"{nuspec} missing (run `dotnet restore Uix.slnx`)")
            continue
        text = nuspec.read_text(encoding="utf-8")
        lic = re.search(r'<license type="(\w+)"[^>]*>([^<]+)</license>', text)
        copyright_ = re.search(r"<copyright>([^<]*)</copyright>", text)
        project_url = re.search(r"<projectUrl>([^<]*)</projectUrl>", text)
        license_id = None
        copyright_text = (copyright_.group(1).strip() if copyright_ else "")
        if lic and lic.group(1) == "expression":
            license_id = lic.group(2).strip()
        elif lic and lic.group(1) == "file":
            license_text = (folder / lic.group(2)).read_text(encoding="utf-8", errors="replace")
            license_id = sniff_license(license_text)
            copyright_text = copyright_text or first_copyright(license_text)
        entry.update(license=license_id or "UNKNOWN", copyright=copyright_text, url=project_url.group(1) if project_url else "")
        if entry["license"] not in ALLOWED:
            errors.append(f"NuGet {key}: license {entry['license']} is not on the permissive allowlist")
        result.append(entry)
    return result, errors


def npm_packages(project: str) -> tuple[list[dict], list[dict], list[str]]:
    """(shipped runtime packages, dev-only packages, errors) of one npm project."""
    folder = ROOT / "src" / project
    lock = json.loads((folder / "package-lock.json").read_text(encoding="utf-8"))
    errors: list[str] = []
    shipped, dev = [], []
    for path, meta in lock["packages"].items():
        if not path:
            continue
        name = path.split("node_modules/")[-1]
        pkg_json = folder / path / "package.json"
        license_id = meta.get("license")
        copyright_text = ""
        url = ""
        if pkg_json.exists():
            pj = json.loads(pkg_json.read_text(encoding="utf-8"))
            license_id = license_id or (pj.get("license") if isinstance(pj.get("license"), str) else None)
            repo = pj.get("repository")
            url = (repo.get("url") if isinstance(repo, dict) else repo) or pj.get("homepage") or ""
            for candidate in ("LICENSE", "LICENSE.md", "LICENSE.txt", "license", "LICENCE"):
                lf = folder / path / candidate
                if lf.exists():
                    copyright_text = first_copyright(lf.read_text(encoding="utf-8", errors="replace"))
                    break
        elif not meta.get("dev") and not meta.get("optional"):
            errors.append(f"npm {project}: {name} not installed (run `npm ci` in src/{project})")
        url = re.sub(r"^git\+|\.git$", "", url)
        entry = {"name": name, "version": meta.get("version", "?"), "license": license_id or "UNKNOWN", "copyright": copyright_text, "url": url}
        if meta.get("dev") or meta.get("devOptional"):
            dev.append(entry)
            if not _all_allowed(entry["license"], DEV_ALLOWED):
                errors.append(f"npm {project} (dev): {name}@{entry['version']} has license {entry['license']}")
        else:
            shipped.append(entry)
            if not _all_allowed(entry["license"], ALLOWED):
                errors.append(f"npm {project}: {name}@{entry['version']} has license {entry['license']} (not permissive)")
    return sorted(shipped, key=lambda e: e["name"]), sorted(dev, key=lambda e: e["name"]), errors


def _all_allowed(expression: str, allowed: set[str]) -> bool:
    # "(MIT OR Apache-2.0)" is fine if one alternative is allowed; "A AND B" needs both.
    expr = expression.strip("()")
    if " OR " in expr:
        return any(_all_allowed(p, allowed) for p in expr.split(" OR "))
    return all(p.strip("() ") in allowed for p in expr.split(" AND "))


def python_errors() -> list[str]:
    data = tomllib.loads((ROOT / "python" / "pyproject.toml").read_text(encoding="utf-8"))
    deps = data["project"].get("dependencies", [])
    return [f"python/pyproject.toml declares runtime dependencies {deps} (the client must stay standard-library only)"] if deps else []


def render(nuget: list[dict], web: list[dict], web_dev: list[dict], ext: list[dict], ext_dev: list[dict]) -> str:
    def table(rows: list[dict], with_copyright: bool = True) -> list[str]:
        head = "| Package | Version | License | Copyright / Source |" if with_copyright else "| Package | Version | License |"
        out = [head, "|---|---|---|---|" if with_copyright else "|---|---|---|"]
        for r in rows:
            if with_copyright:
                src = "; ".join(x for x in (r["copyright"], r["url"]) if x)
                out.append(f"| {r['name']} | {r['version']} | {r['license']} | {src} |")
            else:
                out.append(f"| {r['name']} | {r['version']} | {r['license']} |")
        return out

    def summary(rows: list[dict]) -> str:
        counts: dict[str, int] = {}
        for r in rows:
            counts[r["license"]] = counts.get(r["license"], 0) + 1
        return ", ".join(f"{k} × {v}" for k, v in sorted(counts.items()))

    lines = [
        "# Third-party notices",
        "",
        "Uix is licensed under the MIT License (see `LICENSE`). The release artifacts contain the third-party components listed",
        "below. All of them are under permissive licenses (MIT, Apache-2.0, BSD); there is no copyleft component and no non-free",
        "SDK in any artifact. Generated by `python tools/third_party.py --write` from the lock files, the NuGet package metadata and",
        "the installed npm packages; `--check` (run in CI) fails if a license is not on the allowlist or this file is out of date.",
        "",
        "Not redistributed, provided by Windows or installed by the user: the .NET 10 Desktop Runtime (MIT, bundled only in a",
        "`-SelfContained` package), the Microsoft Edge WebView2 Runtime, UI Automation/MSAA (`UIAutomationCore.dll`, `oleacc.dll`),",
        "`ia2comproxy.dll`, `Windows.Media.Ocr`, the Java Access Bridge (`WindowsAccessBridge-64.dll`, part of the JDK/JRE) and SAP GUI",
        "Scripting. The IAccessible2 interfaces are declared from the public IA2 IDL (BSD-3-Clause, Linux Foundation).",
        "",
        "## .NET packages (`uix-<version>-win-x64.zip`)",
        "",
        f"Runtime dependencies of `uix.exe`, `Uix.Inspector.exe` and `Uix.NativeHost.exe` ({summary(nuget)}). Build-only:",
        "`Microsoft.Windows.CsWin32` (MIT, source generator, not shipped); test-only: `xunit.v3` (Apache-2.0).",
        "",
        *table(nuget),
        "",
        "## Inspector frontend (`wwwroot/` in `uix-<version>-win-x64.zip`)",
        "",
        f"Bundled into the Inspector's JavaScript by Vite ({summary(web)}).",
        "",
        *table(web),
        "",
        "## Browser extension (`uix-extension-<version>.zip`, `extension/`)",
        "",
        "The extension has no runtime dependencies: its bundle contains only Uix code (plus the bundler's own small helpers)."
        + (f" Unexpected runtime packages: {', '.join(e['name'] for e in ext)}." if ext else ""),
        "",
        "## Python client (`uix_client-*.whl`, `.tar.gz`)",
        "",
        "No runtime dependencies (Python standard library only). Build-only: `setuptools` (MIT); test-only: `pytest` (MIT).",
        "",
        "## Build and development tools (not shipped)",
        "",
        f"`src/inspector-web` dev dependencies: {summary(web_dev)}. `src/browser-extension` dev dependencies: {summary(ext_dev)}.",
        "Licenses other than MIT/Apache/BSD/ISC among them (e.g. `lightningcss` MPL-2.0, `caniuse-lite` CC-BY-4.0) belong to build",
        "tools only and never end up in an artifact.",
        "",
        "## License texts",
        "",
        "### MIT License",
        "",
        "```",
        "Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation",
        'files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy,',
        "modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the",
        "Software is furnished to do so, subject to the following conditions:",
        "",
        "The above copyright notice and this permission notice shall be included in all copies or substantial portions of the",
        "Software.",
        "",
        'THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE',
        "WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR",
        "COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,",
        "ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.",
        "```",
        "",
        "### Apache License 2.0",
        "",
        "Full text: <https://www.apache.org/licenses/LICENSE-2.0>. Applies to the packages marked Apache-2.0 above",
        "(`ModelContextProtocol.Core` ships no NOTICE file).",
        "",
        "### ISC License (lucide-react)",
        "",
        "```",
        "Permission to use, copy, modify, and/or distribute this software for any purpose with or without fee is hereby granted,",
        "provided that the above copyright notice and this permission notice appear in all copies.",
        "",
        'THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED',
        "WARRANTIES OF MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT, INDIRECT, OR",
        "CONSEQUENTIAL DAMAGES OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF",
        "CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.",
        "```",
        "",
        "### BSD 3-Clause License (Microsoft.Web.WebView2)",
        "",
        "```",
        "Copyright (C) Microsoft Corporation. All rights reserved.",
        "",
        "Redistribution and use in source and binary forms, with or without modification, are permitted provided that the",
        "following conditions are met:",
        "",
        "   * Redistributions of source code must retain the above copyright notice, this list of conditions and the following",
        "     disclaimer.",
        "   * Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following",
        "     disclaimer in the documentation and/or other materials provided with the distribution.",
        "   * The name of Microsoft Corporation, or the names of its contributors may not be used to endorse or promote products",
        "     derived from this software without specific prior written permission.",
        "",
        "THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS \"AS IS\" AND ANY EXPRESS OR IMPLIED WARRANTIES,",
        "INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE",
        "DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,",
        "EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF",
        "USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT,",
        "STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF",
        "ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.",
        "```",
        "",
    ]
    return "\n".join(lines)


def main() -> int:
    mode = sys.argv[1] if len(sys.argv) > 1 else "--check"
    if mode not in ("--check", "--write"):
        print(__doc__)
        return 2
    nuget, errors = nuget_packages()
    web, web_dev, e1 = npm_packages("inspector-web")
    ext, ext_dev, e2 = npm_packages("browser-extension")
    errors += e1 + e2 + python_errors()
    if ext:
        errors.append(f"browser-extension has runtime packages {[e['name'] for e in ext]} (expected none)")
    webview = [n for n in nuget if n["name"] == "Microsoft.Web.WebView2"]
    if webview and webview[0]["license"] != "BSD-3-Clause":
        errors.append("Microsoft.Web.WebView2: expected BSD-3-Clause (license text in THIRD-PARTY-NOTICES.md)")
    text = render(nuget, web, web_dev, ext, ext_dev)
    if errors:
        for e in errors:
            print(f"third-party: {e}")
        return 1
    if mode == "--write":
        NOTICES.write_text(text, encoding="utf-8", newline="\n")
        print(f"wrote {NOTICES.relative_to(ROOT)}: {len(nuget)} NuGet, {len(web)} npm runtime packages")
        return 0
    current = NOTICES.read_text(encoding="utf-8") if NOTICES.exists() else ""
    if current.replace("\r\n", "\n") != text:
        print("third-party: THIRD-PARTY-NOTICES.md is out of date (run: python tools/third_party.py --write)")
        return 1
    print(f"third-party: {len(nuget)} NuGet and {len(web)} npm runtime packages, all permissive; notices current")
    return 0


if __name__ == "__main__":
    sys.exit(main())
