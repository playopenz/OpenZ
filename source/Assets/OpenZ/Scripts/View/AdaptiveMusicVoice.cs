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
        readonly AdaptiveMusicMixer mixer;
        bool paused, disposed;

        internal long ElapsedFrames => mixer.ElapsedFrames;

        internal AdaptiveMusicVoice(Transform parent, float[][] tracks, AdaptiveMusicTrack initial, string biome)
        {
            mixer = new AdaptiveMusicMixer(tracks, AdaptiveMusicBank.GateFrames, AdaptiveMusicBank.FadeFrames, (int)initial, biome);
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
            clip = AudioClip.Create("Reinstrumented common phase", tracks[0].Length / 2, 2,
                AdaptiveMusicBank.SampleRate, true, mixer.Render);
            source.clip = clip;
            source.Play();
        }

        internal void Request(AdaptiveMusicTrack track) => mixer.Request(track);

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
