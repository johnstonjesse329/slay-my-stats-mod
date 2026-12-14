"""Scan a folder that would ship in a Workshop upload against Mega Crit's mod rules 1-4 (https://megacrit.com/sts2-mod-rules/).

    python tools/package_scan.py <folder> [--manifest SlayMyStats.json]

Every file in the folder (recursively):
  .exe / .so / .dylib                       fail (rule 1: no native code)
  .dll that is not a managed assembly       fail (rule 1: no CLI header in the PE file means native code)
  managed .dll named in neither the mod's own name nor the manifest's extra_dlls     fail (rule 3: no unlisted DLLs)
  managed .dll whose metadata has P/Invoke imports (ImplMap rows, methods flagged PInvokeImpl)   fail (rule 1)
  managed .dll referencing System.Reflection.Emit, DynamicMethod, DynamicMethodDefinition, Microsoft.CodeAnalysis
      (rule 3: no runtime code generation), NativeLibrary (rule 1), AssemblyLoadContext or Assembly.Load*
      (rule 3), Process.Start (rule 2)       fail
  a file that cannot be read as what its extension says     fail (rule 4: unreadable)

The managed check is a small ECMA-335 metadata reader in pure Python (standard library only): PE headers, the CLI
header, the #~ table stream. Exit 1 on any hit.
"""
import json
import struct
import sys
from pathlib import Path

NATIVE_EXT = {".exe", ".so", ".dylib"}

# ECMA-335 II.22 table layouts. A column is a fixed size in bytes, "S" / "G" / "B" (#Strings, #GUID, #Blob heap index),
# ("T", n) a plain index into table n, or ("C", name) a coded index.
CODED = {
    "TypeDefOrRef": (2, [2, 1, 27]),
    "HasConstant": (2, [4, 8, 23]),
    "HasCustomAttribute": (5, [6, 4, 1, 2, 8, 9, 10, 0, 14, 23, 20, 17, 26, 27, 32, 35, 38, 39, 40, 42, 44, 43]),
    "HasFieldMarshal": (1, [4, 8]),
    "HasDeclSecurity": (2, [2, 6, 32]),
    "MemberRefParent": (3, [2, 1, 26, 6, 27]),
    "HasSemantics": (1, [20, 23]),
    "MethodDefOrRef": (1, [6, 10]),
    "MemberForwarded": (1, [4, 6]),
    "Implementation": (2, [38, 35, 39]),
    "CustomAttributeType": (3, [None, None, 6, 10, None]),
    "ResolutionScope": (2, [0, 26, 35, 1]),
    "TypeOrMethodDef": (1, [2, 6]),
}


def C(n):
    return ("C", n)


def T(n):
    return ("T", n)


TABLES = {
    0x00: [2, "S", "G", "G", "G"],
    0x01: [C("ResolutionScope"), "S", "S"],
    0x02: [4, "S", "S", C("TypeDefOrRef"), T(0x04), T(0x06)],
    0x03: [T(0x04)],
    0x04: [2, "S", "B"],
    0x05: [T(0x06)],
    0x06: [4, 2, 2, "S", "B", T(0x08)],
    0x07: [T(0x08)],
    0x08: [2, 2, "S"],
    0x09: [T(0x02), C("TypeDefOrRef")],
    0x0A: [C("MemberRefParent"), "S", "B"],
    0x0B: [2, C("HasConstant"), "B"],
    0x0C: [C("HasCustomAttribute"), C("CustomAttributeType"), "B"],
    0x0D: [C("HasFieldMarshal"), "B"],
    0x0E: [2, C("HasDeclSecurity"), "B"],
    0x0F: [2, 4, T(0x02)],
    0x10: [4, T(0x04)],
    0x11: ["B"],
    0x12: [T(0x02), T(0x14)],
    0x13: [T(0x14)],
    0x14: [2, "S", C("TypeDefOrRef")],
    0x15: [T(0x02), T(0x17)],
    0x16: [T(0x17)],
    0x17: [2, "S", "B"],
    0x18: [2, T(0x06), C("HasSemantics")],
    0x19: [T(0x02), C("MethodDefOrRef"), C("MethodDefOrRef")],
    0x1A: ["S"],
    0x1B: ["B"],
    0x1C: [2, C("MemberForwarded"), "S", T(0x1A)],
    0x1D: [4, T(0x04)],
    0x1E: [4, 4],
    0x1F: [4],
    0x20: [4, 2, 2, 2, 2, 4, "B", "S", "S"],
    0x21: [4],
    0x22: [4, 4, 4],
    0x23: [2, 2, 2, 2, 4, "B", "S", "S", "B"],
    0x24: [4, T(0x23)],
    0x25: [4, 4, 4, T(0x23)],
    0x26: [4, "S", "B"],
    0x27: [4, 4, "S", "S", C("Implementation")],
    0x28: [4, 4, "S", C("Implementation")],
    0x29: [T(0x02), T(0x02)],
    0x2A: [2, 2, C("TypeOrMethodDef"), "S"],
    0x2B: [C("MethodDefOrRef"), "B"],
    0x2C: [T(0x2A), C("TypeDefOrRef")],
}

