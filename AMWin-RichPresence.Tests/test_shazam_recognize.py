import asyncio
import importlib.util
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch

try:
    from shazamio.schemas.models import ResponseTrack, SongMetadata, SongSection, TrackInfo
except ImportError:
    ResponseTrack = None


SCRIPT = Path(__file__).parents[1] / "AMWin-RichPresence" / "shazam_recognize.py"
SPEC = importlib.util.spec_from_file_location("shazam_recognize", SCRIPT)
shazam_recognize = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(shazam_recognize)


class ShazamResponseTests(unittest.TestCase):
    def test_extracts_shazam_track_metadata(self):
        response = {
            "track": {
                "subtitle": "Artist",
                "title": "Track",
                "duration": "215000",
                "sections": [
                    {"type": "SONG", "metadata": [{"title": "Album", "text": "Record"}]}
                ],
            }
        }

        self.assertEqual(
            {
                "success": True,
                "artist": "Artist",
                "title": "Track",
                "album": "Record",
                "duration_seconds": 215,
            },
            shazam_recognize.extract_track(response),
        )

    def test_supports_match_track_fallback_and_rejects_empty_results(self):
        self.assertEqual(
            "Track",
            shazam_recognize.extract_track(
                {"matches": [{"track": {"subtitle": "Artist", "title": "Track"}}]}
            )["title"],
        )
        self.assertIsNone(shazam_recognize.extract_track({"matches": []}))

    @unittest.skipIf(ResponseTrack is None, "ShazamIO model classes are not installed")
    def test_extracts_current_shazamio_model_response(self):
        response = ResponseTrack(
            tagid=None,
            track=TrackInfo(
                key=123,
                title="Track",
                subtitle="Artist",
                sections=[
                    SongSection(
                        type="SONG",
                        metapages=[],
                        tabname="Song",
                        metadata=[SongMetadata(title="Album", text="Record")],
                    )
                ],
            ),
        )

        track = shazam_recognize.extract_track(response)

        self.assertEqual("Artist", track["artist"])
        self.assertEqual("Track", track["title"])
        self.assertEqual("Record", track["album"])

    def test_recognition_passes_audio_bytes_to_shazamio_and_closes_client(self):
        state = {"audio": None, "closed": False}

        class FakeHttpClient:
            async def close(self):
                state["closed"] = True

        class FakeShazam:
            def __init__(self):
                self.http_client = FakeHttpClient()

            async def recognize(self, audio):
                state["audio"] = audio
                return {"track": {"subtitle": "Artist", "title": "Track"}}

        with patch.dict(sys.modules, {"shazamio": SimpleNamespace(Shazam=FakeShazam)}):
            result = asyncio.run(shazam_recognize.recognize_audio(b"wav-data"))

        self.assertEqual(b"wav-data", state["audio"])
        self.assertTrue(state["closed"])
        self.assertEqual("Track", result["title"])


if __name__ == "__main__":
    unittest.main()
