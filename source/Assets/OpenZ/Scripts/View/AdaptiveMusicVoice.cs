using System;
using UnityEngine;

namespace OpenZ
{
    /// <summary>One Unity streaming voice; the sample mixer owns musical phase.</summary>
    internal sealed class AdaptiveMusicVoice : IDisposable
    {
        readonly GameObject host;
        readonly AudioSource source;
        readonly AudioLowPassFilter filter;
        readonly AudioClip clip;
        readonly AdaptiveMusicPlayback playback;
        bool paused, disposed;

        internal AdaptiveMusicVoice(Transform parent, float[] opening, AdaptiveMusicMixer mixer, AdaptiveMusicTrack demand)
        {
            playback = new AdaptiveMusicPlayback(opening, mixer, AdaptiveMusicBank.BarFrames, AdaptiveMusicBank.FadeFrames);
            playback.Request(demand);
            host = new GameObject("Adaptive music");
            host.transform.SetParent(parent, false);
            source = host.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0;
            source.loop = true;
            source.priority = 0;
            source.volume = 0;
            source.ignoreListenerPause = false;
            filter = host.AddComponent<AudioLowPassFilter>();
            filter.enabled = false;
            clip = AudioClip.Create("Reinstrumented common phase", AdaptiveMusicBank.ExtendedLoopFrames, 2,
                AdaptiveMusicBank.SampleRate, true, playback.Render);
            source.clip = clip;
            source.Play();
        }

        internal void SetMixer(AdaptiveMusicMixer mixer) => playback.SetMixer(mixer);
        internal void Request(AdaptiveMusicTrack track) => playback.Request(track);

        internal void Apply(float volume, bool pause, bool lowPass)
        {
            if (disposed) return;
            source.volume = Mathf.Clamp01(volume);
            filter.enabled = lowPass;
            if (lowPass) filter.cutoffFrequency = 900;
            if (pause != paused)
            {
                paused = pause;
                if (pause) source.Pause(); else source.UnPause();
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            source.Stop();
            source.clip = null;
            UnityEngine.Object.Destroy(host);
            UnityEngine.Object.Destroy(clip);
        }
    }
}
