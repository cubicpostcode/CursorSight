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
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CursorSight.Models;
using SkiaSharp;

namespace CursorSight.Services
{
    /// <summary>What Ollama reports about an installed model.</summary>
    public sealed record OllamaModelInfo(bool SupportsVision, bool SupportsThinking);

    /// <summary>Result of an Ollama reachability check.</summary>
    public sealed record OllamaStatus(bool IsRunning, IReadOnlyList<string> Models, string? Error)
    {
        /// <summary>Digest and size of each installed model, as /api/tags reports them.</summary>
        public IReadOnlyList<OllamaModelEntry> Entries { get; init; } = Array.Empty<OllamaModelEntry>();
    }

    /// <summary>
    /// One installed model. <see cref="Digest"/> is the SHA-256 of the model's manifest: it identifies the exact files,
    /// while the tag (such as qwen3-vl:4b-instruct) can point to newer files after a later download.
    /// </summary>
    /// <summary>
    /// What CursorSight knows when it asks for a description: the pointer's spot in the crop, the title of the window in
    /// front, and the previous description when it is recent and in the same window. All of it stays on this PC.
    /// </summary>
    public sealed record VisionContext(int MarkX, int MarkY, string? Window = null, string? Previous = null);

    public sealed record OllamaModelEntry(string Name, string Digest, long SizeBytes)
    {
        /// <summary>The first 12 characters, as Ollama itself shows them.</summary>
        public string ShortDigest => Digest.Length > 12 ? Digest[..12] : Digest;
    }

    /// <summary>Thrown when the local Ollama server cannot be reached or returns an error.</summary>
    public sealed class OllamaUnavailableException : Exception
    {
        public OllamaUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// Zero-dependency client for a local Ollama server using only HttpClient and System.Text.Json.
    /// No request is ever made unless one of these methods is called by an explicit user action or setting.
    /// </summary>
    public sealed class OllamaVisionService
    {
        /// <summary>
        /// Instructions for the vision model. The image is a small square of the screen with a ring drawn on the pointer's
        /// spot, so the model is told what matters to a blind or low-vision person: the whole thing at the pointer first
        /// (the part, then the whole), its exact text, what pictures and shapes show, then one clue about what is nearby.
        /// Chosen by A/B testing on the recommended 4B model: 21 of 27 checks right against 15 for the earlier prompt,
        /// with shorter answers. The ring fixed most misses about which item is at the pointer.
        /// </summary>
        public const string SystemPrompt =
            "You are the eyes of a blind or low-vision person who is moving the mouse pointer over their screen to explore it. " +
            "The image is a small area of the screen. A thin magenta ring has been added to mark the exact spot the pointer is on; " +
            "the ring is not part of the screen: never describe it or count it as a circle, dot or shape in the picture. " +
            "Answer in one or two short, plain sentences, under 35 words, that sound natural when spoken.\n" +
            "1. First name the whole thing the ring is on: the whole button, link, icon, field, line of text, number, chart bar or picture, never a single letter or digit. " +
            "If it is part of something larger, name the part, then the whole: \"the elephant's ear, on a drawing of an elephant\".\n" +
            "2. Read its words or numbers exactly as written. If the spot is on a word inside a sentence or line, read that whole sentence or line. " +
            "Never invent or complete text you cannot read.\n" +
            "3. Recognise what pictures, icons, outlines and shapes show, such as an animal, object, person, logo or symbol, even from simple lines " +
            "or without colour, and say what an icon is for if it is clear. If you are not sure, give your best guess with \"looks like\".\n" +
            "4. Then, only if it helps, add one useful clue about what is nearby and in which direction: left, right, above or below.\n" +
            "Use the context you are given (the window, and what you said last) to make sense of the screen. If the spot is still on the same thing " +
            "you described last, do not repeat yourself: say which part it is on now or what is new.\n" +
            "Never mention the ring, the pointer, the image, cropping or picture quality. No lists, no markdown.";

        /// <summary>
        /// The question sent with each image, with what CursorSight knows about the moment: the window in front, and the
        /// last description if it was in the same window a moment ago, so the model can say what changed instead of repeating.
        /// </summary>
        public static string BuildDescribePrompt(VisionContext? context)
        {
            var sb = new StringBuilder();
            string window = Shorten(context?.Window, 100);
            if (window.Length > 0) sb.Append("I am in the window \"").Append(window).Append("\". ");
            string previous = Shorten(context?.Previous, 300);
            if (previous.Length > 0) sb.Append("Last time you said: \"").Append(previous).Append("\" ");
            sb.Append("What is at the marked spot now?");
            return sb.ToString();

            static string Shorten(string? text, int max)
            {
                string t = (text ?? string.Empty).Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ').Trim();
                return t.Length <= max ? t : t[..max].TrimEnd() + "â€¦";
            }
        }

