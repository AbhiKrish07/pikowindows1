using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechRecognition;
using Windows.Media.SpeechSynthesis;

namespace Piko.App;

/// Talking to Wisp: Windows' own speech recognition for one sentence at a time, and its voice for the answer.
static class Voice
{
    static MediaPlayer? player;

    public static async Task<(string Text, string? Problem)> Listen()
    {
        try
        {
            player?.Pause();
            using var recognizer = new SpeechRecognizer();
            var ready = await recognizer.CompileConstraintsAsync();
            if (ready.Status != SpeechRecognitionResultStatus.Success) return ("", $"Speech isn't ready ({ready.Status}).");
            var heard = await recognizer.RecognizeAsync();
            return heard.Status == SpeechRecognitionResultStatus.Success && heard.Text.Length > 0 ? (heard.Text, null) : ("", "I didn't catch that.");
        }
        catch (Exception e)
        {
            // Usually "Online speech recognition" or the microphone is switched off.
            return ("", $"Windows wouldn't listen. Check Settings, Privacy, Speech and Microphone. ({e.Message})");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    public static bool Held(char key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    /// Hold the key and talk, as on the Mac. A quick tap listens for one sentence instead.
    public static async Task<(string Text, string? Problem)> Hold(Func<bool> held, Action<string> heard)
    {
        var began = DateTime.UtcNow;
        try
        {
            player?.Pause();
            using var recognizer = new SpeechRecognizer();
            var ready = await recognizer.CompileConstraintsAsync();
            if (ready.Status != SpeechRecognitionResultStatus.Success) return ("", $"Speech isn't ready ({ready.Status}).");
            if (!held() && DateTime.UtcNow - began < TimeSpan.FromSeconds(1.5)) return await Listen();
            var said = new List<string>();
            var session = recognizer.ContinuousRecognitionSession;
            session.ResultGenerated += (_, e) => { lock (said) said.Add(e.Result.Text); };
            recognizer.HypothesisGenerated += (_, e) => heard(e.Hypothesis.Text);
            await session.StartAsync();
            // Two minutes at most, in case a release is missed.
            while (held() && DateTime.UtcNow - began < TimeSpan.FromMinutes(2)) await Task.Delay(50);
            await session.StopAsync();
            lock (said)
            {
                var text = string.Join(' ', said).Trim();
                return text.Length > 0 ? (text, null) : ("", "I didn't catch that.");
            }
        }
        catch (Exception e)
        {
            return ("", $"Windows wouldn't listen. Check Settings, Privacy, Speech and Microphone. ({e.Message})");
        }
    }

    /// Set from the chosen character.
    public static double Rate = 1, Pitch = 1;

    public static bool Quiet;

    public static async Task Speak(string text)
    {
        if (Quiet) return;
        try
        {
            using var voice = new SpeechSynthesizer();
            voice.Options.SpeakingRate = Rate;
            voice.Options.AudioPitch = Pitch;
            var stream = await voice.SynthesizeTextToStreamAsync(text.Length > 600 ? text[..600] : text);
            player ??= new MediaPlayer();
            player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            player.Play();
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); } // no voice installed
    }
}
