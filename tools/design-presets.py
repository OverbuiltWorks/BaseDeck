"""Works out the presets that come with BaseDeck, and prints them.

    python design-presets.py [folder for the downloaded measurements]

Each preset is two curves added together, then fitted to the base station's ten bands:

1. What this headset gets wrong, according to published measurements by oratory1990 (with noise cancelling on and off,
   averaged) against the Harman 2018 target, both as collected by the AutoEq project. The files are downloaded, not
   kept here. Laboratories agree about this headset between 400 Hz and 5 kHz, agree on the direction but not the amount
   at 125-250 Hz, and disagree by 10 dB below that and above 7 kHz; so the correction is used fully, by half, and not at
   all in those ranges.
2. The character of the preset: its purpose, from published knowledge about hearing (see the comments below).

The width of the base station's filters is not published. So the gains are chosen to fit well on average for a wide
(Q 1), a medium (1.414) and a narrow one (2), not perfectly for a guess.
Only the standard library is needed.
"""
import cmath, csv, math, os, sys, urllib.parse, urllib.request

BASE = "https://raw.githubusercontent.com/jaakkopasanen/AutoEq/7ae0f56d53074872b028649617a22bbb4232feb7/"
HEADSET = "measurements/oratory1990/data/over-ear/SteelSeries Arctis Nova Pro Wireless (Bluetooth, ANC %s).csv"
TARGET = "targets/Harman over-ear 2018.csv"
BANDS = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000]
GRID = [20 * 1000 ** (i / 90) for i in range(91)]
WEIGHT = [1 if 30 <= f <= 12500 else .2 for f in GRID]
FS = 48000


def load(folder, path):
    file = os.path.join(folder, os.path.basename(path))
    if not os.path.exists(file):
        with urllib.request.urlopen(BASE + urllib.parse.quote(path), timeout=30) as r, open(file, "wb") as out:
            out.write(r.read())
    with open(file, encoding="utf-8-sig", newline="") as f:
        rows = list(csv.DictReader(f))
    return [(float(r["frequency"]), float(r["raw"])) for r in rows]


def at(curve, f):
    """Level at a frequency, between the points of a curve on a logarithmic scale."""
    if f <= curve[0][0]: return curve[0][1]
    for (a, x), (b, y) in zip(curve, curve[1:]):
        if f <= b: return x + (y - x) * math.log(f / a) / math.log(b / a)
    return curve[-1][1]


def octave(curve, f):
    """Average over one octave: the bands are that wide and can't follow anything finer."""
    steps = [f * 2 ** (i / 24 - .5) for i in range(25)]
    return sum(at(curve, min(max(s, 20), 20000)) for s in steps) / len(steps)


def level_out(values):
    middle = [v for f, v in zip(GRID, values) if 200 <= f <= 6000]
    return [v - sum(middle) / len(middle) for v in values]


def trust(f):
    points = [(20, 0), (90, 0), (125, .5), (250, .5), (400, 1), (5000, 1), (7000, 0), (20000, 0)]
    return at(points, f)


def band_db(centre, gain, q, f):
    a = 10 ** (gain / 40); w = 2 * math.pi * centre / FS; al = math.sin(w) / (2 * q); c = math.cos(w)
    z = cmath.exp(-2j * math.pi * f / FS)
    return 20 * math.log10(abs(((1 + al * a) - 2 * c * z + (1 - al * a) * z * z) / ((1 + al / a) - 2 * c * z + (1 - al / a) * z * z)))


_cache = {}
def response(gains, q=1.414):
    total = [0.0] * len(GRID)
    for i, g in enumerate(gains):
        if not g: continue
        key = (i, g, q)
        if key not in _cache: _cache[key] = [band_db(BANDS[i], g, q, f) for f in GRID]
        total = [t + x for t, x in zip(total, _cache[key])]
    return total


def cost(gains, wanted, q=None, penalty=.004):
    """Mean square difference in shape (level doesn't count), with a small price on every gain."""
    if q is None:
        each = [cost(gains, wanted, x, penalty) for x in (1, 1.414, 2)]
        return sum(c for c, _ in each) / 3, sum(e for _, e in each) / 3
    r = response(gains, q)
    offset = sum(w * (d - x) for w, d, x in zip(WEIGHT, wanted, r)) / sum(WEIGHT)
    square = sum(w * (x + offset - d) ** 2 for w, d, x in zip(WEIGHT, wanted, r)) / sum(WEIGHT)
    return square + penalty * sum(g * g for g in gains), math.sqrt(square)


