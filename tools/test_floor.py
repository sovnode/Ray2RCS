"""Checks the automatic floor leveling on made-up rooms: is the right surface taken for the floor, and how level is it?

  python tools/test_floor.py [path/to/Ray2RCS.dll]      (needs numpy; default: bin/Ray2RCS.dll)
"""
import json
import os
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor

import numpy as np

DLL = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "..", "bin", "Ray2RCS.dll")
RANDOM = np.random.default_rng(1)


def sheet(count, x, y, z):
    """Points spread over a box; a side given as one number is flat."""
    return np.column_stack([RANDOM.uniform(*side, count) if isinstance(side, tuple) else np.full(count, float(side))
                            for side in (x, y, z)])


def room(ramp=0.0):
    """A 12 x 8 m room, 2.4 m high, with a dense table top. The ceiling holds the most points, as in many scans."""
    ground = sheet(150_000, (0, 12), (0, 8), 0)
    ground[:, 2] += ramp * np.maximum(0, ground[:, 0] - 6)
    return np.vstack([ground, sheet(400_000, (0, 12), (0, 8), 2.4), sheet(200_000, (2, 4), (2, 3), 0.9),
                      *(sheet(60_000, x, (0, 8), (0, 2.4)) for x in (0, 12)),
                      *(sheet(90_000, (0, 12), y, (0, 2.4)) for y in (0, 8))])


def steps():
    """A hall whose floor goes down in low steps: a plane leaning 0.95 degrees touches all of them."""
    return np.vstack([*(sheet(60_000, (3 * i, 3 * i + 3), (0, 8), -0.05 * i) for i in range(6)),
                      sheet(400_000, (0, 18), (0, 8), 3), *(sheet(60_000, x, (0, 8), (-0.25, 3)) for x in (0, 18)),
                      *(sheet(150_000, (0, 18), y, (-0.25, 3)) for y in (0, 8))])


def dock():
    """A yard with a smaller raised floor beside it, 1.2 m higher, under one roof."""
    return np.vstack([sheet(300_000, (0, 20), (0, 12), 0), sheet(120_000, (20, 28), (0, 12), 1.2),
                      sheet(400_000, (0, 28), (0, 12), 5), sheet(30_000, 20, (0, 12), (0, 1.2)),
                      *(sheet(150_000, (0, 28), y, (1.2, 5)) for y in (0, 12))])


def above(points, z):
    return points[points[:, 2] > z]


def walk(x0, x1, y, z):
    step = np.linspace(0, 1, 400)
    return np.column_stack([x0 + (x1 - x0) * step, y + np.sin(6 * step), z + 0.05 * np.sin(40 * step)])


def turn(lean):
    a, b = np.radians(lean)
    return (np.array([[1, 0, 0], [0, np.cos(a), -np.sin(a)], [0, np.sin(a), np.cos(a)]])
            @ np.array([[np.cos(b), 0, np.sin(b)], [0, 1, 0], [-np.sin(b), 0, np.cos(b)]]))


def write_ply(path, points):
    vertex = np.zeros(len(points), [("at", "<f8", 3), ("rgb", "u1", 3)])
    vertex["at"], vertex["rgb"] = points, 128
    with open(path, "wb") as fh:
        fh.write(("ply\nformat binary_little_endian 1.0\n" f"element vertex {len(points)}\n"
                  + "".join(f"property double {n}\n" for n in "xyz")
                  + "".join(f"property uchar {n}\n" for n in ("red", "green", "blue")) + "end_header\n").encode())
        vertex.tofile(fh)


def ray2rcs(*args):
    run = subprocess.run(["dotnet", DLL, *args], capture_output=True, text=True)
    if run.returncode:
        raise RuntimeError(run.stderr)
    return run


