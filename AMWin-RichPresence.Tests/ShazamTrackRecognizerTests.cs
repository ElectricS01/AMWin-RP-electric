using AMWin_RichPresence;
using System;
using Xunit;

namespace AMWin_RichPresence.Tests {
    public class ShazamTrackRecognizerTests {
        [Fact]
        public void ParseResponse_ReturnsTrackMetadata() {
            const string response = """
                {
                  "success": true,
                  "artist": "Artist",
                  "title": "Track",
                  "album": "Record",
                  "duration_seconds": 215
                }
                """;

            var track = ShazamTrackRecognizer.ParseResponse(response);

            Assert.NotNull(track);
            Assert.Equal("Artist", track.Artist);
            Assert.Equal("Track", track.Title);
            Assert.Equal("Record", track.Album);
            Assert.Equal(215, track.DurationSeconds);
        }

        [Theory]
        [InlineData("""{"success":false}""")]
        [InlineData("""{"success":true,"artist":" ","title":"Track"}""")]
        [InlineData("""{"success":true,"artist":12,"title":"Track"}""")]
        [InlineData("""["unexpected response"]""")]
        [InlineData("not json")]
        public void ParseResponse_RejectsInvalidOrIncompleteMatches(string response) {
            Assert.Null(ShazamTrackRecognizer.ParseResponse(response));
        }

        [Fact]
        public void NextRecognitionTime_WaitsUntilNearExpectedTrackEnd() {
            var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            var nextRecognition = VinylLineInService.NextRecognitionTime(
                start,
                durationSeconds: 240,
                now: start.AddSeconds(25));

            Assert.Equal(start.AddSeconds(250), nextRecognition);
        }

        [Fact]
        public void NextRecognitionTime_UsesLongFallbackForUnknownDuration() {
            var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            var nextRecognition = VinylLineInService.NextRecognitionTime(
                now,
                durationSeconds: null,
                now: now);

            Assert.Equal(now.AddMinutes(2), nextRecognition);
        }

        [Fact]
        public void RecognitionClip_UsesSupportedTwelveSecondWindow() {
            const int sampleRate = 44100;
            const int channels = 2;
            const int bitsPerSample = 16;

            var clipByteCount = VinylLineInService.GetClipByteCount(
                sampleRate,
                channels,
                bitsPerSample,
                VinylLineInService.RecognitionClipSeconds);
            var bytesPerSecond = sampleRate * channels * bitsPerSample / 8;
            var actualDurationSeconds = clipByteCount / bytesPerSecond;

            Assert.Equal(12, actualDurationSeconds);
            Assert.InRange(
                actualDurationSeconds,
                1,
                VinylLineInService.MaximumRecognitionClipSeconds - 1);
        }

        [Fact]
        public void WebsiteScrobblePayload_IncludesVinylServiceOnlyForVinylScrobbles() {
            var vinylScrobble = AppleMusicWebsiteScrobbler.BuildEventPayload(
                "scrobble", "Artist", "Album", "Track", eventSourceService: "Vinyl");
            var appleScrobble = AppleMusicWebsiteScrobbler.BuildEventPayload(
                "scrobble", "Artist", "Album", "Track");
            var vinylNowPlaying = AppleMusicWebsiteScrobbler.BuildEventPayload(
                "now_playing", "Artist", "Album", "Track", eventSourceService: "Vinyl");

            Assert.Equal("Vinyl", vinylScrobble["service"]);
            Assert.False(appleScrobble.ContainsKey("service"));
            Assert.False(vinylNowPlaying.ContainsKey("service"));
        }

        [Fact]
        public void ParseITunesAlbumName_UsesExactTrackAndArtistMatch() {
            const string response = """
                {
                  "results": [
                    {
                      "trackName": "Speak Up",
                      "artistName": "POP ETC",
                      "collectionName": "Halfway Around the World"
                    },
                    {
                      "trackName": "Speak Up",
                      "artistName": "Other Artist",
                      "collectionName": "Wrong Album"
                    }
                  ]
                }
                """;

            Assert.Equal(
                "Halfway Around the World",
                AppleMusicWebScraper.ParseITunesAlbumName(response, "Speak Up", "POP ETC"));
        }

        [Fact]
        public void ParseITunesAlbumName_DoesNotUseNonMatchingSearchResults() {
            const string response = """
                {
                  "results": [
                    {
                      "trackName": "Speak Up",
                      "artistName": "Other Artist",
                      "collectionName": "Wrong Album"
                    }
                  ]
                }
                """;

            Assert.Null(AppleMusicWebScraper.ParseITunesAlbumName(response, "Speak Up", "POP ETC"));
        }

        [Fact]
        public void ParseITunesAlbumName_IgnoresMalformedResults() {
            const string response = """
                {
                  "results": [
                    null,
                    {
                      "trackName": 123,
                      "artistName": "POP ETC",
                      "collectionName": "Wrong Album"
                    }
                  ]
                }
                """;

            Assert.Null(AppleMusicWebScraper.ParseITunesAlbumName(response, "Speak Up", "POP ETC"));
        }

        [Fact]
        public void PlaybackSourceSelector_KeepsBothActiveAndShowsLatestSourceUpdate() {
            var selector = new PlaybackSourceSelector();
            var apple = Track("Apple track", isPaused: false);
            var vinyl = Track("Vinyl track", isPaused: false);
            var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            Assert.Same(apple, selector.Update(PlaybackSource.AppleMusic, apple, time, showPaused: false));
            Assert.Same(vinyl, selector.Update(PlaybackSource.Vinyl, vinyl, time.AddSeconds(1), showPaused: false));
            Assert.Same(apple, selector.Update(PlaybackSource.AppleMusic, apple, time.AddSeconds(2), showPaused: false));
            Assert.Same(apple, selector.Update(PlaybackSource.Vinyl, null, time.AddSeconds(3), showPaused: false));
        }

        [Fact]
        public void PlaybackSourceSelector_PreservesOtherPlayingSourceWhenOnePauses() {
            var selector = new PlaybackSourceSelector();
            var apple = Track("Apple track", isPaused: true);
            var vinyl = Track("Vinyl track", isPaused: false);
            var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            selector.Update(PlaybackSource.AppleMusic, apple, time, showPaused: true);

            Assert.Same(vinyl, selector.Update(PlaybackSource.Vinyl, vinyl, time.AddSeconds(1), showPaused: true));
            Assert.Same(vinyl, selector.Update(PlaybackSource.AppleMusic, apple, time.AddSeconds(2), showPaused: true));
        }

        private static AppleMusicInfo Track(string title, bool isPaused) {
            return new AppleMusicInfo(title, title, "Album", "Artist") {
                IsPaused = isPaused
            };
        }
    }
}
