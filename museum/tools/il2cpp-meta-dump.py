#!/usr/bin/env python3
"""List every type and its method names from an IL2CPP global-metadata.dat (metadata v31, Unity 6).

No game binary or decompiler needed: names come from the metadata alone. Method addresses and
signatures are not included (those need GameAssembly.dll and Cpp2IL / Il2CppDumper).

    python3 -I il2cpp-meta-dump.py <TPM_Data/il2cpp_data/Metadata/global-metadata.dat> <out.tsv>

Output: one line per type, tab separated: assembly, full type name (nested types as Outer/Inner),
field count, space-separated method names in declaration order.

Struct sizes are checked against the section sizes, so a format change fails loudly instead of
printing garbage. Written for Two Point Museum 12.1.249096 (metadata v31).
"""
import struct
import sys

TYPEDEF_SIZE = 88   # v31 Il2CppTypeDefinition
METHOD_SIZE = 36    # v31 Il2CppMethodDefinition
IMAGE_SIZE = 40     # v31 Il2CppImageDefinition

SECTIONS = ["stringLiteral", "stringLiteralData", "string", "events", "properties", "methods",
            "paramDefVals", "fieldDefVals", "fieldParamDefData", "fieldMarshaled", "parameters",
            "fields", "genericParameters", "genericParamConstraints", "genericContainers",
            "nestedTypes", "interfaces", "vtableMethods", "interfaceOffsets", "typeDefinitions",
            "images", "assemblies"]


def main(path, out):
    b = open(path, "rb").read()
    sanity, ver = struct.unpack_from("<Ii", b, 0)
    if sanity != 0xFAB11BAF:
        sys.exit("not IL2CPP metadata (bad magic %#x); encrypted or wrong file" % sanity)
    if ver != 31:
        print("warning: metadata version %d, written for 31" % ver, file=sys.stderr)
    H = {n: struct.unpack_from("<ii", b, 8 + 8 * i) for i, n in enumerate(SECTIONS)}
    for sec, size in (("typeDefinitions", TYPEDEF_SIZE), ("methods", METHOD_SIZE), ("images", IMAGE_SIZE)):
        if H[sec][1] % size:
            sys.exit("%s section size %d is not a multiple of %d: layout changed" % (sec, H[sec][1], size))

    so = H["string"][0]

    def s(i):
        e = b.index(b"\0", so + i)
        return b[so + i:e].decode("utf8", "replace")

    to, tsz = H["typeDefinitions"]
    types = []
    for t in range(tsz // TYPEDEF_SIZE):
        f = struct.unpack_from("<iiiiiiiIiiiiiiii8HII", b, to + t * TYPEDEF_SIZE)
        types.append(dict(name=s(f[0]), ns=s(f[1]), fieldCount=f[18], methodStart=f[9], methodCount=f[16],
                          nestedStart=f[12], nestedCount=f[20]))

    no = H["nestedTypes"][0]
    parent = {}
    for t, T in enumerate(types):
        for k in range(T["nestedCount"]):
            parent[struct.unpack_from("<i", b, no + 4 * (T["nestedStart"] + k))[0]] = t

    def full(t):
        T = types[t]
        if t in parent:
            return full(parent[t]) + "/" + T["name"]
        return T["ns"] + "." + T["name"] if T["ns"] else T["name"]

    mo = H["methods"][0]
    io, isz = H["images"]
    n = 0
    with open(out, "w", encoding="utf8") as o:
        for i in range(isz // IMAGE_SIZE):
            f = struct.unpack_from("<iiiiiiiIii", b, io + i * IMAGE_SIZE)
            image, start, count = s(f[0]), f[2], f[3]
            for t in range(start, start + count):
                T = types[t]
                ms = []
                if T["methodStart"] >= 0:
                    for m in range(T["methodStart"], T["methodStart"] + T["methodCount"]):
                        ms.append(s(struct.unpack_from("<i", b, mo + m * METHOD_SIZE)[0]))
                o.write("%s\t%s\t%d\t%s\n" % (image, full(t), T["fieldCount"], " ".join(ms)))
                n += 1
    print("metadata v%d: %d types, %d methods, %d images -> %s"
          % (ver, n, H["methods"][1] // METHOD_SIZE, isz // IMAGE_SIZE, out))


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