def fit(wanted, highest=4.0):
    limits = [(-8, min(highest, 3) if i in (7, 9) else highest) for i in range(10)]
    gains = [0.0] * 10
    best = cost(gains, wanted)
    for step in (2.0, 1.0, .5):
        moved = True
        while moved:
            moved = False
            tries = []
            for i in range(10):
                for d in (-step, step):
                    tries.append(gains[:i] + [gains[i] + d] + gains[i + 1:])
                    if i < 9: tries.append(gains[:i] + [gains[i] + d, gains[i + 1] - d] + gains[i + 2:])
            for t in tries:
                if any(not lo <= g <= hi for g, (lo, hi) in zip(t, limits)): continue
                c = cost(t, wanted)
                if c[0] < best[0] - 1e-9: gains, best, moved = t, c, True
    return gains


# How much of the correction, then the character at the ten bands (dB).
#  Clear voices: speech is understood mostly from 1-4 kHz (ANSI S3.5: 72 % of the weight), hardly from below 200 Hz.
#  Footsteps: no measurements of steps in games are published; real ones are broadband. So: less rumble that covers them,
#    nothing taken from 250-500 Hz, a little more at 2-4 kHz where hearing is most sensitive.
#  Quiet listening: the ear's loss for 10 dB less volume (ISO 226), four fifths of it.
#  Soft treble: this headset has a narrow peak near 8 kHz in every published measurement.
#                                       32    64   125   250   500    1k    2k    4k    8k   16k
PRESETS = {
    "Balanced":        (1.0, [        0,    0,    0,    0,    0,    0,    0,    0,    0,    0]),
    "Warm":            (0.7, [      1.5,    2,    2,    1,    0,    0, -0.5,   -2, -2.5, -1.5]),
    "Deep bass":       (1.0, [        5,    4,  1.5,    0,    0,    0,    0,    0,    0,    0]),
    "Less boom":       (1.0, [       -1,   -2,   -3, -1.5,    0,    0,    0,    0,    0,    0]),
    "Clear voices":    (1.0, [       -6,   -5,   -3,   -1,    0,  0.5,    2,    2, -0.5,   -1]),
    "Footsteps":       (1.0, [       -6,   -5,   -3,    0,  0.5,    0,    2,  2.5,    0,   -1]),
    "Film":            (1.0, [        3,  2.5,    0,   -1, -0.5,    0,  1.5,    1,    0,    0]),
    "Airy":            (1.0, [       -1,   -1,   -1,   -1, -0.5,    0,    0,  0.5,    1,    3]),
    "Soft treble":     (1.0, [        0,    0,    0,    0,    0,    0,    0,   -1,   -4,   -2]),
    "Quiet listening": (0.7, [      3.8,    3,  2.2,  1.2,  0.5,    0, -0.3, -0.3,    0,    1]),
}

if __name__ == "__main__":
    folder = sys.argv[1] if len(sys.argv) > 1 else "measurements"
    os.makedirs(folder, exist_ok=True)
    target = load(folder, TARGET)
    wrong = [0.0] * len(GRID)
    errors = {}
    for mode in ("on", "off"):
        curve = load(folder, HEADSET % mode)
        errors[mode] = level_out([octave(curve, f) - octave(target, f) for f in GRID])
        wrong = [w + e / 2 for w, e in zip(wrong, errors[mode])]
    correction = [-w * trust(f) for w, f in zip(wrong, GRID)]
    print("correction at the bands:", " ".join("%+.1f" % at(list(zip(GRID, correction)), f) for f in BANDS))
    for name, (share, character) in PRESETS.items():
        shape = list(zip(BANDS, character))
        wanted = [share * c + at(shape, f) for c, f in zip(correction, GRID)]
        gains = fit(wanted)
        print("%-16s %s   boost %+.1f  error %.2f (Q 1: %.2f, 1.414: %.2f, 2: %.2f)" % (name, ", ".join("%4.1f" % g for g in gains), max(response(gains)),
              cost(gains, wanted)[1], cost(gains, wanted, 1)[1], cost(gains, wanted, 1.414)[1], cost(gains, wanted, 2)[1]))
    balanced = fit(correction)
    for mode, e in errors.items():
        print("difference to the target, noise cancelling %s: %.2f dB without EQ, %.2f dB with Balanced" % (mode, cost([0] * 10, [-x for x in e])[1], cost(balanced, [-x for x in e])[1]))