        /// <summary>Draws the ring the prompt refers to on a copy of the crop, at the pointer's spot.</summary>
        private static SKBitmap MarkPointer(SKBitmap crop, int x, int y)
        {
            SKBitmap marked = crop.Copy();
            float r = Math.Max(8f, Math.Min(crop.Width, crop.Height) * 14f / 448f);
            float stroke = Math.Max(2f, r / 5f);
            using var canvas = new SKCanvas(marked);
            using var halo = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = stroke * 0.7f, Color = SKColors.White };
            using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = stroke, Color = new SKColor(255, 0, 255) };
            canvas.DrawCircle(x, y, r + stroke * 0.8f, halo);
            canvas.DrawCircle(x, y, r, ring);
            canvas.Flush();
            return marked;
        }

        /// <summary>Oldest Ollama version known to run the recommended Qwen3-VL models.</summary>
        public static readonly Version MinimumVersion = new(0, 12, 7);

        /// <summary>How long Ollama keeps the model in memory after each use, so the next description is fast.</summary>
        public const string KeepAlive = "30m";

        // One shared HttpClient for the whole process; per-call timeouts come from linked CancellationTokens.
        private static readonly HttpClient Http = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseProxy = false,
            // Never follow a redirect: a local endpoint must not be able to send the request (and the screen image) elsewhere.
            AllowAutoRedirect = false,
            ConnectCallback = ConnectLoopbackFirstAsync
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        private static readonly Regex ThinkBlock = new("<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

        private static readonly Regex SentenceEnd = new(@"(?<=[.!?])\s+", RegexOptions.Compiled);

        private readonly Func<string> _endpoint;
        private readonly Func<string> _model;
        private readonly Dictionary<string, OllamaModelInfo> _infoCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _infoLock = new();

        public OllamaVisionService(Func<string> endpoint, Func<string> model)
        {
            _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
            _model = model ?? throw new ArgumentNullException(nameof(model));
        }

        /// <summary>
        /// Ollama listens on 127.0.0.1 by default, but Windows resolves "localhost" to the IPv6 address ::1 first, and a refused
        /// IPv6 connection can take about 2 seconds before .NET falls back. Connecting to IPv4 first makes the first contact
        /// instant, so a running Ollama is never mistaken for a stopped one.
        /// </summary>
        private static async ValueTask<Stream> ConnectLoopbackFirstAsync(SocketsHttpConnectionContext context, CancellationToken ct)
        {
            DnsEndPoint target = context.DnsEndPoint;
            IPAddress[] addresses = string.Equals(target.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                ? new[] { IPAddress.Loopback, IPAddress.IPv6Loopback }
                : await Dns.GetHostAddressesAsync(target.Host, ct).ConfigureAwait(false);

            SocketException? last = null;
            foreach (IPAddress address in addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetworkV6 ? 1 : 0))
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, target.Port), ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (SocketException ex)
                {
                    socket.Dispose();
                    last = ex;
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
            throw last ?? new SocketException((int)SocketError.HostNotFound);
        }

        /// <summary>GET /api/tags with a 3-second timeout. Never throws for connectivity problems.</summary>
        public async Task<OllamaStatus> CheckStatusAsync(CancellationToken ct)
        {
            if (!TryBuildUri("/api/tags", out Uri? uri, out string? error)) return new OllamaStatus(false, Array.Empty<string>(), error);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using HttpResponseMessage response = await Http.GetAsync(uri, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return new OllamaStatus(false, Array.Empty<string>(), $"Ollama returned HTTP {(int)response.StatusCode}.");
                }

                string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                var models = new List<string>();
                var entries = new List<OllamaModelEntry>();
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.TryGetProperty("models", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement m in arr.EnumerateArray())
                        {
                            string? name = m.TryGetProperty("name", out JsonElement n) ? n.GetString()
                                : m.TryGetProperty("model", out JsonElement mm) ? mm.GetString() : null;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            models.Add(name);
                            string digest = m.TryGetProperty("digest", out JsonElement d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? string.Empty : string.Empty;
                            if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) digest = digest[7..];
                            long size = m.TryGetProperty("size", out JsonElement sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out long bytes) ? bytes : 0;
                            entries.Add(new OllamaModelEntry(name, digest.ToLowerInvariant(), size));
                        }
                    }
                }
                return new OllamaStatus(true, models, null) { Entries = entries };
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new OllamaStatus(false, Array.Empty<string>(), "Ollama did not respond.");
            }
            catch (HttpRequestException ex)
            {
                return new OllamaStatus(false, Array.Empty<string>(), "Ollama is not running. " + ex.Message);
            }
            catch (JsonException)
            {
                return new OllamaStatus(false, Array.Empty<string>(), "Unexpected response from Ollama.");
            }
        }

        /// <summary>
        /// Streams POST /api/pull and reports overall download percentage (0-100, monotonic).
        /// Throws <see cref="OllamaUnavailableException"/> on connection or server errors.
        /// </summary>
        public async Task PullModelAsync(string modelName, IProgress<int>? progress, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(modelName)) throw new OllamaUnavailableException("No model name was given.");
            GuardModelName(modelName.Trim());
            if (!TryBuildUri("/api/pull", out Uri? uri, out string? error)) throw new OllamaUnavailableException(error!);

            var body = new JsonObject
            {
                ["name"] = modelName,
                ["model"] = modelName,
                ["stream"] = true
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };

            HttpResponseMessage response;
            try
            {
                response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new OllamaUnavailableException("Local vision is offline.", ex);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    string err = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    throw new OllamaUnavailableException(ExtractError(err) ?? $"Ollama returned HTTP {(int)response.StatusCode}.");
                }

                var totals = new Dictionary<string, (long Total, long Completed)>(StringComparer.Ordinal);
                int lastReported = -1;
                bool success = false;

                await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (true)
                {
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    JsonNode? node;
                    try { node = JsonNode.Parse(line); }
                    catch (JsonException) { continue; }
                    if (node is not JsonObject obj) continue;

                    if (obj["error"] is JsonNode errNode)
                    {
                        throw new OllamaUnavailableException(errNode.ToString());
                    }

                    string status = obj["status"]?.GetValue<string>() ?? string.Empty;
                    if (string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
                    {
                        success = true;
                        continue;
                    }

                    string? digest = obj["digest"]?.GetValue<string>();
                    long total = TryGetLong(obj["total"]);
                    long completed = TryGetLong(obj["completed"]);
                    if (!string.IsNullOrEmpty(digest) && total > 0)
                    {
                        totals[digest] = (total, Math.Min(completed, total));
                        long sumTotal = 0, sumDone = 0;
                        foreach ((long t, long c) in totals.Values)
                        {
                            sumTotal += t;
                            sumDone += c;
                        }

                        int percent = sumTotal > 0 ? (int)Math.Clamp(sumDone * 100 / sumTotal, 0, 99) : 0;
                        if (percent > lastReported)
                        {
                            lastReported = percent;
                            progress?.Report(percent);
                        }
                    }
                }

                if (!success) throw new OllamaUnavailableException("The model download ended before it finished.");
                progress?.Report(100);
            }
        }

        /// <summary>Asks the configured vision model for a short spoken description of the crop. See <see cref="DescribeStreamingAsync"/>.</summary>
        public Task<string> DescribeCropAsync(SKBitmap crop, CancellationToken ct, VisionContext? context = null) =>
            DescribeStreamingAsync(crop, null, ct, context);

        /// <summary>
        /// Encodes the crop as raw Base64 PNG and streams a description from the configured vision model. Each complete
        /// sentence is passed to <paramref name="onSentence"/> as soon as it arrives, so speech can start before the model
        /// has finished. Returns the whole description. Throws <see cref="OllamaUnavailableException"/> if Ollama is
        /// offline, the model is missing, cannot see images, or is an online (cloud) model. <paramref name="context"/> gives
        /// the pointer's spot in the crop (the centre if omitted), the window in front and the previous description.
        /// </summary>
        public async Task<string> DescribeStreamingAsync(SKBitmap crop, Action<string>? onSentence, CancellationToken ct, VisionContext? context = null)
        {
            ArgumentNullException.ThrowIfNull(crop);
            string model = (_model() ?? string.Empty).Trim();
            GuardModelName(model);
            if (!TryBuildUri("/api/chat", out Uri? uri, out string? error)) throw new OllamaUnavailableException(error!);

            OllamaModelInfo info = await GetModelInfoAsync(model, ct).ConfigureAwait(false);
            if (!info.SupportsVision) throw new OllamaUnavailableException($"The model {model} cannot see images. Choose a vision model such as {AppSettingsModels.Recommended}.");

            string base64;
            using (SKBitmap marked = MarkPointer(crop, context?.MarkX ?? crop.Width / 2, context?.MarkY ?? crop.Height / 2))
            using (SKData data = marked.Encode(SKEncodedImageFormat.Png, 100))
            {
                if (data == null) throw new InvalidOperationException("Could not encode the screen capture.");
                base64 = Convert.ToBase64String(data.AsSpan());
            }

            JsonObject body = ChatBody(model, info, SystemPrompt, BuildDescribePrompt(context), base64, stream: true, maxTokens: 120);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(150));
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };

            var full = new StringBuilder();
            var pending = new StringBuilder();
            try
            {
                using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    string err = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                    throw new OllamaUnavailableException(ExtractError(err) ?? $"Ollama returned HTTP {(int)response.StatusCode}.");
                }

                await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                bool inThink = false;
                while (await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) is string line)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    JsonNode? node;
                    try { node = JsonNode.Parse(line); }
                    catch (JsonException) { continue; }
                    if (node is not JsonObject obj) continue;
                    if (obj["error"] is JsonNode errNode) throw new OllamaUnavailableException(errNode.ToString());

                    string piece = obj["message"]?["content"]?.GetValue<string>() ?? string.Empty;
                    // Some models still write their reasoning inline; never speak it.
                    if (piece.Contains("<think>", StringComparison.OrdinalIgnoreCase)) inThink = true;
                    if (inThink)
                    {
                        int close = piece.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
                        if (close < 0) continue;
                        piece = piece[(close + 8)..];
                        inThink = false;
                    }
                    full.Append(piece);
                    pending.Append(piece);
                    if (onSentence != null) FlushSentences(pending, onSentence, final: false);
                    if (obj["done"]?.GetValue<bool>() == true) break;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new OllamaUnavailableException("Local vision timed out.");
            }
            catch (HttpRequestException ex)
            {
                throw new OllamaUnavailableException("Local vision is offline.", ex);
            }

            if (onSentence != null) FlushSentences(pending, onSentence, final: true);
            return CleanDescription(full.ToString());
        }

        private static void FlushSentences(StringBuilder pending, Action<string> onSentence, bool final)
        {
            string text = pending.ToString();
            string[] parts = SentenceEnd.Split(text);
            int complete = final ? parts.Length : parts.Length - 1;
            int consumed = 0;
            for (int i = 0; i < complete; i++)
            {
                string sentence = CleanDescription(parts[i]);
                consumed += parts[i].Length;
                if (sentence.Length > 0) onSentence(sentence);
            }
            if (final)
            {
                pending.Clear();
                return;
            }
            if (complete > 0)
            {
                int index = text.IndexOf(parts[complete], consumed, StringComparison.Ordinal);
                pending.Clear().Append(index >= 0 ? text[index..] : parts[complete]);
            }
        }

        private static JsonObject ChatBody(string model, OllamaModelInfo info, string system, string user, string? base64Image, bool stream, int maxTokens)
        {
            var userMessage = new JsonObject { ["role"] = "user", ["content"] = user };
            if (base64Image != null) userMessage["images"] = new JsonArray { base64Image };
            var body = new JsonObject
            {
                ["model"] = model,
                ["stream"] = stream,
                ["keep_alive"] = KeepAlive,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = system },
                    userMessage
                },
                ["options"] = new JsonObject { ["temperature"] = 0.2, ["num_predict"] = maxTokens }
            };
            // Thinking makes small models slow and wordy; descriptions should start in seconds.
            if (info.SupportsThinking) body["think"] = false;
            return body;
        }

        /// <summary>
        /// Loads the model (and its image encoder) into memory with a tiny image, so the first real description is fast.
        /// Returns true when the model answered. Throws <see cref="OllamaUnavailableException"/> on errors.
        /// </summary>
        public async Task<bool> WarmUpAsync(CancellationToken ct)
        {
            string model = (_model() ?? string.Empty).Trim();
            GuardModelName(model);
            if (!TryBuildUri("/api/chat", out Uri? uri, out string? error)) throw new OllamaUnavailableException(error!);
            OllamaModelInfo info = await GetModelInfoAsync(model, ct).ConfigureAwait(false);

            string base64;
            using (var tiny = new SKBitmap(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Opaque)))
            {
                tiny.Erase(SKColors.White);
                using SKData data = tiny.Encode(SKEncodedImageFormat.Png, 100);
                base64 = Convert.ToBase64String(data.AsSpan());
            }
            JsonObject body = ChatBody(model, info, "Reply with one word.", "Say ready.", info.SupportsVision ? base64 : null, stream: false, maxTokens: 3);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(240));
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            try
            {
                using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return true;
                string err = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                throw new OllamaUnavailableException(ExtractError(err) ?? $"Ollama returned HTTP {(int)response.StatusCode}.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new OllamaUnavailableException("The vision model took too long to load.");
            }
            catch (HttpRequestException ex)
            {
                throw new OllamaUnavailableException("Local vision is offline.", ex);
            }
        }

        /// <summary>GET /api/version with a 2-second timeout. Returns null if Ollama does not answer.</summary>
        public async Task<Version?> GetVersionAsync(CancellationToken ct)
        {
            if (!TryBuildUri("/api/version", out Uri? uri, out _)) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                string json = await Http.GetStringAsync(uri, timeout.Token).ConfigureAwait(false);
                string? text = JsonNode.Parse(json)?["version"]?.GetValue<string>();
                return ParseVersion(text);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                return null;
            }
        }

        /// <summary>Parses "0.12.7", "0.13.0-rc1" and similar into a comparable version.</summary>
        public static Version? ParseVersion(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            Match m = Regex.Match(text, @"(\d+)\.(\d+)(?:\.(\d+))?");
            if (!m.Success) return null;
            return new Version(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture),
                m.Groups[3].Success ? int.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) : 0);
        }

        /// <summary>POST /api/show: whether the model can see images and think. Cached per model name.</summary>
        public async Task<OllamaModelInfo> GetModelInfoAsync(string model, CancellationToken ct)
        {
            lock (_infoLock)
            {
                if (_infoCache.TryGetValue(model, out OllamaModelInfo? cached)) return cached;
            }
            if (!TryBuildUri("/api/show", out Uri? uri, out string? error)) throw new OllamaUnavailableException(error!);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var body = new JsonObject { ["model"] = model };
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            try
            {
                using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
                string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    string? message = ExtractError(json);
                    throw new OllamaUnavailableException(message ?? $"The vision model {model} is not installed.");
                }
                bool vision = false, thinking = false;
                if (JsonNode.Parse(json)?["capabilities"] is JsonArray caps)
                {
                    foreach (JsonNode? cap in caps)
                    {
                        string c = cap?.GetValue<string>() ?? string.Empty;
                        if (c.Equals("vision", StringComparison.OrdinalIgnoreCase)) vision = true;
                        if (c.Equals("thinking", StringComparison.OrdinalIgnoreCase)) thinking = true;
                    }
                }
                else
                {
                    // Older Ollama versions do not report capabilities: assume a vision model, without thinking.
                    vision = true;
                }
                var info = new OllamaModelInfo(vision, thinking);
                lock (_infoLock) _infoCache[model] = info;
                return info;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new OllamaUnavailableException("Ollama did not respond.");
            }
            catch (HttpRequestException ex)
            {
                throw new OllamaUnavailableException("Local vision is offline.", ex);
            }
            catch (JsonException ex)
            {
                throw new OllamaUnavailableException("Unexpected response from Ollama.", ex);
            }
        }

        /// <summary>Forgets cached model details (after a download or a model change).</summary>
        public void ClearModelCache()
        {
            lock (_infoLock) _infoCache.Clear();
        }

        // ------------------------------------------------------------------ plug-and-play helpers

        /// <summary>
        /// True for models that run on Ollama's online service instead of this PC (tags such as "cloud" or "â€¦-cloud").
        /// CursorSight never uses them, because screen content would leave the computer.
        /// </summary>
        public static bool IsCloudModel(string? model)
        {
            string m = (model ?? string.Empty).Trim().ToLowerInvariant();
            int colon = m.IndexOf(':');
            string tag = colon >= 0 ? m[(colon + 1)..] : string.Empty;
            return tag == "cloud" || tag.EndsWith("-cloud", StringComparison.Ordinal) || m.EndsWith("-cloud", StringComparison.Ordinal);
        }

        private static void GuardModelName(string model)
        {
            if (model.Length == 0) throw new OllamaUnavailableException("No vision model is selected.");
            if (IsCloudModel(model))
            {
                throw new OllamaUnavailableException($"{model} is an online model that would send your screen to the internet. CursorSight only uses models that run on this PC.");
            }
        }

        /// <summary>
        /// True when the endpoint is an http(s) address on this computer (localhost, 127.x.x.x or ::1) without a user name
        /// or password in it. CursorSight only ever talks to such an address, so screen images never leave the PC.
        /// </summary>
        public static bool IsLocalEndpoint(string? endpoint) => AppSettings.IsLocalEndpoint(endpoint);

        /// <summary>Is the model in Ollama's installed list? "name" without a tag means "name:latest".</summary>
        public static bool IsInstalled(IReadOnlyList<string> installed, string model)
        {
            string want = WithTag(model);
            foreach (string m in installed)
            {
                if (string.Equals(WithTag(m), want, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>The installed entry for a model name (":latest" is implied when no tag is given), or null.</summary>
        public static OllamaModelEntry? FindEntry(IReadOnlyList<OllamaModelEntry> entries, string model)
        {
            string want = WithTag(model);
            foreach (OllamaModelEntry e in entries)
            {
                if (string.Equals(WithTag(e.Name), want, StringComparison.OrdinalIgnoreCase)) return e;
            }
            return null;
        }

        private static string WithTag(string model)
        {
            string m = (model ?? string.Empty).Trim();
            return m.Contains(':', StringComparison.Ordinal) ? m : m + ":latest";
        }

        /// <summary>
        /// The Ollama desktop app installed for this user, or null. The Windows installer puts it in
        /// %LOCALAPPDATA%\Programs\Ollama and needs no administrator rights.
        /// </summary>
        public static string? FindInstalledOllamaApp()
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama");
            foreach (string name in new[] { "ollama app.exe", "ollama.exe" })
            {
                string path = Path.Combine(folder, name);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        /// <summary>Folder where Ollama stores models (OLLAMA_MODELS, or %USERPROFILE%\.ollama\models).</summary>
        public static string ModelsFolder()
        {
            string? custom = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
            if (!string.IsNullOrWhiteSpace(custom)) return custom.Trim();
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
        }

        /// <summary>Free space in gigabytes on the drive that holds Ollama's models, or -1 if unknown.</summary>
        public static double FreeSpaceGb()
        {
            try
            {
                string? root = Path.GetPathRoot(Path.GetFullPath(ModelsFolder()));
                if (string.IsNullOrEmpty(root)) return -1;
                return new DriveInfo(root).AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return -1;
            }
        }

        /// <summary>Installed memory in gigabytes, or 0 if Windows does not say.</summary>
        public static double TotalMemoryGb()
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref status) ? status.ullTotalPhys / 1024.0 / 1024.0 / 1024.0 : 0;
        }

        /// <summary>
        /// The model CursorSight recommends for this PC. Qwen3-VL instruct models read screen text and interface elements well,
        /// answer without slow "thinking", and are small downloads. PCs with less than 8 GB of memory get the 2B model.
        /// </summary>
        public static string RecommendedModel()
        {
            double gb = TotalMemoryGb();
            return gb > 0 && gb < 7.5 ? AppSettingsModels.Light : AppSettingsModels.Recommended;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        private bool TryBuildUri(string path, out Uri? uri, out string? error)
        {
            string endpoint = (_endpoint() ?? string.Empty).Trim().TrimEnd('/');
            if (!IsLocalEndpoint(endpoint))
            {
                // Last line of defence: whatever the settings say, nothing is sent to another computer.
                uri = null;
                error = "The Ollama address must be on this PC, such as http://localhost:11434. Reset it in Settings, Vision.";
                return false;
            }
            if (Uri.TryCreate(endpoint + path, UriKind.Absolute, out uri))
            {
                error = null;
                return true;
            }

            uri = null;
            error = "The Ollama endpoint address is not valid.";
            return false;
        }

        private static string CleanDescription(string raw)
        {
            string text = ThinkBlock.Replace(raw ?? string.Empty, " ");
            text = Whitespace.Replace(text, " ").Trim().Trim('"', '\'', '*', ' ');
            text = text.Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal);
            if (text.Length > 300) text = text[..300].TrimEnd() + ".";
            return text;
        }

        private static long TryGetLong(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue(out long l)) return l;
            return 0;
        }

        private static string? ExtractError(string json)
        {
            try
            {
                return JsonNode.Parse(json)?["error"]?.GetValue<string>();
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                return null;
            }
        }
    }
}

