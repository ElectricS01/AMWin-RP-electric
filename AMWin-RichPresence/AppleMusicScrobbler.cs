using IF.Lastfm.Core.Api;
using IF.Lastfm.Core.Objects;
using IF.Lastfm.Core.Scrobblers;
using MetaBrainz.ListenBrainz;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace AMWin_RichPresence {
    internal interface IScrobblerCredentials { }

    public struct LastFmCredentials : IScrobblerCredentials {
        public string apiKey;
        public string apiSecret;
        public string username;
        public string password;
        public string sessionKey;
    }

    public struct ListenBrainzCredentials : IScrobblerCredentials {
        public string userToken;
    }

    public struct WebsiteCredentials : IScrobblerCredentials {
        public string apiUrl;
        public string sessionToken;
    }

    internal class AlbumCleaner {

        private static readonly Regex AlbumCleanerRegex = new Regex(@"\s-\s((Single)|(EP))$", RegexOptions.Compiled);

        public static string CleanAlbumName(string songName) {
            // Remove " - Single" and " - EP"
            return AlbumCleanerRegex.Replace(songName, new MatchEvaluator((m) => { return ""; }));
        }

    }

    /// <summary>
    /// Removes " (Mixed)", " [Mixed]", " (Mixed]", and " [Mixed)" from the end of song names, which Apple Music DJ Playlisted often appends to the end of the song name, and causes scrobbling issues.
    /// </summary>
    internal class SongCleaner {
        private static readonly Regex SongCleanerRegex = new Regex(@"\s(\(|\[)Mixed(\]|\))$", RegexOptions.Compiled);

        public static string CleanSongName(string songName) {
            // Remove " (Mixed)", " [Mixed]", " (Mixed]", and " [Mixed)"
            return SongCleanerRegex.Replace(songName, new MatchEvaluator((m) => { return ""; }));
        }
    }

    internal abstract class AppleMusicScrobbler<C> where C : IScrobblerCredentials {
        protected int elapsedSeconds;
        protected string? lastSongID;
        protected bool hasScrobbled;
        protected bool nowPlayingSent;
        protected double lastSongProgress;
        protected Logger? logger;
        protected string serviceName;
        protected string region;
        protected bool scrobbleInProgress;

        public AppleMusicScrobbler(string serviceName, string region, Logger? logger = null) {
            this.serviceName = serviceName;
            this.logger = logger;
            this.region = region;
        }

        protected bool IsTimeToScrobble(AppleMusicInfo info) {
            if (info.SongDuration.HasValue && info.SongDuration.Value >= 30) { // we should only scrobble tracks with more than 30 seconds
                double halfSongDuration = info.SongDuration.Value / 2;
                return elapsedSeconds >= halfSongDuration || elapsedSeconds >= Properties.Settings.Default.ScrobbleMaxWait; // half the song has passed or more than 4 minutes
            }
            return elapsedSeconds > Constants.LastFMTimeBeforeScrobbling;
        }

        protected bool IsRepeating(AppleMusicInfo info) {
            if (info.CurrentTime.HasValue && info.SongDuration.HasValue) {
                double currentTime = info.CurrentTime.Value;
                double songDuration = info.SongDuration.Value;
                double repeatThreshold = 1.5 * Constants.RefreshPeriod;
                return currentTime <= repeatThreshold && lastSongProgress >= (songDuration - repeatThreshold);
            }

            return false;
        }

        public abstract Task<bool> init(C credentials);

        public abstract Task<bool> UpdateCredsAsync(C credentials);

        protected abstract Task<bool> UpdateNowPlaying(string artist, string album, string song, int durationSeconds, int positionSeconds);

        protected abstract Task ScrobbleSong(string artist, string album, string song, int durationSeconds, int positionSeconds);

        protected virtual void UpdateArtwork(AppleMusicInfo info) { }

        protected virtual Task UpdateProgress(string artist, string album, string song, int durationSeconds, int positionSeconds) {
            return Task.CompletedTask;
        }

        public async void Scrobbleit(AppleMusicInfo info) {
            // This gets called every five seconds (Constants.RefreshPeriod) when a song is playing. There are some rules before we want to scrobble.
            // First, when the song changes, start start "our" timer over at 0.  Every time this gets called, increment by five seconds (RefreshPeriod).
            // If we hit the threshold (Constants.LastFMTimeBeforeScrobbling) then go ahead and Scrobble it.  Note that this works well because this method
            //    never gets called when the song is paused!  Also, make sure that we don't keep re-Scrobbling, so set a variable "hasScrobbled" for each song.
            //
            // Important caveat:  this does not have any "Scrobbler queue" built in - so only real-time Scrobbling will work (no offline capability).  Fair trade-off
            //    until an official Scrobbler is released.

            try {
                UpdateArtwork(info);
                var thisSongID = info.SongArtist + info.SongName + info.SongAlbum;
                var webScraper = new AppleMusicWebScraper(info.SongName, info.SongAlbum, info.SongArtist, region);
                var artist = Properties.Settings.Default.LastfmScrobblePrimaryArtist ? (await webScraper.GetArtistList()).FirstOrDefault(info.SongArtist) : info.SongArtist;
                var album = Properties.Settings.Default.LastfmCleanAlbumName ? AlbumCleaner.CleanAlbumName(info.SongAlbum) : info.SongAlbum;
                var song = Properties.Settings.Default.LastfmCleanSongName ? SongCleaner.CleanSongName(info.SongName) : info.SongName;
                var durationSeconds = Math.Max(info.SongDuration ?? 0, 0);
                var positionSeconds = Math.Clamp(info.CurrentTime ?? 0, 0, durationSeconds);

                if (thisSongID != lastSongID) {
                    lastSongID = thisSongID;
                    elapsedSeconds = 0;
                    scrobbleInProgress = false;
                    hasScrobbled = false;
                    nowPlayingSent = false;
                    logger?.Log($"[{serviceName} scrobbler] New Song: {lastSongID}");
                } else {
                    elapsedSeconds += Constants.RefreshPeriod;

                    if (hasScrobbled && IsRepeating(info)) {
                        hasScrobbled = false;
                        elapsedSeconds = 0;
                        logger?.Log($"[{serviceName} scrobbler] Repeating Song: {lastSongID}");
                    }

                    if (IsTimeToScrobble(info) && !hasScrobbled && !scrobbleInProgress) {
                        logger?.Log($"[{serviceName} scrobbler] Scrobbling: {lastSongID}");

                        try {
                            scrobbleInProgress = true;
                            await ScrobbleSong(artist, album, song, durationSeconds, positionSeconds);
                            hasScrobbled = true;
                        } finally {
                            scrobbleInProgress = false;
                        }
                    }

                    lastSongProgress = info.CurrentTime ?? 0.0;
                }

                if (!nowPlayingSent) {
                    nowPlayingSent = await UpdateNowPlaying(artist, album, song, durationSeconds, positionSeconds);
                    if (nowPlayingSent) {
                        logger?.Log($"[{serviceName} scrobbler] Updated now playing: {lastSongID}");
                    }
                } else {
                    await UpdateProgress(artist, album, song, durationSeconds, positionSeconds);
                }
            } catch (Exception ex) {
                logger?.Log($"[{serviceName} scrobbler] An error occurred while scrobbling: {ex}");
            }
        }
    }

    internal class AppleMusicLastFmScrobbler : AppleMusicScrobbler<LastFmCredentials> {
        private LastAuth? lastfmAuth;
        private IScrobbler? lastFmScrobbler;
        private ITrackApi? trackApi;

        public AppleMusicLastFmScrobbler(string region, Logger? logger = null) : base("Last.FM", region, logger) { }

        public async override Task<bool> init(LastFmCredentials credentials) {
            if (string.IsNullOrEmpty(credentials.apiKey)
                || string.IsNullOrEmpty(credentials.apiSecret)) {
                return false;
            }
            lastfmAuth = new LastAuth(credentials.apiKey, credentials.apiSecret, Constants.HttpClient);

            if (!string.IsNullOrWhiteSpace(credentials.sessionKey)) {
                lastfmAuth.LoadSession(new LastUserSession {
                    Username = credentials.username,
                    Token = credentials.sessionKey
                });
            } else if (!string.IsNullOrWhiteSpace(credentials.username)
                && !string.IsNullOrWhiteSpace(credentials.password)) {
                // Keep existing username/password installations working until they connect through the browser.
                await lastfmAuth.GetSessionTokenAsync(credentials.username, credentials.password);
            }

            lastFmScrobbler = new MemoryScrobbler(lastfmAuth, Constants.HttpClient);
            trackApi = new TrackApi(lastfmAuth, Constants.HttpClient);

            if (lastfmAuth.Authenticated) {
                logger?.Log("Last.FM authentication succeeded");
            } else {
                logger?.Log("Last.FM authentication failed");
            }

            return lastfmAuth.Authenticated;
        }

        public async override Task<bool> UpdateCredsAsync(LastFmCredentials credentials) {
            logger?.Log("[Last.FM scrobbler] Updating credentials");
            lastfmAuth = null;
            lastFmScrobbler = null;
            trackApi = null;
            return await init(credentials);
        }

        public async Task<(string Username, string SessionKey)> AuthorizeAsync(string apiKey, string apiSecret) {
            if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret)) {
                throw new InvalidOperationException("Last.fm API credentials are missing.");
            }

            var tokenParameters = new Dictionary<string, string> {
                ["api_key"] = apiKey,
                ["method"] = "auth.getToken"
            };
            var tokenResponse = await SendAuthenticationRequestAsync(tokenParameters, apiSecret);
            var token = tokenResponse.GetProperty("token").GetString();
            if (string.IsNullOrWhiteSpace(token)) {
                throw new InvalidOperationException("Last.fm did not return an authorization token.");
            }

            var authorizationUrl = new Uri(
                $"https://www.last.fm/api/auth/?api_key={Uri.EscapeDataString(apiKey)}&token={Uri.EscapeDataString(token)}");
            Process.Start(new ProcessStartInfo {
                FileName = authorizationUrl.ToString(),
                UseShellExecute = true
            });
            logger?.Log("[Last.FM scrobbler] Opened browser authorization");

            var sessionParameters = new Dictionary<string, string> {
                ["api_key"] = apiKey,
                ["method"] = "auth.getSession",
                ["token"] = token
            };

            for (var attempt = 0; attempt < 60; attempt++) {
                await Task.Delay(TimeSpan.FromSeconds(3));
                try {
                    var sessionResponse = await SendAuthenticationRequestAsync(sessionParameters, apiSecret);
                    var session = sessionResponse.GetProperty("session");
                    var username = session.GetProperty("name").GetString();
                    var sessionKey = session.GetProperty("key").GetString();

                    if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(sessionKey)) {
                        throw new InvalidOperationException("Last.fm returned an incomplete session.");
                    }

                    logger?.Log($"[Last.FM scrobbler] Browser authorization succeeded for {username}");
                    return (username, sessionKey);
                } catch (LastFmAuthorizationException ex) when (ex.ErrorCode == 14) {
                    // Last.fm returns error 14 while the user has not yet approved the browser request.
                }
            }

            throw new TimeoutException("Last.fm authorization timed out. Approve access in the browser and try again.");
        }

        private static async Task<JsonElement> SendAuthenticationRequestAsync(
            Dictionary<string, string> parameters,
            string apiSecret) {
            var signatureInput = string.Concat(
                parameters.OrderBy(parameter => parameter.Key, StringComparer.Ordinal)
                    .Select(parameter => parameter.Key + parameter.Value)) + apiSecret;
            var signature = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(signatureInput)))
                .ToLowerInvariant();
            var queryParameters = parameters
                .Select(parameter => $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}")
                .Append($"api_sig={signature}")
                .Append("format=json");
            var url = $"https://ws.audioscrobbler.com/2.0/?{string.Join("&", queryParameters)}";

            using var response = await Constants.HttpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = json.RootElement;
            if (root.TryGetProperty("error", out var error)) {
                var errorCode = error.GetInt32();
                var message = root.TryGetProperty("message", out var errorMessage)
                    ? errorMessage.GetString()
                    : null;
                throw new LastFmAuthorizationException(errorCode, message ?? "Last.fm authorization failed.");
            }

            return root.Clone();
        }

        private sealed class LastFmAuthorizationException(int errorCode, string message) : Exception(message) {
            public int ErrorCode { get; } = errorCode;
        }

        protected async override Task ScrobbleSong(string artist, string album, string song, int durationSeconds, int positionSeconds) {
            if (lastFmScrobbler == null || lastfmAuth?.Authenticated != true) {
                return;
            }

            var scrobble = new Scrobble(artist, album, song, DateTime.UtcNow);
            await lastFmScrobbler.ScrobbleAsync(scrobble);
        }

        protected async override Task<bool> UpdateNowPlaying(string artist, string album, string song, int durationSeconds, int positionSeconds) {
            if (trackApi == null || lastfmAuth?.Authenticated != true) {
                return false;
            }

            var scrobble = new Scrobble(artist, album, song, DateTime.UtcNow);
            await trackApi.UpdateNowPlayingAsync(scrobble);
            return true;
        }
    }

    internal class AppleMusicListenBrainzScrobbler : AppleMusicScrobbler<ListenBrainzCredentials> {
        private ListenBrainz? listenBrainzClient;

        public AppleMusicListenBrainzScrobbler(string region, Logger? logger = null) : base("ListenBrainz", region, logger) { }

        public async override Task<bool> init(ListenBrainzCredentials credentials) {
            listenBrainzClient = new();

            if (string.IsNullOrEmpty(credentials.userToken)) {
                logger?.Log("No ListenBrainz user token found");
                return false;
            }

            var tokenValidation = await listenBrainzClient.ValidateTokenAsync(credentials.userToken);

            if (tokenValidation.Valid == true) {
                logger?.Log("ListenBrainz authentication succeeded");
                listenBrainzClient.UserToken = credentials.userToken;
            } else {
                logger?.Log("ListenBrainz authentication failed");
                listenBrainzClient.UserToken = null;
            }

            return tokenValidation.Valid ?? false;
        }

        public async override Task<bool> UpdateCredsAsync(ListenBrainzCredentials credentials) {
            logger?.Log("[ListenBrainz] Updating credentials");
            return await init(credentials);
        }

        protected async override Task ScrobbleSong(string artist, string album, string song, int durationSeconds, int positionSeconds) {
            if (string.IsNullOrEmpty(listenBrainzClient?.UserToken)) {
                return;
            }

            await listenBrainzClient.SubmitSingleListenAsync(song, artist, album);
        }

        protected async override Task<bool> UpdateNowPlaying(string artist, string album, string song, int durationSeconds, int positionSeconds) {
            if (string.IsNullOrEmpty(listenBrainzClient?.UserToken)) {
                return false;
            }

            await listenBrainzClient.SetNowPlayingAsync(song, artist, album);
            return true;
        }
    }

    internal class AppleMusicWebsiteScrobbler : AppleMusicScrobbler<WebsiteCredentials> {
        private Uri? apiRoot;
        private string? sessionToken;
        private string? lastWebsiteSongId;
        private string? lastWebsiteEvent;
        private bool playbackEventInProgress;
        private string? lastSubmittedArtist;
        private string? lastSubmittedAlbum;
        private string? lastSubmittedTrack;
        private string? lastSubmittedArtworkBase64;
        private string? currentArtworkUrl;
        private string? currentArtworkBase64;
        private bool artworkLoaded;
        private bool artworkUrlInitialized;
        private DateTime lastProgressSentAt = DateTime.MinValue;
        private readonly string? sourceService;

        public AppleMusicWebsiteScrobbler(
            string region,
            Logger? logger = null,
            string? sourceService = null) : base("Website", region, logger) {
            this.sourceService = sourceService;
        }

        public async override Task<bool> init(WebsiteCredentials credentials) {
            apiRoot = null;
            sessionToken = null;

            var apiUrl = credentials.apiUrl?.Trim();
            var token = credentials.sessionToken?.Trim();
            if (string.IsNullOrEmpty(apiUrl) || string.IsNullOrEmpty(token)) {
                logger?.Log("[Website scrobbler] API URL or session token is missing");
                return false;
            }

            if (!Uri.TryCreate(apiUrl, UriKind.Absolute, out var parsedUrl)
                || (parsedUrl.Scheme != Uri.UriSchemeHttps
                    && !(parsedUrl.Scheme == Uri.UriSchemeHttp && parsedUrl.IsLoopback))
                || parsedUrl.AbsolutePath != "/"
                || !string.IsNullOrEmpty(parsedUrl.Query)
                || !string.IsNullOrEmpty(parsedUrl.Fragment)
                || !string.IsNullOrEmpty(parsedUrl.UserInfo)) {
                logger?.Log("[Website scrobbler] API URL must be an HTTPS origin (HTTP is allowed for localhost)");
                return false;
            }

            apiRoot = new Uri(parsedUrl.GetLeftPart(UriPartial.Authority) + "/");
            sessionToken = token;

            try {
                using var request = CreateRequest(HttpMethod.Get, "api/user");
                using var response = await Constants.HttpClient.SendAsync(request);
                if (!response.IsSuccessStatusCode) {
                    logger?.Log($"[Website scrobbler] Authentication failed with HTTP {(int)response.StatusCode}");
                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                        || response.StatusCode == System.Net.HttpStatusCode.Forbidden) {
                        apiRoot = null;
                        sessionToken = null;
                    }
                    return false;
                }

                logger?.Log("[Website scrobbler] Authentication succeeded");
                return true;
            } catch (HttpRequestException ex) {
                logger?.Log($"[Website scrobbler] Authentication request failed: {ex.Message}");
                return false;
            } catch (TaskCanceledException ex) {
                logger?.Log($"[Website scrobbler] Authentication request timed out: {ex.Message}");
                return false;
            }
        }

        public async override Task<bool> UpdateCredsAsync(WebsiteCredentials credentials) {
            logger?.Log("[Website scrobbler] Updating credentials");
            lastWebsiteEvent = null;
            lastWebsiteSongId = null;
            nowPlayingSent = false;
            return await init(credentials);
        }

        protected override void UpdateArtwork(AppleMusicInfo info) {
            if (artworkUrlInitialized && currentArtworkUrl == info.CoverArtUrl) {
                return;
            }

            artworkUrlInitialized = true;
            currentArtworkUrl = info.CoverArtUrl;
            currentArtworkBase64 = null;
            artworkLoaded = false;
            nowPlayingSent = false;
            logger?.Log(string.IsNullOrWhiteSpace(currentArtworkUrl)
                ? "[Website scrobbler] No cover art URL available for current track"
                : "[Website scrobbler] Cover art URL available for current track");
        }

        protected async override Task ScrobbleSong(string artist, string album, string song, int durationSeconds, int positionSeconds) {
            if (apiRoot == null || string.IsNullOrEmpty(sessionToken)) {
                return;
            }

            await SendEventAsync(
                "scrobble",
                artist,
                album,
                song,
                durationSeconds,
                positionSeconds,
                await GetArtworkBase64Async(),
                sourceService);
            lastWebsiteEvent = "scrobble";
        }

        protected async override Task<bool> UpdateNowPlaying(string artist, string album, string song, int durationSeconds, int positionSeconds) {
            if (apiRoot == null || string.IsNullOrEmpty(sessionToken)) {
                return false;
            }

            var artworkBase64 = await GetArtworkBase64Async();
            if (!string.IsNullOrWhiteSpace(currentArtworkUrl) && artworkBase64 == null) {
                return false;
            }

            await SendEventAsync("now_playing", artist, album, song, durationSeconds, positionSeconds, artworkBase64);
            lastWebsiteEvent = "now_playing";
            lastWebsiteSongId = lastSongID;
            lastProgressSentAt = DateTime.UtcNow;
            return true;
        }

        protected async override Task UpdateProgress(string artist, string album, string song, int durationSeconds, int positionSeconds) {
            if (apiRoot == null
                || string.IsNullOrEmpty(sessionToken)
                || playbackEventInProgress
                || DateTime.UtcNow - lastProgressSentAt < TimeSpan.FromSeconds(30)) {
                return;
            }

            playbackEventInProgress = true;
            try {
                await SendEventAsync("progress", artist, album, song, durationSeconds, positionSeconds);
                lastProgressSentAt = DateTime.UtcNow;
            } finally {
                playbackEventInProgress = false;
            }
        }

        public async Task SetPausedAsync(AppleMusicInfo info) {
            if (apiRoot == null || string.IsNullOrEmpty(sessionToken)) {
                return;
            }

            UpdateArtwork(info);
            var songId = info.SongArtist + info.SongName + info.SongAlbum;
            if (playbackEventInProgress || (lastWebsiteEvent == "paused" && lastWebsiteSongId == songId)) {
                return;
            }

            if (songId != lastSongID) {
                lastSongID = songId;
                elapsedSeconds = 0;
                hasScrobbled = false;
            }

            playbackEventInProgress = true;
            try {
                var artworkBase64 = await GetArtworkBase64Async();
                if (!string.IsNullOrWhiteSpace(currentArtworkUrl) && artworkBase64 == null) {
                    return;
                }

                await SendEventAsync(
                    "paused",
                    info.SongArtist,
                    info.SongAlbum,
                    info.SongName,
                    Math.Max(info.SongDuration ?? 0, 0),
                    Math.Clamp(info.CurrentTime ?? 0, 0, Math.Max(info.SongDuration ?? 0, 0)),
                    artworkBase64);
                lastWebsiteEvent = "paused";
                lastWebsiteSongId = songId;
                nowPlayingSent = false;
            } catch (HttpRequestException ex) {
                logger?.Log($"[Website scrobbler] Failed to update paused track: {ex.Message}");
            } catch (TaskCanceledException ex) {
                logger?.Log($"[Website scrobbler] Paused-track request timed out: {ex.Message}");
            } finally {
                playbackEventInProgress = false;
            }
        }

        public async Task StopAsync() {
            if (apiRoot == null || string.IsNullOrEmpty(sessionToken)) {
                return;
            }

            if (playbackEventInProgress || lastWebsiteEvent == null || lastWebsiteEvent == "stopped") {
                return;
            }

            playbackEventInProgress = true;
            try {
                await SendEventAsync(
                    "stopped",
                    lastSubmittedArtist ?? "",
                    lastSubmittedAlbum ?? "",
                    lastSubmittedTrack ?? "",
                    artworkBase64: lastSubmittedArtworkBase64);
                lastWebsiteEvent = "stopped";
                lastWebsiteSongId = null;
                lastSubmittedArtist = null;
                lastSubmittedAlbum = null;
                lastSubmittedTrack = null;
                lastSubmittedArtworkBase64 = null;
                lastSongID = null;
                elapsedSeconds = 0;
                hasScrobbled = false;
                nowPlayingSent = false;
                currentArtworkUrl = null;
                currentArtworkBase64 = null;
                artworkLoaded = false;
            } catch (HttpRequestException ex) {
                logger?.Log($"[Website scrobbler] Failed to clear now playing: {ex.Message}");
            } catch (TaskCanceledException ex) {
                logger?.Log($"[Website scrobbler] Stop request timed out: {ex.Message}");
            } finally {
                playbackEventInProgress = false;
            }
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string path) {
            var request = new HttpRequestMessage(method, new Uri(apiRoot!, path));
            request.Headers.TryAddWithoutValidation("Authorization", sessionToken);
            return request;
        }

        private async Task SendEventAsync(
            string eventName,
            string artist,
            string album,
            string song,
            int durationSeconds = 0,
            int positionSeconds = 0,
            string? artworkBase64 = null,
            string? eventSourceService = null) {
            if (apiRoot == null || string.IsNullOrEmpty(sessionToken)) {
                throw new InvalidOperationException("Website scrobbler is not authenticated");
            }

            var payload = BuildEventPayload(
                eventName,
                artist,
                album,
                song,
                durationSeconds,
                positionSeconds,
                artworkBase64,
                eventSourceService);

            using var request = CreateRequest(HttpMethod.Post, "api/scrobble");
            request.Content = JsonContent.Create(payload);
            using var response = await Constants.HttpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode) {
                var responseBody = (await response.Content.ReadAsStringAsync())
                    .Replace("\r", " ")
                    .Replace("\n", " ");
                if (responseBody.Length > 500) {
                    responseBody = responseBody[..500];
                }

                throw new HttpRequestException(
                    $"Website API rejected {eventName} (track field included: {payload.ContainsKey("track")}, track length: {song.Length}) with {(int)response.StatusCode} {response.ReasonPhrase}: {responseBody}",
                    null,
                    response.StatusCode);
            }

            if (eventName != "stopped") {
                lastSubmittedArtist = artist;
                lastSubmittedAlbum = album;
                lastSubmittedTrack = song;
                lastSubmittedArtworkBase64 = artworkBase64;
                logger?.Log(payload.TryGetValue("artwork_base64", out var artwork)
                    ? $"[Website scrobbler] {eventName} accepted with artwork ({((string)artwork).Length} base64 characters)"
                    : $"[Website scrobbler] {eventName} accepted without artwork");
            }
        }

        internal static Dictionary<string, object> BuildEventPayload(
            string eventName,
            string artist,
            string album,
            string song,
            int durationSeconds = 0,
            int positionSeconds = 0,
            string? artworkBase64 = null,
            string? eventSourceService = null) {
            var payload = new Dictionary<string, object> {
                ["event"] = eventName
            };
            if (eventName != "stopped" || !string.IsNullOrEmpty(song)) {
                payload["album"] = album;
                payload["artist"] = artist;
                payload["track"] = song;
                payload["duration_seconds"] = durationSeconds;
                payload["position_seconds"] = positionSeconds;
                if (!string.IsNullOrEmpty(artworkBase64)) {
                    payload["artwork_mime_type"] = "image/jpeg";
                    payload["artwork_base64"] = artworkBase64;
                }
            }

            if (eventName == "scrobble" && !string.IsNullOrWhiteSpace(eventSourceService)) {
                payload["service"] = eventSourceService;
            }

            return payload;
        }

        private async Task<string?> GetArtworkBase64Async() {
            if (artworkLoaded) {
                return currentArtworkBase64;
            }

            if (string.IsNullOrWhiteSpace(currentArtworkUrl)) {
                artworkLoaded = true;
                return null;
            }

            try {
                var imageBytes = await Constants.HttpClient.GetByteArrayAsync(currentArtworkUrl);
                currentArtworkBase64 = EncodeArtwork(imageBytes);
                artworkLoaded = true;
                logger?.Log($"[Website scrobbler] Prepared cover art ({currentArtworkBase64.Length} base64 characters)");
                return currentArtworkBase64;
            } catch (Exception ex) when (
                ex is HttpRequestException
                or TaskCanceledException
                or InvalidDataException
                or FormatException
                or NotSupportedException) {
                artworkLoaded = false;
                logger?.Log($"[Website scrobbler] Could not load cover art: {ex.Message}");
                return null;
            }
        }

        private static string EncodeArtwork(byte[] imageBytes) {
            foreach (var width in new[] { 96, 64, 32 }) {
                using var source = new MemoryStream(imageBytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = width;
                bitmap.StreamSource = source;
                bitmap.EndInit();
                bitmap.Freeze();

                var encoder = new JpegBitmapEncoder { QualityLevel = 75 };
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var compressedImage = new MemoryStream();
                encoder.Save(compressedImage);

                var artworkBase64 = Convert.ToBase64String(compressedImage.ToArray());
                if (artworkBase64.Length <= 20000) {
                    return artworkBase64;
                }
            }

            throw new InvalidDataException("Resized artwork exceeds the website API limit");
        }
    }
}
