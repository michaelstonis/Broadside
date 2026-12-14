#!/usr/bin/env python3
"""Profiles with DToB and BToD tags (ICC.1:2022 10.16 multiProcessElementsType) and their reference values by Little CMS.

Development only: the profiles it writes are committed in tests/Broadside.Fuzz/Seeds/icc-profile/ (the seeds of the icc-profile
fuzz target, which the tests and the benchmark also read), the values it prints are committed in
tests/Broadside.Rendering.Tests/Icc/IccMultiProcessReferences.cs, and neither this script nor Little CMS is a dependency of
anything that ships (ADR 0001).

The profiles (all version 4.4, built here from the helpers of tests/Corpus/generate.py):

  * mpe-rgb.icc: an input RGB profile, PCSXYZ, a media white that is not the PCS white, matrix/TRC tags (gamma 1.8, sRGB
    primaries) and DToB0 (bACS, curve set, CLUT, eACS), DToB1 (segmented curves with a sampled segment, the green and blue
    channels sharing one curve; matrix with offsets), DToB2 (the logarithmic and exponential formulas; matrix), DToB3 (curves and a
    matrix that give ICC-absolute values), BToD0 (matrix, CLUT, curves), BToD1 and BToD3 (matrix, curves);
  * mpe-cmyk.icc: an output CMYK profile, PCSLAB, with AToB1 and BToA1 (lutAToBType, lutBToAType) for one made-up press and
    DToB1 (curves, four-input CLUT of L*a*b* values, matrix) and BToD1 (matrix that normalizes L*a*b*, CLUT, curves) for another;
  * mpe-gray.icc: a display gray profile, PCSXYZ, with a gray TRC (gamma 2.2) and DToB1 (curve, 1 to 3 matrix).

Printed, with Little CMS doing every conversion (double precision, no optimisation, no black point compensation):

  * "srgb": device colors, media-relative colorimetric to Little CMS's built-in sRGB, 0..255 (through DToB1);
  * "pcs": the same colors to the profile's own PCS, media-relative colorimetric (through DToB1);
  * "tags": mpe-rgb.icc's DToB0, DToB2 and DToB3 evaluated directly with cmsReadTag and cmsPipelineEvalFloat. A whole-transform
    reference is not used for these: Little CMS forces black point compensation for version 4 profiles in the perceptual and
    saturation intents, and applies the media white point to DToB3 as it does to AToB1, which 6.2.3 says not to;
  * "btod": PCS values to device colors, media-relative colorimetric (through BToD1), and mpe-rgb.icc's BToD0 and BToD3
    evaluated directly.

Device CMYK in Little CMS's floating-point formats is 0..100; it is printed 0..1.

    python3 -I tools/IccReference/mpe_reference.py            # print the references
    python3 -I tools/IccReference/mpe_reference.py --write    # also write the profiles
"""

from __future__ import annotations

import ctypes
import importlib.util
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
SEEDS = os.path.join(ROOT, "tests", "Broadside.Fuzz", "Seeds", "icc-profile")

RELATIVE = 1
D50 = (0.9642, 1.0, 0.8249)
PAPER = (0.9, 0.93, 0.74)
WIDE = ((0.6097, 0.2053, 0.1492), (0.3111, 0.6257, 0.0632), (0.0195, 0.0609, 0.7446))
"""Rows X, Y, Z of a wider RGB than sRGB (the Adobe RGB (1998) primaries adapted to D50)."""

RGB_SAMPLES = [(0, 0, 0), (1, 1, 1), (1, 0, 0), (0, 1, 0), (0, 0, 1), (0.5, 0.5, 0.5), (0.25, 0.6, 0.9), (0.9, 0.35, 0.05),
               (0.02, 0.03, 0.01)]
CMYK_SAMPLES = [(0, 0, 0, 0), (1, 0, 0, 0), (0, 1, 0, 0), (0, 0, 1, 0), (0, 0, 0, 1), (0.2, 0.4, 0.6, 0.1), (0.5, 0.5, 0.5, 0.5),
                (0.85, 0.15, 0.6, 0.3)]
