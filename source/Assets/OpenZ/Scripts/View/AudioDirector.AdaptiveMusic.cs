using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenZ.Sim;
using UnityEngine;

namespace OpenZ
{
    public partial class AudioDirector
    {
        public static bool AdaptiveMusicEnabled
        {
            get => PlayerPrefs.GetInt("oz_adaptive_music", 0) != 0;
            set { PlayerPrefs.SetInt("oz_adaptive_music", value ? 1 : 0); PlayerPrefs.Save(); }
        }

        // Surge is -14.3 LUFS at 0.35 gain. The adaptive masters are near -16 LUFS
        // through a -12 dB Music bus, so this matches their nominal output levels.
        const float AdaptiveMusicMakeupDb = 4.6f;

        AdaptiveMusicSimulation adaptiveState;
        AdaptiveMusicVoice adaptiveVoice;
        Task<float[][]> adaptiveLoad;
        CancellationTokenSource adaptiveCancellation;
        ZWorld adaptiveWorld;
        bool adaptiveFailed;
        float adaptiveFade;
        bool AdaptiveMusicOwns => adaptiveVoice != null && AdaptiveMusicEnabled &&
            game != null && game.World != null && !game.World.GameOver;

        void AdaptiveMusicTick(float dt)
        {
            var world = game != null ? game.World : null;
            if (!ReferenceEquals(world, adaptiveWorld))
            {
                StopAdaptiveMusic();
                adaptiveWorld = world;
                adaptiveFailed = false;
            }
            if (world == null || world.GameOver || !AdaptiveMusicEnabled || !MusicOn)
            {
                StopAdaptiveMusic();
                if (world != null && !AdaptiveMusicEnabled) adaptiveFailed = false;
                return;
            }
            if (adaptiveFailed) return;
            if (adaptiveVoice == null && adaptiveLoad == null)
            {
                string biome;
                switch ((world.Map?.planet ?? "").ToLowerInvariant())
                {
                    case "arctic": case "snow": biome = "Arctic"; break;
                    case "city": biome = "City"; break;
                    case "jungle": biome = "Jungle"; break;
                    case "volcanic": biome = "Volcanic"; break;
                    case "desert": biome = "Desert"; break;
                    default:
                        adaptiveFailed = true;
                        Debug.LogWarning("[AdaptiveMusic] Unknown biome; OpenZ music remains active.");
                        return;
                }
                string directory = Path.Combine(Application.streamingAssetsPath, "AdaptiveMusic", biome);
                adaptiveState = new AdaptiveMusicSimulation(world.Time);
                world.AdaptiveMusic = adaptiveState;
                adaptiveCancellation = new CancellationTokenSource();
                var token = adaptiveCancellation.Token;
                adaptiveLoad = Task.Run(() => AdaptiveMusicBank.Load(directory, token), token);
                // Observe failures even when a scene/mode change cancels and drops the task.
                adaptiveLoad.ContinueWith(task => { _ = task.Exception; },
                    TaskContinuationOptions.OnlyOnFaulted);
            }
            if (adaptiveVoice == null && adaptiveLoad != null && adaptiveLoad.IsCompleted)
            {
                try
                {
                    var tracks = adaptiveLoad.GetAwaiter().GetResult();
                    adaptiveVoice = new AdaptiveMusicVoice(transform, tracks, adaptiveState.Requested, world.Map.planet);
                    adaptiveFade = 0;
                    FadeMusicOut(.6f);
                    Debug.Log("[AdaptiveMusic] Full biome bank ready; shared phase, two- or four-bar gates.");
                }
                catch (Exception error)
                {
                    adaptiveFailed = true;
                    Debug.LogWarning("[AdaptiveMusic] Bank could not be loaded; OpenZ music remains active. " + error.Message);
                }
                adaptiveLoad = null;
                adaptiveCancellation.Dispose(); adaptiveCancellation = null;
                if (adaptiveFailed) StopAdaptiveMusic();
            }
            if (adaptiveVoice == null) return;
            bool paused = AudioListener.pause || Time.timeScale <= 0 || game.paused;
            if (!paused) adaptiveFade = Mathf.Min(1, adaptiveFade + Mathf.Max(0, dt) / .6f);
            adaptiveVoice.Request(adaptiveState.Requested);
            float gain = masterVolume * Db(BusGainDb("Music") + pauseMusicDb + AdaptiveMusicMakeupDb) * adaptiveFade;
            adaptiveVoice.Apply(gain, paused, pauseMusicDb < 0);
        }

        void StopAdaptiveMusic()
        {
            if (adaptiveState != null && adaptiveWorld?.AdaptiveMusic == adaptiveState)
                adaptiveWorld.AdaptiveMusic = null;
            adaptiveState = null;
            adaptiveCancellation?.Cancel();
            adaptiveCancellation?.Dispose(); adaptiveCancellation = null;
            adaptiveLoad = null;
            adaptiveVoice?.Dispose(); adaptiveVoice = null;
            adaptiveFade = 0;
        }
    }
}
