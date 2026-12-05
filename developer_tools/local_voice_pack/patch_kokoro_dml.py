import argparse
import sys

import numpy as np
import onnx
import onnxruntime as ort


def rewrite(model):
    changed = []
    for node in model.graph.node:
        if node.op_type != "ConvTranspose":
            continue
        attrs = {a.name: a for a in node.attribute}
        if "output_padding" not in attrs or "pads" not in attrs:
            continue
        out_pad = list(attrs["output_padding"].ints)
        pads = list(attrs["pads"].ints)
        rank = len(out_pad)
        if rank == 0 or len(pads) != 2 * rank or any(p < 0 for p in out_pad):
            continue
        ends = pads[rank:]
        if any(op > e for op, e in zip(out_pad, ends)):
            raise SystemExit(f"{node.name}: output_padding larger than the end pad; cannot rewrite safely")
        new_pads = pads[:rank] + [e - op for e, op in zip(ends, out_pad)]
        attrs["pads"].ints[:] = new_pads
        node.attribute.remove(attrs["output_padding"])
        changed.append(f"{node.name}: pads {pads} + output_padding {out_pad} -> pads {new_pads}")
    return changed


def run(path, ids, style, speed):
    so = ort.SessionOptions()
    so.graph_optimization_level = ort.GraphOptimizationLevel.ORT_DISABLE_ALL
    s = ort.InferenceSession(path, so, providers=["CPUExecutionProvider"])
    return s.run(None, {"input_ids": ids, "style": style, "speed": speed})[0]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--model", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--voice", required=True)
    a = ap.parse_args()

    model = onnx.load(a.model)
    changed = rewrite(model)
    if not changed:
        raise SystemExit("No ConvTranspose with output_padding found; the upstream model changed. Check it by hand.")
    for line in changed:
        print(line)
    onnx.save(model, a.out)

    voice = np.fromfile(a.voice, dtype=np.float32).reshape(-1, 1, 256)
    rng = np.random.default_rng(7)
    worst = 0.0
    hello_world = [50, 156, 86, 54, 31, 16, 65, 156, 87, 123, 54, 46, 5]
    cases = [hello_world] + [rng.integers(16, 158, size=n).tolist() for n in (12, 57, 160)]
    for tokens in cases:
        length = len(tokens)
        ids = np.array([[0, *tokens, 0]], dtype=np.int64)
        style = voice[length]
        speed = np.ones(1, dtype=np.float32)
        before = run(a.model, ids, style, speed).astype(np.float64)
        after = run(a.out, ids, style, speed).astype(np.float64)
        if before.shape != after.shape:
            raise SystemExit(f"length {length}: shape changed {before.shape} -> {after.shape}")
        if not np.array_equal(np.isnan(before), np.isnan(after)):
            raise SystemExit(f"length {length}: the patch changed where the output is not a number")
        finite = np.isfinite(before)
        diff = float(np.max(np.abs(before[finite] - after[finite]))) if finite.any() else 0.0
        worst = max(worst, diff)
        print(f"tokens {length}: {before.shape[-1]} samples, {int((~finite).sum())} non-finite in both, max difference {diff:.3g}")
    if not np.isfinite(run(a.out, np.array([[0, *hello_world, 0]], dtype=np.int64), voice[len(hello_world)], np.ones(1, dtype=np.float32))).all():
        raise SystemExit("The patched model gives non-finite audio for a real phrase.")
    if worst > 1e-4:
        raise SystemExit(f"Patched model differs from the original (max {worst:.3g}).")
    print("Patched model matches the original on the processor.")


if __name__ == "__main__":
    sys.exit(main())
