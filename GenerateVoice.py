import argparse
import getpass
import io
import json
import os
from pathlib import Path
import re
import urllib.error
import urllib.parse
import urllib.request
import wave


def main():
    parser = argparse.ArgumentParser(description="Generate the local WAV bank with Deepgram Flux.")
    parser.add_argument("destination", type=Path)
    parser.add_argument("--model", default="flux-andrei-ru")
    args = parser.parse_args()
    token = os.environ.get("DEEPGRAM_API_KEY") or getpass.getpass("Deepgram API key: ")
    if not re.fullmatch(r"[a-zA-Z0-9._-]{16,256}", token):
        raise SystemExit("Invalid API key format.")
    lines_path = Path(__file__).parent / "Data" / "voice-lines.tsv"
    phrases = [line.split("\t", 1) for line in lines_path.read_text(encoding="utf-8").splitlines() if line]
    query = urllib.parse.urlencode(
        {"model": args.model, "encoding": "linear16", "container": "wav", "sample_rate": 24000}
    )
    args.destination.mkdir(parents=True, exist_ok=True)
    for name, phrase in phrases:
        request = urllib.request.Request(
            "https://api.deepgram.com/v2/speak?" + query,
            data=json.dumps({"text": phrase}, ensure_ascii=False).encode("utf-8"),
            headers={"Authorization": f"Token {token}", "Content-Type": "application/json"},
            method="POST",
        )
        try:
            with urllib.request.urlopen(request, timeout=15) as response:
                audio = response.read(500_000)
        except urllib.error.HTTPError as error:
            try:
                body = json.loads(error.read(4096))
            except (UnicodeDecodeError, json.JSONDecodeError):
                body = {}
            code = body.get("err_code", "unknown") if isinstance(body, dict) else "unknown"
            print(f"{name}: Deepgram HTTP {error.code} ({code})", flush=True)
            return 1
        except urllib.error.URLError:
            print(f"{name}: Deepgram connection failed", flush=True)
            return 1
        with wave.open(io.BytesIO(audio), "rb") as clip:
            if clip.getnchannels() != 1 or clip.getsampwidth() != 2:
                raise ValueError(f"{name}: expected mono PCM16 voice")
            rate = clip.getframerate()
            samples = clip.readframes(len(audio) // 2)
        if len(samples) < 10_000 or len(samples) % 2:
            raise ValueError(f"{name}: invalid sample data")
        # Batch responses can use a streaming length marker. Write a finalized RIFF header.
        with wave.open(str(args.destination / f"{name}.wav"), "wb") as clip:
            clip.setnchannels(1)
            clip.setsampwidth(2)
            clip.setframerate(rate)
            clip.writeframes(samples)
        duration = len(samples) / (rate * 2)
        print(f"{name}: {duration:.2f} s", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
