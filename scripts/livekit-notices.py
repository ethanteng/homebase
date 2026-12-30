#!/usr/bin/env python3
"""Writes the licenses and notices of what the iPhone app makes calls with, for its Settings to show: LiveKit's library for
Swift, and the two frameworks it brings, which come ready built (docs/calls.md, The iPhone app).

What's in them isn't written down with them, so it's worked out from their source: LiveKitWebRTC's from WebRTC's own list of
what it's made of and where each part's license is (tools_webrtc/libs/generate_licenses.py), at the revisions it pins, and
RustLiveKitFFI's from its lockfile, as Cargo resolves it for an iPhone with the features LiveKit builds it with for Swift. A
part that turns out not to be in this build is listed all the same. A text that's the same word for word is given once.

  scripts/livekit-notices.py            write them again, after moving LiveKit in the Xcode project. Needs the network, git
                                        and cargo.
  scripts/livekit-notices.py --check    whether they're for the versions the Xcode project has
"""
import ast, base64, concurrent.futures, hashlib, json, os, pathlib, re, subprocess, sys, tempfile, urllib.request

ROOT = pathlib.Path(__file__).resolve().parent.parent
OUT = ROOT / "src/Uncloud.iOS/Uncloud/call-licenses.txt"
PINS = ROOT / "src/Uncloud.iOS/Uncloud.xcodeproj/project.xcworkspace/xcshareddata/swiftpm/Package.resolved"

# The branch LiveKitWebRTC 150.* is built from, as it was when these were written, and the Rust release LiveKit's
# rust-toolchain.toml asks for, which RustLiveKitFFI names inside.
WEBRTC = "02b23792db1a0b33902ef2a9fa6707c9b01e5966"
RUST = "1.97.1"
SPDX = "v3.29.0"

# WebRTC's parts that can be in a build for an iPhone. The others it lists are for Android, for building, for a Mac, or no
# longer there (base64).
PARTS = """webrtc abseil-cpp boringssl fiat compiler-rt crc32c dav1d jsoncpp libaom libc++ libc++abi libjpeg_turbo libsrtp
           libunwind libvpx libyuv llvm-libc opus pffft protobuf rnnoise zlib fft g711 g722 ooura
           spl_sqrt_floor""".split()

NAMED = re.compile(r"(?i)^(licen[cs]e|copying|notice|patents|copyright|unlicense)([._-][^/]*)?$")
CODE = re.compile(r"(?i)\.(rs|c|h|cc|cpp|s|py|sh|pl|pm|json|ya?ml|toml|html?|in|tmpl|go)$")
SKIP = {"tests", "test", "testdata", "benches", "examples", "fuzz", ".github", "target"}


def versions():
    pins = json.loads(PINS.read_text())["pins"]
    return {pin["identity"]: pin["state"]["version"] for pin in pins}


def heading(name, version):
    return f"{name} {version}"


def fetch(url):
    for left in (2, 1, 0):
        try:
            with urllib.request.urlopen(url, timeout=60) as answer:
                return answer.read()
        except OSError:
            if not left:
                sys.exit(f"Couldn't fetch {url}")


def raw(repository, revision, path):
    return fetch(f"https://raw.githubusercontent.com/{repository}/{revision}/{path}").decode("utf-8", "replace")


def webrtc():
    """Each part's name and license, from the repository and revision WebRTC pins it at."""
    script = raw("webrtc-sdk/webrtc", WEBRTC, "tools_webrtc/libs/generate_licenses.py")
    listed = ast.literal_eval(script.split("LIB_TO_LICENSES_DICT = ", 1)[1].split("\n}\n", 1)[0] + "\n}")
    deps = raw("webrtc-sdk/webrtc", WEBRTC, "DEPS")
    pinned = re.findall(r"'src/([^']+)':\s*(?:\{\s*'url':\s*)?'(https://[^'@]+)@([0-9a-f]{40})'", deps)
    # The longest first, so a part with a repository of its own isn't looked for in the one around it.
    pinned.sort(key=lambda pin: -len(pin[0]))

    def text(path):
        for at, repository, revision in pinned:
            if path.startswith(at + "/"):
                found = fetch(f"{repository}/+/{revision}/{path[len(at) + 1:]}?format=TEXT")
                return base64.b64decode(found).decode("utf-8", "replace")
        return raw("webrtc-sdk/webrtc", WEBRTC, path)

    wanted = [(part, path) for part in PARTS for path in listed[part]]
    with concurrent.futures.ThreadPoolExecutor(6) as pool:
        return [(f"WebRTC: {part}", body) for (part, _), body in zip(wanted, pool.map(lambda one: text(one[1]), wanted))]


