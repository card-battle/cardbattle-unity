using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace AGame.Core
{
    public class SoundManager : SingletonMono<SoundManager>
    {
        private readonly Dictionary<string, SoundData> _audioPool = new();
        private readonly Dictionary<string, AudioSource> _SFXAudioSourcePool = new();
        private AudioSource _BGMAudioSource;

        // Every sound SoundSetting configured, keyed by Path - kept around (not just the ones
        // that failed) so RetryFailedClips/the lazy per-play retry below can look a failed key's
        // SoundKVP back up without needing to hold the whole SoundSetting object alive.
        private readonly Dictionary<string, SoundSetting.SoundKVP> _allSounds = new();

        // Paths whose most recent load attempt came back null (ClipLoader/Resources.Load
        // returned null, or ClipLoader threw) - kept out of _audioPool entirely (see LoadOne)
        // rather than pooled with a null Clip, so RetryFailedClips/TryRetryInBackground have
        // something to act on instead of PlaySFX/PlayBGM silently no-oping on a zombie entry for
        // the rest of the session.
        private readonly HashSet<string> _failedPaths = new();

        // Paths currently mid-load, whether from the initial batch, an explicit
        // RetryFailedClips() call, or an on-play retry - guards against two of those triggers
        // firing a redundant concurrent load for the same key (a UI sound mashed rapidly while
        // its very first retry is still in flight, for instance).
        private readonly HashSet<string> _loadingInFlight = new();

        private const string SoundOnKey = "AGameCore_IsSoundOn";
        private const string VibrateOnKey = "AGameCore_IsVibrateOn";

        private bool _isInitialize;
        private string _previousBGMKey = "";
        private CancellationTokenSource _bgmFadeCts;

        public bool IsSoundOn { get; private set; } = true;
        public bool IsVibrateOn { get; private set; } = true;

        /// <summary>
        ///     Optional override for resolving a SoundKVP.Path to its AudioClip. Unset (the default)
        ///     keeps the original Resources.Load(path) behavior; set it before calling Load() to
        ///     route through something else instead - e.g. content-pipeline's Addressables-backed
        ///     IAssetProvider - so clips don't have to live under a Resources folder (and ship in
        ///     every build) just to be playable. This package can't reference content-pipeline
        ///     itself (content-pipeline already depends on this package), so the wiring has to come
        ///     from project code that depends on both.
        /// </summary>
        public Func<string, UniTask<AudioClip>> ClipLoader { get; set; }

        protected override void Awake()
        {
            base.Awake();
            IsSoundOn = SaveManager.GetBool(SoundOnKey, true);
            IsVibrateOn = SaveManager.GetBool(VibrateOnKey, true);
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            _bgmFadeCts?.Cancel();
            _bgmFadeCts?.Dispose();
        }

        /// <summary>
        ///     Enables or disables sound effects/BGM playback and persists the choice.
        /// </summary>
        public void SetSoundOn(bool isOn)
        {
            IsSoundOn = isOn;
            SaveManager.SetBool(SoundOnKey, isOn);
        }

        /// <summary>
        ///     Enables or disables device vibration and persists the choice.
        /// </summary>
        public void SetVibrateOn(bool isOn)
        {
            IsVibrateOn = isOn;
            SaveManager.SetBool(VibrateOnKey, isOn);
        }

        /// <summary>
        ///     Loads the SoundSetting asset and preloads every configured clip into the audio pool.
        ///     Safe to call multiple times; only the first call does any work - see
        ///     <see cref="RetryFailedClips"/> to retry whatever failed (e.g. once the caller knows
        ///     the underlying content is now actually available), and PlaySFX/PlayBGM/
        ///     PlaySFXMultipleTimes below, which retry a failed key lazily the moment something
        ///     tries to play it.
        /// </summary>
        public async UniTask Load()
        {
            if (_isInitialize) return;

            _isInitialize = true;

            var setting = SoundSetting.LoadAsset();
            foreach (var sound in setting.SoundData) _allSounds[sound.Path] = sound;

            await DelayToShow(setting);
        }

        private async UniTask DelayToShow(SoundSetting setting)
        {
            foreach (var sound in setting.SoundData)
            {
                await LoadOne(sound);
                await UniTask.Yield();
            }
        }

        /// <summary>
        ///     Loads one SoundKVP's clip and pools it under sound.Path, unless a load for that
        ///     exact path is already in flight (see _loadingInFlight). A load that comes back null
        ///     - because the loader returned null, or because it threw - is recorded in
        ///     _failedPaths and left out of _audioPool entirely, rather than pooled with
        ///     Clip == null: PlaySFX/PlayBGM would otherwise find the key present, treat it as
        ///     loaded, and silently do nothing every time for the rest of the session with no way
        ///     to recover. Idempotent either way: a retry that succeeds clears the path from
        ///     _failedPaths; one that fails again leaves it there for the next retry.
        /// </summary>
        private async UniTask LoadOne(SoundSetting.SoundKVP sound)
        {
            if (_loadingInFlight.Contains(sound.Path)) return;
            _loadingInFlight.Add(sound.Path);

            try
            {
                AudioClip clip;
                try
                {
                    clip = ClipLoader != null
                        ? await ClipLoader(sound.Path)
                        : Resources.Load<AudioClip>(sound.Path);
                }
                catch (Exception e)
                {
                    // A custom ClipLoader throwing (rather than returning null) must not behave
                    // any differently from an ordinary load failure - otherwise one bad clip would
                    // abort the whole batch this is called from (DelayToShow's/RetryFailedClips'
                    // own foreach), leaving every sound after it never even attempted.
                    GameLog.LogWarning($"[SoundManager] ClipLoader threw loading '{sound.Path}': {e.Message}");
                    clip = null;
                }

                if (clip == null)
                {
                    GameLog.LogWarning($"[SoundManager] Failed to load clip for '{sound.Path}' - will retry.");
                    _failedPaths.Add(sound.Path);
                    return;
                }

                _failedPaths.Remove(sound.Path);
                _audioPool[sound.Path] = new SoundData
                {
                    Clip = clip,
                    Volume = sound.Volume
                };
            }
            finally
            {
                _loadingInFlight.Remove(sound.Path);
            }
        }

        /// <summary>
        ///     Explicitly retries every clip _failedPaths is still holding onto. Meant for a
        ///     caller that knows the underlying content just became available - e.g. the game's
        ///     own login flow calling this once its startup content download finishes, since
        ///     that's the point any Addressables bundle a clip lives in is guaranteed to actually
        ///     be present locally, making a retry here near-certain to succeed for anything that
        ///     only failed because this class's own initial Load() (typically fired long before
        ///     that download even starts) got there first. PlaySFX/PlayBGM/PlaySFXMultipleTimes
        ///     cover anything this misses lazily, on next use.
        ///     Snapshotted into an array first since LoadOne mutates _failedPaths (removing an
        ///     entry on success), and iterating the live collection while doing that would skip
        ///     whichever entry follows a just-removed one.
        /// </summary>
        public async UniTask RetryFailedClips()
        {
            // HashSet<T> has no native ToArray() (that's a LINQ extension method this file
            // otherwise has no need to import) - List<T>'s IEnumerable<T> constructor snapshots
            // it just as well.
            foreach (var path in new List<string>(_failedPaths))
            {
                if (_allSounds.TryGetValue(path, out var sound)) await LoadOne(sound);
                await UniTask.Yield();
            }
        }

        /// <summary>
        ///     Kicks off a background reload for soundKey if it's a known sound that previously
        ///     failed, without blocking the caller - called from PlaySFX/PlayBGM/
        ///     PlaySFXMultipleTimes whenever they find soundKey missing from _audioPool. This
        ///     specific play attempt still finds nothing to play (there is no synchronous way to
        ///     wait on a fetch without blocking a frame), but the *next* attempt self-heals once
        ///     this lands, without requiring any caller to remember to call Load()/
        ///     RetryFailedClips again. A no-op for a key that never failed (nothing to retry) or
        ///     isn't a configured sound at all (a typo'd soundKey, say).
        /// </summary>
        private void TryRetryInBackground(string soundKey)
        {
            if (!_failedPaths.Contains(soundKey)) return;
            if (!_allSounds.TryGetValue(soundKey, out var sound)) return;
            LoadOne(sound).Forget();
        }

        /// <summary>
        ///     Crossfades from the currently playing BGM (if any) into the clip registered under soundKey.
        /// </summary>
        public AudioSource PlayBGM(string soundKey, float volume = 1f)
        {
            if (!_audioPool.TryGetValue(soundKey, out var value))
            {
                TryRetryInBackground(soundKey);
                return null;
            }

            if (_BGMAudioSource == null)
            {
                var newAudioSource = new GameObject("BGM AudioSource").AddComponent<AudioSource>();
                newAudioSource.transform.parent = transform;
                _BGMAudioSource = newAudioSource;
            }

            if (_previousBGMKey != soundKey)
            {
                _previousBGMKey = soundKey;

                // Cancel any fade already in flight so it can't keep fighting this one over
                // _BGMAudioSource.volume/.clip (a superseded fade would otherwise never see its
                // own exit condition satisfied and run forever).
                _bgmFadeCts?.Cancel();
                _bgmFadeCts?.Dispose();
                _bgmFadeCts = new CancellationTokenSource();
                FadeThenChange(_BGMAudioSource, value.Clip, volume, _bgmFadeCts.Token).Forget();
            }

            if (!_BGMAudioSource.isPlaying) _BGMAudioSource.UnPause();

            return _BGMAudioSource;
        }

        /// <summary>
        ///     Triggers a haptic vibration on iOS/Android, if vibration is enabled.
        /// </summary>
        public void Vibration()
        {
            if (!IsVibrateOn)
                return;

#if UNITY_IOS || UNITY_IPHONE || UNITY_ANDROID
            Handheld.Vibrate();
#endif
        }

        /// <summary>
        ///     Plays a sound effect registered under soundKey. Reuses one AudioSource per key,
        ///     so calling this again for the same key while it's playing restarts that source.
        /// </summary>
        public void PlaySFX(string soundKey, float pitch = 1f, float volume = -1.0f)
        {
            if (!IsSoundOn) return;

            if (!_audioPool.ContainsKey(soundKey))
            {
                TryRetryInBackground(soundKey);
                return;
            }

            if (!_SFXAudioSourcePool.TryGetValue(soundKey, out var source))
            {
                source = new GameObject("SFX AudioSource").AddComponent<AudioSource>();
                source.transform.parent = transform;
                _SFXAudioSourcePool.Add(soundKey, source);
            }

            var pooled = _audioPool[soundKey];
            // Resolve volume: explicit override, or the volume configured for this sound in SoundSetting.
            volume = volume.Equals(-1.0f) ? pooled.Volume : volume;

            source.volume = volume;
            source.pitch = pitch;
            source.clip = pooled.Clip;

            // PlayOneShot so overlapping calls don't cancel a sound already in progress.
            source.PlayOneShot(pooled.Clip);
        }

        /// <summary>
        ///     Plays soundKey back-to-back "times" times. No-op if it's already playing.
        /// </summary>
        public async UniTask PlaySFXMultipleTimes(string soundKey, int times)
        {
            if (!IsSoundOn) return;

            if (!_audioPool.TryGetValue(soundKey, out var pooled))
            {
                TryRetryInBackground(soundKey);
                return;
            }

            if (!_SFXAudioSourcePool.TryGetValue(soundKey, out var source))
            {
                source = new GameObject("SFX AudioSource").AddComponent<AudioSource>();
                source.transform.parent = transform;
                _SFXAudioSourcePool.Add(soundKey, source);
            }

            if (source.isPlaying) return;

            for (var i = 0; i < times; i++)
            {
                source.PlayOneShot(pooled.Clip);
                await UniTask.Delay((int)(pooled.Clip.length * 1000));
            }
        }

        public void StopSFX(string soundKey)
        {
            if (_SFXAudioSourcePool.TryGetValue(soundKey, out var source)) source.Stop();
        }

        public bool ResumeBGM()
        {
            if (_BGMAudioSource == null) return false;

            _BGMAudioSource.UnPause();

            return true;
        }

        public void PauseBGM()
        {
            if (_BGMAudioSource == null) return;

            _BGMAudioSource.Pause();
        }

        /// <summary>
        ///     Fully stops the BGM and clears the current track, so the next PlayBGM call
        ///     (even for the same key) starts fresh instead of being treated as a no-op.
        /// </summary>
        public void StopBGM()
        {
            if (_BGMAudioSource == null) return;

            _BGMAudioSource.Stop();
            _previousBGMKey = "";
        }

        /// <summary>
        ///     Coroutine-based fade-out, kept for callers that aren't using UniTask.
        /// </summary>
        public static IEnumerator FadeOut(AudioSource audioSource, float fadeTime)
        {
            var startVolume = audioSource.volume;

            while (audioSource.volume > 0)
            {
                audioSource.volume -= startVolume * Time.deltaTime / fadeTime;

                yield return null;
            }

            audioSource.Stop();
            audioSource.volume = startVolume;
        }

        private const float BgmFadeDuration = .75f;

        /// <summary>
        ///     Fades the current clip out to silence, swaps to newClip, then fades in to targetVolume.
        ///     Driven by elapsed time (not the current volume) so it always completes in
        ///     BgmFadeDuration seconds even if another fade is concurrently changing a.volume.
        /// </summary>
        private static async UniTask FadeThenChange(AudioSource a, AudioClip newClip, float targetVolume,
            CancellationToken token)
        {
            var startVolume = a.volume;

            for (var t = 0f; t < BgmFadeDuration; t += Time.deltaTime)
            {
                a.volume = Mathf.Lerp(startVolume, 0f, t / BgmFadeDuration);
                if (await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow()) return;
            }

            if (token.IsCancellationRequested) return;

            a.volume = 0f;
            a.clip = newClip;
            a.loop = true;
            a.Play();

            for (var t = 0f; t < BgmFadeDuration; t += Time.deltaTime)
            {
                a.volume = Mathf.Lerp(0f, targetVolume, t / BgmFadeDuration);
                if (await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow()) return;
            }

            if (!token.IsCancellationRequested) a.volume = targetVolume;
        }

        private class SoundData
        {
            public AudioClip Clip;
            public float Volume;
        }
    }
}
