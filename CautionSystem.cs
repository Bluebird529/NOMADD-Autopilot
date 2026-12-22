using System;
using UnityEngine;

namespace NOMADD.Autopilot
{
    public class CautionSystem : MonoBehaviour
    {
        private AudioClip _connectClip;
        private AudioClip _disconnectClip;

        private void Awake()
        {
            BuildProceduralClips();
        }

        public void NotifyModeEngaged(string summary)
        {
            string msg = string.IsNullOrEmpty(summary)
                ? "AP <b>Engaged</b>"
                : $"AP <b>{summary}</b> Engaged";
            PushHudReport(msg);
            PlayClip(_connectClip);
        }

        public void NotifyInfo(string message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                PushHudReport(message);
            }
        }

        public void TriggerDisconnected(string reason, bool isWarning = true)
        {
            string prefix = isWarning ? "CAUTION: AP <b>Disconnected</b>" : "AP <b>Disconnected</b>";
            string msg = string.IsNullOrEmpty(reason)
                ? prefix
                : $"{prefix} - {reason}";
            PushHudReport(msg);
            PlayClip(_disconnectClip);
        }

        private void PushHudReport(string message)
        {
            float duration = Plugin.CautionDisplaySeconds != null ? Plugin.CautionDisplaySeconds.Value : 4.5f;
            Plugin.Log?.LogInfo($"[AP] {message}");

            try
            {
                if (SceneSingleton<AircraftActionsReport>.i != null)
                {
                    SceneSingleton<AircraftActionsReport>.i.ReportText(message, duration);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"AircraftActionsReport unavailable: {ex.Message}");
            }
        }

        private void PlayClip(AudioClip clip)
        {
            if (clip == null || (Plugin.PlayCautionAudio != null && !Plugin.PlayCautionAudio.Value)) return;

            try
            {
                if (SoundManager.i != null)
                {
                    SoundManager.PlayInterfaceOneShot(clip);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"Could not play caution tone: {ex.Message}");
            }
        }

        private void BuildProceduralClips()
        {
            const int sampleRate = 44100;
            _connectClip = CreateToneClip("NOMADD_AP_Connect", sampleRate, new[]
            {
                (880f, 0.075f, 0.22f),
                (0f, 0.025f, 0.00f),
                (1174.66f, 0.110f, 0.24f)
            });

            _disconnectClip = CreateToneClip("NOMADD_AP_Disconnect", sampleRate, new[]
            {
                (1046.5f, 0.085f, 0.30f),
                (783.99f, 0.085f, 0.30f),
                (0f, 0.035f, 0.00f),
                (1046.5f, 0.085f, 0.30f),
                (783.99f, 0.085f, 0.30f),
                (0f, 0.035f, 0.00f),
                (659.25f, 0.150f, 0.28f)
            });
        }

        private static AudioClip CreateToneClip(string name, int sampleRate, (float freq, float dur, float amp)[] segments)
        {
            int totalSamples = 0;
            foreach (var seg in segments) totalSamples += Mathf.Max(1, Mathf.RoundToInt(seg.dur * sampleRate));

            float[] data = new float[totalSamples];
            int cursor = 0;
            foreach (var seg in segments)
            {
                int count = Mathf.Max(1, Mathf.RoundToInt(seg.dur * sampleRate));
                int fadeSamples = Mathf.Min(count / 8, Mathf.RoundToInt(0.008f * sampleRate));
                for (int i = 0; i < count && cursor < totalSamples; i++, cursor++)
                {
                    if (seg.freq <= 0f || seg.amp <= 0f) { data[cursor] = 0f; continue; }
                    float env = i < fadeSamples ? (float)i / fadeSamples : (i > count - fadeSamples ? (float)(count - i) / fadeSamples : 1f);
                    float t = (float)i / sampleRate;
                    float wave = Mathf.Sin(2f * Mathf.PI * seg.freq * t) * 0.85f + Mathf.Sin(4f * Mathf.PI * seg.freq * t) * 0.15f;
                    data[cursor] = wave * seg.amp * env;
                }
            }

            AudioClip clip = AudioClip.Create(name, totalSamples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
