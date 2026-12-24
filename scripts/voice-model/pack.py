"""Makes the files of a voice-model release from the three archives sherpa-onnx publishes.

    python scripts/voice-model/pack.py <folder with the archives> <folder for the result>

The archives have to be exactly the ones named here; nightly builds get replaced
at their source, and another build could have other functions behind the same
names. The result is the same to the byte wherever this runs, so the sums it is
checked against are the ones kritzel already knows (SpeechModels.cs and
Kritzel.App.csproj).
"""
import hashlib
import io
import sys
import tarfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).parents[2]
MODEL = "nemotron-3-diarization.int8.onnx"
LIBRARIES = ["onnxruntime.dll", "sherpa-onnx-c-api.dll"]
LICENCES = ["ONNX Runtime.txt", "sherpa-onnx.txt"]

ARCHIVES = {
    "voices-model.tar.bz2": "cbc655c4bead88b20d4b229b84db6084631a1699170d3c8c5ea38bfa3e5ccf53",
    "win-arm64.tar.bz2": "af558d2f2d4f8b2f831bcbda1fbf638cd9a73f438e59fd6e8f6f570bd83b7f45",
    "win-x64.tar.bz2": "f22df3b97cbee63ae8bda3eb178f6f9e3b37be19b158c74b026997411cffb3d5",
}
RESULTS = {
    MODEL: "f8080df07a3d4f9410cca87d2af09f07d0d71eb293665a7913ae13a262af3040",
    "voices-win-arm64.zip": "a4fe1ba6b6ec82f21f42b59aef922aff6a07918854651ac9dacfdd537d49a76d",
    "voices-win-x64.zip": "5e416df6b79c751fb108276833392b83158f5b2bf3f4403edd43d81c485faec1",
}


def check(name, data, expected):
    found = hashlib.sha256(data).hexdigest()
    if found != expected:
        sys.exit(f"{name} is not the expected file: {found} instead of {expected}")


def text(name):
    # Whatever line ends Git gave the file on this computer.
    return (ROOT / "Licenses" / name).read_bytes().replace(b"\r\n", b"\n")


def packed(archive, names):
    found = {}
    with tarfile.open(fileobj=io.BytesIO(archive)) as tar:
        for member in tar:
            path = member.name.split("/")
            # The nightly has everything twice, in bin and in lib.
            if member.isfile() and path[-1] in names and "bin" not in path:
                found[path[-1]] = tar.extractfile(member).read()
    if sorted(found) != sorted(names):
        sys.exit(f"Missing in the archive: {set(names) - set(found)}")
    return found


def library_zip(files):
    result = io.BytesIO()
    with zipfile.ZipFile(result, "w", zipfile.ZIP_STORED) as target:
        for name in sorted(files):
            # Not compressed and without a date, or the bytes would depend on the computer.
            entry = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            entry.create_system = 0
            target.writestr(entry, files[name])
    return result.getvalue()


def main(source, target):
    archives = {}
    for name, expected in ARCHIVES.items():
        archives[name] = (source / name).read_bytes()
        check(name, archives[name], expected)
    results = packed(archives["voices-model.tar.bz2"], [MODEL])
    for runtime in "win-arm64", "win-x64":
        files = packed(archives[f"{runtime}.tar.bz2"], LIBRARIES) | {name: text(name) for name in LICENCES}
        results[f"voices-{runtime}.zip"] = library_zip(files)
    target.mkdir(parents=True, exist_ok=True)
    for name, data in results.items():
        check(name, data, RESULTS[name])
        (target / name).write_bytes(data)
        print(f"{name} {len(data)} {RESULTS[name]}")


main(Path(sys.argv[1]), Path(sys.argv[2]))
