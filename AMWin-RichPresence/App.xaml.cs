﻿using Hardcodet.Wpf.TaskbarNotification;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Localisation = AMWin_RichPresence.Properties.Localisation;
using MessageBox = Wpf.Ui.Controls.MessageBox;
using MessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace AMWin_RichPresence {
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application {
        private static readonly CultureInfo InitialUICulture = CultureInfo.CurrentUICulture;
        private const string OpenSettingsWindowArg = "--open-settings-window";

        private TaskbarIcon? taskbarIcon;
        private AppleMusicClientScraper amScraper;
        private AppleMusicDiscordClient discordClient;
        private AppleMusicLastFmScrobbler lastFmScrobblerClient;
        private AppleMusicListenBrainzScrobbler listenBrainzScrobblerClient;
        private AppleMusicWebsiteScrobbler websiteScrobblerClient;
        private AppleMusicLastFmScrobbler vinylLastFmScrobblerClient;
        private AppleMusicListenBrainzScrobbler vinylListenBrainzScrobblerClient;
        private AppleMusicWebsiteScrobbler vinylWebsiteScrobblerClient;
        private VinylLineInService? vinylLineInService;
        private Logger? logger;
        private readonly SemaphoreSlim vinylConfigurationLock = new(1, 1);
        private readonly object sourceDispatchLock = new();
        private readonly PlaybackSourceSelector playbackSourceSelector = new();

        internal static string NormalizeLanguageCode(string? languageCode) {
            return languageCode?.Trim().ToLowerInvariant() switch {
                "en" => "en",
                "de" => "de",
                "tr" => "tr",
                "ko" => "ko",
                "ja" => "ja",
                "ru" => "ru",
                "es" => "es",
                "es-MX" => "es-MX",
                _ => ""
            };
        }

        internal static void ApplyLanguagePreference() {
            var languageCode = NormalizeLanguageCode(AMWin_RichPresence.Properties.Settings.Default.Language);
            var culture = languageCode == ""
                ? InitialUICulture
                : CultureInfo.GetCultureInfo(languageCode);

            Thread.CurrentThread.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            Localisation.Culture = culture;
        }

        internal static void RestartApplication(bool openSettingsWindow = false) {
            var exePath = Constants.ExePath;
            if (!string.IsNullOrWhiteSpace(exePath)) {
                Process.Start(new ProcessStartInfo {
                    FileName = exePath,
                    Arguments = openSettingsWindow ? OpenSettingsWindowArg : "",
                    UseShellExecute = true
                });
            }
            Application.Current.Shutdown();
        }

        public LastFmCredentials lastFmCredentials {
            get {
                var creds = new LastFmCredentials();
                creds.apiKey = string.IsNullOrWhiteSpace(AMWin_RichPresence.Properties.Settings.Default.LastfmAPIKey)
                    ? Constants.LastFMApiKey
                    : AMWin_RichPresence.Properties.Settings.Default.LastfmAPIKey;
                creds.apiSecret = string.IsNullOrWhiteSpace(AMWin_RichPresence.Properties.Settings.Default.LastfmSecret)
                    ? Constants.LastFMApiSecret
                    : AMWin_RichPresence.Properties.Settings.Default.LastfmSecret;
                creds.username = AMWin_RichPresence.Properties.Settings.Default.LastfmUsername;
                creds.password = SettingsWindow.GetLastFMPassword();
                creds.sessionKey = SettingsWindow.GetLastFMSessionKey();
                return creds;
            }
        }

        public ListenBrainzCredentials listenBrainzCredentials {
            get {
                var creds = new ListenBrainzCredentials();
                creds.userToken = AMWin_RichPresence.Properties.Settings.Default.ListenBrainzUserToken;
                return creds;
            }
        }

        public WebsiteCredentials websiteCredentials {
            get {
                var creds = new WebsiteCredentials();
                creds.apiUrl = AMWin_RichPresence.Properties.Settings.Default.WebsiteApiUrl;
                creds.sessionToken = SettingsWindow.GetWebsiteSessionToken();
                return creds;
            }
        }

        public App() {
            ApplyLanguagePreference();

            // make logger
            try {
                logger = new Logger();
                logger.Log("Application started");
                logger.Log($"{Environment.OSVersion}");
                logger.Log($"Using UI language: {CultureInfo.CurrentUICulture.Name}");
            } catch {
                logger = null;
            }

            // try to auto detect region
            if (AMWin_RichPresence.Properties.Settings.Default.AppleMusicRegion == "") {
                var region = RegionInfo.CurrentRegion.Name.ToLower();
                if (Constants.ValidAppleMusicRegions.Contains(region)) {
                    AMWin_RichPresence.Properties.Settings.Default.AppleMusicRegion = region;
                } else {
                    AMWin_RichPresence.Properties.Settings.Default.AppleMusicRegion = Constants.DefaultAppleMusicRegion;
                }
                AMWin_RichPresence.Properties.Settings.Default.Save();
            }
            logger?.Log($"Using region {AMWin_RichPresence.Properties.Settings.Default.AppleMusicRegion}");

            // check for updates
            if (AMWin_RichPresence.Properties.Settings.Default.CheckForUpdatesOnStartup) {
                _ = CheckForUpdates();
            }

            // start Discord RPC
            var statusDisplayOptions = (AppleMusicDiscordClient.RPStatusDisplayOptions)AMWin_RichPresence.Properties.Settings.Default.RPDisplayChoice;
            var classicalComposerAsArtist = AMWin_RichPresence.Properties.Settings.Default.ClassicalComposerAsArtist;
            var preferredDiscordClient = (DiscordClientType)AMWin_RichPresence.Properties.Settings.Default.DiscordClientPreference;
            discordClient = new(Constants.DiscordClientID, enabled: false, statusDisplayOptions: statusDisplayOptions, logger: logger, preferredClient: preferredDiscordClient);

            // start Last.FM scrobbler
            var amRegion = AMWin_RichPresence.Properties.Settings.Default.AppleMusicRegion;
            lastFmScrobblerClient = new AppleMusicLastFmScrobbler(region: amRegion, logger: logger);
            _ = lastFmScrobblerClient.init(lastFmCredentials);
            vinylLastFmScrobblerClient = new AppleMusicLastFmScrobbler(region: amRegion, logger: logger);
            _ = vinylLastFmScrobblerClient.init(lastFmCredentials);

            var lastFMApiKey = AMWin_RichPresence.Properties.Settings.Default.LastfmAPIKey;
            if (lastFMApiKey == null || lastFMApiKey == "") {
                logger?.Log("No Last.FM API key found");
            }

            // start ListenBrainz scrobbler
            listenBrainzScrobblerClient = new AppleMusicListenBrainzScrobbler(region: amRegion, logger: logger);
            _ = listenBrainzScrobblerClient.init(listenBrainzCredentials);
            vinylListenBrainzScrobblerClient = new AppleMusicListenBrainzScrobbler(region: amRegion, logger: logger);
            _ = vinylListenBrainzScrobblerClient.init(listenBrainzCredentials);

            // start personal website scrobbler
            websiteScrobblerClient = new AppleMusicWebsiteScrobbler(region: amRegion, logger: logger);
            vinylWebsiteScrobblerClient = new AppleMusicWebsiteScrobbler(
                region: amRegion,
                logger: logger,
                sourceService: "Vinyl");
            if (AMWin_RichPresence.Properties.Settings.Default.WebsiteScrobbleEnable) {
                _ = websiteScrobblerClient.init(websiteCredentials);
                _ = vinylWebsiteScrobblerClient.init(websiteCredentials);
            }

            // start Apple Music scraper
            amScraper = new(lastFMApiKey, Constants.RefreshPeriod, classicalComposerAsArtist,
                AMWin_RichPresence.Properties.Settings.Default.AppleMusicRegion, OnAppleMusicPlaybackUpdated, logger);

            if (AMWin_RichPresence.Properties.Settings.Default.VinylLineInEnabled) {
                _ = UpdateVinylLineInAsync();
            }
        }

        protected override void OnStartup(StartupEventArgs e) {
            base.OnStartup(e);
            taskbarIcon = (TaskbarIcon)FindResource("TaskbarIcon");
            if (e.Args.Contains(OpenSettingsWindowArg, StringComparer.OrdinalIgnoreCase)) {
                Current.Dispatcher.BeginInvoke(new Action(() => {
                    var settingsWindow = new SettingsWindow();
                    settingsWindow.Show();
                    settingsWindow.Focus();
                }));
            }
        }

        private async void Application_Exit(object sender, ExitEventArgs e) {
            taskbarIcon?.Dispose();
            await vinylConfigurationLock.WaitAsync();
            try {
                if (vinylLineInService != null) {
                    vinylLineInService.PlaybackUpdated -= OnVinylPlaybackUpdated;
                    await vinylLineInService.StopAsync();
                    vinylLineInService = null;
                }
            } finally {
                vinylConfigurationLock.Release();
            }
            discordClient.Disable();
            logger?.Log("Application finished");
        }

        private void OnAppleMusicPlaybackUpdated(AppleMusicInfo? info) {
            PublishPlaybackUpdate(info, PlaybackSource.AppleMusic);
        }

        private void OnVinylPlaybackUpdated(AppleMusicInfo? info) {
            PublishPlaybackUpdate(info, PlaybackSource.Vinyl);
        }

        internal VinylLineInStatus GetVinylLineInStatus() {
            if (vinylLineInService != null) {
                return vinylLineInService.GetStatus();
            }

            return new VinylLineInStatus(
                AMWin_RichPresence.Properties.Settings.Default.VinylLineInEnabled
                    ? "Not running"
                    : "Off",
                0);
        }

        private void PublishPlaybackUpdate(AppleMusicInfo? info, PlaybackSource source) {
            lock (sourceDispatchLock) {
                var sourceWebsiteScrobbler = source == PlaybackSource.Vinyl
                    ? vinylWebsiteScrobblerClient
                    : websiteScrobblerClient;
                if (AMWin_RichPresence.Properties.Settings.Default.WebsiteScrobbleEnable) {
                    if (info == null) {
                        _ = sourceWebsiteScrobbler.StopAsync();
                    } else if (info.IsPaused) {
                        _ = sourceWebsiteScrobbler.SetPausedAsync(info);
                    } else {
                        sourceWebsiteScrobbler.Scrobbleit(info);
                    }
                }

                if (info != null && (AMWin_RichPresence.Properties.Settings.Default.ShowRPWhenMusicPaused || !info.IsPaused)) {
                    var sourceLastFmScrobbler = source == PlaybackSource.Vinyl
                        ? vinylLastFmScrobblerClient
                        : lastFmScrobblerClient;
                    var sourceListenBrainzScrobbler = source == PlaybackSource.Vinyl
                        ? vinylListenBrainzScrobblerClient
                        : listenBrainzScrobblerClient;
                    if (AMWin_RichPresence.Properties.Settings.Default.LastfmEnable) {
                        sourceLastFmScrobbler.Scrobbleit(info);
                    }

                    if (AMWin_RichPresence.Properties.Settings.Default.ListenBrainzEnable) {
                        sourceListenBrainzScrobbler.Scrobbleit(info);
                    }
                }

                var selectedPresence = playbackSourceSelector.Update(
                    source,
                    info,
                    DateTime.UtcNow,
                    AMWin_RichPresence.Properties.Settings.Default.ShowRPWhenMusicPaused);
                ApplyDiscordPresence(selectedPresence);
            }
        }

        private void ApplyDiscordPresence(AppleMusicInfo? info) {
            lock (sourceDispatchLock) {
                if (AMWin_RichPresence.Properties.Settings.Default.EnableDiscordRP && info != null) {
                    discordClient.Enable();
                    discordClient.SetPresence(info,
                        AMWin_RichPresence.Properties.Settings.Default.ShowAppleMusicIcon,
                        AMWin_RichPresence.Properties.Settings.Default.EnableRPCoverImages,
                        AMWin_RichPresence.Properties.Settings.Default.ShowAlbumTitle);
                } else {
                    discordClient.Disable();
                }
            }
        }

        internal async Task<bool> UpdateVinylLineInAsync() {
            await vinylConfigurationLock.WaitAsync();
            try {
                if (vinylLineInService != null) {
                    vinylLineInService.PlaybackUpdated -= OnVinylPlaybackUpdated;
                    await vinylLineInService.StopAsync();
                    vinylLineInService = null;
                }

                _ = vinylWebsiteScrobblerClient.StopAsync();
                lock (sourceDispatchLock) {
                    var selectedInfo = playbackSourceSelector.Update(
                        PlaybackSource.Vinyl,
                        null,
                        DateTime.UtcNow,
                        AMWin_RichPresence.Properties.Settings.Default.ShowRPWhenMusicPaused);
                    ApplyDiscordPresence(selectedInfo);
                }

                if (!AMWin_RichPresence.Properties.Settings.Default.VinylLineInEnabled) {
                    return true;
                }

                try {
                    var service = new VinylLineInService(
                        AMWin_RichPresence.Properties.Settings.Default.VinylInputDeviceName,
                        AMWin_RichPresence.Properties.Settings.Default.VinylPythonExecutable,
                        AMWin_RichPresence.Properties.Settings.Default.AppleMusicRegion,
                        AMWin_RichPresence.Properties.Settings.Default.LastfmAPIKey,
                        logger);
                    service.PlaybackUpdated += OnVinylPlaybackUpdated;
                    vinylLineInService = service;
                    await service.StartAsync();
                    return true;
                } catch (Exception ex) {
                    logger?.Log($"[Vinyl] Could not start line-in monitoring: {ex.Message}");
                    if (vinylLineInService != null) {
                        vinylLineInService.PlaybackUpdated -= OnVinylPlaybackUpdated;
                        await vinylLineInService.StopAsync();
                        vinylLineInService = null;
                    }
                    return false;
                }
            } finally {
                vinylConfigurationLock.Release();
            }
        }

        internal void UpdateRPStatusDisplay(AppleMusicDiscordClient.RPStatusDisplayOptions newVal) {
            discordClient.statusDisplayOptions = newVal;
        }

        internal void UpdateDiscordClientPreference(DiscordClientType newClient) {
            discordClient.SetPreferredClient(newClient);
        }

        internal async Task<bool> UpdateLastfmCreds() {
            var results = await Task.WhenAll(
                lastFmScrobblerClient.UpdateCredsAsync(lastFmCredentials),
                vinylLastFmScrobblerClient.UpdateCredsAsync(lastFmCredentials));
            return results.All(result => result);
        }

        internal Task<(string Username, string SessionKey)> AuthorizeLastFmAsync() {
            return lastFmScrobblerClient.AuthorizeAsync(lastFmCredentials.apiKey, lastFmCredentials.apiSecret);
        }

        internal async Task<bool> UpdateListenBrainzCreds() {
            var results = await Task.WhenAll(
                listenBrainzScrobblerClient.UpdateCredsAsync(listenBrainzCredentials),
                vinylListenBrainzScrobblerClient.UpdateCredsAsync(listenBrainzCredentials));
            return results.All(result => result);
        }

        internal async Task<bool> UpdateWebsiteCreds() {
            var results = await Task.WhenAll(
                websiteScrobblerClient.UpdateCredsAsync(websiteCredentials),
                vinylWebsiteScrobblerClient.UpdateCredsAsync(websiteCredentials));
            return results.All(result => result);
        }

        internal Task StopWebsiteScrobbling() {
            return Task.WhenAll(websiteScrobblerClient.StopAsync(), vinylWebsiteScrobblerClient.StopAsync());
        }

        internal void UpdateRegion() {
            var region = AMWin_RichPresence.Properties.Settings.Default.AppleMusicRegion;
            logger?.Log($"Changed region to {region}");
            amScraper.ChangeRegion(region);
        }

        internal void UpdateScraperPreferences(bool composerAsArtist) {
            amScraper.composerAsArtist = composerAsArtist;
        }

        internal async Task CheckForUpdates() {
            try {
                static int StringVerToInt(string v) {
                    var verStr = v[1..].Split("b")[0].Replace(".", "").PadRight(4, '0');
                    return int.Parse(verStr);
                }

                if (!Constants.HttpClient.DefaultRequestHeaders.UserAgent.Any()) {
                    Constants.HttpClient.DefaultRequestHeaders.Add("User-Agent", "AMWin-RP");
                }

                var result = await Constants.HttpClient.GetStringAsync(Constants.GithubReleasesApiUrl);
                using var json = JsonDocument.Parse(result);

                var verLocal = Constants.ProgramVersionBase;
                var verRemote = json.RootElement.GetProperty("name").GetString()!;

                var numverLocal = StringVerToInt(verLocal);
                var numverRemote = StringVerToInt(verRemote);

                // TODO add support for multiple beta versions (i.e. b1 and b2)
                if (numverRemote > numverLocal || (numverRemote == numverLocal && verLocal.Contains('b') && !verRemote.Contains('b'))) {
                    Application.Current.Dispatcher.Invoke((Action)async delegate {
                        var result = await new MessageBox {
                            Title = Localisation.Message_AppUpdate_Title,
                            Content = Localisation.Message_AppUpdate,
                            IsCloseButtonEnabled = false,
                            PrimaryButtonText = Localisation.Message_Yes,
                            SecondaryButtonText = Localisation.Message_No
                        }.ShowDialogAsync();

                        if (result == MessageBoxResult.Primary) {
                            Process.Start(new ProcessStartInfo {
                                FileName = Constants.GithubReleasesUrl,
                                UseShellExecute = true
                            });
                        }
                    });
                } else {
                    logger?.Log("No AMWin-RP updates available.");
                }
            } catch (Exception e) {
                logger?.Log($"Could not check for AMWin-RP updates: {e.Message}");
            }
        }
    }
}
