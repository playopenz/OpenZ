using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenZ
{
    // One music source survives the outgoing scene while a map is loading.
    internal sealed class OzLoadingMusic : MonoBehaviour
    {
        internal const string Label = "LOADING MUSIC";
        const string Preference = "oz_loading_music";
        static OzLoadingMusic current;
        AudioSource source;
        float gain = 1f;

        internal static bool Enabled
        {
            get => PlayerPrefs.GetInt(Preference, 1) != 0;
            set { PlayerPrefs.SetInt(Preference, value ? 1 : 0); PlayerPrefs.Save(); }
        }

        internal static bool ReplacingSoundtrack => current && current.source && current.source.isPlaying;

        internal static void Begin()
        {
            if (current || !Enabled || !AudioDirector.MusicEnabled || Application.isBatchMode) return;
            var clip = Resources.Load<AudioClip>("Surge");
            if (!clip) return;

            var host = new GameObject("Map loading music");
            DontDestroyOnLoad(host);
            current = host.AddComponent<OzLoadingMusic>();
            var audio = current.source = host.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 0f;
            audio.ignoreListenerPause = true;
            audio.loop = true;
            audio.clip = clip;
            audio.volume = Volume;
            SceneManager.sceneLoaded += current.MapLoaded;
            audio.Play();
        }

        static float Volume => 0.35f * Mathf.Clamp01(PlayerPrefs.GetFloat("oz_vol_music", 1f))
            * (AudioDirector.I ? AudioDirector.I.masterVolume : 1f);

        void Update()
        {
            if (!Enabled || !AudioDirector.MusicEnabled) Destroy(gameObject);
            else source.volume = gain * Volume;
        }

        void MapLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single) return;
            SceneManager.sceneLoaded -= MapLoaded;
            StartCoroutine(Finish());
        }

        IEnumerator Finish()
        {
            // Keep the music playing while the first battlefield frame is initialized.
            yield return null;
            while (gain > 0f)
            {
                gain = Mathf.MoveTowards(gain, 0f, Time.unscaledDeltaTime / 0.25f);
                source.volume = gain * Volume;
                yield return null;
            }
            Destroy(gameObject);
        }

        void OnDisable()
        {
            SceneManager.sceneLoaded -= MapLoaded;
            if (current == this) current = null;
            if (source) source.Stop();
        }
    }
}