GRAY_SAMPLES = [(0,), (0.1,), (0.25,), (0.5,), (0.75,), (1,)]
LAB_SAMPLES = [(50, 0, 0), (75, 20, -30), (30, -40, 25), (90, 5, 60), (20, 10, 10)]
XYZ_SAMPLES = [(0.2, 0.2, 0.15), (0.5, 0.45, 0.3), (0.77, 0.8, 0.66), (0.1, 0.05, 0.4), (0.004, 0.004, 0.003)]


def load(name: str, path: str):
    sys.dont_write_bytecode = True  # leave no __pycache__ in tests/Corpus or here
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def f32(*values: float) -> bytes:
    return b"".join(struct.pack(">f", v) for v in values)


def pad(data: bytes) -> bytes:
    return data + b"\x00" * (-len(data) % 4)


def parf(function: int, *params: float) -> bytes:
    """Table 59: a formula segment; function 0 takes g a b c, 1 takes g a b c d, 2 takes a b c d e (Table 60)."""
    assert len(params) == (4, 5, 5)[function]
    return b"parf" + b"\x00" * 4 + struct.pack(">HH", function, 0) + f32(*params)


def samf(*entries: float) -> bytes:
    """Table 61: a sampled segment; the entries lie evenly up to the upper break-point, the first point is not stored."""
    return b"samf" + b"\x00" * 4 + struct.pack(">I", len(entries)) + f32(*entries)


def curf(breaks: list[float], segments: list[bytes]) -> bytes:
    """Table 58: a curve of n segments and n - 1 break-points."""
    assert len(breaks) == len(segments) - 1
    return b"curf" + b"\x00" * 4 + struct.pack(">HH", len(segments), 0) + f32(*breaks) + b"".join(segments)


def formula(function: int, *params: float) -> bytes:
    return curf([], [parf(function, *params)])


def cvst(curves: list[bytes]) -> bytes:
    """Table 57: a curve set; equal curves are stored once and share a position, as 10.16.2.2 permits."""
    body = b""
    positions = b""
    stored: dict[bytes, int] = {}
    for curve in curves:
        if curve not in stored:
            stored[curve] = 12 + 8 * len(curves) + len(body)
            body += pad(curve)
        positions += struct.pack(">II", stored[curve], len(curve))
    return b"cvst" + b"\x00" * 4 + struct.pack(">HH", len(curves), len(curves)) + positions + body


def matf(rows: list[tuple[float, ...]], offsets: tuple[float, ...]) -> bytes:
    """Table 62: a q x p matrix row by row, then q offsets (Equation 20)."""
    assert len(rows) == len(offsets)
    return (b"matf" + b"\x00" * 4 + struct.pack(">HH", len(rows[0]), len(rows))
            + b"".join(f32(*row) for row in rows) + f32(*offsets))


def clut(grids: list[int], outputs: int, function) -> bytes:
    """Table 63: a CLUT of float32Number values, the first input varying least rapidly."""
    values: list[float] = []

    def walk(prefix: list[float], depth: int) -> None:
        if depth == len(grids):
            result = function(*prefix)
            assert len(result) == outputs
            values.extend(result)
            return
        for i in range(grids[depth]):
            walk(prefix + [i / (grids[depth] - 1)], depth + 1)
    walk([], 0)
    return (b"clut" + b"\x00" * 4 + struct.pack(">HH", len(grids), outputs) + bytes(grids + [0] * (16 - len(grids)))
            + f32(*values))


def acs(signature: bytes, channels: int) -> bytes:
    """Tables 64 and 65: a pass-through element."""
    return signature + b"\x00" * 4 + struct.pack(">HH", channels, channels) + b"test"


def mpet(inputs: int, outputs: int, elements: list[bytes]) -> bytes:
    """Table 55: the elements in processing order, each on a 4-byte boundary."""
    offset = 16 + 8 * len(elements)
    positions = b""
    body = b""
    for element in elements:
        positions += struct.pack(">II", offset + len(body), len(element))
        body += pad(element)
    return b"mpet" + b"\x00" * 4 + struct.pack(">HHI", inputs, outputs, len(elements)) + positions + body


