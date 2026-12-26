// Copyright (C) 2026 Cubic Postcode
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CursorSight.Core.Speech;

namespace CursorSight.Platform.Linux.Voice;

/// <summary>The Vosk speech recognizer and its small English model, both shipped with CursorSight. Works offline.</summary>
internal sealed partial class VoskModel : IDisposable
{
    private const string Library = "vosk";
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "speech");
    private static readonly string LibraryFile = Path.Combine(Folder, "libvosk.so"), ModelFolder = Path.Combine(Folder, "model");
    private byte[] _grammar = [];
    private readonly Lock _lock = new();
    private nint _model;

    static VoskModel() => NativeLibrary.SetDllImportResolver(typeof(VoskModel).Assembly, (string name, Assembly _, DllImportSearchPath? _) =>
        name == Library ? NativeLibrary.Load(LibraryFile) : 0);

    public static bool IsShipped => File.Exists(LibraryFile) && Directory.Exists(ModelFolder);

    /// <summary>A recognizer for CursorSight's commands. The first call loads the model, which can take a second or two.</summary>
    public Recognizer? TryCreate()
    {
        lock (_lock)
        {
            if (!Load()) return null;
            nint r = vosk_recognizer_new_grm(_model, 16000, _grammar);
            if (r == 0) return null;
            vosk_recognizer_set_words(r, 1);
            return new Recognizer(r);
        }
    }

    public bool Load()
    {
        lock (_lock)
        {
            if (_model != 0) return true;
            try
            {
                vosk_set_log_level(-1);
                _model = vosk_model_new(Encoding.UTF8.GetBytes(ModelFolder + "\0"));
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Core.Diagnostics.ErrorLog.Write(ex);
            }
            if (_model != 0) _grammar = Grammar();
            return _model != 0;
        }
    }

    /// <summary>All commands made of words that the model knows, as null-terminated JSON. "[unk]" stands for everything else that is said.</summary>
    private byte[] Grammar()
    {
        var known = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Knows(string word) => known.TryGetValue(word, out bool k) ? k : known[word] = vosk_model_find_word(_model, Encoding.UTF8.GetBytes(word + "\0")) >= 0;
        IEnumerable<string> phrases = VoiceGrammar.SamplePhrases().Where(p => p.Split(' ').All(Knows)).Append("[unk]");
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(phrases, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\0");
    }

    /// <summary>Frees the memory. It is loaded again when needed.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_model != 0) vosk_model_free(_model);   // Recognizers in use keep it alive themselves.
            _model = 0;
        }
    }

    /// <summary>What was heard, how sure the recognizer is of its least certain word, and when the first word began, in seconds.</summary>
    internal readonly record struct Heard(string Text, double Confidence, double Start)
    {
        public static Heard FromJson(string json)
        {
            using JsonDocument d = JsonDocument.Parse(json);
            string text = d.RootElement.TryGetProperty("text", out JsonElement t) ? t.GetString() ?? string.Empty : string.Empty;
            if (text.Length == 0 || !d.RootElement.TryGetProperty("result", out JsonElement words) || words.GetArrayLength() == 0) return new Heard(string.Empty, 0, 0);
            return new Heard(text, words.EnumerateArray().Min(w => w.GetProperty("conf").GetDouble()), words[0].GetProperty("start").GetDouble());
        }
    }

    internal sealed class Recognizer(nint handle) : IDisposable
    {
        /// <summary>True when somebody has finished saying something; <see cref="Result"/> then has it.</summary>
        public bool Accept(byte[] sound) => vosk_recognizer_accept_waveform(handle, sound, sound.Length) == 1;
        public Heard Result() => Heard.FromJson(Marshal.PtrToStringUTF8(vosk_recognizer_result(handle)) ?? "{}");
        public Heard FinalResult() => Heard.FromJson(Marshal.PtrToStringUTF8(vosk_recognizer_final_result(handle)) ?? "{}");
        public bool HearsSomething()
        {
            using JsonDocument d = JsonDocument.Parse(Marshal.PtrToStringUTF8(vosk_recognizer_partial_result(handle)) ?? "{}");
            return d.RootElement.TryGetProperty("partial", out JsonElement p) && p.GetString() is { Length: > 0 };
        }
        public void Dispose()
        {
            if (handle != 0) vosk_recognizer_free(handle);
            handle = 0;
        }
    }

    [LibraryImport(Library)] private static partial void vosk_set_log_level(int level);
    [LibraryImport(Library)] private static partial nint vosk_model_new(byte[] path);
    [LibraryImport(Library)] private static partial int vosk_model_find_word(nint model, byte[] word);
    [LibraryImport(Library)] private static partial void vosk_model_free(nint model);
    [LibraryImport(Library)] private static partial nint vosk_recognizer_new_grm(nint model, float rate, byte[] grammar);
    [LibraryImport(Library)] private static partial void vosk_recognizer_set_words(nint recognizer, int words);
    [LibraryImport(Library)] private static partial int vosk_recognizer_accept_waveform(nint recognizer, byte[] data, int length);
    [LibraryImport(Library)] private static partial nint vosk_recognizer_result(nint recognizer);
    [LibraryImport(Library)] private static partial nint vosk_recognizer_final_result(nint recognizer);
    [LibraryImport(Library)] private static partial nint vosk_recognizer_partial_result(nint recognizer);
    [LibraryImport(Library)] private static partial void vosk_recognizer_free(nint recognizer);
}
