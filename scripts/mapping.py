from argparse import ArgumentParser
from configparser import ConfigParser
from pathlib import Path


parser = ArgumentParser()
parser.add_argument("target", nargs="?", choices=("cs", "cpp", "both"), default="both")
target = parser.parse_args().target

shared = Path(__file__).resolve().parents[1] / "shared"

layout = ConfigParser(interpolation=None)
layout.optionxform = str

layout.read_string(
    (shared / "contracts/transport.layout")
    .read_text(encoding="utf-8-sig")
)

cs = [
    "namespace CoreX.Gateway.Transport;",
    "",
    "internal static class TransportLayout",
    "{"
]

cpp = [
    "#pragma once",
    "",
    "namespace corex::transport::layout",
    "{"
]

for section in layout.sections():
    cs.append(f"    internal static class {section}\n\t{{")
    cpp.append(f"    namespace {section}\n\t{{")

    for key, raw in layout[section].items():
        value = int(raw, 0)

        if not 0 <= value <= 0x7FFFFFFF:
            raise ValueError(f"Invalid constant {section}.{key}")

        cs.append(
            f"        internal const int {key} = {value};"
        )

        cpp.append(
            f"        inline constexpr int {key} = {{ {value} }};"
        )

    cs.append("    }")
    cpp.append("    }")

def write(name, lines):
    path = shared / "generated" / name
    path.parent.mkdir(exist_ok=True)

    content = "\n".join([
        "// Generated from transport.layout",
        *lines,
        "}",
        ""
    ])

    if not path.exists() or path.read_text(encoding="utf-8") != content:
        path.write_text(content, encoding="utf-8", newline="\n")


if target in ("cs", "both"):
    write("TransportLayout.g.cs", cs)

if target in ("cpp", "both"):
    write("transport-layout.hpp", cpp)