# Type / member references that break a rule, by (namespace, type) or namespace prefix.
BAD_NAMESPACES = {
    "System.Reflection.Emit": "rule 3: runtime code generation (System.Reflection.Emit)",
    "Microsoft.CodeAnalysis": "rule 3: runtime code generation (Roslyn)",
}
BAD_TYPES = {
    ("System.Runtime.Loader", "AssemblyLoadContext"): "rule 3: loads DLLs at runtime (AssemblyLoadContext)",
    ("System.Runtime.InteropServices", "NativeLibrary"): "rule 1: NativeLibrary",
    ("System.Reflection", "DynamicMethod"): "rule 3: runtime code generation (DynamicMethod)",
    ("MonoMod.Utils", "DynamicMethodDefinition"): "rule 3: runtime code generation (DynamicMethodDefinition)",
    ("System.Diagnostics", "ProcessStartInfo"): "rule 2: starts programs (ProcessStartInfo)",
}
BAD_MEMBERS = {
    ("System.Diagnostics", "Process", "Start"): "rule 2: starts programs (Process.Start)",
    ("System.Reflection", "Assembly", "LoadFrom"): "rule 3: loads DLLs at runtime (Assembly.LoadFrom)",
    ("System.Reflection", "Assembly", "LoadFile"): "rule 3: loads DLLs at runtime (Assembly.LoadFile)",
    ("System.Reflection", "Assembly", "UnsafeLoadFrom"): "rule 3: loads DLLs at runtime (Assembly.UnsafeLoadFrom)",
    ("System.Reflection", "Assembly", "Load"): "rule 3: loads DLLs at runtime (Assembly.Load)",
    ("System", "AppDomain", "Load"): "rule 3: loads DLLs at runtime (AppDomain.Load)",
    ("System.Runtime.InteropServices", "Marshal", "GetDelegateForFunctionPointer"): "rule 1: native function pointer",
}


class NotManaged(Exception):
    pass


class Unreadable(Exception):
    pass


def managed_findings(data: bytes):
    """Rule hits in a managed assembly's metadata. Raises NotManaged for a PE file without a CLI header,
    Unreadable for anything that doesn't parse."""
    try:
        return _read(data)
    except (NotManaged, Unreadable):
        raise
    except (struct.error, IndexError, ValueError, KeyError) as e:
        raise Unreadable(f"metadata does not parse ({type(e).__name__}: {e})")


