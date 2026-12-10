#!/usr/bin/env python3
"""List every type and its method names from an IL2CPP global-metadata.dat, metadata v24.2 to v31.

Campus is Unity 2020 (metadata v27.x [guess]); museum/tools/il2cpp-meta-dump.py reads v31 only. This one tries the
known struct layouts and keeps the one whose decoded names and ranges are all valid, so a wrong layout fails loudly
instead of printing garbage. No game binary, decompiler or network needed (the cloud cannot reach nuget for Cpp2IL).

    python3 -I campus/tools/il2cpp-names.py <TPC_Data/il2cpp_data/Metadata/global-metadata.dat> <out.tsv>

Output: one line per type, tab separated: assembly, full type name (nested as Outer/Inner), field count, method names.
NOT YET RUN on a real file: written from the IL2CPP struct definitions. If every layout is rejected, use Il2CppDumper or
Cpp2IL on the PC and report the metadata version printed here.
"""
import struct
import sys

SECTIONS = ["stringLiteral", "stringLiteralData", "string", "events", "properties", "methods",
            "paramDefVals", "fieldDefVals", "fieldParamDefData", "fieldMarshaled", "parameters",
            "fields", "genericParameters", "genericParamConstraints", "genericContainers",
            "nestedTypes", "interfaces", "vtableMethods", "interfaceOffsets", "typeDefinitions",
            "images", "assemblies"]


def typedef_layout(byref, rgctx):
    """Il2CppTypeDefinition: name, namespace, byval, [byref], declaring, parent, element, [rgctxStart, rgctxCount],
    genericContainer, flags, fieldStart, methodStart, eventStart, propertyStart, nestedTypesStart, interfacesStart,
    vtableStart, interfaceOffsetsStart, 8 x uint16 counts (method, property, field, event, nested, vtable, interfaces,
    interfaceOffsets), bitfield, token."""
    ints = ["name", "ns", "byval"] + (["byref"] if byref else []) + ["declaring", "parent", "element"] \
        + (["rgctxStart", "rgctxCount"] if rgctx else []) + ["genericContainer", "flags", "fieldStart", "methodStart",
        "eventStart", "propertyStart", "nestedStart", "interfacesStart", "vtableStart", "interfaceOffsetsStart"]
    shorts = ["methodCount", "propertyCount", "fieldCount", "eventCount", "nestedCount", "vtableCount",
              "interfacesCount", "interfaceOffsetsCount"]
    fmt = "<" + "i" * len(ints) + "H" * len(shorts) + "II"
    return dict(fmt=fmt, size=struct.calcsize(fmt), names=ints + shorts + ["bitfield", "token"],
                label="typedef%s%s" % ("+byref" if byref else "", "+rgctx" if rgctx else ""))


TYPEDEFS = [typedef_layout(False, False), typedef_layout(True, False), typedef_layout(True, True)]
# Il2CppMethodDefinition: name, declaringType, returnType, [returnParameterToken v31], parameterStart,
# genericContainer, token, flags, iflags, slot, parameterCount
METHOD_SIZES = [36, 32]
IMAGE_SIZE = 40   # name, assembly, typeStart, typeCount, exportedTypeStart, exportedTypeCount, entryPoint, token, caStart, caCount


def main(path, out):
    b = open(path, "rb").read()
    sanity, ver = struct.unpack_from("<Ii", b, 0)
    if sanity != 0xFAB11BAF:
        sys.exit("not IL2CPP metadata (bad magic %#x): encrypted, obfuscated or the wrong file" % sanity)
    print("metadata version %d" % ver, file=sys.stderr)
    H = {n: struct.unpack_from("<ii", b, 8 + 8 * i) for i, n in enumerate(SECTIONS)}
    so, ssz = H["string"]

    def s(i):
        if i < 0 or i >= ssz:
            raise ValueError("string index %d out of range" % i)
        e = b.index(b"\0", so + i)
        return b[so + i:e].decode("utf8")

    to, tsz = H["typeDefinitions"]
    io, isz = H["images"]
    mo, msz = H["methods"]
    if isz % IMAGE_SIZE:
        sys.exit("images section %d is not a multiple of %d: unknown layout" % (isz, IMAGE_SIZE))
    images = [struct.unpack_from("<iiiiiiiIii", b, io + i * IMAGE_SIZE) for i in range(isz // IMAGE_SIZE)]
    want_types = sum(f[3] for f in images)

    errors = []
    for L in (TYPEDEFS if ver >= 31 else TYPEDEFS[1:] + TYPEDEFS[:1]):
        if tsz % L["size"] or tsz // L["size"] != want_types:
            errors.append("%s: %d bytes per type does not give the %d types the images list" % (L["label"], L["size"], want_types))
            continue
        for msize in (METHOD_SIZES if ver >= 31 else METHOD_SIZES[::-1]):
            if msz % msize:
                continue
            try:
                types = []
                nmeth = msz // msize
                for t in range(want_types):
                    f = dict(zip(L["names"], struct.unpack_from(L["fmt"], b, to + t * L["size"])))
                    T = dict(name=s(f["name"]), ns=s(f["ns"]), fieldCount=f["fieldCount"], methodStart=f["methodStart"],
                             methodCount=f["methodCount"], nestedStart=f["nestedStart"], nestedCount=f["nestedCount"])
                    if not T["name"]:
                        raise ValueError("type %d has no name" % t)
                    if T["methodStart"] >= 0 and T["methodStart"] + T["methodCount"] > nmeth:
                        raise ValueError("type %d (%s) methods out of range" % (t, T["name"]))
                    types.append(T)
                meth = lambda m: s(struct.unpack_from("<i", b, mo + m * msize)[0])
                # spot check: every method of the first 200 types with methods decodes to a non-empty name
                checked = 0
                for T in types:
                    if T["methodStart"] >= 0 and T["methodCount"]:
                        for m in range(T["methodStart"], T["methodStart"] + T["methodCount"]):
                            if not meth(m):
                                raise ValueError("empty method name in %s" % T["name"])
                        checked += 1
                        if checked >= 200:
                            break
            except (ValueError, UnicodeDecodeError, struct.error) as ex:
                errors.append("%s, method %d bytes: %s" % (L["label"], msize, ex))
                continue
            write(out, b, H, images, types, meth)
            print("layout %s, method %d bytes: %d types, %d methods, %d images -> %s"
                  % (L["label"], msize, len(types), nmeth, len(images), out))
            return
    sys.exit("no known layout fits metadata v%d:\n  %s" % (ver, "\n  ".join(errors)))


def write(out, b, H, images, types, meth):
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

    so = H["string"][0]
    with open(out, "w", encoding="utf8") as o:
        for f in images:
            e = b.index(b"\0", so + f[0])
            image = b[so + f[0]:e].decode("utf8", "replace")
            for t in range(f[2], f[2] + f[3]):
                T = types[t]
                ms = [meth(m) for m in range(T["methodStart"], T["methodStart"] + T["methodCount"])] if T["methodStart"] >= 0 else []
                o.write("%s\t%s\t%d\t%s\n" % (image, full(t), T["fieldCount"], " ".join(ms)))


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
