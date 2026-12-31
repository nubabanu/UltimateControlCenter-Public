"""
Ultimate Control Center — Serverless Cloud GPU Media Turbo (Modal)
==================================================================
Zero-idle-cost (scale-to-zero) T4 GPU endpoints for:
  1. POST /srt     -> Faster-Whisper Large-v3-Turbo movie/episode .SRT generation
  2. POST /demucs  -> HTDemucs neural 2-stem (no_vocals.mp3) Jukebox Karaoke separation

Security:
  - Zero hardcoded secrets in source code.
  - Protected by Modal Secret `ucc-modal-auth` (`UCC_MODAL_AUTH_TOKEN`) verified in constant time.
  - Ultimate Control Center automatically falls back 100% to local offline `whisper-cli.exe`
    and local `FFmpeg` stereo phase-cancellation if unconfigured, offline, or out of credits.
"""

import hmac
import os
import subprocess
import tempfile
from pathlib import Path

import modal

app = modal.App("ucc-media-turbo")
model_cache = modal.Volume.from_name("ucc-media-models", create_if_missing=True)

gpu_image = (
    modal.Image.debian_slim(python_version="3.11")
    .apt_install("ffmpeg")
    .pip_install(
        "fastapi[standard]>=0.115.0",
        "faster-whisper>=1.1.0",
        "demucs>=4.0.1",
        "soundfile>=0.12.1",
    )
    .env(
        {
            "HF_HOME": "/cache/hf",
            "TORCH_HOME": "/cache/torch",
            "XDG_CACHE_HOME": "/cache/xdg",
        }
    )
)


def _verify_bearer(authorization: str | None) -> bool:
    expected = (os.environ.get("UCC_MODAL_AUTH_TOKEN") or "").strip()
    if not expected:
        return False
    raw = (authorization or "").strip()
    if raw.lower().startswith("bearer "):
        supplied = raw[7:].strip()
    else:
        supplied = raw
    if not supplied:
        return False
    return hmac.compare_digest(supplied.encode("utf-8"), expected.encode("utf-8"))


def _fmt_srt_ts(seconds: float) -> str:
    ms_total = max(0, int(round(seconds * 1000)))
    hrs = ms_total // 3_600_000
    rem = ms_total % 3_600_000
    mins = rem // 60_000
    rem %= 60_000
    secs = rem // 1000
    ms = rem % 1000
    return f"{hrs:02d}:{mins:02d}:{secs:02d},{ms:03d}"


@app.function(
    image=gpu_image,
    gpu="T4",
    timeout=300,
    scaledown_window=60,
    volumes={"/cache": model_cache},
    secrets=[modal.Secret.from_name("ucc-modal-auth")],
)
@modal.fastapi_endpoint(method="POST", label="ucc-whisper-srt")
async def srt(request):
    from fastapi import Request
    from fastapi.responses import JSONResponse
    from faster_whisper import WhisperModel

    req: Request = request
    if not _verify_bearer(req.headers.get("Authorization")):
        return JSONResponse({"ok": False, "error": "Unauthorized"}, status_code=401)

    body = await req.body()
    if not body or len(body) < 256:
        return JSONResponse({"ok": False, "error": "Empty audio payload"}, status_code=400)

    lang_hdr = (req.headers.get("X-Audio-Lang") or "auto").strip().lower()
    lang_arg = lang_hdr if (len(lang_hdr) == 2 and lang_hdr != "auto") else None

    with tempfile.TemporaryDirectory() as tmpdir:
        in_path = Path(tmpdir) / "input_audio.mp3"
        in_path.write_bytes(body)

        cache_dir = "/cache/whisper"
        os.makedirs(cache_dir, exist_ok=True)
        model = WhisperModel(
            "large-v3-turbo",
            device="cuda",
            compute_type="float16",
            download_root=cache_dir,
        )
        segments, info = model.transcribe(
            str(in_path),
            language=lang_arg,
            beam_size=3,
            vad_filter=True,
        )

        lines: list[str] = []
        idx = 1
        for seg in segments:
            text = (seg.text or "").strip()
            if not text:
                continue
            lines.append(str(idx))
            lines.append(f"{_fmt_srt_ts(seg.start)} --> {_fmt_srt_ts(seg.end)}")
            lines.append(text)
            lines.append("")
            idx += 1

        if idx == 1:
            lines = ["1", "00:00:00,000 --> 00:00:02,000", "[No speech detected]", ""]

        model_cache.commit()
        return JSONResponse(
            {
                "ok": True,
                "provider": "modal-gpu-whisper-large-v3-turbo",
                "detectedLanguage": getattr(info, "language", lang_hdr),
                "segments": idx - 1,
                "srt": "\n".join(lines),
            }
        )


@app.function(
    image=gpu_image,
    gpu="T4",
    timeout=300,
    scaledown_window=60,
    volumes={"/cache": model_cache},
    secrets=[modal.Secret.from_name("ucc-modal-auth")],
)
@modal.fastapi_endpoint(method="POST", label="ucc-demucs-karaoke")
async def demucs(request):
    from fastapi import Request
    from fastapi.responses import JSONResponse, Response

    req: Request = request
    if not _verify_bearer(req.headers.get("Authorization")):
        return JSONResponse({"ok": False, "error": "Unauthorized"}, status_code=401)

    body = await req.body()
    if not body or len(body) < 1024:
        return JSONResponse({"ok": False, "error": "Empty audio payload"}, status_code=400)

    with tempfile.TemporaryDirectory() as tmpdir:
        tmp = Path(tmpdir)
        in_audio = tmp / "track_input"
        wav_audio = tmp / "track.wav"
        out_dir = tmp / "out"
        in_audio.write_bytes(body)

        subprocess.run(
            ["ffmpeg", "-y", "-i", str(in_audio), "-ac", "2", "-ar", "44100", str(wav_audio)],
            check=True,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )

        subprocess.run(
            [
                "python",
                "-m",
                "demucs.separate",
                "--two-stems=vocals",
                "-n",
                "htdemucs",
                "--mp3",
                "--mp3-bitrate",
                "256",
                "-o",
                str(out_dir),
                str(wav_audio),
            ],
            check=True,
        )

        matches = list(out_dir.rglob("no_vocals.mp3"))
        if not matches:
            return JSONResponse({"ok": False, "error": "Demucs output missing"}, status_code=500)

        mp3_bytes = matches[0].read_bytes()
        model_cache.commit()
        return Response(content=mp3_bytes, media_type="audio/mpeg")