def _read(d: bytes):
    if d[:2] != b"MZ":
        raise Unreadable("not a PE file (no MZ header)")
    pe = struct.unpack_from("<I", d, 0x3C)[0]
    if d[pe:pe + 4] != b"PE\0\0":
        raise Unreadable("not a PE file (no PE signature)")
    nsec, = struct.unpack_from("<H", d, pe + 6)
    optsize, = struct.unpack_from("<H", d, pe + 20)
    opt = pe + 24
    magic, = struct.unpack_from("<H", d, opt)
    if magic == 0x10B:
        dirs = opt + 96
    elif magic == 0x20B:
        dirs = opt + 112
    else:
        raise Unreadable("unknown PE optional header")
    cli_rva, cli_size = struct.unpack_from("<II", d, dirs + 14 * 8)
    sections = []
    sec = opt + optsize
    for i in range(nsec):
        vsize, vaddr, rsize, rptr = struct.unpack_from("<IIII", d, sec + i * 40 + 8)
        sections.append((vaddr, max(vsize, rsize), rptr))

    def off(rva):
        for va, size, ptr in sections:
            if va <= rva < va + size:
                return rva - va + ptr
        raise Unreadable(f"RVA {rva:#x} is in no section")

    if cli_rva == 0 or cli_size == 0:
        raise NotManaged("PE file with no CLI header (native code)")
    cli = off(cli_rva)
    meta_rva, meta_size = struct.unpack_from("<II", d, cli + 8)
    meta = off(meta_rva)
    if d[meta:meta + 4] != b"BSJB":
        raise Unreadable("CLI metadata signature missing")
    vlen, = struct.unpack_from("<I", d, meta + 12)
    p = meta + 16 + vlen + 2
    nstreams, = struct.unpack_from("<H", d, p)
    p += 2
    streams = {}
    for _ in range(nstreams):
        so, ss = struct.unpack_from("<II", d, p)
        p += 8
        end = d.index(b"\0", p)
        name = d[p:end].decode("ascii")
        p = (end + 1 + 3) & ~3
        streams[name] = (meta + so, ss)
    if "#~" not in streams and "#-" not in streams:
        raise Unreadable("no #~ metadata table stream")
    tstart, _ = streams.get("#~") or streams["#-"]
    sstart, ssize = streams.get("#Strings", (0, 0))

    def string(i):
        a = sstart + i
        return d[a:d.index(b"\0", a)].decode("utf-8", "replace")

    heapsizes = d[tstart + 6]
    valid, = struct.unpack_from("<Q", d, tstart + 8)
    p = tstart + 24
    rows = {}
    for t in range(64):
        if valid >> t & 1:
            rows[t], = struct.unpack_from("<I", d, p)
            p += 4
    if any(t not in TABLES for t in rows):
        raise Unreadable("unknown metadata table present: " + ", ".join(hex(t) for t in rows if t not in TABLES))
    heap = {"S": 4 if heapsizes & 1 else 2, "G": 4 if heapsizes & 2 else 2, "B": 4 if heapsizes & 4 else 2}

    def coded_size(name):
        bits, tabs = CODED[name]
        biggest = max(rows.get(t, 0) for t in tabs if t is not None)
        return 4 if biggest >= 1 << (16 - bits) else 2

    def col_size(c):
        if isinstance(c, int):
            return c
        if isinstance(c, str):
            return heap[c]
        if c[0] == "T":
            return 4 if rows.get(c[1], 0) >= 1 << 16 else 2
        return coded_size(c[1])

    layouts = {t: [col_size(c) for c in TABLES[t]] for t in rows}
    base = {}
    for t in sorted(rows):
        base[t] = p
        p += rows[t] * sum(layouts[t])

    def row(t, r):  # r is 1-based
        a = base[t] + (r - 1) * sum(layouts[t])
        vals = []
        for sz in layouts[t]:
            vals.append(int.from_bytes(d[a:a + sz], "little"))
            a += sz
        return vals

    def coded(name, v):
        bits, tabs = CODED[name]
        return tabs[v & ((1 << bits) - 1)], v >> bits

    findings = []
    # P/Invoke: ImplMap rows and MethodDef.Flags with PInvokeImpl (0x2000), one line each, with a few names
    imports = [string(row(0x1C, r)[2]) for r in range(1, rows.get(0x1C, 0) + 1)]
    flagged = [string(row(0x06, r)[3]) for r in range(1, rows.get(0x06, 0) + 1) if row(0x06, r)[2] & 0x2000]
    for what, names in (("P/Invoke imports (ImplMap rows)", imports), ("methods flagged PInvokeImpl", flagged)):
        if names:
            e = ", ".join(sorted(set(names))[:3])
            findings.append(f"rule 1: {len(names)} {what}, e.g. {e}")
    # references
    typerefs = {}
    for r in range(1, rows.get(0x01, 0) + 1):
        _, name, ns = row(0x01, r)
        typerefs[r] = (string(ns), string(name))
        n, t = typerefs[r]
        for bad, why in BAD_NAMESPACES.items():
            if n == bad or n.startswith(bad + "."):
                findings.append(f"{why}: {n}.{t}")
        if (n, t) in BAD_TYPES:
            findings.append(f"{BAD_TYPES[(n, t)]}")
    for r in range(1, rows.get(0x0A, 0) + 1):
        cls, name, _ = row(0x0A, r)
        tab, idx = coded("MemberRefParent", cls)
        if tab == 1 and idx in typerefs:
            ns, t = typerefs[idx]
            key = (ns, t, string(name))
            if key in BAD_MEMBERS:
                findings.append(BAD_MEMBERS[key])
    # Type forwarders/other loads of AssemblyLoadContext.Load* are covered by the type reference above.
    return sorted(set(findings))


