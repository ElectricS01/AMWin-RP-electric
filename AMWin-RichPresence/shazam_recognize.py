import asyncio
import json
import sys
from collections.abc import Mapping
from typing import Any


def _get(value: Any, name: str, default: Any = None) -> Any:
    if isinstance(value, Mapping):
        return value.get(name, default)
    return getattr(value, name, default)


def extract_track(result: Any) -> dict[str, Any] | None:
    matches = _get(result, "matches") or []
    track = _get(result, "track")
    if track is None:
        first_match = matches[0] if matches else None
        track = _get(first_match, "track", {})
    if track is None:
        return None

    artist = _get(track, "subtitle")
    title = _get(track, "title")
    if not isinstance(artist, str) or not artist.strip() or not isinstance(title, str) or not title.strip():
        return None

    album = None
    for section in _get(track, "sections", []) or []:
        if _get(section, "type") != "SONG":
            continue
        for item in _get(section, "metadata", []) or []:
            if _get(item, "title") == "Album":
                album = _get(item, "text")
                break

    duration_seconds = None
    raw_duration = _get(track, "duration")
    try:
        duration_value = int(raw_duration)
        duration_seconds = round(duration_value / 1000) if duration_value > 10000 else duration_value
        if duration_seconds <= 0:
            duration_seconds = None
    except (TypeError, ValueError):
        pass

    return {
        "success": True,
        "artist": artist.strip(),
        "title": title.strip(),
        "album": album.strip() if isinstance(album, str) and album.strip() else None,
        "duration_seconds": duration_seconds,
    }


async def recognize_audio(audio_data: bytes) -> dict[str, Any] | None:
    from shazamio import Shazam

    client = Shazam()
    try:
        response = await client.recognize(audio_data)
        return extract_track(response)
    finally:
        await client.http_client.close()


def main() -> int:
    audio_data = sys.stdin.buffer.read()
    if not audio_data:
        print(json.dumps({"success": False}))
        return 2
    try:
        result = asyncio.run(recognize_audio(audio_data))
        print(json.dumps(result or {"success": False}, ensure_ascii=False))
        return 0
    except Exception as error:
        print(f"ShazamIO error: {error}", file=sys.stderr)
        print(json.dumps({"success": False}))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
