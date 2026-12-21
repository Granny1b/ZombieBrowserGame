"""Builds the game's finished sound set from raw sound packs (offline, reproducible).

    python build_sounds.py <sfx_packs_folder> <output_folder>
                           [--voices <folder>] [--previews <folder>] [--only <id prefix>]

<sfx_packs_folder>  holds the packs: Survival Sound Kit, Gore Sounds Pro, Monsters Sounds Pro (and
                    Ui & Item Sounds, Impacts & Sweeps, which no recipe uses yet). It is only read.
<output_folder>     gets <id>_01.wav ... (mono, 44.1 kHz, 16 bit) and manifest.json. Must not be in git.
--voices            the CC0 based infected voices; default: ../Infected next to the packs folder.
--previews          also writes reels to listen to, and reports on a simulated full auto burst.
--only              rebuilds the ids that start with this, and keeps the rest.

Needs numpy and scipy. A sound is a recipe: slices of recordings, each brought to peak 1 and given a gain
in dB, laid on a timeline, shaped, then mastered to the loudness its family has in the mix. The noise comes
from fixed seeds, so the same packs give the same files.
"""
import argparse
import json
import os
import warnings
import wave
import zlib

import numpy as np
from scipy import ndimage, signal
from scipy.io import wavfile

SR = 44100
PACKS = {"surv": "Survival Sound Kit", "ui": "Ui & Item", "imp": "Impacts & Sweeps", "gore": "Gore Sounds", "mon": "Monsters Sounds"}


# ---------------------------------------------------------------------------------------------- sources

class Library:
    """Finds recordings by 'pack/name' (no case, no extension) and remembers which ones a sound used."""

    def __init__(self, packs, voices):
        self.paths, self.cache, self.used = {}, {}, set()
        for folder in sorted(os.listdir(packs)):
            key = next((k for k, v in PACKS.items() if folder.startswith(v)), None)
            if key:
                self._index(key, os.path.join(packs, folder))
        self._index("inf", voices)

    def _index(self, key, root):
        for folder, _, files in sorted(os.walk(root)):
            for name in sorted(files):
                if name.lower().endswith(".wav"):
                    self.paths[f"{key}/{name[:-4].strip().lower()}"] = os.path.join(folder, name)

    def get(self, name):
        self.used.add(name)
        if name not in self.cache:
            self.cache[name] = read_wav(self.paths[name])
        return self.cache[name]


