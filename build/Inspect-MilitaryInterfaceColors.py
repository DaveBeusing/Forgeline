"""Checks the colours of docs/military-interface/tokens.json. Needs only the Python standard library.

Contrast follows WCAG 2.2. Colour blindness uses the full-severity matrices of
Machado, Oliveira and Fernandes (2009) in linear RGB; distances are CIE76 in Lab.
"""
import argparse
import itertools
import json
import pathlib
import sys

TOKENS = pathlib.Path(__file__).resolve().parent.parent / "docs/military-interface/tokens.json"
BODY_CONTRAST = 4.5
MARK_CONTRAST = 3.0
DISTINCT = 20.0
VISION = {
    "normal": ((1, 0, 0), (0, 1, 0), (0, 0, 1)),
    "protanopia": ((0.152286, 1.052583, -0.204868), (0.114503, 0.786281, 0.099216), (-0.003882, -0.048116, 1.051998)),
    "deuteranopia": ((0.367322, 0.860646, -0.227968), (0.280085, 0.672501, 0.047413), (-0.011820, 0.042940, 0.968881)),
    "tritanopia": ((1.255528, -0.076749, -0.178779), (-0.078411, 0.930809, 0.147602), (0.004733, 0.691367, 0.303900)),
    "greyscale": ((0.2126, 0.7152, 0.0722),) * 3,
}


def linear(color):
    if len(color) != 7 or color[0] != "#":
        raise ValueError(f"Expected #RRGGBB, got {color!r}.")
    values = [int(color[i:i + 2], 16) / 255 for i in (1, 3, 5)]
    return [v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4 for v in values]


def luminance(color):
    return sum(w * v for w, v in zip((0.2126, 0.7152, 0.0722), linear(color)))


def contrast(first, second):
    high, low = sorted((luminance(first), luminance(second)), reverse=True)
    return (high + 0.05) / (low + 0.05)


def lab(color, vision):
    rgb = linear(color)
    r, g, b = (min(1, max(0, sum(m * v for m, v in zip(row, rgb)))) for row in VISION[vision])
    xyz = ((0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047, 0.2126 * r + 0.7152 * g + 0.0722 * b,
           (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883)
    x, y, z = (v ** (1 / 3) if v > 0.008856 else 7.787 * v + 16 / 116 for v in xyz)
    return 116 * y - 16, 500 * (x - y), 200 * (y - z)


def distance(first, second, vision):
    return sum((a - b) ** 2 for a, b in zip(lab(first, vision), lab(second, vision))) ** 0.5


def inspect(tokens):
    """Returns (report lines, problems)."""
    colors, lines, problems = tokens["colors"], [], []

    def ratio(name, surface, minimum):
        value = contrast(colors[name], colors[surface])
        lines.append(f"{name:<14} on {surface:<12} {value:5.2f} : 1   (at least {minimum})")
        if value < minimum:
            problems.append(f"{name} on {surface} reaches only {value:.2f} : 1, needs {minimum}.")

    for surface in tokens["surfaces"]:
        for name in tokens["bodyText"]:
            ratio(name, surface, BODY_CONTRAST)
        for name in tokens["marks"]:
            ratio(name, surface, MARK_CONTRAST)
    for name in tokens["inverseText"]["on"]:
        ratio(tokens["inverseText"]["ink"], name, BODY_CONTRAST)

    for group, members in tokens["groups"].items():
        for key in ("shape", "code"):
            values = [member[key] for member in members.values() if key in member]
            if key == "shape" and len(values) != len(members):
                problems.append(f"Every member of {group} needs a shape.")
            if len(set(values)) != len(values):
                problems.append(f"Two members of {group} share the same {key}.")
        for (a, first), (b, second) in itertools.combinations(members.items(), 2):
            close = [vision for vision in VISION
                     if distance(colors[first["color"]], colors[second["color"]], vision) < DISTINCT]
            if "normal" in close:
                problems.append(f"{a} and {b} look alike even with normal colour vision.")
            lines.append(f"{group}: {a} / {b}: " + ("colour alone is enough" if not close else
                         "shape needed for " + ", ".join(close)))
    return lines, problems


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tokens", nargs="?", type=pathlib.Path, default=TOKENS)
    lines, problems = inspect(json.loads(parser.parse_args().tokens.read_text(encoding="utf-8")))
    print("\n".join(lines))
    for problem in problems:
        print("PROBLEM:", problem, file=sys.stderr)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
