"""Transcribe local 16 kHz mono s16le PCM with Cohere Transcribe 2.0."""

import json
import os
import sys
from time import perf_counter
from unicodedata import east_asian_width


def fail(message):
    sys.exit(f"SUBTITLE_ERROR: {message}")


# Use only the native provider and backend modules installed by the host.
for key in ("TRANSCRIBE_LIBRARY", "TRANSCRIBE_NATIVE_PROVIDER", "TRANSCRIBE_BACKEND", "GGML_BACKEND_PATH"):
    os.environ.pop(key, None)

try:
    import numpy as np
    import transcribe_cpp as tc
except Exception as error:
    fail(f"无法加载识别组件（{type(error).__name__}），请检查 Python 环境和显卡驱动。")


SAMPLE_RATE = 16_000
SAMPLES_PER_MS = SAMPLE_RATE // 1000
FRAME = SAMPLE_RATE // 10


def quietest_cut(samples):
    frames = samples.reshape(-1, FRAME)
    energy = np.square(frames, dtype=np.float32).sum(axis=1)
    return int(energy.argmin()) * FRAME


def windows(samples):
    # Match the model's 30–35 s energy split while bounding memory and reporting progress per piece.
    start = 0
    while samples.size - start > 35 * SAMPLE_RATE:
        search = start + 30 * SAMPLE_RATE
        end = search + quietest_cut(samples[search:start + 35 * SAMPLE_RATE - FRAME])
        yield start, end
        start = end
    yield start, samples.size


def split_cues(result, offset, limit):
    # Alignment omits punctuation-only tokens. Slice the original transcript to keep them.
    text = result.text.strip()
    cursor = begin = 0
    start = end = None
    for word in result.words:
        token = word.text.strip()
        pos = text.find(token, cursor)
        if not token or pos < 0:
            continue
        left = offset + word.t0_ms
        right = min(limit, offset + word.t1_ms)
        if right <= left:
            continue
        if start is not None and left >= end:
            line = text[begin:pos].strip()
            width = sum(2 if east_asian_width(c) in "WF" else 1 for c in line)
            if left - end >= 600 or right - start > 6000 or width >= 46 or line.endswith((".", "?", "!", "。", "？", "！", "؟")):
                yield {"startMs": start, "endMs": end, "text": line}
                begin = pos
                start = end = None
        if start is None:
            start = left
        end = max(end or 0, right)
        cursor = pos + len(token)
    if start is not None:
        yield {"startMs": start, "endMs": end, "text": text[begin:].strip()}
    elif text:
        # Preserve unaligned text for manual correction without inventing word times.
        yield {"startMs": offset, "endMs": limit, "text": text}
        print(f"STATS {offset / 1000:.1f} 秒处缺少词时间，已保留整段原文，请校对时间轴。", flush=True)


def transcribe(session, samples, language):
    cues = []
    splits = 0

    def recognize_piece(chunk, offset, depth=0):
        nonlocal splits
        if not chunk.any():
            return
        start_ms = offset // SAMPLES_PER_MS
        end_ms = (offset + chunk.size) // SAMPLES_PER_MS
        try:
            result = session.run(chunk, language=language, timestamps="word", transcript_style="verbatim")
        except tc.OutputTruncated:
            if depth >= 2 or chunk.size < 8 * SAMPLE_RATE:
                cues.append({"startMs": start_ms, "endMs": end_ms, "text": "", "truncated": True})
                print(f"STATS 音轨 {start_ms}–{end_ms} 毫秒识别截断，待校对。", flush=True)
                return
        else:
            cues.extend(split_cues(result, start_ms, end_ms))
            return

        # Search within one second of the midpoint, keeping at least four seconds on each side.
        middle = chunk.size // (2 * FRAME) * FRAME
        radius = min(SAMPLE_RATE, middle - 4 * SAMPLE_RATE)
        first = middle - radius
        cut = first + quietest_cut(chunk[first:middle + radius + FRAME])
        splits += 1
        recognize_piece(chunk[:cut], offset, depth + 1)
        print(f"PROGRESS {(offset + cut) // SAMPLES_PER_MS}", flush=True)
        recognize_piece(chunk[cut:], offset + cut, depth + 1)

    print("PROGRESS 0", flush=True)
    for start, end in windows(samples):
        chunk = samples[start:end].astype(np.float32)
        chunk /= 32768
        recognize_piece(chunk, start)
        print(f"PROGRESS {end // SAMPLES_PER_MS}", flush=True)
    if not cues:
        fail("没有识别出可用文字，请检查所选音轨并指定原声语言。")

    # Give short replies some reading time without covering the next speaker.
    for index, cue in enumerate(cues):
        if not cue.get("truncated") and cue["endMs"] - cue["startMs"] < 500:
            until = cues[index + 1]["startMs"] if index + 1 < len(cues) else samples.size // SAMPLES_PER_MS
            cue["endMs"] = min(until, cue["startMs"] + 500)
    return cues, splits


def recognize(model_path, pcm, language, output):
    try:
        samples = np.memmap(pcm, mode="r", dtype="<i2")
    except (OSError, ValueError):
        fail("无法读取临时音频，请重新提取音轨。")
    if samples.size < 20 * SAMPLES_PER_MS:
        fail("音轨不足 20 毫秒，请选择带有对白的音轨。")

    started = perf_counter()
    try:
        devices = (d for d in tc.backends() if d.kind == "vulkan" and d.device_type in ("gpu", "igpu"))
        device = max(devices, key=lambda d: (d.device_type == "gpu", d.memory_total), default=None)
        if device is None:
            fail("未找到可用的 Vulkan 显卡，请检查显卡驱动和 Python 识别环境。")
        with tc.Model(model_path, device=device) as model, model.session() as session:
            name = model.device.description or model.device.name
            ready = perf_counter()
            print(f"STATS Cohere Transcribe 2.0 2B · Vulkan · {name} · 模型加载 {ready - started:.2f} 秒", flush=True)
            cues, splits = transcribe(session, samples, None if language == "auto" else language)
            gaps = sum(1 for cue in cues if cue.get("truncated"))
            print(f"STATS 识别 {perf_counter() - ready:.2f} 秒 · 原声 {language} · 已识别 {len(cues) - gaps} 条"
                  f" · 截断拆分 {splits} 次 · 待校对 {gaps} 段", flush=True)
    except (tc.TranscribeError, OSError, MemoryError) as error:
        fail(f"Vulkan 语音识别失败（{type(error).__name__}），请检查显卡驱动、可用显存和模型文件。")

    try:
        with open(output, "x", encoding="utf-8") as target:
            json.dump({"device": name, "segments": cues}, target, ensure_ascii=False)
    except OSError:
        fail("写入识别结果失败，请检查临时目录和磁盘空间。")


if __name__ == "__main__":
    recognize(*sys.argv[1:])