def invert(m):
    (a, b, c), (d, e, f), (g, h, i) = m
    det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g)
    return ((e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det), \
           ((f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det), \
           ((d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det)


def srgb_decode(v: float) -> float:
    return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4


def profiles(g) -> dict[str, bytes]:
    v44 = bytes([4, 0x40])
    srgb = g.ICC_SRGB_D50

    # DToB1: the sRGB curve as a linear formula up to 0.04045, eight samples up to 0.5, a power formula up to 1 and a line
    # above it; then the wide matrix with a little flare. BToD1 is its inverse.
    upper = [0.04045 + (0.5 - 0.04045) * j / 8 for j in range(1, 9)]
    decode = curf([0.04045, 0.5, 1.0], [
        parf(0, 1.0, 1 / 12.92, 0.0, 0.0),
        samf(*[srgb_decode(x) for x in upper]),
        parf(0, 2.4, 1 / 1.055, 0.055 / 1.055, 0.0),
        parf(0, 1.0, 1.0, 0.0, 0.0)])
    flare = (0.002, 0.002, 0.0015)
    encode = curf([0.0031308], [parf(0, 1.0, 12.92, 0.0, 0.0), parf(0, 1 / 2.4, 1.055 ** 2.4, 0.0, -0.055)])
    wide_inverse = invert(WIDE)
    back = tuple(-sum(row[c] * flare[c] for c in range(3)) for row in wide_inverse)

    # DToB3 and BToD3: gamma 2.2 and the wide matrix times the media white over the PCS white, so ICC-absolute values.
    scale = tuple(p / w for p, w in zip(PAPER, D50))
    absolute = [tuple(v * scale[r] for v in WIDE[r]) for r in range(3)]
    absolute_inverse = [tuple(wide_inverse[r][c] / scale[c] for c in range(3)) for r in range(3)]

    def perceptual(r: float, gr: float, b: float) -> tuple[float, float, float]:
        lifted = [0.04 + 0.96 * v for v in (r, gr, b)]
        return tuple(row[0] * lifted[0] + row[1] * lifted[1] + row[2] * lifted[2] for row in srgb)

    def to_device(x: float, y: float, z: float) -> tuple[float, float, float]:
        linear = [sum(wide_inverse[r][c] * (x, y, z)[c] * D50[c] for c in range(3)) for r in range(3)]
        return tuple(min(max(v, 0.0), 1.0) ** 0.9 for v in linear)

    rgb = g.icc_profile(b"scnr", b"RGB ", [
        (b"desc", g.icc_mluc("Broadside RGB multiProcessElements")),
        (b"cprt", g.icc_mluc("No copyright, use freely")),
        (b"wtpt", g.icc_xyz(*PAPER)),
        (b"rXYZ", g.icc_xyz(*(row[0] for row in srgb))),
        (b"gXYZ", g.icc_xyz(*(row[1] for row in srgb))),
        (b"bXYZ", g.icc_xyz(*(row[2] for row in srgb))),
        (b"rTRC", g.icc_gamma(1.8)),
        (b"gTRC", g.icc_gamma(1.8)),
        (b"bTRC", g.icc_gamma(1.8)),
        (b"D2B0", mpet(3, 3, [acs(b"bACS", 3), cvst([formula(0, 2.2, 1.0, 0.0, 0.0)] * 3), clut([5, 5, 5], 3, perceptual),
                              acs(b"eACS", 3)])),
        (b"D2B1", mpet(3, 3, [cvst([decode] * 3), matf(list(WIDE), flare)])),
        (b"D2B2", mpet(3, 3, [cvst([formula(2, 1.0, 2.0, 1.0, 0.0, -1.0), formula(1, 1.0, 1.0, 9.0, 1.0, 0.0),
                                    formula(0, 1.5, 1.0, 0.0, 0.0)]), matf(list(srgb), (0.0, 0.0, 0.0))])),
        (b"D2B3", mpet(3, 3, [cvst([formula(0, 2.2, 1.0, 0.0, 0.0)] * 3), matf(absolute, (0.0, 0.0, 0.0))])),
        (b"B2D0", mpet(3, 3, [matf([(1 / D50[0], 0, 0), (0, 1 / D50[1], 0), (0, 0, 1 / D50[2])], (0.0, 0.0, 0.0)),
                              clut([4, 4, 4], 3, to_device), cvst([formula(0, 1 / 0.9, 1.0, 0.0, 0.0)] * 3)])),
        (b"B2D1", mpet(3, 3, [matf(list(wide_inverse), back), cvst([encode] * 3)])),
        (b"B2D3", mpet(3, 3, [matf(absolute_inverse, (0.0, 0.0, 0.0)), cvst([formula(0, 1 / 2.2, 1.0, 0.0, 0.0)] * 3)])),
    ], v44)

    # The AToB1 and BToA1 press is lighter than the DToB1 and BToD1 press, so the tags give visibly different colors.
    def table(c: float, m: float, y: float, k: float):
        return g.icc_lab_v4(g.icc_ink(c, m, y, k, 0.98, 0.6))

    def elements(c: float, m: float, y: float, k: float):
        return g.icc_ink(c, m, y, k, 0.9, 0.85)

    def separation(l: float, a: float, b: float):
        return tuple(0.9 * v for v in g.icc_cmyk_from_lab((100 * l, 255 * a - 128, 255 * b - 128)))

    cmyk = g.icc_profile(b"prtr", b"CMYK", [
        (b"desc", g.icc_mluc("Broadside CMYK multiProcessElements")),
        (b"cprt", g.icc_mluc("No copyright, use freely")),
        (b"wtpt", g.icc_xyz(*(0.9 * w for w in D50))),
        (b"A2B1", g.icc_mab(b"mAB ", 4, 3, [g.ICC_IDENTITY] * 3, clut=g.icc_clut([3] * 4, 2, table), a=[g.ICC_IDENTITY] * 4)),
        (b"B2A1", g.icc_mab(b"mBA ", 3, 4, [g.ICC_IDENTITY] * 3,
                            clut=g.icc_clut([5] * 3, 2, lambda l, a, b: g.icc_cmyk_from_lab((100 * l, 255 * a - 128, 255 * b - 128))),
                            a=[g.ICC_IDENTITY] * 4)),
        (b"D2B1", mpet(4, 3, [cvst([formula(0, 1.1, 1.0, 0.0, 0.0)] * 4), clut([5] * 4, 3, elements),
                              matf([(1, 0, 0), (0, 1, 0), (0, 0, 1)], (0.25, 0.0, 0.0))])),
        (b"B2D1", mpet(3, 4, [matf([(1 / 100, 0, 0), (0, 1 / 255, 0), (0, 0, 1 / 255)], (0.0, 128 / 255, 128 / 255)),
                              clut([5] * 3, 4, separation), cvst([formula(0, 1.0, 1.0, 0.0, 0.0)] * 4)])),
    ], v44, pcs=b"Lab ")

    gray = g.icc_profile(b"mntr", b"GRAY", [
        (b"desc", g.icc_mluc("Broadside gray multiProcessElements")),
        (b"cprt", g.icc_mluc("No copyright, use freely")),
        (b"wtpt", g.icc_xyz(*D50)),
        (b"kTRC", g.icc_gamma(2.2)),
        (b"D2B1", mpet(1, 3, [cvst([formula(0, 1.6, 1.0, 0.0, 0.0)]), matf([(D50[0],), (D50[1],), (D50[2],)], (0.0, 0.0, 0.0))])),
    ], v44)
    return {"mpe-rgb.icc": rgb, "mpe-cmyk.icc": cmyk, "mpe-gray.icc": gray}


def floats(values) -> str:
    return ", ".join("%gf" % v for v in values)


def fixed(values) -> str:
    return ", ".join("%.4ff" % v for v in values)


def main() -> int:
    lut = load("lut_reference", os.path.join(HERE, "lut_reference.py"))
    reference = load("reference", os.path.join(HERE, "reference.py"))
    generator = load("generate", os.path.join(ROOT, "tests", "Corpus", "generate.py"))
    made = profiles(generator)
    if "--write" in sys.argv[1:]:
        os.makedirs(SEEDS, exist_ok=True)
        for name, data in made.items():
            with open(os.path.join(SEEDS, name), "wb") as handle:
                handle.write(data)

    lib = reference.little_cms()
    if lib is None:
        print("Little CMS not found (set LCMS2_LIBRARY)", file=sys.stderr)
        return 1
    lut.bind(lib)
    srgb = lib.cmsCreate_sRGBProfile()
    lab = lib.cmsCreateLab4Profile(None)
    xyz = lib.cmsCreateXYZProfile()
    print("// Little CMS %d" % lib.cmsGetEncodedCMMversion())
    handles = {}
    for name, data in made.items():
        handle = lib.cmsOpenProfileFromMem(data, len(data))
        if not handle:
            raise RuntimeError("Little CMS cannot open " + name)
        handles[name] = handle
    kinds = {"mpe-rgb.icc": ("rgb", RGB_SAMPLES), "mpe-cmyk.icc": ("cmyk", CMYK_SAMPLES), "mpe-gray.icc": ("gray", GRAY_SAMPLES)}

    print("// srgb")
    for name, (kind, samples) in kinds.items():
        scale = 100 if kind == "cmyk" else 1
        for sample in samples:
            rgb = lut.transform(lib, handles[name], lut.TYPE[kind], srgb, lut.TYPE_RGB_DBL, RELATIVE, [v * scale for v in sample], 3)
            print('{ "%s", [%s], [%s] },' % (name, floats(sample), ", ".join("%.3ff" % (255 * min(max(v, 0), 1)) for v in rgb)))

    print("// pcs")
    for name, (kind, samples) in kinds.items():
        scale = 100 if kind == "cmyk" else 1
        target, out_type = (lab, lut.TYPE_LAB_DBL) if kind == "cmyk" else (xyz, lut.TYPE_XYZ_DBL)
        for sample in samples:
            pcs = lut.transform(lib, handles[name], lut.TYPE[kind], target, out_type, RELATIVE, [v * scale for v in sample], 3)
            print('{ "%s", RenderingIntent.RelativeColorimetric, [%s], [%s] },' % (name, floats(sample), fixed(pcs)))

    def evaluate(tag: bytes, sample, outputs: int):
        pipeline = lib.cmsReadTag(handles["mpe-rgb.icc"], struct.unpack(">I", tag)[0])
        if not pipeline:
            raise RuntimeError("Little CMS cannot read " + tag.decode())
        data = (ctypes.c_float * len(sample))(*sample)
        out = (ctypes.c_float * outputs)()
        lib.cmsPipelineEvalFloat(data, out, pipeline)
        return list(out)

    print("// tags (mpe-rgb.icc D2B0, D2B2, D2B3)")
    for tag, label in ((b"D2B0", "Perceptual"), (b"D2B2", "Saturation"), (b"D2B3", "AbsoluteColorimetric")):
        for sample in RGB_SAMPLES:
            print('{ "mpe-rgb.icc", RenderingIntent.%s, [%s], [%s] },' % (label, floats(sample), fixed(evaluate(tag, sample, 3))))

    print("// btod")
    for sample in XYZ_SAMPLES:
        device = lut.transform(lib, xyz, lut.TYPE_XYZ_DBL, handles["mpe-rgb.icc"], lut.TYPE["rgb"], RELATIVE, list(sample), 3)
        print('{ "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [%s], [%s] },' % (floats(sample), fixed(min(max(v, 0), 1) for v in device)))
    for sample in LAB_SAMPLES:
        device = lut.transform(lib, lab, lut.TYPE_LAB_DBL, handles["mpe-cmyk.icc"], lut.TYPE["cmyk"], RELATIVE, list(sample), 4)
        print('{ "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [%s], [%s] },' % (floats(sample), fixed(min(max(v / 100, 0), 1) for v in device)))
    for tag, label in ((b"B2D0", "Perceptual"), (b"B2D3", "AbsoluteColorimetric")):
        for sample in XYZ_SAMPLES:
            device = evaluate(tag, sample, 3)
            print('{ "mpe-rgb.icc", RenderingIntent.%s, [%s], [%s] },' % (label, floats(sample), fixed(min(max(v, 0), 1) for v in device)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