def read_wav(path):
    with warnings.catch_warnings():
        warnings.simplefilter("ignore", wavfile.WavFileWarning)  # tags the reader does not know
        rate, x = wavfile.read(path)
    scale = {np.dtype(np.int16): 2.0 ** 15, np.dtype(np.int32): 2.0 ** 31}.get(x.dtype, 1.0)
    x = (x.astype(np.float64) - 128) / 128 if x.dtype == np.uint8 else x / scale
    x = x.mean(axis=1) if x.ndim > 1 else x
    return x if rate == SR else signal.resample_poly(x, SR // np.gcd(rate, SR), rate // np.gcd(rate, SR))


LIB = None


# ---------------------------------------------------------------------------------------------- tools

def db(v):
    return 10 ** (v / 20)


def secs(t):
    return int(round(t * SR))


def rng(name):
    return np.random.default_rng(zlib.crc32(name.encode()))


def hp(x, f, order=2):
    return signal.sosfilt(signal.butter(order, f, "high", fs=SR, output="sos"), x)


def lp(x, f, order=2):
    return signal.sosfilt(signal.butter(order, min(f, 21000), "low", fs=SR, output="sos"), x)


def bp(x, a, b, order=2):
    return lp(hp(x, a, order), b, order)


def eq(x, f, gain, q=1.0, kind="peak"):
    """RBJ cookbook filter: peak, low shelf or high shelf."""
    a, w = 10 ** (gain / 40), 2 * np.pi * f / SR
    c, al = np.cos(w), np.sin(w) / (2 * q)
    if kind == "peak":
        num, den = [1 + al * a, -2 * c, 1 - al * a], [1 + al / a, -2 * c, 1 - al / a]
    else:
        s, r = (1 if kind == "low" else -1), 2 * np.sqrt(a) * al
        num = [a * (a + 1 - s * (a - 1) * c + r), s * 2 * a * (a - 1 - s * (a + 1) * c), a * (a + 1 - s * (a - 1) * c - r)]
        den = [a + 1 + s * (a - 1) * c + r, -s * 2 * (a - 1 + s * (a + 1) * c), a + 1 + s * (a - 1) * c - r]
    return signal.lfilter(np.array(num) / den[0], np.array(den) / den[0], x)


def pitch(x, semitones):
    """Tape speed: pitch, size and length together."""
    if not semitones or len(x) < 8:
        return x
    pad = np.concatenate([x, np.zeros(1024)])
    y = signal.resample(pad, int(round(len(pad) / 2 ** (semitones / 12))))
    return y[: int(round(len(x) / 2 ** (semitones / 12)))]


def glide(x, points):
    """Tape speed that moves: points are (share of the sound 0..1, semitones)."""
    place, semis = zip(*points)
    clock = np.cumsum(2 ** (-np.interp(np.linspace(0, 1, len(x)), place, semis) / 12))  # when each source sample is played
    source = np.arange(len(x))
    return np.interp(np.interp(np.arange(0, clock[-1] - 1), clock, source), source, x)


def fade(x, start=0.0005, end=0.01):
    x = x.copy()
    a, b = min(secs(start), len(x)), min(secs(end), len(x))
    if a:
        x[:a] *= np.linspace(0, 1, a)
    if b:
        x[-b:] *= 0.5 + 0.5 * np.cos(np.linspace(0, np.pi, b))
    return x


def shape(x, points):
    """Gain over time: points are (seconds, dB); straight lines in dB between them."""
    t, g = zip(*points)
    return x * db(np.interp(np.arange(len(x)) / SR, t, g))


def unit(x):
    return x / (np.abs(x).max() + 1e-12)


def even(x):
    """Voices: the same loudness rather than the same peak."""
    return 0.2 * x / (np.sqrt(ndimage.uniform_filter1d(x * x, min(len(x), secs(0.1))).max()) + 1e-12)


def onset(x, level=-20.0):
    return int(np.argmax(np.abs(x) > db(level) * np.abs(x).max()))


def lay(name, a=None, b=None, semi=0, gain=0, low=None, high=None, out=0.012, env=None, start=-20.0, voice=False):
    """One layer: seconds a..b of a recording, from its attack, brought to level 1 and then given a gain in dB."""
    x = LIB.get(name)[secs(a or 0): secs(b) if b else None]
    x = pitch(x, semi)
    if low:
        x = hp(x, low)
    if high:
        x = lp(x, high)
    x = x[max(0, onset(x, start) - 20):]
    if env:
        x = shape(x, env)[: secs(env[-1][0])]
    return fade(even(x) if voice else unit(x), 0.003 if voice else 0.0003, out) * db(gain)


def mix(*parts):
    """Parts are layers, or (seconds, layer). A layer can be a (seconds, layer) itself: the times add up."""
    flat = []
    for p in parts:
        t = 0.0
        while isinstance(p, tuple):
            t, p = t + p[0], p[1]
        flat.append((0.0, fade(p[-secs(t):], 0.001, 0)) if t < 0 else (t, p))
    parts = flat
    out = np.zeros(max(secs(t) + len(x) for t, x in parts))
    for t, x in parts:
        out[secs(t): secs(t) + len(x)] += x
    return out


def peak_at(t, x):
    """Places a whoosh so that its loudest moment is at t."""
    off = secs(t) - int(np.argmax(ndimage.uniform_filter1d(np.abs(x), secs(0.03))))
    return (off / SR, x) if off >= 0 else (0.0, fade(x[-off:], 0.01, 0.01))


def envelope(x, attack, release, hop=16):
    """Peak follower in blocks."""
    n = len(x) // hop + 1
    e = np.abs(np.pad(x, (0, n * hop - len(x)))).reshape(n, hop).max(axis=1)
    up, down = np.exp(-hop / SR / attack), np.exp(-hop / SR / release)
    out, level = np.empty(n), 0.0
    for i, v in enumerate(e):
        k = up if v > level else down
        level = out[i] = k * level + (1 - k) * v
    return np.interp(np.arange(len(x)), np.arange(n) * hop + hop / 2, out) + 1e-9


def compress(x, threshold, ratio, attack=0.003, release=0.08):
    over = 20 * np.log10(envelope(x, attack, release)) - threshold
    return x * db(-np.maximum(over, 0) * (1 - 1 / ratio))


def transient(x, amount, release=0.03):
    """Lifts what rises faster than a slow follower can: more stick, same body."""
    rise = 20 * np.log10(envelope(x, 0.0004, release) / envelope(x, 0.012, release))
    return x * db(np.clip(rise, 0, 12) / 12 * amount)


def clip(x, drive=0.0, knee=0.45):
    """Soft clip to +-1, four times oversampled: density, and harmonics that small speakers can play."""
    y = signal.resample_poly(np.concatenate([x, np.zeros(64)]) * db(drive), 4, 1)
    a = np.abs(y)
    y = np.sign(y) * np.where(a < knee, a, knee + (1 - knee) * np.tanh((a - knee) / (1 - knee)))
    return signal.resample_poly(y, 1, 4)[: len(x)]


def limit(x, ceiling):
    need = np.minimum(1.0, ceiling / (np.abs(x) + 1e-12))
    look = secs(0.0015)
    g = ndimage.uniform_filter1d(ndimage.minimum_filter1d(need, 2 * look + 1), look)
    return np.clip(x * g, -ceiling, ceiling)


def loudness(x, window=0.2):
    """K-weighted level (LUFS scale) of the loudest 0.2 s, about the time the ear adds up."""
    k = signal.sosfilt(signal.butter(1, 38, "high", fs=SR, output="sos"), eq(x, 1650, 4, 0.71, "high"))
    k = np.concatenate([np.zeros(10), k, np.zeros(secs(window))])
    c = np.concatenate([[0], np.cumsum(k * k)])
    n = secs(window)
    return -0.691 + 10 * np.log10((c[n:] - c[:-n]).max() / n + 1e-12)


def master(x, target, longest, tail=0.06, floor=-52.0, start=-20.0, rise=0.0003, ceiling=-1.0, low=30, squash=24.0):
    """Trim, level and finish: to the target loudness, with drive only when the peak is in the way."""
    x = unit(hp(x, low))
    x = x[max(0, onset(x, start) - 25):][: secs(longest)]
    e = ndimage.maximum_filter1d(np.abs(x), secs(0.02))
    over = np.nonzero(e > db(floor) * e.max())[0]
    x = fade(x[: over[-1] + 1], rise, min(tail, len(x) / SR * 0.4))
    top = db(ceiling - 0.1)

    def finish(drive):
        y = limit(clip(x, drive), 0.97) if drive > 0 else x
        return y * min(db(target - loudness(y)), top / np.abs(y).max())

    y = finish(0.0)
    if loudness(y) < target - 0.1:
        lo, hi = 0.0, squash
        for _ in range(9):
            mid = (lo + hi) / 2
            lo, hi = (mid, hi) if loudness(finish(mid)) < target - 0.05 else (lo, mid)
        y = finish(hi)
    return fade(y - y.mean(), rise, min(tail, len(y) / SR * 0.4))


# ---------------------------------------------------------------------------------------------- made layers

def noise(seed, length):
    return rng(seed).standard_normal(secs(length))


def decay(length, tau):
    return np.exp(-np.arange(secs(length)) / SR / tau)


def thump(f0, f1, tau, bend=0.018, drive=4.0, gain=0.0, length=None):
    """The kick: a sine that falls from f0 to f1, driven so it has harmonics a laptop can play."""
    n = secs(length or tau * 5)
    t = np.arange(n) / SR
    x = np.sin(2 * np.pi * np.cumsum(f1 + (f0 - f1) * np.exp(-t / bend)) / SR) * np.exp(-t / tau)
    x = np.tanh(x * db(drive) * 1.4) * np.exp(-t / (tau * 1.5))
    return fade(unit(x), 0.0008, tau) * db(gain)


def snap(seed, tau=0.0022, low=1800, gain=0.0):
    """A dry crack of a few milliseconds that starts at full level."""
    x = hp(noise(seed, tau * 9) * decay(tau * 9, tau), low, 1)
    x[:12] += np.array([1, .9, .4, -.5, -1, -.8, -.3, .3, .5, .3, .1, 0]) * 3
    return fade(unit(x), 0.0, tau) * db(gain)


def bullet(gain=0.0, width=0.0009):
    """The N shaped wave of a supersonic bullet, with its bounce off the ground."""
    n = secs(width)
    x = np.zeros(secs(0.02))
    x[:n] += np.linspace(1, -1, n)
    x[secs(0.0042): secs(0.0042) + n] -= 0.5 * np.linspace(1, -1, n)
    return unit(hp(x, 300, 1)) * db(gain)


def air(seed, taps, t60, bright=2600, length=1.6):
    """Open land answering: soft slaps from far tree lines and walls, and a diffuse tail that darkens."""
    n = secs(length)
    t = np.arange(n) / SR
    out = np.zeros(n)
    r = rng(seed)
    for at, g in taps:
        spread = secs(0.015 + 0.16 * at)
        burst = lp(r.standard_normal(spread) * np.hanning(spread), max(500, bright * (1 - at)), 1)
        k = secs(at)
        m = min(spread, n - k)
        out[k:k + m] += g * (burst / np.sqrt((burst ** 2).sum() + 1e-12))[:m]
    for (a, b), share, g in (((40, 400), 1.0, 1.0), ((400, 1500), 0.7, 0.8), ((1500, bright * 1.6), 0.4, 0.5)):
        if b > a:
            d = bp(r.standard_normal(n), a, b, 1) * np.exp(-6.9 * t / (t60 * share)) * np.minimum(1, t / 0.03)
            out += 0.5 * g * d / np.sqrt((d ** 2).sum())
    return out


def wet(x, response, gain):
    y = signal.fftconvolve(x, response)
    return unit(y) * np.abs(x).max() * db(gain)


# ---------------------------------------------------------------------------------------------- clicks cut out of the recordings

AR, PI, SG, CP = "surv/assault rifle reload", "surv/pistol reload", "surv/shotgun reload", "surv/crafting pistol"
CUTS = {
    "ar.grab": (AR + " 6", 0.048, 0.180), "ar.tick": (AR, 0.074, 0.112), "ar.tick2": (AR + " 6", 0.764, 0.808),
    "ar.out": (AR + " 2", 0.278, 0.380), "ar.out2": (AR + " 3", 0.298, 0.388), "ar.out3": (AR, 1.232, 1.358),
    "ar.catch": (AR + " 2", 0.097, 0.225), "ar.catch2": (AR + " 5", 0.098, 0.200), "ar.catch3": (AR + " 2", 1.018, 1.100),
    "ar.in": (AR + " 2", 1.450, 1.625), "ar.in2": (AR + " 5", 0.936, 1.075), "ar.in3": (AR + " 3", 0.672, 0.852),
    "ar.slap": (AR + " 3", 0.894, 1.056), "ar.slap2": (AR + " 6", 1.281, 1.406), "ar.slap3": (AR, 1.890, 2.030),
    "ar.back": (AR + " 6", 1.736, 1.905), "ar.home": (AR + " 6", 1.948, 2.138),
    "ar.back2": (AR + " 5", 1.550, 1.690), "ar.home2": (AR + " 5", 1.700, 1.905),
    "ar.back3": (AR + " 4", 0.793, 0.930), "ar.home3": (AR + " 2", 1.910, 2.045),
    "ar.clack": (AR + " 4", 0.220, 0.500), "ar.snap": (AR, 1.126, 1.186),
    "pi.tick": (PI + " 2", 0.132, 0.165), "pi.in": (PI + " 2", 0.505, 0.597), "pi.slam": (PI + " 2", 0.820, 0.915),
    "pi.grab": (PI, 0.219, 0.300), "pi.out": (PI, 1.137, 1.245), "pi.back": (PI, 1.672, 1.764), "pi.home": (PI, 1.838, 2.038),
    "cp.hammer": (CP, 0.780, 0.856), "cp.open": (CP, 0.082, 0.170), "cp.tick": (CP + " 2", 0.164, 0.198),
    "cp.seat": (CP + " 2", 2.848, 2.965), "cp.soft": (CP + " 2", 0.852, 0.918), "cp.click": (CP + " 2", 2.403, 2.460),
    "sg.back": (SG + " 2", 0.060, 0.235), "sg.home": (SG + " 2", 0.270, 0.455),
    "sg.back2": (SG, 0.070, 0.300), "sg.home2": (SG, 0.345, 0.525),
}


def cut(name, semi=0, gain=0.0, **more):
    source, a, b = CUTS[name]
    return lay(source, a, b, semi=semi, gain=gain, **more)


def struck(x):
    """Seconds to the loudest moment of a click."""
    return int(np.argmax(ndimage.uniform_filter1d(x * x, secs(0.004)))) / SR


def metal(name, semi=0, gain=0.0, weight=-7.0, size=-7, knock=170):
    """A click with a body: the recordings have nothing under 1 kHz, so a slowed copy and a knock on wood
    (a recording too) carry the weight. Both strike with the click, and the layer comes with the offset that puts the strike at the time it is given."""
    sharp, slow = cut(name, semi), cut(name, semi + size, high=3800) * db(weight + 2)
    hit = struck(sharp)
    wood = lay("surv/wood impact hard surface 5", semi=12 * np.log2(knock / 170), gain=weight + 1, low=90, high=900, env=[(0, 0), (.02, -3), (.07, -36)])
    x = mix(sharp, (hit - struck(slow), slow), (hit - struck(wood), wood))
    return -hit, x * db(gain)


BAGS = (("surv/checking bags", 0.24), ("surv/checking bags 4", 0.28), ("surv/checking bags 15", 0.31), ("surv/checking bags 7", 0.36),
        ("surv/checking bags 2", 0.06), ("surv/checking bags 13", 0.57), ("surv/checking bags 11", 0.68), ("surv/checking bags 6", 0.48))


def dense(x, drive=8):
    """Presses the sharpest points of a click down, so that what is left is heard as weight."""
    return clip(unit(x), drive)


def cloth(i, length=0.16, gain=-16.0, semi=0):
    """A hand on fabric: short takes of the bag recordings."""
    name, at = BAGS[i % len(BAGS)]
    x = fade(lay(name, at, at + length * 2 ** (semi / 12), semi=semi, low=180, start=-14, out=length * 0.6), length * .12, 0)
    return compress(x, -14, 3) * db(gain)


# ---------------------------------------------------------------------------------------------- shots

P, A, S, B = "surv/pistol shot ", "surv/assault rifle shot", "surv/shotgun shot", "surv/punch"

# body, bite: recordings with semitones. thump: f0, f1, tau, dB. env: how fast the recording has to get out of the way.
# ring, mids: where the weapon speaks (Hz, dB). Every list has one entry per variant.
GUNS = {
    "pistol_light": dict(
        body=[(P + "1", 3), (P + "3", 4), (P + "5", 3.5), (P + "4", 4.5)], body_low=110,
        env=[(0, 0), (.03, -1), (.08, -9), (.14, -20), (.24, -42)],
        bite=[(A + " 2", 5), (A + " 5", 5), (A, 6), (A + " 2", 7)], bite_gain=1, bite_env=[(0, 0), (.012, -3), (.04, -18), (.07, -40)],
        punch=[B + " 12", B, B + " 2", B + " 12"], punch_gain=-5, thump=(230, 78, .030, -2.0), crack=1.0, snap=.0018,
        clack=("pi.slam", 3, .034, -13), tail=-15, t60=.75, taps=((.05, .5), (.11, .35), (.19, .2)), ring=(3400, 4, 1.0), mids=(230, 2),
        target=-13.0, longest=.50),
    "pistol_heavy": dict(
        body=[(P + "2", -4), (P + "4", -3), (P + "5", -5), (P + "3", -3)], body_low=60,
        env=[(0, 0), (.06, 0), (.14, -8), (.24, -20), (.40, -42)],
        bite=[(S + " 5", 2), (S, 2), (S + " 3", 3), (S + " 5", 4)], bite_gain=0, bite_env=[(0, 0), (.03, -2), (.09, -14), (.16, -40)],
        punch=[B + " 4", B + " 3", B + " 8", B + " 4"], punch_gain=-2, thump=(170, 50, .075, 0.0), crack=-1.0, snap=.0030,
        clack=("cp.hammer", -4, .085, -17), tail=-13, t60=.95, taps=((.07, .6), (.15, .4), (.26, .25)), ring=(1700, 4, .9), mids=(190, 3),
        target=-11.5, longest=.72),
    "ar_carbine": dict(
        body=[(A + " 2", 1), (A + " 5", 1), (A, 2), (A + " 2", 3)], body_low=75,
        env=[(0, 0), (.025, -1), (.07, -9), (.13, -18), (.22, -36), (.30, -60)],
        bite=[(A + " 5", 7), (A, 7), (A + " 2", 8), (A + " 5", 9)], bite_gain=1.5, bite_env=[(0, 0), (.015, -2), (.05, -16), (.08, -40)],
        punch=[B + " 8", B + " 2", B + " 12", B + " 9"], punch_gain=-5, thump=(200, 64, .036, -2.0), crack=2.0, snap=.0026,
        clack=("ar.snap", 1, .045, -15), tail=-20, t60=.80, taps=((.07, .5), (.15, .3), (.25, .2)), ring=(2700, 5, 1.0), mids=(250, 2),
        target=-12.5, longest=.60),
    "ar_battle": dict(
        body=[(A + " 4", -2), (A + " 3", -1), (A, -4), (A + " 5", -4)], body_low=45,
        env=[(0, 0), (.05, 0), (.10, -7), (.18, -18), (.32, -40)],
        bite=[(S + " 3", 4), (S + " 5", 5), (S, 4), (A + " 2", 0)], bite_gain=1, bite_env=[(0, 0), (.03, -2), (.08, -14), (.14, -40)],
        punch=[B + " 3", B + " 4", B + " 11", B + " 3"], punch_gain=-3, thump=(170, 46, .060, 0.0), crack=1.0, snap=.0034,
        clack=("ar.home3", -3, .062, -16), tail=-14, t60=.95, taps=((.08, .6), (.17, .4), (.30, .25)), ring=(2100, 5, .9), mids=(210, 3),
        target=-11.0, longest=.74),
    "shotgun_pump": dict(
        body=[(S + " 4", 0), (S + " 3", -1), (S + " 2", 0), (S, -2)], body_low=32,
        env=[(0, 0), (.12, 0), (.25, -7), (.45, -20), (.75, -44)],
        bite=[(S + " 5", 3), (S + " 4", 4), (S + " 3", 3), (S + " 5", 1)], bite_gain=3, bite_env=[(0, 0), (.06, -1), (.14, -12), (.24, -40)],
        punch=[B + " 7", B + " 4", B + " 3", B + " 7"], punch_gain=-2, thump=(135, 38, .130, 0.0), crack=-1.0, snap=.0060,
        boom=["surv/c4 explosion 2", "surv/car explosion 2", "surv/c4 explosion", "surv/car explosion"], boom_gain=-2,
        clack=None, tail=-12, t60=1.2, taps=((.09, .7), (.19, .5), (.33, .35)), ring=(1500, 5, .7), mids=(180, 3),
        target=-9.5, longest=1.05),
    "sniper_bolt": dict(
        body=[(A + " 4", -5), (A + " 2", -5), (A + " 3", -4), (A, -6)], body_low=32,
        env=[(0, 0), (.07, 0), (.16, -7), (.30, -18), (.55, -42)],
        bite=[(A + " 2", 0), (S + " 3", 4), (A + " 5", 0), (S + " 5", 5)], bite_gain=3, bite_env=[(0, 0), (.03, -1), (.09, -14), (.16, -40)],
        punch=[B + " 4", B + " 3", B + " 4", B + " 8"], punch_gain=-2, thump=(160, 36, .120, 0.0), crack=3.0, snap=.0040,
        boom=["surv/c4 explosion", "surv/c4 explosion 2", "surv/car explosion 2", "surv/c4 explosion"], boom_gain=-4, bullet=2.0,
        clack=None, tail=-9, t60=2.0, taps=((.13, .55), (.29, .45), (.50, .33), (.78, .22), (1.1, .14)), ring=(2400, 6, .8), mids=(200, 3),
        target=-10.0, longest=1.75),
}


def gun(weapon, v):
    """The dry shot, before the open air and the mastering."""
    g = GUNS[weapon]
    i = v % 4
    (name, semi), (bite, bite_semi) = g["body"][i], g["bite"][i]
    seed = f"{weapon}{v}"
    f0, f1, tau, level = g["thump"]
    wobble = (1.0, 0.90, 1.08, 0.95)[i]  # the same gun, never the same shot
    parts = [
        lay(name, semi=semi, low=g["body_low"], env=g["env"], start=-14),
        lay(bite, semi=bite_semi, gain=g["bite_gain"] + (0, 1.5, -1.5, .5)[i], low=900, env=g["bite_env"], start=-14),
        lay(g["punch"][i], gain=g["punch_gain"], low=110, high=1400, env=[(0, 0), (.03, -2), (.09, -30)]),
        thump(f0 * wobble, f1 * wobble, tau, gain=level),
        snap(seed, g["snap"], gain=g["crack"]),
    ]
    if "boom" in g:
        parts.append(lay(g["boom"][i], 0.0, 1.0, gain=g["boom_gain"], low=32, high=240, start=-10, env=[(0, 0), (.15, -3), (.4, -20), (.6, -45)]))
    if "bullet" in g:
        parts.append(bullet(g["bullet"]))
    f, gain, q = g["ring"]
    x = eq(eq(mix(*parts), f * (1.0, 0.82, 1.2, 0.92)[i], gain, q), g["mids"][0] * (1.0, 1.15, 0.88, 1.06)[i], g["mids"][1], 0.9)
    return clip(unit(transient(eq(x, 5500, 3, .7, "high"), 5)), 7)


def fire(weapon, v):
    g = GUNS[weapon]
    x = gun(weapon, v)
    room = air(f"{weapon}room{v}", g["taps"], g["t60"], bright=3600, length=g["longest"])
    parts = [x, (0.008, wet(hp(x, 140), room, g["tail"]))]
    if g["clack"]:
        name, semi, at, gain = g["clack"]
        parts.append((at * (1 + 0.08 * (v % 3)), cut(name, semi + (v % 2), gain, low=1200)))
    x = compress(mix(*parts), -9, 2.5, 0.004, 0.09)
    return master(x, g["target"], g["longest"], tail=g["longest"] * 0.35, floor=-50, start=-12, low=28)


FAR = {  # low pass, echoes, t60, longest, loudness
    "pistol_light": (1500, ((.10, .5), (.21, .35), (.36, .2)), 1.3, .95, -19),
    "pistol_heavy": (1050, ((.12, .5), (.25, .35), (.43, .2)), 1.6, 1.15, -18),
    "ar_carbine": (1300, ((.11, .5), (.24, .35), (.41, .25)), 1.6, 1.15, -18),
    "ar_battle": (900, ((.14, .5), (.30, .4), (.5, .25)), 1.8, 1.3, -17),
    "shotgun_pump": (650, ((.16, .5), (.36, .35), (.60, .2)), 2.0, 1.4, -16),
    "sniper_bolt": (950, ((.18, .55), (.38, .45), (.63, .35), (.95, .25)), 2.4, 1.6, -15),
}


def far(weapon, v):
    """60 to 200 m away: the crack is gone, the boom rolls on and the land answers."""
    cutoff, taps, t60, longest, target = FAR[weapon]
    x = gun(weapon, v * 2 + 1)
    dull = lp(lp(x, cutoff, 2), cutoff * 1.8, 1)
    speck = bp(x, 1500, 3200, 1)[: secs(0.02)]  # what is left of the crack
    body = mix(clip(unit(dull), 8), fade(unit(speck), 0, 0.01) * db(-17))
    echo = air(f"{weapon}far{v}", [(t * (1 + 0.16 * v), g) for t, g in taps], t60, bright=cutoff * 1.5, length=longest)
    x = compress(mix(body, (0.004, wet(body, echo, 3))), -14, 2.5, 0.004, 0.25)
    return master(x, target, longest, tail=longest * 0.45, floor=-46, start=-14, low=38)


# ---------------------------------------------------------------------------------------------- weapon handling

def dryfire(weapon, v):
    name, semi, body = {
        "pistol_light": (("pi.tick", "cp.tick"), 0, 320), "pistol_heavy": (("cp.hammer", "cp.click"), -5, 210),
        "ar_carbine": (("ar.tick", "ar.tick2"), -2, 270), "ar_battle": (("ar.tick2", "ar.tick"), -5, 220),
        "sniper_bolt": (("ar.snap", "cp.click"), -4, 200), "shotgun_pump": (("cp.click", "cp.hammer"), -7, 170)}[weapon]
    body *= (1, 1.25)[v]
    x = mix(cut(name[v], semi + 2 * v, env=[(0, 0), (.02, -4), (.07, -40)]), thump(body * 1.7, body, 0.007, bend=.004, gain=-6), ((.016, .023)[v], cut("ar.tick", semi - 3, -15)))
    return master(x, -25, 0.09, tail=0.02)


def brass(v, gain):
    """Empty cases: coins, slowed until they are brass."""
    fall = [(0, 0), (.10, -6), (.34, -36)]
    return mix(lay(("surv/coins 5", "surv/coins 6")[v], semi=-15, gain=gain, high=9000, env=fall), (0.07, lay(("surv/coins 4", "surv/coins 5")[v], semi=-17, gain=gain - 3, high=8000, env=fall)))


def reload(weapon, v):
    """The clicks where the hands are: the shares are the ones of WeaponPoseModel (TacticalLeft, RoundsLeft)."""
    if weapon == "sniper_bolt":
        t = 3.0
        x = mix((0.00, cloth(2 + v, .12, -20)),
                (.075 * t, metal(("ar.catch3", "ar.snap")[v], -3, -7)), (.118 * t, metal(("ar.back", "ar.back2")[v], -3, -2)),           # bolt up, back
                (.240 * t, cloth(v, .20, -13)), (.300 * t, brass(v, -24)),
                (.425 * t, metal(("ar.out", "cp.soft")[v], -2, -8)), (.462 * t, metal(("cp.seat", "ar.catch2")[v], -4, -3, knock=140)),  # first round
                (.575 * t, cloth(3 + v, .18, -15)),
                (.742 * t, metal(("cp.soft", "ar.out")[v], -3, -8)), (.772 * t, metal(("ar.catch2", "cp.seat")[v], -5, -3, knock=140)),  # second round
                (.900 * t, metal(("ar.home", "ar.home3")[v], -3, 0)), (.938 * t, metal(("ar.slap", "ar.slap3")[v], -5, -2, knock=130)))  # forward, down
        return master(dense(x), -22, 3.0, tail=0.12, start=-34, rise=.003)
    t, semi, k = {"pistol_light": (1.5, 1, 220), "pistol_heavy": (1.7, -2, 160), "ar_carbine": (2.2, 0, 180), "ar_battle": (2.4, -3, 140)}[weapon]
    if weapon == "pistol_heavy":  # a revolver: the cylinder swings out, is emptied, filled and pushed shut
        ratchet = [((.80 + .022 * i * (1 + .12 * i)) * t, cut("cp.tick", -2 - i, -19 - i)) for i in range(4)]
        x = mix((0.00, cloth(4 + v, .10, -20)),
                (.200 * t, metal(("cp.open", "pi.back")[v], semi, -5, knock=k)), (.285 * t, metal(("pi.out", "ar.catch")[v], semi, -5, knock=k)),
                (.325 * t, brass(v, -13)), (.430 * t, cloth(v, .20, -13)),
                (.615 * t, cut("cp.soft", -2, -9)), (.645 * t, metal(("cp.seat", "pi.in")[v], semi - 1, -3, knock=k)),
                (.735 * t, metal(("pi.slam", "pi.home")[v], semi - 3, 0, weight=-4, knock=k)), *ratchet, (.900 * t, cloth(5 + v, .12, -18)))
        return master(dense(x), -22, t, tail=0.08, start=-34, rise=.003)
    release, out, into, seat = {
        "pistol_light": (("pi.tick", "pi.out", "pi.in", "pi.slam"), ("cp.tick", "ar.out2", "cp.seat", "cp.hammer")),
        "ar_carbine": (("ar.tick2", "ar.out", "ar.in3", "ar.slap"), ("ar.tick", "ar.out2", "ar.in2", "ar.slap2")),
        "ar_battle": (("ar.tick", "ar.out3", "ar.in", "ar.slap3"), ("ar.tick2", "ar.catch", "ar.in2", "ar.home3"))}[weapon][v]
    x = mix((0.00, cloth(v + (1 if t > 2 else 4), .12, -19)),
            (.197 * t, cut(release, semi, -9)), (.228 * t, metal(out, semi, -4, knock=k)), (.255 * t, cloth(2 + v, .14, -17)),            # catch, magazine out
            (.430 * t, cloth(v + 5, .22, -12)), (.475 * t, cut("ar.grab", semi - 2, -21)),                                                # pouch
            (.640 * t, metal(into, semi, -3, knock=k)), (.685 * t, metal(seat, semi - 2, 0, weight=-3, knock=k * .8)),                    # in, and the slap
            (.880 * t, mix(cloth(6 + v, .12, -17), cut("ar.grab", semi - 3, -17))))                                                       # back to the grip
    return master(dense(x), -22, t, tail=0.08, start=-34, rise=.003)


def rack(weapon, v):
    """The action after an empty magazine. The pose model pulls it from 0.69 to 0.82 of the empty reload."""
    gap, semi, back, home, k = {"pistol_light": (.260, 1, "pi.back", "pi.home", 200), "ar_carbine": (.364, 0, "ar.back3", "ar.home", 170),
                                "ar_battle": (.390, -3, "ar.back2", "ar.home2", 130)}[weapon]
    return master(dense(mix(metal(back, semi, -5, knock=k), (gap, metal(home, semi - 1, 0, weight=-3, knock=k)))), -21, gap + .24, tail=.06)


def shell(v):
    edge, seat, semi = (("ar.out", "cp.seat", -5), ("cp.soft", "ar.catch3", -6), ("pi.out", "ar.snap", -7), ("ar.out2", "pi.in", -8))[v]
    slide = lay(SG + " 2", 0.066, 0.150, semi=-4, gain=-17, high=5000, out=.04)
    x = mix(metal(edge, semi, -7, knock=230), (.022, slide), (.095 + .008 * v, metal(seat, semi + 1, 0, weight=-3, knock=150)),
            (.150 + .01 * v, cut("cp.click", semi, -15)), (.16, cloth(v, .12, -20)))
    return master(dense(x), -22, .36, tail=.08)


def equip(weapon, v):
    semi, grab, lock, length = {
        "pistol_light": (2, ("pi.grab", "cp.soft"), ("pi.slam", "cp.hammer"), .34), "pistol_heavy": (-3, ("cp.open", "pi.grab"), ("cp.seat", "pi.home"), .40),
        "ar_carbine": (0, ("ar.grab", "ar.catch"), ("ar.slap2", "ar.slap"), .44), "ar_battle": (-4, ("ar.catch2", "ar.grab"), ("ar.slap3", "ar.in"), .48),
        "shotgun_pump": (-5, ("ar.catch", "cp.open"), ("ar.in", "ar.slap3"), .50), "sniper_bolt": (-5, ("ar.grab", "ar.catch2"), ("cp.seat", "ar.home3"), .50)}[weapon]
    rattle = lay(("surv/metal tools foley 9", "surv/metal tools foley 3")[v], .38, .55, semi=semi - 5, gain=-17, high=7000, out=.08)
    x = mix(cut(grab[v], semi, -9), cloth(v * 3 + 1, .20, -7, semi=-2), (.07, rattle),
            (length * .52, metal(lock[v], semi - 1, 0, weight=-4, knock=170 + semi * 8)), (length * .60, cloth(v + 4, .12, -17)))
    return master(dense(x), -22, length, tail=.08)


def pump(v):
    """Back and forward: the fore end is open 0.145 s after it starts and home at 0.315 s."""
    back, home = (("sg.back", "sg.home"), ("sg.back2", "sg.home2"))[v]
    x, y = cut(back, -2, -1, out=.05), cut(home, -3, 0, out=.06)
    x = mix(cut("ar.snap", -5, -7), thump(260, 130, .012, gain=-9), (.140 - struck(x), x), (.140, metal("ar.back3", -5, -4, weight=-3, knock=150)),
            (.312 - struck(y), y), (.312, metal(("ar.slap", "ar.home3")[v], -5, 0, weight=-1, knock=110)), (.350, cut("ar.tick", -4, -18)))
    x = shape(compress(x, -10, 2, .002, .05), [(0, 0), (.02, -6), (.07, -7), (.135, 0), (.155, -3), (.195, -15), (.25, -9), (.305, 0), (.335, -3), (.44, -22)])
    return master(dense(x, 4), -18, .46, tail=.07)


def bolt(v):
    """Up, back, forward, down, as the pose model works it: 0, 0.19, 0.24 and 0.42 s. Then the hand goes back."""
    up, back, go, down = (("ar.catch3", "ar.back", "ar.out", "ar.home"), ("ar.snap", "ar.back2", "ar.out2", "ar.slap3"))[v]
    slide = lay(SG, .13, .27, semi=-3, gain=-17, high=6000, out=.05)
    x = mix(metal(up, -3, -4, knock=190), (.06, slide), (.165, metal(back, -4, -1, knock=140)), (.262, slide), (.275, cut(go, -4, -11)),
            (.350, metal("cp.seat", -5, -5, knock=150)), (.415, metal(down, -5, 0, weight=-3, knock=115)), (.50, brass(v, -20)), (.60, cloth(v + 2, .16, -17)))
    return master(dense(x), -19, .88, tail=.14)


def whoosh(seed, length, peak, f0, f1, gain):
    """Air off an edge: noise through a band that sweeps up to the peak and down again."""
    n = secs(length)
    t = np.arange(n) / SR
    g = np.exp(-((t - peak) / np.where(t < peak, peak * .42, (length - peak) * .36)) ** 2)
    raw, out = noise(seed, length), np.zeros(n)
    now = f0 * (f1 / f0) ** g
    for c in np.geomspace(f0 * .7, f1 * 1.4, 7):
        out += bp(raw, c / 1.25, c * 1.25) * np.exp(-(np.log2(now / c) / .55) ** 2)
    return unit(out * g) * db(gain)


def axe_fire(v):
    """Wind up 0.25 s, blow 0.15 s: the rush is loudest just before the blade is there (0.28 s)."""
    name, semi = (("surv/torch swing 2", -1), ("surv/torch swing 4", -2), ("surv/torch swing 6", 0), ("surv/torch swing 3", -4))[v]
    x = mix(peak_at(.275, lay(name, semi=semi, low=45, high=2500, start=-30, out=.1)), whoosh(f"axe{v}", .50, .28, 260 + 25 * v, 1900 + 260 * v, -3),
            peak_at(.27, lay(f"inf/swing_0{v + 1}", semi=-5, start=-30, gain=-6)), cloth(v, .18, -15, semi=-3))
    return master(compress(x, -12, 3, .01, .08), -16, .52, tail=.14, start=-34, rise=.004, low=45)


def flesh_hit(wetness, thud, crunch, seed, sub=(150, 52, .05), thud_gain=-1.0, crunch_gain=-8.0):
    return mix(lay(wetness[0], semi=wetness[1], low=140, gain=3), lay(thud, gain=thud_gain, low=50, high=1800, env=[(0, 0), (.06, -2), (.2, -30)]),
               lay(crunch[0], semi=crunch[1], gain=crunch_gain, low=500, env=[(0, 0), (.05, -4), (.16, -35)]), thump(*sub), snap(seed, .0016, 1500, -3))


AXE, WET = "gore/bloody axe impact ", "gore/bloody punches "


def axe_contact(v):
    w = ((AXE + "1", -2), (AXE + "4", -3), (AXE + "8", -2), (AXE + "3", -3))[v]
    c = (("surv/chopping wood 18", -3), ("surv/chopping wood 17", -2), ("surv/chopping wood 14", -4), ("surv/chopping wood 8", -2))[v]
    x = mix(flesh_hit(w, B + (" 4", " 3", " 7", " 8")[v], c, f"axehit{v}", sub=(150, 50, .060, .018, 5.0, -4), thud_gain=2, crunch_gain=-1),
            (.055, lay("gore/bloody stabs " + ("2", "8", "3", "10")[v], semi=-4, gain=-11, env=[(0, 0), (.2, -8), (.36, -30)])))
    return master(clip(transient(eq(eq(x, 260, 4), 1500, 5, .7, "high"), 4), 3), -13.5, .48, tail=.16, start=-16)


MINE = "surv/mining (hitting stone with pickaxe) "


def axe_wall(v):
    wood, hard = (("surv/chopping wood 3", MINE + "8"), ("surv/chopping wood 14", MINE + "10"), ("surv/chopping wood 5", MINE + "4"))[v]
    x = mix(lay(wood, semi=-2, env=[(0, 0), (.1, -5), (.4, -40)]), lay(hard, semi=-3, gain=-5, env=[(0, 0), (.1, -10), (.35, -40)]),
            thump(170, 62, .04, gain=-2), snap(f"wall{v}", .002, gain=-3), (.09, lay("surv/digging " + ("16", "12", "21")[v], gain=-19, env=[(0, 0), (.3, -30)])))
    return master(transient(x, 4), -14.5, .46, tail=.16, start=-14)


def axe_equip(v):
    rattle = lay(("surv/metal tools foley 9", "surv/metal tools foley 7")[v], (.38, .12)[v], (.60, .35)[v], semi=-7, gain=-12, high=6000, out=.1)
    x = mix(cloth(v + 1, .22, -5, semi=-3), (.03, rattle), (.10, whoosh(f"aeq{v}", .3, .12, 300, 1100, -10)),
            (.20, lay(("surv/chopping wood 12", "surv/chopping wood 16")[v], semi=2, gain=-5, low=180, env=[(0, 0), (.05, -8), (.15, -35)])))
    return master(x, -22, .44, tail=.12)


# ---------------------------------------------------------------------------------------------- impacts and feedback

def impact_flesh(v):
    w = ((WET + "3", -2), (WET + "5", -3), (WET + "8", -2), (WET + "9", -3), (WET + "10", -2))[v]
    c = (("surv/stabbing (person) 13", -4), ("surv/stabbing (person) 5", -5), ("surv/sword stab (flesh) 7", -3), ("surv/stabbing (person) 7", -4), ("surv/sword stab (flesh) 3", -5))[v]
    x = flesh_hit(w, B + (" 12", " 2", "", " 8", " 9")[v], c, f"flesh{v}", sub=(210, 85, .024), thud_gain=0, crunch_gain=-5)
    return master(transient(eq(shape(x, [(0, 0), (.06, -2), (.22, -26)]), 1300, 6, .7, "high"), 4), -15, .24, tail=.10, start=-14)


def impact_head(v):
    bone, at = (("surv/wood break 4", .17), ("surv/wood break 3", .11), ("surv/wood break 2", .33), ("surv/wood break 5", .12))[v]
    x = mix(lay(bone, at, semi=5, low=700, env=[(0, 0), (.02, -3), (.09, -35)]), lay("gore/skull crashed " + ("1", "2", "1", "2")[v], semi=(0, 1, -3, -2)[v], gain=-1, low=120),
            thump(230, 62, .045), snap(f"head{v}", .003, 1400, 1), lay(B + " 4", gain=-3, low=80, high=1500, env=[(0, 0), (.08, -30)]),
            (.014, lay((AXE + "2", WET + "5", AXE + "5", AXE + "10")[v], semi=-1, gain=-2, low=250)),
            (.030, lay("gore/head exploding " + ("1", "5", "2", "4")[v], semi=2, gain=-3, low=110, start=-12)),
            (.085, lay(("gore/bloody stabs 10", "gore/bloody stabs 4", "gore/bloody stabs 1", "gore/popping bloody sac 2")[v], semi=-3, gain=-9, env=[(0, 0), (.25, -14), (.38, -40)])))
    return master(clip(transient(eq(x, 2600, 2), 5), 3), -13, .52, tail=.2, start=-14)


def impact_sever(v):
    bone, at = (("surv/wood break 4", .17), ("surv/wood break 9", .22), ("surv/wood break 3", .28), ("surv/wood break", .28))[v]
    guts = ("gore/ripping guts out of body 7", "gore/ripping guts out of body 1", "gore/eating guts 4", "gore/ripping guts out of body 8")[v]
    x = mix(lay(AXE + ("10", "2", "6", "9")[v], semi=-3, low=130), lay(bone, at, semi=2, gain=-1, low=350, env=[(0, 0), (.05, -3), (.16, -35)]),
            thump(160, 55, .05, gain=-1), snap(f"sev{v}", .002, gain=-4), (.035, lay("gore/ripping flesh " + ("5", "9", "7", "6")[v], semi=-4, gain=-2, out=.1, start=-12)),
            (.16, lay(guts, .12, .50, semi=-3, gain=-8, out=.15)))
    return master(clip(transient(eq(x, 1300, 4, .7, "high"), 4), 2), -14, .62, tail=.2, start=-14)


def impact_world(v):
    x = mix(lay(MINE + ("2", "12", "3", "11", "9")[v], semi=(1, 3, -1, 2, 0)[v], env=[(0, 0), (.03, -3), (.12, -20), (.25, -45)]),
            lay("surv/digging " + ("16", "21", "12", "15", "11")[v], semi=2, gain=-4, env=[(0, 0), (.1, -8), (.3, -35)]),
            lay("surv/stone impact" + ("", " 3", " 5", " 2", " 4")[v], semi=4, gain=-5, env=[(0, 0), (.04, -3), (.15, -32)]),
            thump(190, 80, .02, gain=-5), snap(f"world{v}", .002, gain=-1), (.07, lay("surv/digging " + ("17", "13", "22", "18", "25")[v], semi=4, gain=-17, env=[(0, 0), (.2, -20)])))
    return master(transient(x, 4), -15.5, .32, tail=.12, start=-14)


def hit_body(v):
    x = mix(snap(f"tick{v}", .0012, 2200), lay(("gore/needle piercing flesh 2", "gore/eye pops 2", WET + "8")[v], semi=(-5, -3, 0)[v], gain=-4, low=900, env=[(0, 0), (.012, -6), (.035, -40)]),
            cut(("ar.tick", "ar.tick2", "cp.tick")[v], -4, -5, env=[(0, 0), (.012, -5), (.04, -40)]), thump(760, 520, .006, bend=.003, drive=0, gain=-7))
    return master(x, -22, .05, tail=.02, low=250)


def hit_head(v):
    """A struck bar: a real anvil hit for the metal, three partials for the pitch that says 'head'."""
    t = np.arange(secs(.22)) / SR
    base = (2350, 2640)[v]
    ping = sum(a * np.sin(2 * np.pi * base * r * t) * np.exp(-t / d) for r, a, d in ((1, 1, .045), (1.506, .55, .030), (2.76, .35, .016)))
    anvil = lay("surv/blacksmith hitting hammer " + ("4", "6")[v], semi=2, gain=-4, low=1500, env=[(0, 0), (.04, -8), (.16, -40)])
    x = mix(snap(f"dink{v}", .0012, 2500, -1), fade(unit(ping), .0003, .05) * db(-3), anvil, lay(WET + "5", gain=-9, low=700, env=[(0, 0), (.05, -30)]), thump(420, 260, .010, gain=-9))
    return master(x, -18, .20, tail=.08, low=180)


def shell_ring(base, length, modes):
    """A struck steel shell: inharmonic modes (ratio, level, decay), not the harmonic partials of a bar."""
    t = np.arange(secs(length)) / SR
    return fade(unit(sum(a * np.sin(2 * np.pi * base * r * t) * np.exp(-t / d) for r, a, d in modes)), .0003, .03)


def hit_helmet(v):
    """At the zombie: a bullet on a steel helmet. A hard tick, a short clang of the shell, a glance of metal."""
    base = (1380, 1210, 1530)[v]
    ring = shell_ring(base, .32, ((1, 1, .060), (1.59, .70, .045), (2.14, .45, .030), (2.65, .35, .022), (3.9, .2, .012)))
    anvil = lay("surv/blacksmith hitting hammer " + ("3", "7", "11")[v], semi=(5, 4, 6)[v], gain=-5, low=1200, env=[(0, 0), (.03, -8), (.12, -40)])
    rattle = lay("surv/metal tools foley " + ("3", "7", "9")[v], (.40, .12, .38)[v], (.52, .24, .50)[v], semi=3, gain=-15, high=7000, out=.05)
    x = mix(snap(f"helm{v}", .0010, 3000, 0), ring * db(-2), anvil, (.012, rattle), thump(520, 300, .008, gain=-10))
    return master(transient(x, 5), -16, .36, tail=.12, start=-14)


def hit_blocked(v):
    """The shooter's own: the helmet took it. A dull, low knock with a short dead ring, never the bright head ping."""
    base = (820, 760)[v]
    ring = shell_ring(base, .16, ((1, 1, .028), (1.59, .55, .020), (2.14, .30, .014)))
    anvil = lay("surv/blacksmith hitting hammer " + ("2", "12")[v], semi=-4, gain=-8, low=500, high=4000, env=[(0, 0), (.02, -10), (.08, -40)])
    x = mix(snap(f"blk{v}", .0012, 1600, -3), ring * db(-5), anvil, thump(300, 180, .012, gain=-5))
    return master(x, -21, .18, tail=.06, low=150)


def glass_break(v):
    """A shop window bursts (ADR 024): a dry crack, then the recorded break with its falling shards; under 1.5 s."""
    name = "surv/glass breaking" + ("", " 3", " 5", " 7")[v]
    x = mix(snap(f"glass{v}", .0015, 2600, -2), (.004, lay(name, gain=0, low=160)), thump(260, 120, .018, gain=-12))
    return master(x, -16, 1.45, tail=.35)


def hit_kill(v):
    anvil = lay("surv/blacksmith hitting hammer " + ("9", "5")[v], semi=-3, gain=-8, low=900, env=[(0, 0), (.06, -8), (.24, -40)])
    x = mix(thump(180, 66, .050, gain=-4), lay(B + (" 4", " 8")[v], gain=0, low=80, high=2200, env=[(0, 0), (.1, -24)]), snap(f"kill{v}", .0025, 1800, 0),
            cut(("ar.slap", "pi.slam")[v], -5, -3), (.045, anvil), lay(AXE + "8", semi=-2, gain=-5, low=400, env=[(0, 0), (.12, -20)]))
    return master(clip(x / 2, 3), -16.5, .32, tail=.14)


def grunt(name, semi, gain, longest=.45):
    x = lay(name, semi=semi, voice=True, low=130, start=-16, out=.06)[: secs(longest)]
    return fade(eq(clip(x * 2.2, 4), 1100, 3), .002, .08) * .8 * db(gain)


def player_hurt(v):
    voice = (("surv/male taking damage", -1), ("surv/male taking damage 2", -2), ("surv/male taking damage 3", 0), ("surv/male jump 3", -2))[v]
    x = mix(lay(B + (" 4", " 6", " 11", " 10")[v], semi=-2, high=2600, env=[(0, 0), (.08, -5), (.26, -36)]), thump(130, 50, .05, gain=-1),
            lay(WET + ("10", "8", "3", "9")[v], semi=-4, gain=-11, low=300), snap(f"hurt{v}", .002, 900, -8), (.030, grunt(*voice, 3)))
    return master(x, -15, .46, tail=.14, start=-16)


def player_death(v):
    x = mix(lay(B + " 4", semi=-3, high=2200, env=[(0, 0), (.08, -5), (.3, -36)]), thump(120, 42, .08), (.04, grunt(("surv/male death", "surv/male death 3")[v], (-2, -3)[v], 3, .72)),
            (.60, lay(("surv/body fall 9", "surv/body fall 6")[v], semi=-2, gain=2, env=[(0, 0), (.15, -5), (.5, -36)], start=-14)), (.60, thump(110, 46, .06, gain=-1)),
            (.70, cloth(v, .25, -13)))
    return master(x, -16, 1.2, tail=.25, start=-16)


DIRT, GRASS = "surv/footsteps dirt (running) ", "surv/footsteps grass (running) "


def step(v):
    x = mix(lay(DIRT + ("10", "11", "14", "4", "7", "8")[v], low=55, env=[(0, 0), (.07, -4), (.2, -36)]),
            lay(GRASS + ("2", "4", "6", "9", "11", "13")[v], gain=-10, low=200, high=7500, env=[(0, 0), (.1, -10), (.2, -36)]))
    return master(eq(x, 180, 2), -28, .21, tail=.09, start=-16, low=55)


def step_hard(v):
    x = mix(lay("surv/footsteps concrete running " + ("10", "3", "5", "8", "11", "13")[v], low=70, env=[(0, 0), (.06, -5), (.17, -36)]),
            lay("surv/footsteps concrete (walking) " + ("2", "4", "6", "8", "10", "12")[v], gain=-4, low=350, env=[(0, 0), (.04, -6), (.13, -36)]), snap(f"heel{v}", .0015, 1200, -13))
    return master(eq(eq(x, 190, 3), 2400, 3), -28, .19, tail=.08, start=-16, low=60)


def player_jump(v):
    x = mix(lay(DIRT + ("11", "8")[v], gain=-3, low=60), cloth(v + 1, .20, -8, semi=-2), (.02, grunt("surv/male jump " + ("2", "4")[v], -1, -9, .30)))
    return master(x, -25, .34, tail=.12, start=-18)


def player_land(v):
    x = mix(lay(DIRT + ("4", "14", "10")[v], semi=-3, low=50), (.028, lay(DIRT + ("8", "7", "11")[v], semi=-2, gain=-3, low=60)),
            lay(B + (" 13", " 5", " 6")[v], semi=-3, gain=-5, high=900, env=[(0, 0), (.15, -30)]), thump(120, 58, .03, gain=-5), (.02, cloth(v + 3, .2, -9, semi=-2)))
    return master(x, -22, .32, tail=.12, start=-16)


def loot_pickup(v):
    rattle = lay("surv/metal tools foley " + ("9", "3", "7")[v], (.38, .40, .12)[v], (.5, .55, .3)[v], semi=-6, gain=-13, high=7000, out=.08)
    x = mix(cloth((1, 3, 0)[v], .20, -2, semi=-1), cut(("ar.catch", "ar.grab", "cp.open")[v], -2, -8), (.05, rattle), (.11, metal(("ar.slap", "cp.seat", "ar.in2")[v], -2, 0, weight=-2, knock=190)))
    return master(dense(x, 6), -20, .34, tail=.11)


def loot_ammo(v):
    purse = "surv/coin in purse shaking "
    x = mix(lay(purse + ("6", "9")[v], semi=-11, high=9000, start=-14, env=[(0, 0), (.25, -4), (.5, -34)]), (.03, lay(purse + ("8", "6")[v], semi=-14, gain=-4, high=7000, env=[(0, 0), (.3, -30)])),
            cloth(v + 2, .18, -6), (.12, metal(("cp.seat", "ar.out3")[v], -4, -4, knock=210)))
    return master(compress(x, -14, 3), -21, .46, tail=.16)


def loot_drop(v):
    x = mix(cloth(v, .16, -5, semi=-2), cut(("ar.grab", "ar.catch")[v], -3, -9), peak_at(.15, lay("surv/torch swing " + ("5", "4")[v], semi=3, low=80, start=-30, gain=-2)),
            whoosh(f"drop{v}", .38, .15, 320, 1500, -5))
    return master(x, -22, .40, tail=.14, start=-24)


def loot_thud(v):
    trap, at = (("surv/metal trap closing 3", .17), ("surv/metal trap closing 6", .10), ("surv/metal trap closing 5", .27))[v]
    x = mix(lay(trap, at, semi=-3, gain=-3, env=[(0, 0), (.1, -7), (.4, -36)]), lay("surv/body fall" + ("", " 4", " 10")[v], semi=2, gain=-1, env=[(0, 0), (.2, -30)], start=-12),
            thump(160, 66, .03, gain=-3), (.085 + .01 * v, metal(("ar.in", "ar.slap3", "ar.clack")[v], -6, -5, knock=150)),
            (.17 + .015 * v, metal(("ar.catch", "ar.out3", "ar.catch2")[v], -5, -11, knock=180)), (.25 + .01 * v, cut(("ar.tick", "ar.snap", "ar.tick2")[v], -5, -17)))
    return master(dense(transient(x, 3), 6), -18.5, .50, tail=.16, start=-16)


def loot_open(v):
    first = lay(("surv/opening zipper", "surv/opening locker 4")[v], (None, .38)[v], semi=-2, gain=(-4, -5)[v], out=.1)[: secs(.4)]
    x = mix(first, (.10, cloth(1, .36, -2, semi=-3)), (.42, cloth(3, .36, -3, semi=-2)), (.34, lay("surv/metal tools foley 9", .38, .6, semi=-7, gain=-16, high=6000, out=.1)),
            (.62, cut(("ar.grab", "cp.seat")[v], -4, -10)), (.66, cloth(6, .22, -5)))
    return master(dense(compress(x, -16, 3)), -23, .90, tail=.2)


# ---------------------------------------------------------------------------------------------- using an item (ADR 023 S7)

# Played in the own ears when a use starts and stopped when it is cancelled, so each ends inside its use time:
# bandage 3 s, medkit 6 s, food and drink 2 s (D7 to D10).
BANDAGE, EAT, DRINK = "surv/applying bandage to wound", "surv/eating", "surv/drinking"


def player_bandage(v):
    x = lay(BANDAGE + (" 4", " 5", " 2")[v], low=120, out=.25)
    return master(x, -22, 2.85, tail=.3, start=-24)


def player_medkit(v):
    """The kit unzipped, a dressing wound on, the kit zipped shut."""
    x = mix(lay("surv/opening zipper" + ("", " 5")[v], gain=-3, low=150, out=.08),
            (.9, lay(BANDAGE + (" 9", " 3")[v], low=120, out=.25)[: secs(3.6)]),
            (4.6, lay("surv/closing zipper" + (" 2", " 3")[v], gain=-4, low=150, out=.08)))
    return master(x, -22, 5.8, tail=.3, start=-24)


def player_eat(v):
    x = lay(EAT + (" 5", " 7", " 8")[v], low=90, out=.2)
    return master(x, -22, 1.9, tail=.25, start=-24)


def player_drink(v):
    x = lay(DRINK + (" 6", " 11")[v], low=90, out=.2)
    return master(x, -22, 1.9, tail=.25, start=-24)


# ---------------------------------------------------------------------------------------------- infected

def rot(x, seed, rattle=28, depth=.5, drive=8, breath=-20, size=1.0, low=110, nasal=2.0):
    """From animal to a dead man's throat: loose folds that flap, a human vowel, air that leaks, and dirt."""
    r = rng(seed)
    knots = np.arange(0, len(x) + 900, 900)
    rate = rattle * (1 + .35 * np.interp(np.arange(len(x)), knots, r.standard_normal(len(knots)).clip(-1.5, 1.5)))
    flap = np.abs(np.cos(np.pi * np.cumsum(rate) / SR)) ** .7
    x = hp(x, low) * (1 - depth * .6 * (1 - flap))
    leak = bp(r.standard_normal(len(x)), 1400, 5200, 1) * envelope(x, .004, .05) * (1 - depth * .5 * (1 - flap))
    x = clip(x * 2, drive, .3) * (1 - depth * (1 - flap)) + leak * db(breath) * 4
    for f, g, q in ((620, 4, 1.6), (1150, 4, 1.8), (2500, 3 + nasal, 1.6), (300, -2, 1.0)):
        x = eq(x, f * size, g, q)
    return x


def throat(*voices):
    """A blend of voices, all from their onset and at the same loudness: (name, semitones, dB, from, to)."""
    return mix(*[lay(name, a, b, semi=semi, gain=gain, voice=True, start=-18, out=.06) for name, semi, gain, a, b in voices])


def swell(x, attack, length, release, sag=-6):
    t = min(len(x) / SR, length)
    return shape(x[: secs(t)], [(0, -10 if attack > .02 else 0), (attack, 0), (t - release, sag), (t, -50)])


def land(x, seed, gain=-17):
    """A voice outdoors: a little of it comes back."""
    return mix(x, (.02, wet(hp(x, 250), air(seed, ((.06, .5), (.14, .35), (.24, .2)), .9, bright=2400, length=.6), gain)))


def z_breath(v):
    m, semi = (("mon/medium monster breathing 02", 5), ("mon/medium monster breathing 03", 4), ("mon/large monster breathing 02", 6), ("mon/small monster breathing 03", 3))[v]
    x = throat((f"inf/breath_0{v + 1}", (-1, 1, -2, 0)[v], 0, None, None), (m, semi, -5, None, None), (m, semi - 2, -8, None, None))
    return master(rot(x, f"br{v}", 17 + 3 * v, .75, 4, -10, low=170, nasal=3), -24, (1.35, 1.5, 1.3, 1.4)[v], tail=.3, start=-28, rise=.02, floor=-40)


def z_groan(v):
    i, g, semi = ((1, "large monster growls 04", 5), (2, "large monster growls 02", 4), (4, "small monster growls 02", -1), (5, "large monster growls 05", 6), (3, "small monster growls 05", -2))[v]
    x = throat((f"inf/groan_0{i}", (1, 2, 1, 2, 3)[v], 0, None, None), ("mon/" + g, semi, -5, None, None))
    x = glide(x, ([(0, -1), (.3, 1), (1, -3)], [(0, 1), (1, -3)], [(0, -2), (.4, 1), (1, -1)], [(0, 1.5), (.5, 0), (1, -4)], [(0, -1), (.6, 1.5), (1, -2)])[v])
    return master(rot(swell(x, .12, 1.5, .45), f"gr{v}", (24, 19, 30, 22, 27)[v], .5, 7, -17), -20.5, (1.5, 1.45, 1.5, 1.35, 1.5)[v], tail=.35, start=-26, rise=.012, floor=-40)


def z_alert(v):
    g, semi = (("small monster growls 03", 1), ("small monster growls 07", -1), ("small monster growls 04", 2), ("small monster growls 06", 2))[v]
    x = throat((f"inf/alert_0{v + 1}", 3, 0, .04, None), ("mon/" + g, semi, -2, None, None), ("gore/male screams 4", -5, -9, (0, .40, .78, .40)[v], (.17, .60, 1.0, .60)[v]))
    x = glide(x, ([(0, -3), (.25, 2), (1, 0)], [(0, -4), (.35, 3), (1, 1)], [(0, 0), (.2, 3), (1, -2)], [(0, -2), (.5, 3), (1, 2)])[v])
    x = shape(rot(swell(x, .03, 1.15, .30, -3), f"al{v}", 34, .45, 9, -18, size=1.05), ([(0, -2), (.08, 0), (.5, -4), (1.1, -9)], [(0, -8), (.45, 0), (.8, -2), (1.1, -10)], [(0, 0), (.2, -1), (1.1, -9)], [(0, -6), (.3, -2), (.6, 0), (1.1, -8)])[v])
    return master(land(x, f"al{v}"), -18.5, (1.3, 1.2, 1.35, 1.15)[v], tail=.35, start=-18, rise=.004, floor=-40)


def z_scream(v):
    name, semi, a, b = (("gore/male screams 4", -4, 1.17, 2.0), ("gore/male screams 7", -5, .03, 1.4), ("gore/male screams 9", -3, .1, 1.5))[v]
    x = throat((name, semi, 0, a, b), (name, semi - 4.8, -5, a, b), (f"inf/scream_0{v + 1}", 4, -2, None, None),
               ("mon/small monster growls 0" + ("1", "7", "3")[v], 3, -3, None, None))
    x = glide(x, ([(0, -5), (.12, 1), (.7, 2), (1, -4)], [(0, -4), (.2, 2), (1, -3)], [(0, -2), (.1, 2), (.5, 0), (1, -5)])[v])
    x = shape(rot(swell(x, .03, 1.2, .30, -3), f"sc{v}", 41, .5, 11, -18, size=1.12), ([(0, -3), (.10, 0), (.5, -2), (1.2, -9)], [(0, -8), (.35, 0), (.8, -2), (1.2, -10)], [(0, 0), (.3, -2), (.6, -1), (1.2, -10)])[v])
    return master(land(x, f"sc{v}", -15), -17.5, 1.5, tail=.4, start=-18, rise=.004, floor=-40)


def z_snarl(v):
    g, semi, a = (("small monster attack 01", 0, .12), ("medium monster growls 05", 3, .03), ("small monster attack 08", -1, .15), ("medium monster growls 04", 4, .04), ("small monster attack 06", 1, .08))[v]
    x = throat((f"inf/snarl_0{v + 1}", (1, 2, 0, 1, 2)[v], 0, None, None), ("mon/" + g, semi, 0, a, None))
    x = glide(x, [(0, -2), (.25, (2, 1, 3, 2, 1)[v]), (1, -3)])
    x = shape(rot(swell(x, .012, .72, .22, -4), f"sn{v}", (44, 36, 48, 33, 40)[v], .55, 9, -16), ([(0, 0), (.06, 0), (.6, -14)], [(0, -2), (.12, 0), (.6, -14)], [(0, -5), (.22, 0), (.7, -12)], [(0, 0), (.05, 0), (.25, -9), (.6, -14)], [(0, 0), (.1, -5), (.22, 0), (.6, -14)])[v])
    return master(x, -18, (.62, .60, .70, .58, .55)[v], tail=.18, start=-16, rise=.003, floor=-40)


def z_heavy(v):
    g, semi, a = (("large monster attack 01", 3, .12), ("large monster attack 02", 4, .1), ("medium monster attack 03", 1, .08), ("large monster attack 04", 3, .05))[v]
    x = glide(throat((f"inf/heavy_0{v + 1}", 0, 0, None, None), ("mon/" + g, semi, 1, a, None)), [(0, -1), (.4, 1), (1, -4)])
    x = shape(rot(swell(x, .015, .95, .28, -4), f"he{v}", 26, .55, 10, -18, size=.92, low=85), [(0, -2), (.06 + .04 * v, 0), (.4, -5), (.9, -14)])
    return master(land(x, f"he{v}", -19), -17, 1.0, tail=.3, start=-16, rise=.003, floor=-40)


def z_pain(v):
    g, semi, a = (("small monster grunt (gets hit) 03", -1, .03), ("medium monster grunt (gets hit) 03", 3, .02), ("small monster grunt (gets hit) 05", -2, .08),
                  ("medium monster grunt (gets hit) 01", 4, .12), ("small monster grunt (gets hit) 02", 0, .08))[v]
    x = glide(throat((f"inf/pain_0{v + 1}", (2, 1, 3, 2, 1)[v], 0, None, None), ("mon/" + g, semi, 0, a, None)), [(0, 3), (.3, 0), (1, -5)])
    return master(rot(swell(x, .006, .50, .18, -6), f"pa{v}", 38, .4, 9, -16, size=1.05), -18, (.42, .46, .38, .44, .40)[v], tail=.14, start=-14, rise=.002, floor=-40)


def z_death(v):
    g, semi = (("medium monster death 02", 3), ("large monster death 02", 5), ("small monster death 02", -2), ("large monster death 01", 5))[v]
    x = glide(throat((f"inf/death_0{v + 1}", 1, 0, None, None), ("mon/" + g, semi, -2, None, None)), [(0, 3), (.2, 1), (1, -7)])
    guts = ("gore/eating guts 5", "gore/eating guts 3", "gore/eating guts 2", "gore/ripping guts out of body 7")[v]
    x = unit(rot(swell(x, .01, 1.5, .55, -8), f"de{v}", 20, .65, 8, -14, size=.96))
    x = mix(x, (.35, lay(guts, semi=-4, voice=True, gain=-9, high=2500, out=.2)[: secs(1.0)]))
    return master(x, -19, (1.45, 1.5, 1.35, 1.5)[v], tail=.45, start=-18, rise=.003, floor=-40)


def z_swing(v):
    x = mix(peak_at(.12, lay(f"inf/swing_0{v + 1}", semi=-2, start=-30)), peak_at(.12, lay("surv/torch swing " + ("5", "3", "4", "2")[v], semi=4, low=70, start=-30, gain=-4)),
            whoosh(f"zsw{v}", .32, .12, 240, 1250 + 150 * v, -4), (.02, cloth(v + 2, .18, -12, semi=-2)))
    return master(x, -23, .34, tail=.12, start=-26, rise=.003)


def z_bite(v):
    growl = lay("mon/small monster attack 0" + ("7", "4", "6")[v], .1, voice=True, gain=2)[: secs(.4)]
    x = mix(lay(f"inf/bite_0{v + 1}", semi=-2), lay("gore/skull crashed " + ("2", "1", "2")[v], semi=(4, 5, 1)[v], gain=-5, low=250, env=[(0, 0), (.05, -5), (.15, -35)]),
            lay(B + " 12", gain=-6, high=1200, env=[(0, 0), (.1, -30)]), (.02, growl),
            (.06, lay("gore/eating guts " + ("1", "4", "1")[v], (.0, .45, .30)[v], semi=-2, gain=-2, env=[(0, 0), (.25, -8), (.42, -36)], start=-12)))
    return master(transient(x, 3), -17, .46, tail=.15, start=-14, floor=-42)


def z_impact(v):
    x = mix(lay(f"inf/impact_0{v + 1}"), lay(B + (" 10", " 6", " 11", " 9")[v], low=55, high=3000, env=[(0, 0), (.08, -6), (.24, -36)]),
            lay(WET + ("9", "8", "3", "10")[v], semi=-4, gain=-9, low=300), thump(140, 58, .035, gain=-3), snap(f"zi{v}", .0016, 1200, -8))
    return master(transient(x, 3), -15.5, .30, tail=.12, start=-14)


def z_sever(v):
    x = mix(lay(f"inf/sever_0{v + 1}"), lay(AXE + ("9", "7", "5", "8")[v], semi=-4, gain=-2, low=120), (.03, lay("gore/ripping flesh " + ("9", "5", "6", "7")[v], semi=-5, gain=-3, start=-12, out=.1)),
            thump(150, 56, .04, gain=-3), lay("surv/wood break" + (" 3", "", " 4", " 9")[v], (.28, .28, .30, .22)[v], semi=1, gain=-4, low=400, env=[(0, 0), (.12, -35)]))
    return master(transient(x, 3), -15.5, .55, tail=.18, start=-14)


def z_fall(v):
    name, at = (("surv/body fall 2", None), ("surv/body fall 8", None), ("surv/body fall 3", .12), ("surv/body fall 5", None))[v]
    x = mix(lay(name, at, semi=-2, start=-14, env=[(0, 0), (.25, -8), (.6, -36)]), lay(f"inf/fall_0{v + 1}", gain=-2), thump(115, 48, .05, gain=-3), (.05, cloth(v, .22, -11, semi=-3)),
            (.12 + .03 * v, lay("surv/digging " + ("21", "16", "11", "12")[v], gain=-15, env=[(0, 0), (.3, -30)])))
    return master(x, -19, .58, tail=.2, start=-14)


BARE = "surv/footsteps walking barefoot (dirt)"


def z_step(v):
    x = mix(lay(f"inf/step_0{v + 1}", gain=-2), lay(BARE + ("", " 2", " 3", " 4", " 3")[v], semi=(-2, -3, -1, -3, -4)[v], gain=-3, env=[(0, 0), (.08, -6), (.22, -36)]),
            (.04, lay(f"inf/scuff_0{v + 1}", gain=-14, env=[(0, 0), (.18, -30)])))
    return master(x, -28, .24, tail=.1, start=-16, low=55)


def z_run(v):
    x = mix(lay(f"inf/run_0{v + 1}", gain=-1), lay(DIRT + ("9", "12", "5", "13", "3")[v], semi=-2, gain=-3, low=60, env=[(0, 0), (.07, -5), (.2, -36)]),
            lay(BARE + (" 2", " 3", " 4", " 2", " 3")[v], semi=(1, 2, 0, -1, 3)[v], gain=-9, env=[(0, 0), (.12, -30)]), thump(120, 66, .018, gain=-8))
    return master(transient(x, 3), -26, .23, tail=.09, start=-16, low=55)


def z_scuff(v):
    x = mix(lay(f"inf/scuff_0{v + 1}"), lay("surv/digging " + ("23", "18", "22", "14")[v], semi=-2, gain=-5, env=[(0, -3), (.06, 0), (.3, -36)]),
            (.03, lay("surv/footsteps grass (walking) " + ("3", "5", "7", "9")[v], gain=-12, high=6000, env=[(0, 0), (.25, -30)])))
    return master(x, -29, .32, tail=.14, start=-20, rise=.001)


def z_palm(v):
    x = mix(lay(f"inf/palm_0{v + 1}", gain=-1), lay(WET + ("10", "6", "8", "9")[v], semi=-6, gain=-11, low=200, high=5000, env=[(0, 0), (.12, -34)]),
            lay(B + (" 13", " 5", "", " 6")[v], semi=2, gain=-5, low=70, high=1500, env=[(0, 0), (.12, -32)]))
    return master(x, -25, .23, tail=.09, start=-16)


def z_drag(v):
    x = mix(lay(f"inf/drag_0{(1, 4, 6, 2)[v]}", start=-18), lay("surv/digging " + ("4", "20", "12", "2")[v], semi=-3, gain=-6, env=[(0, 0), (.3, -8), (.6, -30)]), (.08, cloth(v, .4, -9, semi=-4)),
            (.02, lay("surv/dragging stone 9", (.1, .2, .3, .15)[v], (.6, .7, .78, .6)[v], semi=3, gain=-9, low=140, out=.2)))
    return master(x, -26, (.68, .70, .62, .58)[v], tail=.22, start=-20, rise=.002, low=60)


# ---------------------------------------------------------------------------------------------- the set

def catalogue():
    """id -> (variants, recipe, when to start it or None)"""
    c = {}
    for w in GUNS:
        c[f"sfx.weapon.{w}.fire"] = (4, lambda v, w=w: fire(w, v), None)
        c[f"sfx.weapon.{w}.far"] = (2, lambda v, w=w: far(w, v), None)
        c[f"sfx.weapon.{w}.dryfire"] = (2, lambda v, w=w: dryfire(w, v), None)
        c[f"sfx.weapon.{w}.equip"] = (2, lambda v, w=w: equip(w, v), None)
        if w != "shotgun_pump":
            c[f"sfx.weapon.{w}.reload"] = (2, lambda v, w=w: reload(w, v), "starts with the tactical reload; the empty one is slower by 1.2: play at pitch 0.83" if w == "sniper_bolt" else
                                           "starts with the reload, tactical or empty: the magazine goes out and in at the same time in both")
    for w, at in (("pistol_light", "1.38"), ("ar_carbine", "1.93"), ("ar_battle", "2.07")):
        c[f"sfx.weapon.{w}.rack"] = (1, lambda v, w=w: rack(w, v), f"extra id: only on an empty reload, {at} s after its start (0.69 of it)")
    c["sfx.weapon.shotgun_pump.shell"] = (4, shell, "the round snaps in 0.10 s after the start: start it 0.15 s into the per round stage")
    c["sfx.weapon.shotgun_pump.cycle"] = (2, pump, "0.25 s after the shot (0.12 + 0.22 * cycle length in WeaponPoseModel)")
    c["sfx.weapon.sniper_bolt.cycle"] = (2, bolt, "0.30 s after the shot (0.12 + 0.22 * cycle length in WeaponPoseModel)")
    c["sfx.weapon.melee_fireaxe.fire"] = (4, axe_fire, "starts with the wind up; loudest at 0.28 s")
    c["sfx.weapon.melee_fireaxe.contact"] = (4, axe_contact, None)
    c["sfx.weapon.melee_fireaxe.wall"] = (3, axe_wall, None)
    c["sfx.weapon.melee_fireaxe.equip"] = (2, axe_equip, None)
    for name, n, f in (("impact.flesh", 5, impact_flesh), ("impact.head", 4, impact_head), ("impact.sever", 4, impact_sever), ("impact.world", 5, impact_world),
                       ("hit.body", 3, hit_body), ("hit.head", 2, hit_head), ("hit.kill", 2, hit_kill), ("hit.helmet", 3, hit_helmet), ("hit.blocked", 2, hit_blocked), ("glass.break", 4, glass_break), ("player.hurt", 4, player_hurt), ("player.death", 2, player_death),
                       ("player.step", 6, step), ("player.step_hard", 6, step_hard), ("player.jump", 2, player_jump), ("player.land", 3, player_land),
                       ("player.bandage", 3, player_bandage), ("player.medkit", 2, player_medkit), ("player.eat", 3, player_eat), ("player.drink", 2, player_drink),
                       ("loot.pickup", 3, loot_pickup), ("loot.ammo", 2, loot_ammo), ("loot.drop", 2, loot_drop), ("loot.thud", 3, loot_thud), ("loot.open", 2, loot_open),
                       ("zombie.breath", 4, z_breath), ("zombie.groan", 5, z_groan), ("zombie.alert", 4, z_alert), ("zombie.scream", 3, z_scream), ("zombie.snarl", 5, z_snarl),
                       ("zombie.heavy", 4, z_heavy), ("zombie.pain", 5, z_pain), ("zombie.death", 4, z_death), ("zombie.swing", 4, z_swing), ("zombie.bite", 3, z_bite),
                       ("zombie.impact", 4, z_impact), ("zombie.sever", 4, z_sever), ("zombie.fall", 4, z_fall), ("zombie.step", 5, z_step), ("zombie.run", 5, z_run),
                       ("zombie.scuff", 4, z_scuff), ("zombie.palm", 4, z_palm), ("zombie.drag", 4, z_drag)):
        c["sfx." + name] = (n, f, None)
    return c


BANDS = ((0, 120), (120, 500), (500, 2000), (2000, 6000), (6000, 22050))


def measure(x):
    power = np.abs(np.fft.rfft(x)) ** 2
    f = np.fft.rfftfreq(len(x), 1 / SR)
    a = np.abs(x)
    top = a.max()
    p10, p90 = int(np.argmax(a > .1 * top)), int(np.argmax(a > .9 * top))
    level = ndimage.uniform_filter1d(x * x, secs(.01))
    loud = np.nonzero(ndimage.maximum_filter1d(a, 45) > db(-50) * top)[0]
    return dict(seconds=round(len(x) / SR, 3), loudness=round(float(loudness(x)), 1), peak=round(float(20 * np.log10(top)), 1), crest=round(float(20 * np.log10(top / np.sqrt((x ** 2).mean()))), 1),
                attack_ms=round(p10 / SR * 1000, 2), rise_ms=round((p90 - p10) / SR * 1000, 2), decay20_s=round(float(np.nonzero(level > .01 * level.max())[0][-1] / SR), 3),
                first30_percent=round(float(100 * (x[: secs(.03)] ** 2).sum() / (x ** 2).sum())), bands_percent=[round(float(100 * power[(f >= lo) & (f < hi)].sum() / power.sum())) for lo, hi in BANDS],
                longest_silence_s=round(float(np.diff(np.concatenate([[0], loud, [len(x)]])).max() / SR), 3), ends=round(float(max(a[0], a[-1])), 4), dc=round(float(abs(x.mean())), 5))


def write_wav(path, x):
    with wave.open(path, "wb") as f:
        f.setnchannels(1)
        f.setsampwidth(2)
        f.setframerate(SR)
        f.writeframes(np.round(np.clip(x, -1, 1) * 32767).astype("<i2").tobytes())


# ---------------------------------------------------------------------------------------------- reels

def reels(out, folder):
    """The set as the game plays it: every file at volume 1, the bus turned down, then a limiter."""
    names = [f for f in os.listdir(out) if f.endswith(".wav")]

    def take(name, v=0):
        return read_wav(os.path.join(out, f"{name}_{v % sum(f.startswith(name + '_') for f in names) + 1:02d}.wav"))

    def render(name, events, gain=-5):
        x = np.zeros(secs(max(t + len(sound) / SR for t, sound, _ in events) + .3))
        for t, sound, g in events:
            x[secs(t): secs(t) + len(sound)] += sound * db(g + gain)
        write_wav(os.path.join(folder, name), limit(x, .97))
        print(f"{name}: {len(x) / SR:.1f} s, peak before the limiter {20 * np.log10(np.abs(x).max()):+.1f} dBFS, {100 * np.mean(np.abs(x) > 1):.3f} % of samples over")

    t, ev = .3, []
    for w, gap, n in (("pistol_light", .2, 3), ("pistol_heavy", .42, 3), ("ar_carbine", 60 / 700, 8), ("ar_battle", .12, 6), ("shotgun_pump", .857, 3), ("sniper_bolt", 1.333, 2)):
        s = f"sfx.weapon.{w}."
        ev.append((t, take(s + "equip"), 0))
        t += .9
        for i in range(n):
            ev.append((t, take(s + "fire", i), 0))
            if not GUNS[w]["clack"]:
                ev.append((t + (.25 if w == "shotgun_pump" else .30), take(s + "cycle", i), 0))
            t += gap
        t += .9
        ev.append((t, take(s + "far"), 0))
        t += 1.7
        if w == "shotgun_pump":
            ev += [(t + .55 * i + .15, take(s + "shell", i), 0) for i in range(4)]
            t += 2.6
        else:
            ev.append((t, take(s + "reload"), 0))
            t += 3.3 if w == "sniper_bolt" else 2.7
        ev.append((t, take(s + "dryfire"), 0))
        t += .8
    for i in range(3):
        s = "sfx.weapon.melee_fireaxe."
        ev += [(t, take(s + "fire", i), 0), (t + .325, take(s + ("contact", "contact", "wall")[i], i % 2), 0)]
        t += 1.1
    render("reel_weapons.wav", ev)

    t, ev = .3, []
    for z in "breath groan alert scream snarl heavy pain death swing bite impact sever fall step run scuff palm drag".split():
        walk = z in ("step", "run")
        for i in range(4 if walk else 2):
            x = take("sfx.zombie." + z, i)
            ev.append((t, x, 6))
            t += len(x) / SR + (.12 if walk else .25)
        t += .35
    render("reel_zombies.wav", ev, -2)

    ev, z, w, r = [], "sfx.zombie.", "sfx.weapon.", np.random.default_rng(5)
    for at, name, v, g in ((.2, z + "groan", 0, -3), (1.3, z + "alert", 1, 0), (1.5, z + "breath", 1, -4), (2.4, z + "scream", 0, 0), (3.1, z + "snarl", 1, -2), (4.16, z + "pain", 0, 0),
                           (5.0, "sfx.impact.head", 0, 0), (5.0, "sfx.hit.head", 0, 0), (5.02, "sfx.hit.kill", 0, 0), (5.1, z + "death", 0, 0), (5.7, z + "fall", 0, 0), (5.7, z + "heavy", 0, 0),
                           (5.95, z + "swing", 0, 0), (6.1, z + "impact", 0, 0), (6.1, "sfx.player.hurt", 0, 0), (6.5, w + "ar_carbine.reload", 0, 0), (8.8, w + "shotgun_pump.equip", 0, 0),
                           (9.0, z + "alert", 2, -4), (9.5, w + "shotgun_pump.fire", 0, 0), (9.52, "sfx.impact.sever", 0, 0), (9.53, "sfx.hit.body", 0, 0), (9.55, z + "pain", 2, 0),
                           (9.75, w + "shotgun_pump.cycle", 0, 0), (10.6, z + "snarl", 3, 0), (11.1, w + "shotgun_pump.fire", 1, 0), (11.12, "sfx.impact.head", 1, 0), (11.12, "sfx.hit.kill", 1, 0),
                           (11.35, w + "shotgun_pump.cycle", 1, 0), (11.7, z + "fall", 1, 0), (12.2, w + "sniper_bolt.far", 0, 0), (12.9, z + "groan", 3, -5), (13.4, w + "pistol_light.far", 0, 0),
                           (14.3, "sfx.loot.pickup", 0, 0), (14.75, "sfx.loot.ammo", 0, 0)):
        ev.append((at, take(name, v), g))
    for i in range(22):
        ev.append((.2 + i * .33 if i < 11 else 7.2 + (i - 11) * .33, take("sfx.player.step", int(r.integers(6))), 0))
        ev.append((1.6 + i * .24, take(z + "run", int(r.integers(5))), -3))
    for start, n in ((3.5, 8), (4.7, 4)):
        for i in range(n):
            at = start + i * 60 / 700
            ev.append((at, take(w + "ar_carbine.fire", i), 0))
            if i % 2:
                ev.append((at + .012, take("sfx.impact.world", i // 2), -6))
            else:
                ev += [(at + .012, take("sfx.impact.flesh", i // 2), 0), (at + .02, take("sfx.hit.body", i // 2), 0)]
    render("reel_fight.wav", ev)

    burst, every = np.zeros(secs(1.6)), 60 / 700
    for i in range(8):
        x = take("sfx.weapon.ar_carbine.fire", i)
        burst[secs(i * every): secs(i * every) + len(x)] += x
    level = 10 * np.log10(ndimage.uniform_filter1d(burst ** 2, secs(.008)) + 1e-9)
    dips = [level[secs(i * every): secs(i * every + .02)].max() - level[secs(i * every - .012): secs(i * every - .005)].mean() for i in range(1, 8)]
    print(f"700 rpm burst: peak {20 * np.log10(np.abs(burst).max()):+.1f} dBFS at volume 1, {100 * np.mean(np.abs(burst[: secs(.69)]) > 1):.2f} % of samples over, "
          f"each shot stands {min(dips):.1f} to {max(dips):.1f} dB over what is left of the last")


def main():
    global LIB
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("packs")
    p.add_argument("out")
    p.add_argument("--voices")
    p.add_argument("--previews")
    p.add_argument("--only", default="")
    a = p.parse_args()
    LIB = Library(a.packs, a.voices or os.path.join(a.packs, "..", "Infected"))
    os.makedirs(a.out, exist_ok=True)
    book, done = catalogue(), {}
    path = os.path.join(a.out, "manifest.json")
    if a.only and os.path.exists(path):
        with open(path, encoding="utf-8") as f:
            done = json.load(f)["sounds"]
    for sound, (count, make, sync) in book.items():
        if not sound.startswith(a.only):
            continue
        files = []
        for v in range(count):
            LIB.used = set()
            x = make(v)
            name = f"{sound}_{v + 1:02d}.wav"
            write_wav(os.path.join(a.out, name), x)
            files.append(dict(file=name, **measure(np.round(x * 32767) / 32767), sources=sorted(LIB.used)))

        def mean(key):
            return round(float(np.mean([f[key] for f in files])), 2)

        done[sound] = dict(count=count, seconds=round(sum(f["seconds"] for f in files), 2), loudness=mean("loudness"), peak=max(f["peak"] for f in files), crest=mean("crest"), files=files)
        if sync:
            done[sound]["sync"] = sync
        bands = np.mean([f["bands_percent"] for f in files], axis=0).round().astype(int).tolist()
        print(f"{sound:40s} x{count} {mean('seconds'):5.2f}s {mean('loudness'):6.1f} pk{done[sound]['peak']:5.1f} cr{mean('crest'):5.1f} at{max(f['attack_ms'] for f in files):5.1f} "
              f"rise{mean('rise_ms'):6.1f} d20 {mean('decay20_s'):.2f} 30ms{mean('first30_percent'):3.0f}% {bands}")
    done = {k: done[k] for k in book if k in done}
    total, number = sum(m["seconds"] for m in done.values()), sum(m["count"] for m in done.values())
    with open(path, "w", encoding="utf-8") as f:
        json.dump(dict(format="mono 44100 Hz 16 bit", loudness_measure="K-weighted level of the loudest 0.2 s (LUFS scale)", bands_hz=BANDS, files=number, seconds=round(total, 1), sounds=done), f, indent=1)
    print(f"{number} files, {total:.1f} s")
    if a.previews:
        os.makedirs(a.previews, exist_ok=True)
        reels(a.out, a.previews)


if __name__ == "__main__":
    main()