def crates(work, version):
    """What Cargo resolves for an iPhone: each crate's name, version, declared license, authors and folder."""
    at = work / "rust-sdks"
    subprocess.run(["git", "clone", "-q", "--depth", "1", "-c", "advice.detachedHead=false", "--branch",
                    f"livekit-ffi/v{version}", "https://github.com/livekit/rust-sdks", at], check=True)
    if f'channel = "{RUST}"' not in (at / "rust-toolchain.toml").read_text():
        sys.exit(f"livekit-ffi {version} isn't built with Rust {RUST} any more; put the release it is built with in this script.")
    how = ["--locked", "--no-default-features", "--features",
           subprocess.run([sys.executable, "-I", at / ".github/scripts/ffi_features.py", "swift"], cwd=at, check=True, text=True,
                          stdout=subprocess.PIPE).stdout.split("--features", 1)[1].strip()]
    def cargo(*arguments):
        return subprocess.run(["cargo", *arguments], cwd=at / "livekit-ffi", check=True, text=True, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL).stdout
    tree = cargo("tree", *how, "--target", "aarch64-apple-ios", "-e", "normal,no-proc-macro", "--prefix", "none", "--format", "{p}")
    linked = {tuple(line.split()[:2]) for line in tree.splitlines() if line.strip()}
    packages = json.loads(cargo("metadata", *how, "--format-version", "1"))["packages"]
    found = [p for p in packages if (p["name"], "v" + p["version"]) in linked]
    if len(found) != len(linked):
        sys.exit("Cargo lists crates it doesn't describe.")
    return at, sorted(found, key=lambda p: (p["name"], p["version"]))


def files_in(folder):
    for at, folders, names in os.walk(folder):
        folders[:] = sorted(f for f in folders if f.lower() not in SKIP)
        for name in sorted(names):
            if NAMED.match(name) and not CODE.search(name):
                path = pathlib.Path(at, name)
                yield str(path.relative_to(folder)), path.read_text("utf-8", "replace")


def write():
    now = versions()
    swift, ffi, built = now["client-sdk-swift"], now["livekit-ffi-xcframework"], now["webrtc-xcframework"]
    given = [(f"LiveKit for Swift: {path}", raw("livekit/client-sdk-swift", swift, path))
             for path in ("LICENSE", "NOTICE", "Sources/CLiveKitProto/LICENSE-nanopb.txt")]
    given += webrtc()
    given += [(f"Rust {RUST}'s standard library: {name}", raw("rust-lang/rust", RUST, name))
              for name in ("LICENSE-APACHE", "LICENSE-MIT", "COPYRIGHT")]
    with tempfile.TemporaryDirectory() as work:
        at, linked = crates(pathlib.Path(work).resolve(), ffi)
        given.append(("LiveKit's Rust crates: LICENSE", (at / "LICENSE").read_text()))
        given.append(("LiveKit's Rust crates: NOTICE", (at / "NOTICE").read_text()))
        bare = []
        for crate in linked:
            folder = pathlib.Path(crate["manifest_path"]).parent
            own = at in folder.parents
            files = [] if own else list(files_in(folder))
            given += [(f"{crate['name']} {crate['version']}: {path}", body) for path, body in files]
            if not files and not own:
                if not crate["license"]:
                    sys.exit(f"{crate['name']} {crate['version']} has no license file and declares no license; look at it by hand.")
                bare.append(crate)
        names = [f"{crate['name']} {crate['version']}" for crate in linked]

    ids = sorted({i for crate in bare for i in re.split(r"[\s()/]+", crate["license"]) if i and i not in ("OR", "AND", "WITH")})
    given += [(f"{i}, its standard text", raw("spdx/license-list-data", SPDX, f"text/{i}.txt")) for i in ids]

    texts = {}
    for title, body in given:
        body = "\n".join(line.rstrip() for line in body.replace("\r\n", "\n").strip("\n").split("\n"))
        texts.setdefault(hashlib.sha256(" ".join(body.split()).encode()).hexdigest(), (body, []))[1].append(title)

    lines = ["Uncloud makes calls with LiveKit's library, which carries the work of others.", "",
             heading("LiveKit for Swift", swift), heading("LiveKitWebRTC", built), heading("RustLiveKitFFI", ffi), "",
             "In LiveKitWebRTC: " + ", ".join(PARTS) + ".", "",
             f"In RustLiveKitFFI: Rust {RUST}'s standard library, and " + ", ".join(names) + ".", "",
             "Each one's source is at https://crates.io/crates/ followed by its name and version, LiveKit's own at",
             "https://github.com/livekit/rust-sdks, and WebRTC's at https://github.com/webrtc-sdk/webrtc.", ""]
    if bare:
        lines += ["These carry no license file, so what they declare is given here and its standard text below:"]
        lines += [f"{c['name']} {c['version']}: {c['license']}" + (f"; {', '.join(c['authors'])}" if c["authors"] else "") for c in bare]
        lines += [""]
    for body, titles in texts.values():
        lines += ["=" * 40, *titles, "", body, ""]
    OUT.write_text("\n".join(lines))
    print(f"Wrote {OUT.relative_to(ROOT)}: {len(names)} crates, {len(PARTS)} parts of WebRTC, {len(texts)} texts")


def check():
    now = versions()
    said = OUT.read_text().split("=" * 40, 1)[0].splitlines()
    for name, pin in (("LiveKit for Swift", "client-sdk-swift"), ("LiveKitWebRTC", "webrtc-xcframework"), ("RustLiveKitFFI", "livekit-ffi-xcframework")):
        if heading(name, now[pin]) not in said:
            sys.exit(f"{OUT.relative_to(ROOT)} isn't for {heading(name, now[pin])}. Run scripts/livekit-notices.py to write it again.")
    print(f"{OUT.relative_to(ROOT)} is for the versions of LiveKit in the Xcode project")


check() if sys.argv[1:] == ["--check"] else write()
