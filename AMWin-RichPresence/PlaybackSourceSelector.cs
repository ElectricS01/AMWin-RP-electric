using System;

namespace AMWin_RichPresence {
    internal enum PlaybackSource {
        AppleMusic,
        Vinyl
    }

    internal sealed class PlaybackSourceSelector {
        private readonly object sync = new();
        private AppleMusicInfo? appleMusicInfo;
        private AppleMusicInfo? vinylInfo;
        private DateTime appleMusicUpdatedAt;
        private DateTime vinylUpdatedAt;

        internal AppleMusicInfo? Update(PlaybackSource source, AppleMusicInfo? info, DateTime updatedAt, bool showPaused) {
            lock (sync) {
                if (source == PlaybackSource.AppleMusic) {
                    appleMusicInfo = info;
                    appleMusicUpdatedAt = updatedAt;
                } else {
                    vinylInfo = info;
                    vinylUpdatedAt = updatedAt;
                }

                return SelectLocked(showPaused);
            }
        }

        internal AppleMusicInfo? Select(bool showPaused) {
            lock (sync) {
                return SelectLocked(showPaused);
            }
        }

        private AppleMusicInfo? SelectLocked(bool showPaused) {
            var appleIsPlaying = appleMusicInfo != null && !appleMusicInfo.IsPaused;
            var vinylIsPlaying = vinylInfo != null && !vinylInfo.IsPaused;
            if (appleIsPlaying && vinylIsPlaying) {
                return vinylUpdatedAt > appleMusicUpdatedAt ? vinylInfo : appleMusicInfo;
            }
            if (appleIsPlaying) {
                return appleMusicInfo;
            }
            if (vinylIsPlaying) {
                return vinylInfo;
            }
            if (!showPaused) {
                return null;
            }
            if (appleMusicInfo == null) {
                return vinylInfo;
            }
            if (vinylInfo == null) {
                return appleMusicInfo;
            }
            return vinylUpdatedAt > appleMusicUpdatedAt ? vinylInfo : appleMusicInfo;
        }
    }
}
