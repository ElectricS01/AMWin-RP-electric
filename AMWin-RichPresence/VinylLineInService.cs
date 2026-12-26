using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace AMWin_RichPresence {
    internal sealed record VinylInputDevice(string Name, int DeviceNumber);
    internal sealed record VinylLineInStatus(string State, double CapturedSeconds);

    internal sealed class VinylLineInService : IDisposable {
        private const int SampleRate = 44100;
        private const int Channels = 2;
        private const int BitsPerSample = 16;
        internal const int RecognitionClipSeconds = 12;
        internal const int MaximumRecognitionClipSeconds = 15;
        private const int PauseAfterSeconds = 3;
        private const int StopAfterSeconds = 30;
        private const double AudioThreshold = 0.006;
        private static readonly TimeSpan PlaybackUpdatePeriod = TimeSpan.FromSeconds(Constants.RefreshPeriod);

        private readonly object sync = new();
        private readonly ShazamTrackRecognizer recognizer;
        private readonly Logger? logger;
        private readonly string selectedDeviceName;
        private readonly string region;
        private readonly string? lastFmApiKey;
        private readonly CancellationTokenSource cancellation = new();
        private readonly List<byte> recording = new();
        private readonly int clipByteCount = GetClipByteCount(SampleRate, Channels, BitsPerSample, RecognitionClipSeconds);
        private WaveInEvent? capture;
        private Timer? playbackTimer;
        private Task? recognitionTask;
        private bool recognitionInProgress;
        private bool disposed;
        private DateTime? segmentStartedAt;
        private DateTime? lastAudioAt;
        private DateTime? nextRecognitionAt;
        private DateTime? trackStartedAt;
        private int trackStartPosition;
        private VinylTrack? currentTrack;
        private string? currentTrackKey;
        private string? currentArtworkUrl;
        private bool pauseSent;
        private bool stopSent;

        public event Action<AppleMusicInfo?>? PlaybackUpdated;

        public static string DefaultDeviceName => "System default input";

        internal VinylLineInStatus GetStatus() {
            lock (sync) {
                var capturedSeconds = recognitionInProgress
                    ? RecognitionClipSeconds
                    : segmentStartedAt.HasValue
                        ? Math.Min(
                            recording.Count / (SampleRate * Channels * BitsPerSample / 8.0),
                            RecognitionClipSeconds)
                        : 0;

                var state = disposed
                    ? "Stopped"
                    : recognitionInProgress
                        ? "Recognizing captured clip"
                        : segmentStartedAt.HasValue
                            ? "Capturing recognition clip"
                            : currentTrack != null
                                ? pauseSent
                                    ? $"Paused: {currentTrack.Artist} - {currentTrack.Title}"
                                    : $"Playing: {currentTrack.Artist} - {currentTrack.Title}"
                                : "Listening for line-in audio";

                return new VinylLineInStatus(state, capturedSeconds);
            }
        }

        public static IReadOnlyList<VinylInputDevice> GetInputDevices() {
            var devices = new List<VinylInputDevice> {
                new(DefaultDeviceName, -1)
            };

            for (var index = 0; index < WaveIn.DeviceCount; index++) {
                var capabilities = WaveIn.GetCapabilities(index);
                if (capabilities.Channels > 0) {
                    devices.Add(new VinylInputDevice($"{capabilities.ProductName} (input {index + 1})", index));
                }
            }
            return devices;
        }

        public VinylLineInService(
            string deviceName,
            string pythonExecutable,
            string region,
            string? lastFmApiKey,
            Logger? logger) {
            recognizer = new ShazamTrackRecognizer(pythonExecutable, logger);
            this.logger = logger;
            this.region = region;
            this.lastFmApiKey = lastFmApiKey;
            var device = GetInputDevices().FirstOrDefault(d =>
                string.Equals(d.Name, deviceName, StringComparison.OrdinalIgnoreCase));
            if (device == null) {
                throw new InvalidOperationException($"The selected audio input '{deviceName}' is not available.");
            }

            capture = new WaveInEvent {
                DeviceNumber = device.DeviceNumber,
                WaveFormat = new WaveFormat(SampleRate, BitsPerSample, Channels),
                BufferMilliseconds = 500,
                NumberOfBuffers = 3
            };
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            playbackTimer = new Timer(OnPlaybackTimer, null, PlaybackUpdatePeriod, PlaybackUpdatePeriod);
            selectedDeviceName = device.Name;
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e) {
            if (e.BytesRecorded <= 0) {
                return;
            }

            var now = DateTime.UtcNow;
            var rms = CalculateRms(e.Buffer, e.BytesRecorded);
            byte[]? clip = null;
            DateTime clipStartedAt = now;
            lock (sync) {
                if (disposed) {
                    return;
                }

                if (rms >= AudioThreshold) {
                    lastAudioAt = now;
                    if (!recognitionInProgress
                        && segmentStartedAt == null
                        && (!nextRecognitionAt.HasValue
                            || now >= nextRecognitionAt.Value.AddSeconds(-RecognitionClipSeconds))) {
                        segmentStartedAt = now;
                    }
                }

                if (recognitionInProgress) {
                    return;
                }

                if (segmentStartedAt == null) {
                    return;
                }

                var bytesToCopy = Math.Min(e.BytesRecorded, clipByteCount - recording.Count);
                for (var i = 0; i < bytesToCopy; i++) {
                    recording.Add(e.Buffer[i]);
                }

                if (recording.Count >= clipByteCount) {
                    clip = recording.ToArray();
                    clipStartedAt = segmentStartedAt.Value;
                    recording.Clear();
                    segmentStartedAt = null;
                    recognitionInProgress = true;
                    nextRecognitionAt = null;
                    recognitionTask = RecognizeClipAsync(clip, clipStartedAt);
                }
            }
        }

        private async Task RecognizeClipAsync(byte[] clip, DateTime clipStartedAt) {
            try {
                var track = await recognizer.RecognizeAsync(
                    clip,
                    new WaveFormat(SampleRate, BitsPerSample, Channels),
                    cancellation.Token).ConfigureAwait(false);
                if (cancellation.IsCancellationRequested) {
                    return;
                }

                if (track == null) {
                    lock (sync) {
                        if (!disposed) {
                            nextRecognitionAt = DateTime.UtcNow.AddSeconds(60);
                        }
                    }
                    return;
                }

                var key = $"{track.Artist.Trim()}|{track.Title.Trim()}";
                lock (sync) {
                    if (disposed
                        || !lastAudioAt.HasValue
                        || DateTime.UtcNow - lastAudioAt.Value >= TimeSpan.FromSeconds(StopAfterSeconds)) {
                        return;
                    }

                    if (string.Equals(key, currentTrackKey, StringComparison.OrdinalIgnoreCase)) {
                        var currentDuration = currentTrack?.DurationSeconds;
                        var currentPosition = trackStartedAt.HasValue
                            ? (DateTime.UtcNow - trackStartedAt.Value).TotalSeconds
                            : 0;
                        var repeatWindowStart = currentDuration.HasValue
                            ? Math.Max(RecognitionClipSeconds, currentDuration.Value - RecognitionClipSeconds)
                            : double.MaxValue;
                        if (currentPosition < repeatWindowStart) {
                            nextRecognitionAt = DateTime.UtcNow.AddSeconds(60);
                            return;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(track.Album)) {
                    var metadataScraper = new AppleMusicWebScraper(
                        track.Title,
                        "",
                        track.Artist,
                        region,
                        logger,
                        lastFmApiKey);
                    var album = await metadataScraper.GetAlbumName().ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(album)) {
                        track = track with { Album = album };
                    }
                }

                var artworkUrl = await new AppleMusicWebScraper(
                    track.Title,
                    track.Album ?? "Unknown album",
                    track.Artist,
                    region,
                    logger,
                    lastFmApiKey).GetAlbumArtUrl().ConfigureAwait(false);

                AppleMusicInfo? info;
                lock (sync) {
                    if (disposed
                        || !lastAudioAt.HasValue
                        || DateTime.UtcNow - lastAudioAt.Value >= TimeSpan.FromSeconds(StopAfterSeconds)) {
                        return;
                    }

                    currentTrack = track;
                    currentTrackKey = key;
                    trackStartedAt = clipStartedAt;
                    nextRecognitionAt = NextRecognitionTime(clipStartedAt, track.DurationSeconds, DateTime.UtcNow);
                    trackStartPosition = 0;
                    pauseSent = false;
                    stopSent = false;
                    currentArtworkUrl = artworkUrl;
                    info = BuildPlaybackInfo(paused: false);
                }

                logger?.Log($"[Vinyl] Recognized: {track.Artist} - {track.Title} ({track.Album ?? "Unknown album"})");
                if (!string.IsNullOrWhiteSpace(artworkUrl)) {
                    logger?.Log($"[Vinyl] Found fallback album artwork for {track.Artist} - {track.Title}");
                }
                NotifyPlayback(info);
            } catch (Exception ex) {
                logger?.Log($"[Vinyl] Could not process an audio recognition result: {ex.Message}");
            } finally {
                lock (sync) {
                    recognitionInProgress = false;
                }
            }
        }

        private void OnPlaybackTimer(object? state) {
            AppleMusicInfo? info = null;
            var shouldNotify = false;
            lock (sync) {
                if (disposed || currentTrack == null || trackStartedAt == null || stopSent) {
                    return;
                }

                var silenceFor = lastAudioAt.HasValue
                    ? DateTime.UtcNow - lastAudioAt.Value
                    : TimeSpan.MaxValue;
                if (silenceFor.TotalSeconds >= StopAfterSeconds) {
                    stopSent = true;
                    currentTrack = null;
                    currentTrackKey = null;
                    currentArtworkUrl = null;
                    recording.Clear();
                    segmentStartedAt = null;
                    nextRecognitionAt = null;
                    shouldNotify = true;
                } else {
                    var isPaused = silenceFor.TotalSeconds >= PauseAfterSeconds;
                    if (isPaused != pauseSent) {
                        pauseSent = isPaused;
                        info = BuildPlaybackInfo(isPaused);
                        shouldNotify = true;
                    } else if (!isPaused) {
                        info = BuildPlaybackInfo(paused: false);
                        shouldNotify = true;
                    }
                }
            }

            if (shouldNotify) {
                NotifyPlayback(info);
            }
        }

        private AppleMusicInfo BuildPlaybackInfo(bool paused) {
            var track = currentTrack!;
            var start = trackStartedAt!.Value;
            var elapsed = Math.Max(0, (int)(DateTime.UtcNow - start).TotalSeconds);
            var currentTime = Math.Min(trackStartPosition + elapsed, track.DurationSeconds ?? int.MaxValue);
            var info = new AppleMusicInfo(
                track.Title,
                $"{track.Artist} — {track.Title}",
                track.Album ?? "Unknown album",
                track.Artist) {
                IsPaused = paused,
                PlaybackStart = start,
                PlaybackEnd = track.DurationSeconds.HasValue ? start.AddSeconds(track.DurationSeconds.Value) : null,
                SongDuration = track.DurationSeconds,
                CurrentTime = currentTime,
                IsVinyl = true,
                CoverArtUrl = currentArtworkUrl
            };
            return info;
        }

        internal static DateTime NextRecognitionTime(DateTime trackStart, int? durationSeconds, DateTime now) {
            if (!durationSeconds.HasValue) {
                return now.AddMinutes(2);
            }

            var expectedEnd = trackStart.AddSeconds(durationSeconds.Value + 10);
            return expectedEnd > now.AddSeconds(30)
                ? expectedEnd
                : now.AddSeconds(30);
        }

        internal static int GetClipByteCount(int sampleRate, int channels, int bitsPerSample, int durationSeconds) {
            return sampleRate * channels * bitsPerSample / 8 * durationSeconds;
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e) {
            lock (sync) {
                if (disposed) {
                    return;
                }
                currentTrack = null;
                currentTrackKey = null;
                currentArtworkUrl = null;
                stopSent = true;
                recording.Clear();
                segmentStartedAt = null;
                nextRecognitionAt = null;
            }
            var reason = e.Exception?.Message ?? "the input stream closed";
            logger?.Log($"[Vinyl] Audio capture stopped unexpectedly: {reason}");
            NotifyPlayback(null);
        }

        public async Task StartAsync() {
            if (capture == null || disposed) {
                throw new ObjectDisposedException(nameof(VinylLineInService));
            }
            try {
                await recognizer.EnsureAvailableAsync(cancellation.Token).ConfigureAwait(false);
                capture.StartRecording();
                logger?.Log($"[Vinyl] Line-in monitoring started on '{selectedDeviceName}'");
            } catch {
                Dispose();
                throw;
            }
        }

        private static double CalculateRms(byte[] buffer, int bytesRecorded) {
            var sampleCount = bytesRecorded / sizeof(short);
            if (sampleCount == 0) {
                return 0;
            }

            double sum = 0;
            for (var i = 0; i < sampleCount; i++) {
                var sample = BitConverter.ToInt16(buffer, i * sizeof(short)) / 32768.0;
                sum += sample * sample;
            }
            return Math.Sqrt(sum / sampleCount);
        }

        private void NotifyPlayback(AppleMusicInfo? info) {
            try {
                PlaybackUpdated?.Invoke(info);
            } catch (Exception ex) {
                logger?.Log($"[Vinyl] Playback update callback failed: {ex.Message}");
            }
        }

        public async Task StopAsync() {
            WaveInEvent? activeCapture;
            Task? activeRecognition;
            lock (sync) {
                if (disposed) {
                    return;
                }
                disposed = true;
                cancellation.Cancel();
                activeCapture = capture;
                capture = null;
                activeRecognition = recognitionTask;
            }

            if (activeCapture != null) {
                activeCapture.DataAvailable -= OnDataAvailable;
                activeCapture.RecordingStopped -= OnRecordingStopped;
                try {
                    activeCapture.StopRecording();
                } catch (Exception ex) {
                    logger?.Log($"[Vinyl] Error stopping audio capture: {ex.Message}");
                }
                activeCapture.Dispose();
            }

            playbackTimer?.Dispose();
            playbackTimer = null;
            if (activeRecognition != null) {
                try {
                    await activeRecognition.ConfigureAwait(false);
                } catch (OperationCanceledException) {
                }
            }

            cancellation.Dispose();
            logger?.Log("[Vinyl] Line-in monitoring stopped");
        }

        public void Dispose() {
            StopAsync().GetAwaiter().GetResult();
        }
    }
}
