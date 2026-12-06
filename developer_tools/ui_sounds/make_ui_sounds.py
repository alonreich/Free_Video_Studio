import math
import os
import random
import struct
import sys
import wave

RATE = 44100
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.normpath(os.path.join(HERE, "..", "..", "src", "FreeVideoStudio.App", "Assets", "Sounds"))
CUES = ["click", "mark", "open", "close", "process", "error", "undo", "redo", "snap", "export", "drop", "warning"]


def read(name):
    with wave.open(os.path.join(OUT, name + ".wav")) as w:
        n = w.getnframes()
        ch = w.getnchannels()
        data = struct.unpack("<%dh" % (n * ch), w.readframes(n))
    return [sum(data[i:i + ch]) / (ch * 32768.0) for i in range(0, len(data), ch)]


def write(path, samples):
    peak = max(1e-9, max(abs(s) for s in samples))
    scale = min(1.0, 0.5 / peak)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(b"".join(struct.pack("<h", int(max(-1.0, min(1.0, s * scale)) * 32767)) for s in samples))


def resample(samples, factor):
    out = []
    pos = 0.0
    while pos < len(samples) - 1:
        i = int(pos)
        f = pos - i
        out.append(samples[i] * (1 - f) + samples[i + 1] * f)
        pos += factor
    return out


def trim(samples, seconds):
    n = int(RATE * seconds)
    s = samples[:n]
    fade = min(len(s), int(RATE * 0.01))
    for k in range(fade):
        s[len(s) - 1 - k] *= k / fade
    return s


def mix(*parts):
    n = max(len(p) for p in parts)
    return [sum(p[i] for p in parts if i < len(p)) for i in range(n)]


def delay(samples, seconds):
    return [0.0] * int(RATE * seconds) + samples


def tone(freq, seconds, attack, decay, harmonics=(1.0,), glide=0.0):
    n = int(RATE * seconds)
    out = []
    phase = 0.0
    for i in range(n):
        t = i / RATE
        f = freq * (1 + glide * t / max(seconds, 1e-6))
        phase += 2 * math.pi * f / RATE
        env = min(1.0, t / attack) if attack > 0 else 1.0
        env *= math.exp(-t / decay)
        out.append(env * sum(a * math.sin(phase * (k + 1)) for k, a in enumerate(harmonics)))
    return out


def tick(seconds, bright):
    rnd = random.Random(7)
    n = int(RATE * seconds)
    out = []
    prev = 0.0
    for i in range(n):
        t = i / RATE
        x = rnd.uniform(-1, 1)
        y = x - prev * (0.2 if bright else 0.9)
        prev = x
        out.append(y * math.exp(-t / (0.003 if bright else 0.008)))
    return out


SOFT = {
    "click": lambda: tone(520, 0.09, 0.004, 0.03),
    "mark": lambda: tone(660, 0.16, 0.005, 0.05, (1.0, 0.2)),
    "open": lambda: mix(tone(440, 0.3, 0.01, 0.12), delay(tone(660, 0.3, 0.01, 0.12), 0.07)),
    "close": lambda: mix(tone(660, 0.3, 0.01, 0.12), delay(tone(440, 0.3, 0.01, 0.12), 0.07)),
    "process": lambda: mix(tone(523, 0.5, 0.01, 0.2), delay(tone(659, 0.5, 0.01, 0.2), 0.1), delay(tone(784, 0.6, 0.01, 0.25), 0.2)),
    "error": lambda: mix(tone(330, 0.35, 0.01, 0.15, (1.0, 0.3)), delay(tone(277, 0.4, 0.01, 0.18, (1.0, 0.3)), 0.12)),
    "undo": lambda: tone(600, 0.14, 0.005, 0.05, glide=-0.25),
    "redo": lambda: tone(480, 0.14, 0.005, 0.05, glide=0.25),
    "snap": lambda: tone(900, 0.05, 0.002, 0.012),
    "export": lambda: mix(tone(392, 0.4, 0.01, 0.15), delay(tone(523, 0.45, 0.01, 0.18), 0.09)),
    "drop": lambda: tone(500, 0.2, 0.004, 0.07, (1.0, 0.25), glide=-0.15),
    "warning": lambda: mix(tone(494, 0.25, 0.01, 0.1), delay(tone(494, 0.25, 0.01, 0.1), 0.14)),
}

CRISP = {
    "click": lambda: mix(tick(0.03, True), tone(2400, 0.03, 0, 0.006)),
    "mark": lambda: mix(tick(0.04, True), tone(1760, 0.06, 0, 0.015, (1.0, 0.3))),
    "open": lambda: mix(tone(1320, 0.12, 0, 0.03), delay(tone(1760, 0.14, 0, 0.035), 0.05)),
    "close": lambda: mix(tone(1760, 0.12, 0, 0.03), delay(tone(1320, 0.14, 0, 0.035), 0.05)),
    "process": lambda: mix(tone(1047, 0.2, 0, 0.05), delay(tone(1319, 0.2, 0, 0.05), 0.07), delay(tone(1568, 0.3, 0, 0.08), 0.14)),
    "error": lambda: mix(tone(880, 0.12, 0, 0.04, (1.0, 0.5, 0.3)), delay(tone(740, 0.16, 0, 0.05, (1.0, 0.5, 0.3)), 0.1)),
    "undo": lambda: mix(tick(0.02, True), tone(1500, 0.07, 0, 0.02, glide=-0.3)),
    "redo": lambda: mix(tick(0.02, True), tone(1200, 0.07, 0, 0.02, glide=0.3)),
    "snap": lambda: tick(0.025, True),
    "export": lambda: mix(tone(1175, 0.15, 0, 0.04), delay(tone(1568, 0.2, 0, 0.05), 0.06)),
    "drop": lambda: mix(tick(0.03, False), tone(1100, 0.08, 0, 0.025, glide=-0.2)),
    "warning": lambda: mix(tone(1245, 0.1, 0, 0.03), delay(tone(1245, 0.1, 0, 0.03), 0.11)),
}


def current_extras():
    click, mark, open_, error = read("click"), read("mark"), read("open"), read("error")
    return {
        "undo": resample(mark, 0.84),
        "redo": resample(mark, 1.19),
        "snap": trim(resample(click, 1.5), 0.03),
        "export": trim(resample(open_, 1.12), 0.6),
        "drop": mix(resample(mark, 0.75), delay(resample(click, 1.2), 0.05)),
        "warning": trim(resample(error, 1.26), 0.45),
    }


def main():
    for name, samples in current_extras().items():
        write(os.path.join(OUT, name + ".wav"), samples)
    for style, table in (("soft", SOFT), ("crisp", CRISP)):
        for name in CUES:
            write(os.path.join(OUT, style, name + ".wav"), table[name]())
    print("wrote UI sounds to " + OUT)


if __name__ == "__main__":
    sys.exit(main())
