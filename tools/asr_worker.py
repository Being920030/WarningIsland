#!/usr/bin/env python3
"""
实时字幕插件的本地识别进程（faster-whisper）。

插件通过 stdin/stdout 跟它说话，协议极简：
    << 4 字节小端长度 + 16k 单声道 s16le PCM >>
    >> 一行 UTF-8 文本（空行表示这段没听出内容）

由插件自己拉起，一般不用手动运行。手动调试：
    python asr_worker.py
环境变量：
    ASR_MODEL    tiny / base / small / medium / large-v3，默认 small
    HF_ENDPOINT  国内建议设 https://hf-mirror.com
"""

from __future__ import annotations

import os
import struct
import sys

if not os.environ.get("HF_ENDPOINT"):
    os.environ["HF_ENDPOINT"] = "https://hf-mirror.com"
os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")
os.environ.setdefault("KMP_DUPLICATE_LIB_OK", "TRUE")

import numpy as np  # noqa: E402
from faster_whisper import WhisperModel  # noqa: E402

import re

MODEL_NAME = os.environ.get("ASR_MODEL", "base")
# 提示词：写本节课的专有名词（课文名、人名、地名），专有名词准确率提升明显
PROMPT = os.environ.get("ASR_PROMPT", "").strip() or None
MIN_SECONDS = 3.0   # Whisper 太短的片段容易乱猜，统一补到 3 秒
MAX_SECONDS = 30.0

try:  # 繁简转换（可选）
    from opencc import OpenCC

    _cc = OpenCC("t2s")
except Exception:  # noqa: BLE001
    _cc = None


def to_simplified(text: str) -> str:
    return _cc.convert(text) if _cc is not None else text


def read_exact(stream, n: int) -> bytes:
    buf = b""
    while len(buf) < n:
        chunk = stream.read(n - len(buf))
        if not chunk:
            return buf
        buf += chunk
    return buf


def _flat(s) -> str:
    """去掉标点和空白，只留文字，用来比对是否在复读提示词。"""
    if not s:
        return ""
    return re.sub(r"[^\u4e00-\u9fffA-Za-z0-9]", "", s)


def transcribe(model: WhisperModel, audio: np.ndarray) -> str:
    seconds = len(audio) / 16000.0
    if seconds < MIN_SECONDS:
        pad = int((MIN_SECONDS - seconds) * 16000)
        audio = np.concatenate([audio, np.zeros(pad, dtype=np.float32)])
    elif seconds > MAX_SECONDS:
        audio = audio[: int(MAX_SECONDS * 16000)]

    segments, _ = model.transcribe(
        audio,
        language="zh",
        beam_size=1,
        vad_filter=True,
        condition_on_previous_text=False,
        no_speech_threshold=0.5,
        without_timestamps=True,
        hotwords=PROMPT,
    )
    segments = list(segments)
    if not segments:
        return ""

    # 整段都被判成“没人说话”，多半是环境噪声，丢掉，避免幻听
    if min(seg.no_speech_prob for seg in segments) > 0.6:
        return ""

    text = "".join(seg.text for seg in segments).strip()
    # 连续重复同一个字 4 次以上，基本是幻觉（“丝丝丝丝”）
    if re.search(r"(.)\1{3,}", text):
        return ""
    # 同一段短语重复 3 次以上，是提示词被回读的典型症状
    for size in (4, 5, 6):
        for i in range(0, max(0, len(text) - size)):
            piece = text[i:i + size]
            if text.count(piece) >= 3:
                return ""
    if len(text) < 2:
        return ""

    # 整段跟专业词提示高度雷同 —— 模型把提示词原样吐了出来
    flat_text, flat_prompt = _flat(text), _flat(PROMPT)
    if flat_prompt and len(flat_text) <= len(flat_prompt) + 6:
        grams = {flat_prompt[i:i + 3] for i in range(len(flat_prompt) - 2)}
        hit = sum(1 for i in range(len(flat_text) - 2) if flat_text[i:i + 3] in grams)
        if hit / max(1, len(flat_text) - 2) >= 0.7:
            return ""

    return to_simplified(text)


def main() -> None:
    print(f"加载模型 {MODEL_NAME} …", file=sys.stderr, flush=True)
    model = WhisperModel(MODEL_NAME, device="cpu", compute_type="int8")
    print("READY", file=sys.stderr, flush=True)

    stdin = sys.stdin.buffer
    stdout = sys.stdout

    while True:
        header = read_exact(stdin, 4)
        if len(header) < 4:
            break
        size = struct.unpack("<I", header)[0]
        if size == 0:
            stdout.write("\n")
            stdout.flush()
            continue
        payload = read_exact(stdin, size)
        audio = np.frombuffer(payload, dtype=np.int16).astype(np.float32) / 32768.0

        text = ""
        try:
            text = transcribe(model, audio)
        except Exception as exc:  # noqa: BLE001
            print(f"识别失败：{exc}", file=sys.stderr, flush=True)

        stdout.write(text.replace("\n", " ") + "\n")
        stdout.flush()


if __name__ == "__main__":
    main()
