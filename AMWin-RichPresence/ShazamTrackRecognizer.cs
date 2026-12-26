using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace AMWin_RichPresence {
    internal sealed record VinylTrack(string Artist, string Title, string? Album, int? DurationSeconds);

    internal sealed class ShazamTrackRecognizer {
        private readonly string pythonExecutable;
        private readonly Logger? logger;
        private string HelperPath => Path.Combine(AppContext.BaseDirectory, "shazam_recognize.py");

        public ShazamTrackRecognizer(string pythonExecutable, Logger? logger) {
            this.pythonExecutable = string.IsNullOrWhiteSpace(pythonExecutable) ? "python" : pythonExecutable.Trim();
            this.logger = logger;
        }

        public async Task EnsureAvailableAsync(CancellationToken cancellationToken) {
            if (!File.Exists(HelperPath)) {
                throw new FileNotFoundException("The bundled ShazamIO helper script is missing.", HelperPath);
            }

            var startInfo = CreateProcessStartInfo();
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("import shazamio; print('ShazamIO ready')");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start()) {
                throw new InvalidOperationException("Could not start the configured Python interpreter.");
            }

            process.StandardInput.Close();
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            try {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            } catch (OperationCanceledException) {
                TryKill(process);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("Python/ShazamIO startup check exceeded 15 seconds.");
            }

            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0) {
                var detail = string.IsNullOrWhiteSpace(error) ? output : error;
                throw new InvalidOperationException(
                    $"The configured Python interpreter could not import ShazamIO. Install shazamio in that environment. {Truncate(detail)}");
            }
        }

        public async Task<VinylTrack?> RecognizeAsync(
            byte[] pcm,
            WaveFormat format,
            CancellationToken cancellationToken) {
            using var audio = new MemoryStream();
            using (var waveWriter = new WaveFileWriter(audio, format)) {
                waveWriter.Write(pcm, 0, pcm.Length);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var process = new Process {
                StartInfo = CreateProcessStartInfo()
            };
            process.StartInfo.ArgumentList.Add(HelperPath);

            try {
                if (!process.Start()) {
                    throw new InvalidOperationException("Could not start Python for ShazamIO recognition.");
                }

                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();
                await process.StandardInput.BaseStream.WriteAsync(audio.ToArray(), timeout.Token).ConfigureAwait(false);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);

                var output = await outputTask.ConfigureAwait(false);
                var error = await errorTask.ConfigureAwait(false);
                if (process.ExitCode != 0) {
                    logger?.Log($"[Vinyl] ShazamIO helper exited with code {process.ExitCode}: {Truncate(error)}");
                    return null;
                }

                var track = ParseResponse(output);
                if (track == null) {
                    logger?.Log("[Vinyl] ShazamIO did not identify a track in the captured audio.");
                }
                return track;
            } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
                TryKill(process);
                logger?.Log("[Vinyl] ShazamIO recognition timed out after 45 seconds.");
                return null;
            } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                TryKill(process);
                return null;
            } catch (Exception ex) {
                TryKill(process);
                logger?.Log($"[Vinyl] ShazamIO recognition failed: {ex.Message}");
                return null;
            }
        }

        internal static VinylTrack? ParseResponse(string responseJson) {
            try {
                var jsonText = responseJson.Trim();
                if (!jsonText.StartsWith("{", StringComparison.Ordinal) || !jsonText.EndsWith("}", StringComparison.Ordinal)) {
                    jsonText = responseJson
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .LastOrDefault(line => line.TrimStart().StartsWith("{", StringComparison.Ordinal))
                        ?.Trim() ?? "";
                }
                if (string.IsNullOrEmpty(jsonText)) {
                    return null;
                }

                using var document = JsonDocument.Parse(jsonText);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("success", out var success)
                    || success.ValueKind != JsonValueKind.True
                    || !TryReadText(root, "artist", out var artist)
                    || !TryReadText(root, "title", out var title)) {
                    return null;
                }

                string? album = TryReadText(root, "album", out var albumText) ? albumText : null;
                int? duration = null;
                if (root.TryGetProperty("duration_seconds", out var durationValue)
                    && durationValue.ValueKind == JsonValueKind.Number
                    && durationValue.TryGetInt32(out var seconds)
                    && seconds > 0) {
                    duration = seconds;
                }

                return new VinylTrack(artist, title, album, duration);
            } catch (JsonException) {
                return null;
            }
        }

        private static bool TryReadText(JsonElement element, string propertyName, out string value) {
            value = "";
            if (!element.TryGetProperty(propertyName, out var property)
                || property.ValueKind != JsonValueKind.String) {
                return false;
            }

            value = property.GetString()?.Trim() ?? "";
            return !string.IsNullOrWhiteSpace(value);
        }

        private ProcessStartInfo CreateProcessStartInfo() {
            var startInfo = new ProcessStartInfo {
                FileName = pythonExecutable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppContext.BaseDirectory
            };
            return startInfo;
        }

        private static string Truncate(string value) {
            var trimmed = value.Trim();
            return trimmed.Length > 300 ? trimmed[..300] : trimmed;
        }

        private static void TryKill(Process process) {
            try {
                if (!process.HasExited) {
                    process.Kill(entireProcessTree: true);
                }
            } catch (InvalidOperationException) {
            } catch (System.ComponentModel.Win32Exception) {
            }
        }
    }
}
