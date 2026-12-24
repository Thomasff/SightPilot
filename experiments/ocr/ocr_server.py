"""Local text recognition as a child process for the desktop executor (experiments/desktop/pixels.py, Reader).
PP-OCRv6 small through RapidOCR + onnxruntime on CPU, in its own environment (.lab/env/rapidocr).
One JSON request per line on stdin: {"png": base64 PNG}; one reply per line: {"lines": [{"text", "box", "score"}]},
box as [left, top, right, bottom] in the image's pixels, or {"error": "..."}.
Det.limit_type=max: the default upscales small crops to 736 pixels and made a single cell 15x slower (README)."""
import base64
import io
import json
import sys

from PIL import Image
from rapidocr import RapidOCR

MODELS = r"E:\Develop\models\RapidAI\RapidOCR"
THREADS = 4   # leave the rest of the CPU to the user and the model client


def main():
    engine = RapidOCR(params={
        "Global.model_root_dir": MODELS, "Global.use_cls": False, "Global.log_level": "error",
        "Det.limit_type": "max", "Det.limit_side_len": 2000,
        "EngineConfig.onnxruntime.intra_op_num_threads": THREADS})
    engine(Image.new("RGB", (64, 32), "white"))   # load the models before the first real request
    print(json.dumps({"ready": True}), flush=True)
    for line in sys.stdin:
        try:
            img = Image.open(io.BytesIO(base64.b64decode(json.loads(line)["png"]))).convert("RGB")
            res = engine(img)
            out = []
            for text, points, score in zip(res.txts or (), res.boxes if res.boxes is not None else (), res.scores or ()):
                xs, ys = [p[0] for p in points], [p[1] for p in points]
                out.append(dict(text=text, box=[round(min(xs)), round(min(ys)), round(max(xs)), round(max(ys))],
                                score=round(float(score), 3)))
            reply = {"lines": out}
        except Exception as err:   # one bad request must not end the service
            reply = {"error": f"{type(err).__name__}: {err}"}
        print(json.dumps(reply), flush=True)   # ASCII escapes: the pipe encoding is not ours to pick


if __name__ == "__main__":
    main()