# name: points, lean in degrees, where the map starts, walked path or None, height of the right floor (None: no floor)
START = (1, 4, 1.5)
LIMITS = {"low steps": (0.35, 160)}  # degrees from level and mm from Z = 0; the others: 0.1 and 10
CASES = {
    "level": (room(), (0, 0), START, None, 0),
    "leans 2.5 degrees": (room(), (2.5, 0), START, None, 0),
    "leans both ways": (room(), (-1.5, 3), START, None, 0),
    "leans 7 degrees": (room(), (6, -4), START, None, 0),
    "with a ramp": (room(ramp=0.05), (2, 1), START, None, 0),
    "with a ramp and the walked path": (room(ramp=0.05), (2, 1), START, walk(1, 5.5, 4, 1.5), 0),
    "low steps": (steps(), (2, 1), START, None, -0.125),
    "far from zero": (room(), (2, -1), (-500_000, -4_000_000, -200), None, 0),
    "thin cloud": (room()[RANDOM.random(1_050_000) < 0.02], (2, 1), START, None, 0),
    "noisy cloud": (room() + RANDOM.normal(0, 0.02, (1_050_000, 3)), (2, 1), START, None, 0),
    "too noisy to tell": (room() + RANDOM.normal(0, 0.03, (1_050_000, 3)), (2, 1), START, None, None),
    "with garbage points": (np.vstack([np.full((50, 3), 1e30), room(), np.full((50, 3), -1e30)]), (2, 1), START, None, 0),
    "ceiling mirrored in a shiny floor": (np.vstack([room(), sheet(40_000, (0, 6), (0, 5), -2.4)]), (2, 1), START, None, 0),
    "dock, no path: the larger floor": (dock(), (1, 1), START, None, 0),
    "dock, walked on the raised floor": (dock(), (1, 1), (21, 6, 2.7), walk(21, 27, 6, 2.7), 1.2),
    "table and ceiling, no floor": (above(room(), 0.5), (0, 0), START, None, None),
    "ceiling and wall tops, no floor": (above(room(), 1.4), (2, 1), START, None, None),
}


def check(name, folder):
    points, lean, start, path, height = CASES[name]
    noise = np.random.default_rng(2).normal(0, 0.006, points.shape)
    rotation = turn(lean)
    shading = os.path.join(folder, "".join(c if c.isalnum() else "_" for c in name), "shading")
    os.makedirs(shading)
    cloud = os.path.join(shading, "color_normals_result.ply")
    write_ply(cloud, (points + noise - start) @ rotation.T)
    if path is not None:
        np.savetxt(os.path.join(shading, "trj.txt"), np.column_stack([np.arange(len(path)), (path - start) @ rotation.T]))

    # Look at the written file, not at what the analysis says about itself.
    out = os.path.join(folder, os.path.basename(os.path.dirname(shading)) + ".ply")
    run = ray2rcs(os.path.dirname(shading), "--out", out, "--units", "meters", "--no-normals", "--no-square",
                  "--origin", "raw", "--json")
    result = json.loads(run.stdout)
    if height is None:
        kept = np.allclose(result["rotation3x3"], np.eye(3)) and result["translation_output_units"] == [0, 0, 0]
        good = not result["floor_leveled"] and bool(result["floor_note"]) and "WARNING" in run.stderr and kept
        return good, "says no floor is clear" if good else f"leveled: {result['floor_leveled']}, kept: {kept}"
    with open(out, "rb") as fh:
        head = fh.read(4096)
    vertex = np.dtype([("at", "<f8", 3), ("rgb", "u1", 3)])
    written = np.fromfile(out, vertex, offset=head.index(b"end_header\n") + 11)["at"]
    real = np.abs(points[:, 0]) < 1e6
    middle = np.append(points[real, :2].mean(axis=0), height)
    a, b, _, z = np.linalg.lstsq(np.column_stack([points[real] - middle, np.ones(real.sum())]), written[real, 2], rcond=None)[0]
    degrees = np.degrees(np.arctan(np.hypot(a, b)))
    most_degrees, most_mm = LIMITS.get(name, (0.1, 10))
    return (result["floor_leveled"] and degrees < most_degrees and abs(1000 * z) < most_mm,
            f"{degrees:.3f} degrees from level, floor at Z = {1000 * z:+.1f} mm")


def main():
    failed = 0
    with tempfile.TemporaryDirectory() as folder, ThreadPoolExecutor(4) as pool:
        for name, (good, text) in zip(CASES, pool.map(lambda n: check(n, folder), CASES)):
            failed += not good
            print(f"{'ok    ' if good else 'FAILED'} {name}: {text}")
    print(f"{len(CASES) - failed} of {len(CASES)} passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
