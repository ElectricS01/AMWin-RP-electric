using Meziantou.Framework.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Localisation = AMWin_RichPresence.Properties.Localisation;
using MessageBox = Wpf.Ui.Controls.MessageBox;
using MessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace AMWin_RichPresence {
    /// <summary>
    /// Interaction logic for SettingsWindow.xaml
    /// </summary>
    public partial class SettingsWindow : FluentWindow {
        private bool isLanguageSelectorInitialized;
        private bool isDiscordClientSelectorInitialized;
        private bool isVinylDeviceSelectorInitialized;
        private readonly DispatcherTimer vinylStatusTimer = new() {
            Interval = TimeSpan.FromMilliseconds(500)
        };

        private bool amRegionValid {
            get { return Constants.ValidAppleMusicRegions.Contains(AppleMusicRegion.Text.ToLower()); }
        }

        public SettingsWindow() {
            ApplicationThemeManager.ApplySystemTheme();
            SystemThemeWatcher.Watch(this);
            InitializeComponent();
            InitializeLanguageSelector();
            InitializeDiscordClientSelector();
            InitializeVinylInputDevices();
            vinylStatusTimer.Tick += (_, _) => UpdateVinylRecognitionStatus();
            Closed += (_, _) => vinylStatusTimer.Stop();

            string imagePath = IsDarkMode()
                ? "/Resources/GitHub_Invertocat_White.png"
                : "/Resources/GitHub_Invertocat_Black.png";

            Image_GitHub.Source = new BitmapImage(new Uri(imagePath, UriKind.Relative));
            AppleMusicRegion.Text = Properties.Settings.Default.AppleMusicRegion.ToUpper();
            WebsiteSessionToken.Password = GetWebsiteSessionToken();
            LastfmConnectedUser.Text = string.IsNullOrWhiteSpace(GetLastFMSessionKey())
                ? Localisation.Settings_Scrobbling_LastFM_NotConnected
                : string.Format(
                    Localisation.Settings_Scrobbling_LastFM_ConnectedAs,
                    Properties.Settings.Default.LastfmUsername);
            UpdateVinylPythonStatus();
            UpdateVinylRecognitionStatus();
            vinylStatusTimer.Start();
        }

        private void UpdateVinylRecognitionStatus() {
            var status = ((App)Application.Current).GetVinylLineInStatus();
            VinylCurrentStatus.Text = $"Status: {status.State}";
            VinylClipProgress.Text =
                $"Recognition clip: {status.CapturedSeconds:0.0} / {VinylLineInService.RecognitionClipSeconds:0.0} seconds";
        }

        private void SettingsWindow_PreviewKeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control) {
                e.Handled = true;
                Application.Current.Shutdown();
            }
        }

        private void CheckBox_RunOnStartup_Click(object sender, RoutedEventArgs e) {
            if (CheckBox_RunOnStartup.IsChecked == true) {
                AddStartupShortcut();
            } else {
                RemoveStartupShortcut();
            }
            SaveSettings();
        }

        private void CheckBox_CheckForUpdatesOnStartup_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void CheckBox_ClassicalComposerAsArtist_Click(object sender, RoutedEventArgs e) {
            ((App)Application.Current).UpdateScraperPreferences(CheckBox_ClassicalComposerAsArtist.IsChecked == true);
            SaveSettings();
        }

        private void CheckBox_EnableRPCoverImages_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void InitializeLanguageSelector() {
            TextBlock_LanguageLabel.Text = GetLocalisedString("Settings_General_Language", "Language");
            TextBlock_LanguageDescription.Text = GetLocalisedString("Settings_General_Language_Description", "Restart the app after changing the language.");
            ComboBoxItem_LanguageSystem.Content = GetLocalisedString("Settings_General_Language_System", "System default (System default)");
            ComboBoxItem_LanguageEnglish.Content = GetLocalisedString("Settings_General_Language_English", "English (English)");
            ComboBoxItem_LanguageGerman.Content = GetLocalisedString("Settings_General_Language_German", "German (Deutsch)");
            ComboBoxItem_LanguageTurkish.Content = GetLocalisedString("Settings_General_Language_Turkish", "Turkce (Turkce)");
            ComboBoxItem_LanguageKorean.Content = GetLocalisedString("Settings_General_Language_Korean", "Korean (한국어)");
            ComboBoxItem_LanguageJapanese.Content = GetLocalisedString("Settings_General_Language_Japanese", "Japanese (日本語)");
            ComboBoxItem_LanguageRussian.Content = GetLocalisedString("Settings_General_Language_Russian", "Russian (Русский)");
            ComboBoxItem_LanguageSpanish.Content = GetLocalisedString("Settings_General_Language_Spanish", "Spanish - Spain (Español de España)");
            ComboBoxItem_LanguageLatam.Content = GetLocalisedString("Settings_General_Language_Latam", "Spanish - Latin America (Español de Latinoamérica)");

            var selectedLanguage = App.NormalizeLanguageCode(Properties.Settings.Default.Language);
            if (!String.Equals(selectedLanguage, Properties.Settings.Default.Language, StringComparison.Ordinal)) {
                Properties.Settings.Default.Language = selectedLanguage;
                SaveSettings();
            }

            ComboBox_Language.SelectedItem = selectedLanguage switch {
                "en" => ComboBoxItem_LanguageEnglish,
                "de" => ComboBoxItem_LanguageGerman,
                "tr" => ComboBoxItem_LanguageTurkish,
                "ko" => ComboBoxItem_LanguageKorean,
                "ja" => ComboBoxItem_LanguageJapanese,
                "ru" => ComboBoxItem_LanguageRussian,
                "es" => ComboBoxItem_LanguageSpanish,
                "es-MX" => ComboBoxItem_LanguageLatam,
                _ => ComboBoxItem_LanguageSystem
            };

            isLanguageSelectorInitialized = true;
        }

        private void InitializeDiscordClientSelector() {
            TextBlock_DiscordClientLabel.Text = GetLocalisedString("Settings_Discord_ClientChoice", "Send Rich Presence to");
            TextBlock_DiscordClientDescription.Text = GetLocalisedString("Settings_Discord_ClientChoice_Description", "Choose which Discord app receives Rich Presence when you have more than one running (e.g. Stable and Canary). Leave on Automatic if you only use one.");
            ComboBoxItem_DiscordClientAuto.Content = GetLocalisedString("Settings_Discord_ClientChoice_Auto", "Automatic (any running client)");
            ComboBoxItem_DiscordClientStable.Content = GetLocalisedString("Settings_Discord_ClientChoice_Stable", "Discord (Stable)");
            ComboBoxItem_DiscordClientPTB.Content = GetLocalisedString("Settings_Discord_ClientChoice_PTB", "Discord PTB");
            ComboBoxItem_DiscordClientCanary.Content = GetLocalisedString("Settings_Discord_ClientChoice_Canary", "Discord Canary");

            var selectedIndex = Properties.Settings.Default.DiscordClientPreference;
            if (selectedIndex < 0 || selectedIndex >= ComboBox_DiscordClient.Items.Count) {
                selectedIndex = 0;
            }
            ComboBox_DiscordClient.SelectedIndex = selectedIndex;

            isDiscordClientSelectorInitialized = true;
        }

        private static string GetLocalisedString(string key, string fallback) {
            return Localisation.ResourceManager.GetString(key, Localisation.Culture) ?? fallback;
        }

        private async void ComboBox_Language_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (!isLanguageSelectorInitialized) {
                return;
            }

            if (ComboBox_Language.SelectedItem is not ComboBoxItem selectedItem || selectedItem.Tag is not string selectedLanguage) {
                return;
            }

            var normalizedLanguage = App.NormalizeLanguageCode(selectedLanguage);
            if (normalizedLanguage == App.NormalizeLanguageCode(Properties.Settings.Default.Language)) {
                return;
            }

            Properties.Settings.Default.Language = normalizedLanguage;
            SaveSettings();
            App.ApplyLanguagePreference();

            var result = await new MessageBox {
                Title = GetLocalisedString("Message_RestartRequired_Title", "Restart Required"),
                Content = GetLocalisedString("Message_RestartRequired_Content", "Restart now to apply the language change?"),
                IsCloseButtonEnabled = false,
                PrimaryButtonText = Localisation.Message_Yes,
                SecondaryButtonText = Localisation.Message_No,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            }.ShowDialogAsync();

            if (result == MessageBoxResult.Primary) {
                App.RestartApplication(openSettingsWindow: true);
            }
        }

        private void AppleMusicRegion_TextChanged(object sender, TextChangedEventArgs e) {
            AppleMusicRegion.CharacterCasing = CharacterCasing.Upper;
            AppleMusicRegionStatusIcon.Visibility = amRegionValid ? Visibility.Hidden : Visibility.Visible;
        }

        private void AppleMusicRegion_LostFocus(object sender, RoutedEventArgs e) {
            UpdateAppleMusicRegion();
        }

        private void AppleMusicRegion_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) {
            if (e.Key == System.Windows.Input.Key.Enter) {
                UpdateAppleMusicRegion();
            }
        }

        private void CheckBox_EnableDiscordRP_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void CheckBox_ShowRPWhenMusicPaused_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void CheckBox_ShowAppleMusicIcon_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }
        private void CheckBox_ShowAlbumTitle_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void ComboBox_RPDisplayChoice_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            var newOption = AppleMusicDiscordClient.StatusDisplayOptionFromIndex(ComboBox_RPDisplayChoice.SelectedIndex);
            ((App)Application.Current).UpdateRPStatusDisplay(newOption);
            SaveSettings();
        }

        private void ComboBox_DiscordClient_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (!isDiscordClientSelectorInitialized) {
                return;
            }
            var selectedIndex = ComboBox_DiscordClient.SelectedIndex;
            Properties.Settings.Default.DiscordClientPreference = selectedIndex;
            SaveSettings();
            ((App)Application.Current).UpdateDiscordClientPreference((DiscordClientType)selectedIndex);
        }

        private void CheckBox_EnableSyncLyrics_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void CheckBox_ExtendLyricsLine_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void Button_OpenLyricCache_Click(object sender, RoutedEventArgs e) {
            var path = Path.Combine(Constants.AppDataFolder, "LyricCache");
            if (!Directory.Exists(path)) {
                Directory.CreateDirectory(path);
            }
            Process.Start(new ProcessStartInfo {
                FileName = path,
                UseShellExecute = true
            });
        }

        private async void Button_DeleteLyricCache_Click(object sender, RoutedEventArgs e) {
            var path = Path.Combine(Constants.AppDataFolder, "LyricCache");
            if (Directory.Exists(path)) {
                var result = await new MessageBox {
                    Title = Localisation.Message_ClearLyricCache_Title,
                    Content = Localisation.Message_ClearLyricCache,
                    IsCloseButtonEnabled = false,
                    PrimaryButtonText = Localisation.Message_Yes,
                    SecondaryButtonText = Localisation.Message_No,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                }.ShowDialogAsync();

                if (result == MessageBoxResult.Primary) {
                    try {
                        foreach (var file in Directory.GetFiles(path)) {
                            File.Delete(file);
                        }
                        await new MessageBox {
                            Title = Localisation.Message_ClearedLyricCache_Title,
                            Content = Localisation.Message_ClearedLyricCache,
                            IsPrimaryButtonEnabled = false,
                            IsSecondaryButtonEnabled = false,
                            Owner = this,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        }.ShowDialogAsync();
                    } catch (Exception ex) {
                        await new MessageBox {
                            Title = Localisation.Message_Error,
                            Content = Localisation.Message_ClearLyricCache_Fail + ex.Message,
                            IsPrimaryButtonEnabled = false,
                            IsSecondaryButtonEnabled = false,
                            Owner = this,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        }.ShowDialogAsync();
                    }
                }
            } else {
                await new MessageBox {
                    Title = Localisation.Message_Information,
                    Content = Localisation.Message_ClearLyricCache_FailNotFound,
                    IsPrimaryButtonEnabled = false,
                    IsSecondaryButtonEnabled = false,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                }.ShowDialogAsync();
            }
        }

        private void CheckBox_LastfmEnable_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void CheckBox_ListenBrainzEnable_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private async void CheckBox_WebsiteScrobbleEnable_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
            if (Properties.Settings.Default.WebsiteScrobbleEnable) {
                await ((App)Application.Current).UpdateWebsiteCreds();
            } else {
                await ((App)Application.Current).StopWebsiteScrobbling();
            }
        }

        private void InitializeVinylInputDevices() {
            try {
                foreach (var device in VinylLineInService.GetInputDevices()) {
                    ComboBox_VinylInputDevice.Items.Add(new ComboBoxItem {
                        Content = device.Name,
                        Tag = device.Name
                    });
                }
            } catch (Exception ex) {
                Trace.WriteLine($"Could not enumerate vinyl input devices: {ex.Message}");
                ComboBox_VinylInputDevice.Items.Add(new ComboBoxItem {
                    Content = VinylLineInService.DefaultDeviceName,
                    Tag = VinylLineInService.DefaultDeviceName
                });
            }

            var selectedDevice = Properties.Settings.Default.VinylInputDeviceName;
            ComboBox_VinylInputDevice.SelectedItem = ComboBox_VinylInputDevice.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, selectedDevice, StringComparison.OrdinalIgnoreCase))
                ?? ComboBox_VinylInputDevice.Items.OfType<ComboBoxItem>().FirstOrDefault();
            if (ComboBox_VinylInputDevice.SelectedItem is ComboBoxItem selected
                && selected.Tag is string deviceName
                && selectedDevice != deviceName) {
                Properties.Settings.Default.VinylInputDeviceName = deviceName;
                SaveSettings();
            }

            isVinylDeviceSelectorInitialized = true;
        }

        private async void CheckBox_VinylLineInEnable_Click(object sender, RoutedEventArgs e) {
            Properties.Settings.Default.VinylLineInEnabled = CheckBox_VinylLineInEnable.IsChecked == true;
            SaveSettings();
            if (!await ((App)Application.Current).UpdateVinylLineInAsync()) {
                Properties.Settings.Default.VinylLineInEnabled = false;
                CheckBox_VinylLineInEnable.IsChecked = false;
                SaveSettings();
                await new MessageBox {
                    Title = "Vinyl line-in",
                    Content = "Could not start vinyl recognition. Install ShazamIO for the selected Python interpreter and check that the input device is available. See the AMWin-RP log for details.",
                    IsPrimaryButtonEnabled = false,
                    IsSecondaryButtonEnabled = false,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                }.ShowDialogAsync();
            }
        }

        private async void ComboBox_VinylInputDevice_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (!isVinylDeviceSelectorInitialized
                || ComboBox_VinylInputDevice.SelectedItem is not ComboBoxItem selected
                || selected.Tag is not string deviceName) {
                return;
            }

            Properties.Settings.Default.VinylInputDeviceName = deviceName;
            SaveSettings();
            if (Properties.Settings.Default.VinylLineInEnabled
                && !await ((App)Application.Current).UpdateVinylLineInAsync()) {
                await new MessageBox {
                    Title = "Vinyl line-in",
                    Content = "Could not open the selected audio input. Choose an available input device or check the AMWin-RP log.",
                    IsPrimaryButtonEnabled = false,
                    IsSecondaryButtonEnabled = false,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                }.ShowDialogAsync();
            }
        }

        private async void SaveVinylPythonExecutable_Click(object sender, RoutedEventArgs e) {
            Properties.Settings.Default.VinylPythonExecutable = VinylPythonExecutable.Text.Trim();
            SaveSettings();
            UpdateVinylPythonStatus();
            if (Properties.Settings.Default.VinylLineInEnabled
                && !await ((App)Application.Current).UpdateVinylLineInAsync()) {
                await new MessageBox {
                    Title = "Vinyl line-in",
                    Content = "Could not start the configured Python/ShazamIO runtime. Verify the executable path and install shazamio in that environment.",
                    IsPrimaryButtonEnabled = false,
                    IsSecondaryButtonEnabled = false,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                }.ShowDialogAsync();
            }
        }

        private void UpdateVinylPythonStatus() {
            var executable = string.IsNullOrWhiteSpace(Properties.Settings.Default.VinylPythonExecutable)
                ? "python"
                : Properties.Settings.Default.VinylPythonExecutable;
            VinylPythonStatus.Text = $"Recognition uses ShazamIO through '{executable}'. Python and shazamio must be installed separately.";
        }

        private void CheckBox_LastfmCleanAlbumName_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void CheckBox_LastfmCleanSongName_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void CheckBox_LastfmScrobblePrimary_Click(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private void CheckBox_ScrobblePreferAppleMusicWebDuration_Checked(object sender, RoutedEventArgs e) {
            SaveSettings();
        }

        private static void AddStartupShortcut() {
            // from https://stackoverflow.com/questions/234231/creating-application-shortcut-in-a-directory
            var t = Type.GetTypeFromCLSID(new Guid("72C24DD5-D70A-438B-8A42-98424B88AFB8")); // Windows Script Host Shell Object
            dynamic shell = Activator.CreateInstance(t!)!;
            try {
                var lnk = shell.CreateShortcut(Constants.AppShortcutPath);
                try {
                    lnk.TargetPath = Constants.ExePath;
                    lnk.IconLocation = $"{Constants.ExePath}, 0";
                    lnk.Save();
                } finally {
                    Marshal.FinalReleaseComObject(lnk);
                }
            } finally {
                Marshal.FinalReleaseComObject(shell);
            }
        }

        private static void RemoveStartupShortcut() {
            File.Delete(Constants.AppShortcutPath);
        }

        private static void SaveSettings() {
            Properties.Settings.Default.Save();
        }

        private void UpdateAppleMusicRegion() {
            if (amRegionValid) {
                Properties.Settings.Default.AppleMusicRegion = AppleMusicRegion.Text.ToLower();
            } else {
                AppleMusicRegion.Text = Properties.Settings.Default.AppleMusicRegion.ToUpper();
            }
            SaveSettings();
            ((App)Application.Current).UpdateRegion();
        }

        private void ScrobbleMaxTime_TextChanged(object sender, TextChangedEventArgs e) {
            try {
                int.Parse(ScrobbleMaxTime.Text);
            } catch {
                ScrobbleMaxTime.Text = $"{Properties.Settings.Default.ScrobbleMaxWait}";
            } finally {
                SaveSettings();
            }
        }

        private async void ConnectLastFMCreds_Click(object sender, RoutedEventArgs e) {
            ConnectLastFMCreds.IsEnabled = false;
            try {
                SaveSettings();
                LastfmConnectedUser.Text = Localisation.Settings_Scrobbling_LastFM_Waiting;
                var session = await ((App)Application.Current).AuthorizeLastFmAsync();
                CredentialManager.WriteCredential(
                    applicationName: Constants.LastFMSessionTargetName,
                    userName: session.Username,
                    secret: session.SessionKey,
                    persistence: CredentialPersistence.LocalMachine);
                Properties.Settings.Default.LastfmUsername = session.Username;
                SaveSettings();

                if (!await ((App)Application.Current).UpdateLastfmCreds()) {
                    throw new InvalidOperationException(Localisation.Message_LastFM_Authentication_Fail);
                }

                LastfmConnectedUser.Text = string.Format(
                    Localisation.Settings_Scrobbling_LastFM_ConnectedAs,
                    session.Username);
                await new MessageBox {
                    Title = Localisation.Message_LastFM_Authentication_Title,
                    Content = Localisation.Message_LastFM_Authentication_Success,
                    IsPrimaryButtonEnabled = false,
                    IsSecondaryButtonEnabled = false,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                }.ShowDialogAsync();
            } catch (Exception ex) {
                Trace.WriteLine(ex.Message);
                Trace.WriteLine(ex.StackTrace);
                LastfmConnectedUser.Text = Localisation.Settings_Scrobbling_LastFM_NotConnected;
                await new MessageBox {
                    Title = Localisation.Message_LastFM_Authentication_Title,
                    Content = $"{Localisation.Message_LastFM_Authentication_Fail}{Environment.NewLine}{ex.Message}",
                    IsPrimaryButtonEnabled = false,
                    IsSecondaryButtonEnabled = false,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                }.ShowDialogAsync();
            } finally {
                ConnectLastFMCreds.IsEnabled = CheckBox_LastfmEnable.IsChecked == true;
            }
        }

        private async void SaveListenBrainzCreds_Click(object sender, RoutedEventArgs e) {
            if (Properties.Settings.Default.ListenBrainzEnable) {
                // Signals the ListenBrainz Scrobbler to re-init with new credentials
                var result = await ((App)Application.Current).UpdateListenBrainzCreds();
                if (result) {
                    await new MessageBox {
                        Title = Localisation.Message_ListenBrainz_Authentication_Title,
                        Content = Localisation.Message_ListenBrainz_Authentication_Success,
                        IsPrimaryButtonEnabled = false,
                        IsSecondaryButtonEnabled = false,
                        Owner = this,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    }.ShowDialogAsync();
                } else {
                    await new MessageBox {
                        Title = Localisation.Message_ListenBrainz_Authentication_Title,
                        Content = Localisation.Message_ListenBrainz_Authentication_Fail,
                        IsPrimaryButtonEnabled = false,
                        IsSecondaryButtonEnabled = false,
                        Owner = this,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    }.ShowDialogAsync();
                }
            }
        }

        private async void SaveWebsiteCreds_Click(object sender, RoutedEventArgs e) {
            try {
                CredentialManager.WriteCredential(
                    applicationName: Constants.WebsiteCredentialTargetName,
                    userName: "",
                    secret: WebsiteSessionToken.Password,
                    persistence: CredentialPersistence.LocalMachine);
                SaveSettings();

                if (Properties.Settings.Default.WebsiteScrobbleEnable) {
                    var result = await ((App)Application.Current).UpdateWebsiteCreds();
                    await new MessageBox {
                        Title = Localisation.Message_Website_Authentication_Title,
                        Content = result
                            ? Localisation.Message_Website_Authentication_Success
                            : Localisation.Message_Website_Authentication_Fail,
                        IsPrimaryButtonEnabled = false,
                        IsSecondaryButtonEnabled = false,
                        Owner = this,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    }.ShowDialogAsync();
                }
            } catch (Exception ex) {
                Trace.WriteLine(ex.Message);
                Trace.WriteLine(ex.StackTrace);
                await new MessageBox {
                    Title = Localisation.Message_Website_Authentication_Title,
                    Content = Localisation.Message_Website_Authentication_Fail,
                    IsPrimaryButtonEnabled = false,
                    IsSecondaryButtonEnabled = false,
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                }.ShowDialogAsync();
            }
        }

        public static string GetLastFMPassword() {
            // Read the stored password from Windows Credential Manager and use it to log into Last.FM
            var cred = CredentialManager.ReadCredential(applicationName: Constants.LastFMCredentialTargetName);
            return cred?.Password ?? String.Empty;
        }

        public static string GetLastFMSessionKey() {
            var cred = CredentialManager.ReadCredential(applicationName: Constants.LastFMSessionTargetName);
            return cred?.Password ?? String.Empty;
        }

        public static string GetWebsiteSessionToken() {
            var cred = CredentialManager.ReadCredential(applicationName: Constants.WebsiteCredentialTargetName);
            return cred?.Password ?? String.Empty;
        }

        private void GitHubButton_Click(object sender, RoutedEventArgs e) {
            Process.Start(new ProcessStartInfo {
                FileName = Constants.GithubRepoUrl,
                UseShellExecute = true
            });
        }

        private bool IsDarkMode() {
            var lightTheme = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);

            return lightTheme is int value && value == 0;
        }

        private void NavItemGeneral_Click(object sender, RoutedEventArgs e) {
            ScrollViewerSettings.ScrollToVerticalOffset(
                SectionTitleGeneral.TranslatePoint(new Point(0, 0), ScrollViewerTop).Y
            );
        }

        private void NavItemDiscord_Click(object sender, RoutedEventArgs e) {
            ScrollViewerSettings.ScrollToVerticalOffset(
                SectionTitleDiscord.TranslatePoint(new Point(0, 0), ScrollViewerTop).Y
            );
        }

        private void NavItemScrobbling_Click(object sender, RoutedEventArgs e) {
            ScrollViewerSettings.ScrollToVerticalOffset(
                SectionTitleScrobbling.TranslatePoint(new Point(0, 0), ScrollViewerTop).Y
            );
        }
    }
}
