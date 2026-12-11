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

    public static async Task Speak(string text)
    {
        try
        {
            using var voice = new SpeechSynthesizer();
            var stream = await voice.SynthesizeTextToStreamAsync(text.Length > 600 ? text[..600] : text);
            player ??= new MediaPlayer();
            player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            player.Play();
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); } // no voice installed
    }
}