def scan_folder(folder: Path, manifest: Path | None = None):
    """Returns a list of (file, reason) hits for everything under the folder."""
    hits = []
    allowed = set()
    mod_dll = None
    if manifest and manifest.exists():
        m = json.loads(manifest.read_text(encoding="utf-8-sig"))
        mod_dll = (m.get("id") or "") + ".dll"
        allowed = {n.lower() for n in m.get("extra_dlls", [])}
        allowed.add(mod_dll.lower())
    for path in sorted(p for p in folder.rglob("*") if p.is_file()):
        rel = path.relative_to(folder).as_posix()
        ext = path.suffix.lower()
        if ext in NATIVE_EXT:
            hits.append((rel, f"rule 1: native {ext} file"))
        elif ext == ".dll":
            try:
                found = managed_findings(path.read_bytes())
            except NotManaged as e:
                hits.append((rel, f"rule 1: not a .NET assembly: {e}"))
                continue
            except Unreadable as e:
                hits.append((rel, f"rule 4: unreadable dll: {e}"))
                continue
            for f in found:
                hits.append((rel, f))
            if manifest and path.name.lower() not in allowed and not any(
                    a.lower() == rel.lower() for a in allowed):
                hits.append((rel, f"rule 3: dll is neither the mod's own ({mod_dll}) nor in the manifest's extra_dlls"))
        elif ext in (".gdextension", ".pck", ".bat", ".cmd", ".ps1", ".sh", ".vbs"):
            # GDExtension files (rule 1), and scripts / packs that start programs or load code (rules 2, 3).
            hits.append((rel, f"rules 1-3: {ext} file (GDExtension, script or pack) in the package"))
    return hits


def main(argv):
    args = [a for a in argv if not a.startswith("--")]
    manifest = None
    if "--manifest" in argv:
        manifest = Path(argv[argv.index("--manifest") + 1])
        args = [a for a in args if a != str(manifest)]
    if len(args) != 1:
        print(__doc__)
        return 2
    folder = Path(args[0])
    if manifest is None:
        manifest = next((m for m in (folder / "SlayMyStats.json", Path(__file__).resolve().parent.parent / "SlayMyStats.json")
                         if m.exists()), None)
    if not folder.is_dir():
        print(f"package scan: {folder} is not a folder")
        return 2
    hits = scan_folder(folder, manifest)
    for rel, why in hits:
        print(f"PACKAGE VIOLATION {rel}: {why}")
    print(f"package scan of {folder}: " + (f"FAILED ({len(hits)} hit(s))" if hits else "ok"))
    return 1 if hits else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
